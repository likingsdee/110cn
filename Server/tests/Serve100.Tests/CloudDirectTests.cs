using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CloudDirectTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Direct launch grants bind account and reject invalid signature lifetime and encoding", Tickets);
        yield return ("Direct TLS admission preserves native game and channel framing and reusable grant", Framing);
        yield return ("Direct TLS peer closing before a grant is recorded without a connection failure", MissingProof);
        yield return ("Direct TLS rejects missing invalid and slow proof before lifecycle", Rejected);
        yield return ("Direct TLS classifies unauthenticated probes timeouts invalid grants and resets without error logs", AdmissionClassification);
        yield return ("Direct TLS malformed and slow handshakes release bounded slots on stop", Stop);
        yield return ("Direct TLS peer close cancels blocked dispatch with bounded receive queue", PeerClose);
        yield return ("Public direct binding requires explicit authenticated admission and local stays loopback", Configuration);
        yield return ("Direct Host preflight requires both enable flags and cloud account schema before runtime", Preflight);
        yield return ("Direct advertised IPv4 occupies existing channel and login fields", Endpoints);
    }

    private static Task Tickets()
    {
        byte[] key=RandomNumberGenerator.GetBytes(32);
        var now=DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        byte[] grant=CloudDirectTicket.Create(key,"cloud:42",now,now.AddHours(12));
        var proof=CloudDirectTicket.Verify(key,grant,now);
        Check.Equal("cloud:42",proof.Account);Check.Equal(now.AddHours(12).ToUnixTimeSeconds(),proof.Expiry);
        string[] fields=Encoding.ASCII.GetString(grant)[CloudDirectTicket.Prefix.Length..^1].Split('|');
        byte[] expected=HMACSHA256.HashData(key,Encoding.ASCII.GetBytes(string.Join('|',fields[..3])));
        Check.Bytes(expected,Convert.FromHexString(fields[3]));
        Check.Equal(32,proof.Nonce.Length);
        Check.Throws<InvalidDataException>(()=>CloudDirectTicket.Verify(key,grant,now.AddHours(12)));
        Check.Throws<InvalidDataException>(()=>CloudDirectTicket.Verify(RandomNumberGenerator.GetBytes(32),grant,now));
        byte[] tampered=(byte[])grant.Clone();tampered[CloudDirectTicket.Prefix.Length+6]=(byte)'9';
        Check.Throws<InvalidDataException>(()=>CloudDirectTicket.Verify(key,tampered,now));
        Check.Throws<InvalidDataException>(()=>CloudDirectTicket.Verify(key,grant[..^1],now));
        Check.Throws<ArgumentException>(()=>CloudDirectTicket.Create(key,"cloud:01",now,now.AddHours(1)));
        Check.Throws<ArgumentException>(()=>CloudDirectTicket.Create(key,"cloud:42",now,now.AddHours(12).AddSeconds(1)));
        Check.Throws<ArgumentException>(()=>CloudDirectTicket.Create(key,"cloud:42",now,now));
        return Task.CompletedTask;
    }

    private static async Task Framing()
    {
        using var certificate=Certificate();byte[] key=RandomNumberGenerator.GetBytes(32);
        var sink=new MemorySink();var lifecycle=new CaptureLifecycle();
        var routes=new RouteRegistry(new[] {TransportKind.Channel,TransportKind.Game}.Select(kind=>
            new KeyValuePair<RouteKey,IFrameHandler>(new(kind,PacketDirection.ClientToServer,kind==TransportKind.Channel?(byte)0:(byte)1,77),new Echo())));
        await using var server=Server(certificate,key,sink,lifecycle,routes,native140:true);
        await server.StartAsync();using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var now=DateTimeOffset.UtcNow;byte[] grant=CloudDirectTicket.Create(key,"cloud:42",now,now.AddHours(1));
        foreach(var kind in new[] {TransportKind.Channel,TransportKind.Game})
        {
            using var client=new TcpClient();await client.ConnectAsync(IPAddress.Loopback,kind==TransportKind.Game?server.GamePort:server.ChannelPort,timeout.Token);
            await using var stream=await Tls(client,certificate,timeout.Token);
            Check.Equal(kind==TransportKind.Game?1:0,lifecycle.Count);
            await stream.WriteAsync(grant.AsMemory(0,8),timeout.Token);
            byte[] body=[1,2,3,4,5];
            byte[] request=kind==TransportKind.Game?PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,77,123,body)
                :PacketCodec.EncodeChannel(PacketDirection.ClientToServer,77,body);
            await stream.WriteAsync(grant.AsMemory(8).ToArray().Concat(request).ToArray(),timeout.Token);
            byte[] accepted=new byte[Encoding.ASCII.GetByteCount(CloudDirectTicket.Accepted)];await stream.ReadExactlyAsync(accepted,timeout.Token);
            Check.Equal("S9A1-DIRECT-OK1\n",Encoding.ASCII.GetString(accepted));
            byte[] expected=kind==TransportKind.Game?PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,77,123,body)
                :PacketCodec.EncodeChannel(PacketDirection.ServerToClient,77,body);
            byte[] reply=new byte[expected.Length];await stream.ReadExactlyAsync(reply,timeout.Token);Check.Bytes(expected,reply);
        }
        await server.StopAsync();Check.Equal(2,lifecycle.Count);Check.True(lifecycle.Accounts.All(a=>a=="cloud:42"));
        Check.True(lifecycle.Addresses.All(a=>a=="203.0.113.42"));
        Check.True(sink.Traces.All(t=>!Encoding.ASCII.GetString(t.Raw).Contains("S9A1-DIRECT",StringComparison.Ordinal)));
        Check.True(sink.Traces.All(t=>!(t.Detail??"").Contains(Encoding.ASCII.GetString(grant),StringComparison.Ordinal)));
    }

    private static async Task Rejected()
    {
        using var certificate=Certificate();byte[] key=RandomNumberGenerator.GetBytes(32);
        var sink=new MemorySink();var log=new CaptureLogger();var lifecycle=new CaptureLifecycle();
        await using var server=Server(certificate,key,sink,lifecycle,timeout:TimeSpan.FromMilliseconds(350),log:log);
        await server.StartAsync();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var now=DateTimeOffset.UtcNow;
        byte[] wrongKeyGrant=CloudDirectTicket.Create(RandomNumberGenerator.GetBytes(32),"cloud:42",now,now.AddHours(1));
        byte[] expiredGrant=CloudDirectTicket.Create(key,"cloud:42",now.AddHours(-2),now.AddHours(-1));
        foreach(byte[] proof in new byte[][] {[],"wrong\n"u8.ToArray(),new byte[257],wrongKeyGrant,expiredGrant})
        {
            using var client=new TcpClient();await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await using var stream=await Tls(client,certificate,deadline.Token);
            if(proof.Length!=0)await stream.WriteAsync(proof,deadline.Token);
            try {Check.Equal(0,await stream.ReadAsync(new byte[1],deadline.Token));}catch(IOException){}
        }
        await Check.Eventually(()=>server.ClosedConnections==5);
        Check.Equal(0,lifecycle.Count);
        Check.Equal(5,sink.Count("CloudAdmissionRejected"));
        Check.Equal(0,sink.Count("ConnectionFailure"));
        Check.Equal(0,log.ErrorCount);
        Check.True(sink.Traces.Where(t=>t.Outcome=="CloudAdmissionRejected")
            .Any(t=>t.Detail=="Authentication timed out during launch grant read."));
        Check.True(sink.Traces.Where(t=>t.Outcome=="CloudAdmissionRejected")
            .Count(t=>t.Detail=="Direct launch grant malformed.")==2);
        Check.True(sink.Traces.Any(t=>t.Detail=="Direct launch grant expired."));
        Check.True(sink.Traces.Any(t=>t.Detail=="Direct launch grant signature mismatch."));
        Check.True(sink.Traces.All(t=>!(t.Detail??"").Contains("S9A1-DIRECT",StringComparison.Ordinal)
            &&!(t.Detail??"").Contains("wrong",StringComparison.Ordinal)));
        await server.StopAsync();Check.Equal(0,server.ActiveConnections);
    }

    private static async Task AdmissionClassification()
    {
        using var certificate=Certificate();byte[] key=RandomNumberGenerator.GetBytes(32);
        var sink=new MemorySink();var log=new CaptureLogger();var lifecycle=new CaptureLifecycle();
        await using var server=Server(certificate,key,sink,lifecycle,timeout:TimeSpan.FromMilliseconds(300),log:log);
        await server.StartAsync();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        // 1. Plaintext non-TLS probe on public port.
        using(var probe=new TcpClient())
        {
            await probe.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await probe.GetStream().WriteAsync("GET / HTTP/1.1\r\nHost: example\r\n\r\n"u8.ToArray(),deadline.Token);
            await Check.Eventually(()=>server.ClosedConnections==1);
        }
        // 2. Slow TLS handshake timing out before ClientHello completes.
        using(var slowTls=new TcpClient())
        {
            await slowTls.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await Check.Eventually(()=>server.ClosedConnections==2);
        }
        // 3. Peer immediate disconnect/RST during TLS handshake.
        using(var rst=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){LingerState=new(true,0)})
        {
            await rst.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            rst.Close();
            await Check.Eventually(()=>server.ClosedConnections==3);
        }
        // 4. Partial grant without newline followed by peer EOF.
        using(var partial=new TcpClient())
        {
            await partial.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await using var stream=await Tls(partial,certificate,deadline.Token);
            await stream.WriteAsync("S9A1-DIRECT/1 cloud:99"u8.ToArray(),deadline.Token);
            await stream.ShutdownAsync();
            await Check.Eventually(()=>server.ClosedConnections==4);
        }
        Check.Equal(0,lifecycle.Count);
        Check.Equal(4,sink.Count("CloudAdmissionRejected"));
        Check.Equal(0,sink.Count("ConnectionFailure"));
        Check.Equal(0,log.ErrorCount);
        var details=sink.Traces.Where(t=>t.Outcome=="CloudAdmissionRejected").Select(t=>t.Detail).ToArray();
        Check.True(details.Contains("TLS handshake failed."));
        Check.True(details.Contains("Authentication timed out during TLS handshake."));
        Check.True(details.Contains("Peer disconnected during admission.")||details.Contains("Direct launch grant missing."));
        Check.True(details.All(d=>!(d??"").Contains("cloud:99",StringComparison.Ordinal)&&!(d??"").Contains("HTTP/1.1",StringComparison.Ordinal)));
        await server.StopAsync();
    }

    private static async Task MissingProof()
    {
        using var certificate=Certificate();byte[] key=RandomNumberGenerator.GetBytes(32);
        var sink=new MemorySink();var lifecycle=new CaptureLifecycle();
        await using var server=Server(certificate,key,sink,lifecycle);
        await server.StartAsync();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using(var client=new TcpClient())
        {
            await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await using var stream=await Tls(client,certificate,deadline.Token);
            await stream.ShutdownAsync();
            await Check.Eventually(()=>server.ClosedConnections==1);
        }
        Check.Equal(0,lifecycle.Count);
        Check.True(sink.Count("CloudAdmissionRejected")==1,
            string.Join("; ",sink.Traces.Select(t=>t.Outcome+":"+t.Detail)));
        Check.Equal(0,sink.Count("ConnectionFailure"));
    }

    private static async Task Stop()
    {
        using var certificate=Certificate();byte[] key=RandomNumberGenerator.GetBytes(32);
        var sink=new MemorySink();var log=new CaptureLogger();var lifecycle=new CaptureLifecycle();
        await using var server=Server(certificate,key,sink,lifecycle,log:log);
        await server.StartAsync();using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using(var malformed=new TcpClient())
        {
            await malformed.ConnectAsync(IPAddress.Loopback,server.GamePort,timeout.Token);
            await malformed.GetStream().WriteAsync("not tls\n"u8.ToArray(),timeout.Token);
            await Check.Eventually(()=>server.ClosedConnections>0);Check.Equal(0,lifecycle.Count);
        }
        Check.Equal(1,sink.Count("CloudAdmissionRejected"));
        using var slow=new TcpClient();await slow.ConnectAsync(IPAddress.Loopback,server.GamePort,timeout.Token);
        await Check.Eventually(()=>server.ActiveConnections==1);
        await server.StopAsync().WaitAsync(timeout.Token);Check.Equal(0,server.ActiveConnections);Check.Equal(2,server.AvailableConnectionSlots);
        // Server shutdown cancellation stays an expected close rather than asecond admission rejection or error.
        Check.Equal(1,sink.Count("CloudAdmissionRejected"));
        Check.Equal(0,sink.Count("ConnectionFailure"));
        Check.Equal(0,log.ErrorCount);
    }

    private static Task Configuration()
    {
        Check.Throws<InvalidOperationException>(()=>new ServerOptions {Address="0.0.0.0"}.Validate());
        Check.Throws<InvalidOperationException>(()=>new ServerOptions {CloudDirectEnabled=true,Address="::",AdvertisedAddress="203.0.113.42"}.Validate());
        Check.Throws<InvalidOperationException>(()=>new ServerOptions {CloudDirectEnabled=true,Address="0.0.0.0"}.Validate());
        Check.Throws<InvalidOperationException>(()=>new ServerOptions {CloudDirectEnabled=true,AdvertisedAddress="0.1.2.3"}.Validate());
        Check.Throws<InvalidOperationException>(()=>new TcpServer(new ServerOptions {CloudDirectEnabled=true,Address="0.0.0.0",AdvertisedAddress="203.0.113.42"},
            RouteRegistry.Foundation(),new MemorySink(),NullLogger.Instance));
        new ServerOptions {CloudDirectEnabled=true,Address="0.0.0.0",AdvertisedAddress="203.0.113.42"}.Validate();
        new LocalEntryOptions {LocalAccountEnabled=true,ChannelScript="synthetic"}.Validate(false,
            new ServerOptions {CloudDirectEnabled=true,Address="0.0.0.0",AdvertisedAddress="203.0.113.42"});
        new ServerOptions().Validate();return Task.CompletedTask;
    }

    private static async Task Preflight()
    {
        foreach(var (configured,enabled,cloud,message) in new[]
        {
            (true,true,false,"requires S9A1_CLOUD_ENABLED=true"),
            (true,false,true,"requires both Server:CloudDirectEnabled"),
            (false,true,true,"requires both Server:CloudDirectEnabled")
        })
        {
            string root=Path.Combine(Program.Work,"direct-preflight-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root,"config"));
            await File.WriteAllTextAsync(Path.Combine(root,"config/server.json"),System.Text.Json.JsonSerializer.Serialize(new
            {
                Server=new {CloudDirectEnabled=configured,Address=configured?"0.0.0.0":"127.0.0.1",AdvertisedAddress=configured?"203.0.113.42":"127.0.0.1"},
                Gameplay=new {LocalAccountEnabled=true,ChannelScript="synthetic-not-read"}
            }));
            var start=new ProcessStartInfo("dotnet") {UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true};
            start.ArgumentList.Add(typeof(TcpServer).Assembly.Location);start.ArgumentList.Add("--root");start.ArgumentList.Add(root);
            foreach(string name in start.Environment.Keys.Where(name=>name.StartsWith(EffectiveConfiguration.EnvironmentPrefix,StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(name);
            start.Environment["S9A1_CLOUD_DIRECT_ENABLED"]=enabled?"true":"false";
            start.Environment["S9A1_CLOUD_ENABLED"]=cloud?"true":"false";
            start.Environment.Remove("HF100_GATEWAY_CERTIFICATE");
            using var process=Process.Start(start)??throw new InvalidOperationException("Host preflight did not start");
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(8));
            Task<string> stderr=process.StandardError.ReadToEndAsync(deadline.Token),stdout=process.StandardOutput.ReadToEndAsync(deadline.Token);
            try
            {
                await process.WaitForExitAsync(deadline.Token);string error=await stderr;await stdout;
                Check.Equal(1,process.ExitCode);Check.True(error.Contains(message,StringComparison.Ordinal),error);
                Check.True(!Directory.Exists(Path.Combine(root,"runtime")),"Preflight rejection must precede runtime initialization");
            }
            finally {if(!process.HasExited){process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}}
        }
    }

    private static async Task PeerClose()
    {
        using var certificate=Certificate();byte[] key=RandomNumberGenerator.GetBytes(32);var blocked=new Blocked();
        var routes=new RouteRegistry([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,77),blocked)]);
        await using var server=Server(certificate,key,new MemorySink(),new CaptureLifecycle(),routes);
        await server.StartAsync();using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var client=new TcpClient();await client.ConnectAsync(IPAddress.Loopback,server.GamePort,timeout.Token);
        await using var stream=await Tls(client,certificate,timeout.Token);
        var now=DateTimeOffset.UtcNow;await stream.WriteAsync(CloudDirectTicket.Create(key,"cloud:42",now,now.AddHours(1)),timeout.Token);
        await stream.ReadExactlyAsync(new byte[Encoding.ASCII.GetByteCount(CloudDirectTicket.Accepted)],timeout.Token);
        byte[] frame=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,77,1,[1]);
        await stream.WriteAsync(frame.Concat(frame).Concat(frame).ToArray(),timeout.Token);
        await blocked.Entered.Task.WaitAsync(timeout.Token);client.Close();
        await blocked.Canceled.Task.WaitAsync(timeout.Token);
        await Check.Eventually(()=>server.ActiveConnections==0);
        Check.Equal(2,server.AvailableConnectionSlots);
    }

    private static Task Endpoints()
    {
        byte[] directory=ChannelDirectoryPackets.Directory([new(19,10019)],"203.0.113.42");
        Check.Equal("203.0.113.42",Encoding.ASCII.GetString(directory,40,16).TrimEnd('\0'));
        Check.Equal(10019u,BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(56)));
        byte[] login=LocalEntryPackets.Login(10019,advertisedAddress:"203.0.113.42");
        Check.Equal(12u,BinaryPrimitives.ReadUInt32LittleEndian(login.AsSpan(9)));
        Check.Equal("203.0.113.42",Encoding.ASCII.GetString(login,13,12));
        Check.Throws<ProtocolException>(()=>ChannelDirectoryPackets.Directory([new(19,10019)],"bad"));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Login(10019,advertisedAddress:"::1"));
        return Task.CompletedTask;
    }

    private static TcpServer Server(X509Certificate2 certificate,byte[] key,MemorySink sink,CaptureLifecycle lifecycle,RouteRegistry? routes=null,bool native140=false,TimeSpan? timeout=null,ILogger? log=null)=>new(
        new ServerOptions {CloudDirectEnabled=true,AdvertisedAddress="203.0.113.42",ChannelPort=0,GamePort=0,MaximumConnections=2,ReceiveQueueCapacity=1,SendQueueCapacity=1},
        routes??RouteRegistry.Foundation(),sink,log??NullLogger.Instance,lifecycle:lifecycle,
        cloudDirectAdmission:new CloudDirectAdmission(certificate,key,native140,timeout));

    private static async Task<SslStream> Tls(TcpClient client,X509Certificate2 certificate,CancellationToken token)
    {
        var stream=new SslStream(client.GetStream(),false,(_,received,_,_)=>received?.GetCertHashString()==certificate.GetCertHashString());
        try {await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {TargetHost="localhost"},token);return stream;}
        catch {await stream.DisposeAsync();throw;}
    }
    private static X509Certificate2 Certificate()
    {
        using var rsa=RSA.Create(2048);var request=new CertificateRequest("CN=localhost",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        using var generated=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddHours(1));
        // Schannel cannot serve an ephemeral RSA key; use the same PFX load path as deployment.
        return X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pkcs12),null);
    }
    private sealed class Echo:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            byte[] reply=packet.Transport==TransportKind.Game?PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,77,packet.Sequence,packet.Body)
                :PacketCodec.EncodeChannel(PacketDirection.ServerToClient,77,packet.Body);
            await context.SendAsync(reply,token);return new("Echo");
        }
    }
    private sealed class Blocked:IFrameHandler
    {
        public TaskCompletionSource Entered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Canceled {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            Entered.TrySetResult();
            try {await Task.Delay(Timeout.Infinite,token);return new("UnexpectedCompletion");}
            catch(OperationCanceledException){Canceled.TrySetResult();throw;}
        }
    }
    private sealed class CaptureLifecycle:IConnectionLifecycle
    {
        private int count;public int Count=>Volatile.Read(ref count);
        public List<string> Accounts {get;}=[];public List<string> Addresses {get;}=[];
        public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {lock(Accounts){Accounts.Add(context.AuthenticatedAccount);Addresses.Add(context.AdvertisedAddress);}Interlocked.Increment(ref count);return ValueTask.CompletedTask;}
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)=>ValueTask.CompletedTask;
    }
    private sealed class CaptureLogger:ILogger
    {
        private readonly ConcurrentQueue<(LogLevel Level,string Message,Exception? Error)> entries=new();
        public int ErrorCount=>entries.Count(e=>e.Level>=LogLevel.Error);
        public IDisposable BeginScope<TState>(TState state) where TState:notnull=>NullScope.Instance;
        public bool IsEnabled(LogLevel logLevel)=>true;
        public void Log<TState>(LogLevel logLevel,EventId eventId,TState state,Exception? exception,Func<TState,Exception?,string> formatter)
            =>entries.Enqueue((logLevel,formatter(state,exception),exception));
        private sealed class NullScope:IDisposable {public static readonly NullScope Instance=new();public void Dispose(){}}
    }
}
