using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

if(args.Length!=1 && !(args.Length==2 && args[1] is "--siroco-channels" or "--guide-channels"))
    throw new ArgumentException("Pass the isolated native harness path and optionally --siroco-channels or --guide-channels.");
string harness=Path.GetFullPath(args[0]);
using var rsa=RSA.Create(2048);
X509Certificate2 Certificate(bool expired=false,bool wrongName=false)
{
    var request=new CertificateRequest("CN=direct-transport-isolated-fixture",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
    var san=new SubjectAlternativeNameBuilder();san.AddIpAddress(IPAddress.Parse(wrongName?"8.8.8.8":"127.0.0.1"));request.CertificateExtensions.Add(san.Build());
    request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new("1.3.6.1.5.5.7.3.1")},false));
    using var temporary=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2),DateTimeOffset.UtcNow.AddDays(expired?-1:1));
    return X509CertificateLoader.LoadPkcs12(temporary.Export(X509ContentType.Pfx),null,X509KeyStorageFlags.UserKeySet|X509KeyStorageFlags.Exportable);
}
using var normalCertificate=Certificate();
string[] standardScenarios=["blocking","async","wrong-pin","wrong-ticket","wrong-profile","expired-certificate","wrong-name","cancel","passthrough"];
(string scenario,int listenPort)[] cases=(args.Length==2 ? args[1] : null) switch
{
    "--siroco-channels" => [("channel",10067),("channel",10068)],
    "--guide-channels" => [("channel",10050),("channel",10054),("channel",10063),("channel",10068),
        ("channel",10072),("channel",10073),("channel",10076),("channel",10078)],
    _ => standardScenarios.Select(scenario=>(scenario,0)).ToArray()
};
foreach(var (scenario,listenPort) in cases)
{
    using var special=scenario is "expired-certificate" or "wrong-name"?Certificate(scenario=="expired-certificate",scenario=="wrong-name"):null;
    var certificate=special??normalCertificate;
    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(55));
    var listener=new TcpListener(IPAddress.Loopback,listenPort);listener.Start(1);
    int port=((IPEndPoint)listener.LocalEndpoint).Port;
    long expires=DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();
    string ticket=$"S9A1-DIRECT/1 cloud:42|{expires}|0123456789ABCDEF0123456789ABCDEF|{new string('A',64)}\n";
    byte[] config=new byte[328];BinaryPrimitives.WriteUInt32LittleEndian(config,328);BinaryPrimitives.WriteUInt32LittleEndian(config.AsSpan(4),1);
    Encoding.ASCII.GetBytes("127.0.0.1").CopyTo(config,8);certificate.GetCertHash(HashAlgorithmName.SHA256).CopyTo(config,24);
    if(scenario=="wrong-pin")config[24]^=1;
    BinaryPrimitives.WriteInt64LittleEndian(config.AsSpan(56),expires);byte[] ticketBytes=Encoding.ASCII.GetBytes(ticket);
    BinaryPrimitives.WriteInt32LittleEndian(config.AsSpan(64),ticketBytes.Length);ticketBytes.CopyTo(config,68);
    bool rejection=scenario is "wrong-pin" or "wrong-ticket" or "wrong-profile" or "expired-certificate" or "wrong-name";
    async Task Serve()
    {
        try
        {
            using var client=await listener.AcceptTcpClientAsync(timeout.Token);client.NoDelay=true;
            using var network=client.GetStream();
            if(scenario=="passthrough")
            {
                byte[] data=new byte[4097];await network.ReadExactlyAsync(data,timeout.Token);await network.WriteAsync(data,timeout.Token);client.Client.Shutdown(SocketShutdown.Send);return;
            }
            using var tls=new SslStream(network,false);
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions{ServerCertificate=certificate,EnabledSslProtocols=SslProtocols.Tls12,CertificateRevocationCheckMode=X509RevocationMode.NoCheck},timeout.Token);
            byte[] actual=new byte[ticketBytes.Length];await tls.ReadExactlyAsync(actual,timeout.Token);
            if(!actual.AsSpan().SequenceEqual(ticketBytes))throw new InvalidDataException("Fixture ticket boundary mismatch.");
            if(scenario=="wrong-ticket")return;
            byte[] ack=Encoding.ASCII.GetBytes(scenario=="wrong-profile"?"S9A1-DIRECT-OK1\n":"S9A1-DIRECT-OK0\n");
            // Independent TLS records deliberately split the acknowledgement.
            await tls.WriteAsync(ack.AsMemory(0,2),timeout.Token);await tls.WriteAsync(ack.AsMemory(2),timeout.Token);
            int total=scenario=="async"?256*1024*3+517:4097;
            byte[] bytes=new byte[8191];int received=0;
            while(received<total)
            {
                int n=await tls.ReadAsync(bytes.AsMemory(0,Math.Min(bytes.Length,total-received)),timeout.Token);
                if(n==0)throw new EndOfStreamException("Fixture payload truncated.");
                for(int i=0;i<n;i++)if(bytes[i]!=(byte)(((received+i)*37+(received+i)/251+19)&255))throw new InvalidDataException("Fixture plaintext corruption.");
                // Differing record boundaries test EXTRA and arbitrary stream fragmentation.
                int first=Math.Min(113,n);await tls.WriteAsync(bytes.AsMemory(0,first),timeout.Token);
                if(n>first)await tls.WriteAsync(bytes.AsMemory(first,n-first),timeout.Token);
                received+=n;
            }
            await tls.ShutdownAsync().WaitAsync(timeout.Token);
        }
        catch(Exception e) when((rejection||scenario=="cancel")&&e is IOException or AuthenticationException or OperationCanceledException or SocketException) { }
        finally {listener.Stop();}
    }
    Task server=Serve();
    string mode=rejection?"reject":scenario;
    var start=new ProcessStartInfo(harness){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
    start.ArgumentList.Add(mode);start.ArgumentList.Add(port.ToString(System.Globalization.CultureInfo.InvariantCulture));
    using var process=Process.Start(start)??throw new InvalidOperationException("Native harness did not start.");
    Task<string> output=process.StandardOutput.ReadToEndAsync(timeout.Token),error=process.StandardError.ReadToEndAsync(timeout.Token);
    await process.StandardInput.BaseStream.WriteAsync(config,timeout.Token);process.StandardInput.Close();CryptographicOperations.ZeroMemory(config);
    try {await process.WaitForExitAsync(timeout.Token);await server.WaitAsync(timeout.Token);}
    catch {if(!process.HasExited)process.Kill(entireProcessTree:true);listener.Stop();throw;}
    string stdout=await output,stderr=await error;
    if(process.ExitCode!=0)throw new InvalidOperationException($"Native fixture {scenario} failed ({process.ExitCode}).\n{stdout}{stderr}");
    Console.WriteLine($"PASS {scenario} on 127.0.0.1:{port}: {stdout.Trim()}");
}
Console.WriteLine($"PASS isolated Schannel fixture: {cases.Length} scenarios; no DNF process, player data or cloud access.");
