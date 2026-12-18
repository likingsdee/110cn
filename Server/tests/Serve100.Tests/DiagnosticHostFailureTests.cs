using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;

namespace Serve100.Tests;

/// <summary>Exercises the actual Generic Host observer while sockets are idle: no next network
/// frame or explicit normal stop is available to accidentally surface the failed writer.</summary>
internal static class DiagnosticHostFailureTests
{
    private static readonly TimeSpan Deadline=TimeSpan.FromSeconds(10);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Generic Host idle runtime-log periodic flush failure retires actual TCP and preserves original fatal cause",()=>Failure(false));
        yield return ("Generic Host idle frame-log periodic flush failure retires actual TCP and preserves original writer cause",()=>Failure(true));
        yield return ("Main host disposal awaits completion, propagates normal failure and preserves primary failure with separate cleanup evidence",DisposalBoundary);
    }
    private sealed class TcpHostedService(TcpServer server):IHostedService
    {
        public Task StartAsync(CancellationToken token)=>server.StartAsync(token);
        public Task StopAsync(CancellationToken token)=>server.StopAsync();
    }
    private sealed class ObservedLifecycle:IConnectionLifecycle
    {
        public ConcurrentQueue<bool> ClosedOwners {get;}=new();
        public ValueTask OpenedAsync(Serve100.Protocol.TransportKind transport,RouteContext context,CancellationToken token)=>ValueTask.CompletedTask;
        public ValueTask ClosedAsync(Serve100.Protocol.TransportKind transport,GameSession session)
        {ClosedOwners.Enqueue(!session.Snapshot.Active && session.Completion.IsCompleted);return ValueTask.CompletedTask;}
    }
    private static async Task<Socket> Connect(int port)
    {
        var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        try {await socket.ConnectAsync(IPAddress.Loopback,port);return socket;}
        catch {socket.Dispose();throw;}
    }
    private static async Task DisposalBoundary()
    {
        string root=Path.Combine(Program.Work,"main-host-disposal-"+Guid.NewGuid().ToString("N"));
        await using var runtime=new RuntimeLogging(root);
        var success=new DisposalHost();
        Task normal=Serve100.Host.Program.DisposeHostAsync(success,runtime,null);
        try
        {
            await success.Entered.Task.WaitAsync(Deadline);
            Check.True(!normal.IsCompleted,"The host disposal boundary must await asynchronous cleanup before returning");
        }
        finally {success.Release();}
        await normal.WaitAsync(Deadline);
        Check.Equal(1,success.AsyncCalls);Check.Equal(0,success.SyncCalls);Check.True(success.Completed);

        var singleCause=new IOException("normal host disposal failed",new InvalidOperationException("normal disposal underlying cause"));
        var failed=new DisposalHost(singleCause);
        Task single=Serve100.Host.Program.DisposeHostAsync(failed,runtime,null);
        try {await failed.Entered.Task.WaitAsync(Deadline);}
        finally {failed.Release();}
        await SameFailure(singleCause,single,"Normal shutdown must fail with the original disposal exception");
        Check.Equal(1,failed.AsyncCalls);Check.Equal(0,failed.SyncCalls);Check.True(failed.Completed);

        var primary=new IOException("primary diagnostic writer failed",new InvalidOperationException("primary storage cause"));
        var cleanup=new IOException("secondary host disposal failed",new InvalidOperationException("secondary disposal underlying cause"));
        var both=new DisposalHost(cleanup);
        using var errorOutput=new StringWriter();TextWriter previousError=Console.Error;
        Console.SetError(errorOutput);
        try
        {
            Task dual=ThrowThenDispose(both,runtime,primary);
            try {await both.Entered.Task.WaitAsync(Deadline);}
            finally {both.Release();}
            await SameFailure(primary,dual,"Host disposal in finally must preserve the exact primary exception rather than replace it with cleanup failure");
        }
        finally {both.Release();Console.SetError(previousError);}
        Check.Equal(1,both.AsyncCalls);Check.Equal(0,both.SyncCalls);Check.True(both.Completed);
        Check.True(errorOutput.ToString().Contains(cleanup.Message,StringComparison.Ordinal),"The secondary disposal failure must remain visible on stderr");
        Check.True(errorOutput.ToString().Contains(primary.Message,StringComparison.Ordinal),"Cleanup stderr evidence must correlate the secondary failure with the preserved primary failure");
        bool cleanupPreserved=false;
        foreach(string path in Directory.GetFiles(runtime.DirectoryPath,"fatal-*.json"))
        {
            using var fatal=JsonDocument.Parse(File.ReadAllText(path));var exception=fatal.RootElement.GetProperty("Exception");
            if(exception.GetProperty("Message").GetString()!=cleanup.Message)continue;
            Check.Equal(runtime.RunId,fatal.RootElement.GetProperty("RunId").GetString());
            Check.Equal(cleanup.HResult,exception.GetProperty("HResult").GetInt32());
            Check.Equal(typeof(IOException).FullName,exception.GetProperty("Type").GetString());
            Check.Equal("secondary disposal underlying cause",exception.GetProperty("InnerExceptions")[0].GetProperty("Message").GetString());
            Check.True(exception.GetProperty("FullText").GetString()!.Contains(nameof(DisposalHost)+".DisposeAsync",StringComparison.Ordinal));
            cleanupPreserved=true;
        }
        Check.True(cleanupPreserved,"Swallowing a secondary cleanup exception must retain its full chain in separate fatal evidence");
    }
    private static async Task ThrowThenDispose(IHost host,RuntimeLogging runtime,Exception primary)
    {
        Exception? failure=null;
        try {System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primary).Throw();}
        catch(Exception error){failure=error;throw;}
        finally {await Serve100.Host.Program.DisposeHostAsync(host,runtime,failure);}
    }
    private sealed class DisposalHost(Exception? failure=null):IHost,IAsyncDisposable
    {
        private readonly TaskCompletionSource _release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Entered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int AsyncCalls {get;private set;}
        public int SyncCalls {get;private set;}
        public bool Completed {get;private set;}
        public IServiceProvider Services=>throw new NotSupportedException("The fixture exercises host disposal only");
        public Task StartAsync(CancellationToken token=default)=>Task.CompletedTask;
        public Task StopAsync(CancellationToken token=default)=>Task.CompletedTask;
        public void Release()=>_release.TrySetResult();
        public void Dispose(){SyncCalls++;throw new InvalidOperationException("An asynchronous host must be disposed asynchronously");}
        public async ValueTask DisposeAsync()
        {
            AsyncCalls++;Entered.TrySetResult();await _release.Task;Completed=true;
            if(failure!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
    private static async Task Failure(bool frameFailure)
    {
        string root=Path.Combine(Program.Work,"generic-host-diagnostic-failure-"+Guid.NewGuid().ToString("N"));
        var runtimeStream=new ControlledStream();var frameStream=new ControlledStream();
        var runtime=new RuntimeLogging(root,()=>runtimeStream,TimeProvider.System,TimeSpan.FromMilliseconds(25),16);
        var frames=new JsonLinesDiagnosticSink(()=>frameStream,TimeProvider.System,TimeSpan.FromMilliseconds(25),16);
        var sessions=new ConcurrentQueue<GameSession>();var lifecycle=new ObservedLifecycle();
        var builder=Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings {ContentRootPath=root,Args=[]});
        builder.Logging.ClearProviders();builder.Logging.AddProvider(runtime);
        builder.Services.Configure<HostOptions>(options=>options.ShutdownTimeout=TimeSpan.FromSeconds(5));
        builder.Services.AddSingleton(frames);
        builder.Services.AddSingleton<TcpServer>(services=>new(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=2,SendQueueCapacity=2,SessionQueueCapacity=1},
            RouteRegistry.Foundation(),frames,services.GetRequiredService<ILogger<TcpServer>>(),()=>
            {var session=new GameSession(1,new FoundationExecutor());sessions.Enqueue(session);return session;},lifecycle,runId:runtime.RunId));
        builder.Services.AddSingleton<IHostedService>(services=>new TcpHostedService(services.GetRequiredService<TcpServer>()));
        IHost host=builder.Build();var server=host.Services.GetRequiredService<TcpServer>();
        var lifetime=host.Services.GetRequiredService<IHostApplicationLifetime>();
        CancellationToken stopping=lifetime.ApplicationStopping;
        var cause=new IOException(frameFailure ? "original idle frame periodic flush failure" : "original idle runtime periodic flush failure",
            new InvalidOperationException("independent underlying storage cause"));
        Task? observer=null;bool passed=false;int channelPort=0,gamePort=0;
        try
        {
            await host.StartAsync().WaitAsync(Deadline);channelPort=server.ChannelPort;gamePort=server.GamePort;
            using var channel=await Connect(channelPort);using var game=await Connect(gamePort);
            // Seeing both Connected records in the actual flushed output demonstrates that admission
            // and normal log production finished before the failure is enabled. No packets are sent.
            await Check.Eventually(()=>CountFrames(frameStream,"Connected")==2 && CountRuntime(runtimeStream,"Connected")==2);
            Check.Equal(2,server.ActiveConnections);Check.Equal(2,sessions.Count);
            observer=Serve100.Host.Program.ObserveDiagnosticsAsync(host,runtime);
            Check.True(!observer.IsCompleted,"The real host observer must wait while both writers remain healthy");
            if(frameFailure)
            {
                frameStream.InjectFlushFailure(cause);
                await frames.RecordAsync(new(DateTimeOffset.UtcNow,"idle-fixture","Game","Internal",null,null,[],"IdleFlushProbe",
                    Context:RuntimeLogging.Context(runtime.RunId)),default);
                await frameStream.FailedFlush.Task.WaitAsync(Deadline);
            }
            else
            {
                runtimeStream.InjectFlushFailure(cause);
                runtime.CreateLogger("IdleFlushFixture").LogInformation("Accepted idle event that must fail on its periodic flush");
                await runtimeStream.FailedFlush.Task.WaitAsync(Deadline);
            }
            await SameFailure(cause,observer);
            await SameFailure(cause,frameFailure ? frames.Completion : runtime.Completion);
            Check.True(stopping.IsCancellationRequested,"A writer failure must retract the host's running lifetime");
            Check.Equal(0,server.ActiveConnections);Check.Equal(2L,server.ClosedConnections);
            Check.True(sessions.All(session=>!session.Snapshot.Active && session.Completion.IsCompleted));
            Check.Equal(2,lifecycle.ClosedOwners.Count);Check.True(lifecycle.ClosedOwners.All(joined=>joined),"A failed logger must still release every lifecycle after its business owner is joined");
            using(var timeout=new CancellationTokenSource(Deadline))
            {
                Check.Equal(0,await channel.ReceiveAsync(new byte[1],SocketFlags.None,timeout.Token));
                Check.Equal(0,await game.ReceiveAsync(new byte[1],SocketFlags.None,timeout.Token));
            }
            using var channelReuse=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            using var gameReuse=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            channelReuse.Bind(new IPEndPoint(IPAddress.Loopback,channelPort));gameReuse.Bind(new IPEndPoint(IPAddress.Loopback,gamePort));
            if(!frameFailure)
            {
                Check.True(ReferenceEquals(cause,runtime.Failure));
                string[] fatalFiles=Directory.GetFiles(runtime.DirectoryPath,"fatal-*.json");
                Check.True(fatalFiles.Length>0,"Runtime writer failure must leave independently flushed fatal evidence");
                bool preserved=false;
                foreach(string path in fatalFiles)
                {
                    using var fatal=JsonDocument.Parse(File.ReadAllText(path));var exception=fatal.RootElement.GetProperty("Exception");
                    if(exception.GetProperty("Message").GetString()!=cause.Message)continue;
                    Check.Equal(runtime.RunId,fatal.RootElement.GetProperty("RunId").GetString());
                    Check.Equal(cause.HResult,exception.GetProperty("HResult").GetInt32());
                    Check.Equal(typeof(IOException).FullName,exception.GetProperty("Type").GetString());
                    Check.Equal("independent underlying storage cause",exception.GetProperty("InnerExceptions")[0].GetProperty("Message").GetString());
                    Check.True(exception.GetProperty("FullText").GetString()!.Contains(nameof(RuntimeLogging)+".WriteAsync",StringComparison.Ordinal));
                    preserved=true;
                }
                Check.True(preserved,"Fatal evidence must retain the original writer's full chain rather than cleanup logger errors");
            }
            else Check.True(runtime.Failure is null,"A failing mandatory frame writer must not be hidden as a healthy host shutdown");
            passed=true;
        }
        finally
        {
            // The ordinary logger may fail again while Generic Host writes shutdown messages. Such
            // cleanup failures are expected only when they contain this exact injected cause.
            lifetime.StopApplication();
            try {await host.StopAsync().WaitAsync(Deadline);}catch(Exception error) when(ContainsCause(error,cause)){}
            if(observer!=null){try {await observer.WaitAsync(Deadline);}catch(Exception error) when(ContainsCause(error,cause)){}}
            try
            {
                if(host is IAsyncDisposable asyncHost)await asyncHost.DisposeAsync().AsTask().WaitAsync(Deadline);
                else host.Dispose();
            }
            catch(Exception error) when(ContainsCause(error,cause)){}
            try {await frames.DisposeAsync().AsTask().WaitAsync(Deadline);}catch(Exception error) when(ContainsCause(error,cause)){}
            try {await runtime.DisposeAsync().AsTask().WaitAsync(Deadline);}catch(Exception error) when(ContainsCause(error,cause)){}
            await File.WriteAllTextAsync(Path.Combine(root,"host-failure-test.json"),JsonSerializer.Serialize(new
            {Passed=passed,FailureSource=frameFailure ? "Frames" : "Runtime",runtime.RunId,ChannelPort=channelPort,GamePort=gamePort,
                ActiveConnections=server.ActiveConnections,ClosedConnections=server.ClosedConnections,
                LifecycleClosed=lifecycle.ClosedOwners.Count,LifecycleOwnersJoined=lifecycle.ClosedOwners.All(joined=>joined),
                HostStopping=stopping.IsCancellationRequested,
                RuntimeFailure=runtime.Failure?.ToString(),FrameFailure=frames.Completion.Exception?.ToString(),
                RuntimeSuccessfulFlushes=runtimeStream.SuccessfulFlushes,FrameSuccessfulFlushes=frameStream.SuccessfulFlushes,
                ClientUI="NOT_OBSERVED",ActualPvf="NOT_READ"}));
        }
    }
    private static int CountFrames(ControlledStream stream,string outcome)
    {
        int count=0;
        foreach(string line in stream.Text().Split('\n',StringSplitOptions.RemoveEmptyEntries))
        {try {using var parsed=JsonDocument.Parse(line);if(parsed.RootElement.GetProperty("Outcome").GetString()==outcome)count++;}catch(JsonException){}}
        return count;
    }
    private static int CountRuntime(ControlledStream stream,string outcome)
    {
        int count=0;
        foreach(string line in stream.Text().Split('\n',StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                using var parsed=JsonDocument.Parse(line);
                if(parsed.RootElement.GetProperty("State").EnumerateArray().Any(field=>field.GetProperty("Key").GetString()=="Outcome"
                    && field.GetProperty("Value").GetString()==outcome))count++;
            }
            catch(JsonException){}
        }
        return count;
    }
    private static bool ContainsCause(Exception error,Exception cause)=>ReferenceEquals(error,cause)
        || error is AggregateException aggregate && aggregate.InnerExceptions.Any(inner=>ContainsCause(inner,cause))
        || error.InnerException is {} nested && ContainsCause(nested,cause);
    private static async Task SameFailure(Exception expected,Task operation,string message="Generic Host must fail with the original writer cause, not success or a shutdown wrapper")
    {
        try {await operation.WaitAsync(Deadline);}
        catch(Exception actual){Check.True(ReferenceEquals(expected,actual),message);return;}
        throw new InvalidOperationException(message+"; operation unexpectedly completed successfully");
    }
    private sealed class ControlledStream:Stream
    {
        private readonly MemoryStream _bytes=new();private Exception? _flushFailure;private int _successfulFlushes;
        public TaskCompletionSource FailedFlush {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int SuccessfulFlushes=>Volatile.Read(ref _successfulFlushes);
        public void InjectFlushFailure(Exception error)=>Volatile.Write(ref _flushFailure,error);
        public string Text(){lock(_bytes)return Encoding.UTF8.GetString(_bytes.ToArray());}
        public override bool CanRead=>false;public override bool CanSeek=>false;public override bool CanWrite=>true;
        public override long Length=>throw new NotSupportedException();
        public override long Position {get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override void Flush()=>throw new InvalidOperationException("Diagnostic writers must flush asynchronously");
        public override Task FlushAsync(CancellationToken token)
        {
            if(Volatile.Read(ref _flushFailure) is {} error){FailedFlush.TrySetResult();return Task.FromException(error);}
            Interlocked.Increment(ref _successfulFlushes);return Task.CompletedTask;
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> bytes,CancellationToken token=default)
        {lock(_bytes)_bytes.Write(bytes.Span);return ValueTask.CompletedTask;}
        public override Task WriteAsync(byte[] bytes,int offset,int count,CancellationToken token)=>WriteAsync(bytes.AsMemory(offset,count),token).AsTask();
        public override void Write(byte[] bytes,int offset,int count)=>throw new InvalidOperationException("Diagnostic writers must write asynchronously");
        public override ValueTask DisposeAsync()=>ValueTask.CompletedTask;
        public override int Read(byte[] bytes,int offset,int count)=>throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
    }
}
