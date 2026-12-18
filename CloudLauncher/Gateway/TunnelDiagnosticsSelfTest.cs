using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Serve100.Host;

namespace HF100.CloudGateway;

internal static class TunnelDiagnosticsSelfTest
{
    internal static async Task RunAsync()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var sessions=new SessionStore();
        var login=sessions.Create("diagnostics-private-account","91827364");
        byte[] key=RandomNumberGenerator.GetBytes(32);
        var records=new Records();
        using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        int port=((IPEndPoint)listener.LocalEndpoint).Port;
        var mapping=GameTunnel.Ports.ToDictionary(value=>value,_=>port);
        var builder=WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();builder.Logging.AddProvider(records);
        await using var app=builder.Build();
        using var tunnel=new GameTunnel(Convert.ToHexString(key),mapping,app.Services.GetRequiredService<ILogger<GameTunnel>>());
        app.UseWebSockets();app.Map("/tunnel",context=>tunnel.HandleAsync(context,10019,sessions));
        await app.StartAsync(deadline.Token);
        try
        {
            Uri address=new UriBuilder(app.Urls.Single()){Scheme="ws",Path="/tunnel"}.Uri;
            Task backend=Task.Run(async()=>
            {
                using TcpClient client=await listener.AcceptTcpClientAsync(deadline.Token);
                var stream=client.GetStream();
                byte[] admission=new byte[CloudTunnelTicket.Create(key,"cloud:"+login.AccountMid,DateTimeOffset.UtcNow,System.Net.IPAddress.Loopback).Length];
                await stream.ReadExactlyAsync(admission,deadline.Token);
                await stream.WriteAsync(Encoding.ASCII.GetBytes(CloudTunnelTicket.Accepted),deadline.Token);
                byte[] payload=new byte[4];await stream.ReadExactlyAsync(payload,deadline.Token);
                await stream.WriteAsync(payload,deadline.Token);
                _=await stream.ReadAsync(payload,deadline.Token);
            },deadline.Token);
            using(var socket=new ClientWebSocket())
            {
                socket.Options.SetRequestHeader("Authorization","Bearer "+login.Token);
                await socket.ConnectAsync(address,deadline.Token);
                await socket.SendAsync(new byte[]{1,2,3,4},WebSocketMessageType.Binary,true,deadline.Token);
                byte[] echoed=new byte[4];var result=await socket.ReceiveAsync(echoed.AsMemory(),deadline.Token);
                Require(result.Count==4&&echoed.SequenceEqual(new byte[]{1,2,3,4}),"binary stream survives diagnostics");
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,"done",deadline.Token);
            }
            await backend;
            Task invalidBackend=Task.Run(async()=>
            {
                using TcpClient client=await listener.AcceptTcpClientAsync(deadline.Token);
                var stream=client.GetStream();
                byte[] admission=new byte[CloudTunnelTicket.Create(key,"cloud:"+login.AccountMid,DateTimeOffset.UtcNow,System.Net.IPAddress.Loopback).Length];
                await stream.ReadExactlyAsync(admission,deadline.Token);
                await stream.WriteAsync(Encoding.ASCII.GetBytes(CloudTunnelTicket.Accepted),deadline.Token);
                _=await stream.ReadAsync(new byte[1],deadline.Token);
            },deadline.Token);
            using(var invalid=new ClientWebSocket())
            {
                invalid.Options.SetRequestHeader("Authorization","Bearer "+login.Token);
                await invalid.ConnectAsync(address,deadline.Token);
                await invalid.SendAsync(new byte[]{65},WebSocketMessageType.Text,true,deadline.Token);
                try{_=await invalid.ReceiveAsync(new byte[1].AsMemory(),deadline.Token);}
                catch(WebSocketException){}
            }
            await invalidBackend;
            // A refused backend must be observable without leaking the bearer, account or admission key.
            listener.Stop();
            using(var refused=new ClientWebSocket())
            {
                refused.Options.SetRequestHeader("Authorization","Bearer "+login.Token);
                try{await refused.ConnectAsync(address,deadline.Token);throw new InvalidOperationException("Refused backend was accepted");}
                catch(WebSocketException){}
            }
            await app.StopAsync(deadline.Token);
            Require(records.Messages.Any(row=>row.Contains("TunnelOpened",StringComparison.Ordinal)),"tunnel opened diagnostic");
            Require(records.Messages.Any(row=>row.Contains("ClientClose",StringComparison.Ordinal)&&row.Contains("BytesFromDesktop=4",StringComparison.Ordinal)&&row.Contains("BytesToDesktop=4",StringComparison.Ordinal)),"normal close and byte counts diagnostic");
            Require(records.Messages.Any(row=>row.Contains("SocketError",StringComparison.Ordinal)&&row.Contains("ConnectionRefused",StringComparison.Ordinal)),"backend failure diagnostic");
            Require(records.Messages.Any(row=>row.Contains("BackendIoError",StringComparison.Ordinal)&&row.Contains("IOException",StringComparison.Ordinal)),"first forwarding pump failure is observed before cleanup cancellation");
            string all=string.Join('\n',records.Messages);
            Require(!all.Contains(login.Token,StringComparison.Ordinal)&&!all.Contains("diagnostics-private-account",StringComparison.Ordinal)&&!all.Contains(login.AccountMid,StringComparison.Ordinal)&&!all.Contains(Convert.ToHexString(key),StringComparison.Ordinal),"diagnostics exclude credentials and account identifiers");
            Console.WriteLine("PASS: loopback tunnel diagnostics, binary forwarding, normal close, byte counts, backend refusal and credential exclusion.");
        }
        finally{await app.StopAsync(CancellationToken.None);CryptographicOperations.ZeroMemory(key);}
    }

    private static void Require(bool value,string message){if(!value)throw new InvalidOperationException(message);}
    private sealed class Records : ILoggerProvider,ILogger
    {
        internal ConcurrentQueue<string> Messages {get;}=new();
        public ILogger CreateLogger(string categoryName)=>this;
        public bool IsEnabled(LogLevel level)=>true;
        public IDisposable? BeginScope<TState>(TState state) where TState:notnull=>null;
        public void Log<TState>(LogLevel level,EventId id,TState state,Exception? exception,Func<TState,Exception?,string> formatter)=>Messages.Enqueue(formatter(state,exception));
        public void Dispose(){}
    }
}
