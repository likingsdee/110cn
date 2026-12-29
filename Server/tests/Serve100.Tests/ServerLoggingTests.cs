using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class ServerLoggingTests
{
    private static readonly TimeSpan Deadline=TimeSpan.FromSeconds(10);
    private const string Secret="diagnostic-handshake-key-must-never-appear";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Server logging long messages, full exception branches and safe scopes drain without truncation",LongMessageAndScopes);
        yield return ("Server logging per-run identity preserves old rounds and refuses duplicate identity",RunIdentity);
        yield return ("Server logging bounded backpressure drains every accepted record on shutdown",BackpressureDrain);
        yield return ("Server logging write failure releases blocked producers and preserves original cause",WriteFailure);
        yield return ("Server logging periodic flush failure is observable and emergency evidence bypasses queue",FlushFailure);
        yield return ("Server logging actual locked file open failure propagates to log and disposal",OpenFailure);
        yield return ("Server frame diagnostic context excludes handshake keys and retains full payload",ContextPrivacy);
        yield return ("Server frame diagnostic contexts reuse module names and sample each calling thread",ContextStages);
        yield return ("Server real TCP queued replies retain input trace and sequence across subsequent dispatch",TcpCorrelation);
        yield return ("Server real TCP handler failure retains request, full exception chain and owner state",TcpFailure);
        yield return ("Server real TCP nonthrowing rejection and unsupported opcode have explicit completed outcomes",TcpRejection);
        yield return ("Server real TCP logger failure still joins connections and releases both listener ports",TcpLoggingStopFailure);
        yield return ("Server real TCP diagnostic faults from first Connected and active dispatch cannot bypass owner and lifecycle release",TcpDiagnosticLifecycleFailure);
        yield return ("Server real TCP background notification cannot borrow the causal request waiting for its projection gate",TcpBackgroundCorrelation);
        yield return ("Server real TCP slow handler logs queue and dispatch times without logging the whole backlog",SlowDispatch);
        yield return ("Server startup bind failure survives a simultaneous cleanup logger failure",TcpStartupCleanupFailure);
        if(OperatingSystem.IsWindows())yield return ("Server logging rejects owned-root and runtime junction escapes before any external write",JunctionPaths);
    }
    private static string Folder(string name)=>Path.Combine(Program.Work,"server-logging-"+name+"-"+Guid.NewGuid().ToString("N"));
    private static Exception Thrown(string message)
    {
        try {throw new InvalidOperationException(message,new IOException("inner disk cause"));}
        catch(Exception error){return error;}
    }
    private static async Task LongMessageAndScopes()
    {
        string folder=Folder("long"),message=new('长',150000);var provider=new RuntimeLogging(folder,1);
        var log=provider.CreateLogger("LongDiagnostic");var first=Thrown("primary cause "+message);
        var error=new AggregateException("all branches",first,Thrown("second independent cause"));
        var snapshot=Snapshot(Guid.NewGuid(),19);
        using(log.BeginScope("outer scope"))
        using(log.BeginScope(new Dictionary<string,object?>{{"OwnerSnapshot",snapshot},{"Handshake",new ChannelHandshakeState(3,Secret)},
            {"Sequence",77},{"Nullable",null}}))
            log.LogError(new EventId(29,"LongFailure"),error,"Complete message {Message}",message);
        log.LogInformation("outside scopes");
        log.LogInformation("Snapshot object {Snapshot}",snapshot);
        var cycle=new Dictionary<string,object?>();cycle["Self"]=cycle;
        using(log.BeginScope(cycle))log.LogInformation("cyclic scope remains observable");
        await provider.DisposeAsync().AsTask().WaitAsync(Deadline);
        string[] rows=File.ReadAllLines(provider.EventsPath);Check.Equal(4,rows.Length);
        using var json=JsonDocument.Parse(rows[0]);var row=json.RootElement;
        Check.Equal("Complete message "+message,row.GetProperty("Message").GetString());
        Check.Equal("Error",row.GetProperty("Level").GetString());Check.Equal(29,row.GetProperty("EventId").GetInt32());
        Check.Equal(2,row.GetProperty("Scopes").GetArrayLength());Check.Equal("outer scope",row.GetProperty("Scopes")[0].GetString());
        Check.True(!string.Join('\n',rows).Contains(Secret,StringComparison.Ordinal));
        var exception=row.GetProperty("Exception");Check.Equal(typeof(AggregateException).FullName,exception.GetProperty("Type").GetString());
        Check.Equal(error.HResult,exception.GetProperty("HResult").GetInt32());Check.Equal(error.ToString(),exception.GetProperty("FullText").GetString());
        var branches=exception.GetProperty("InnerExceptions");Check.Equal(2,branches.GetArrayLength());
        Check.Equal(first.StackTrace,branches[0].GetProperty("StackTrace").GetString());
        Check.Equal(typeof(IOException).FullName,branches[0].GetProperty("InnerExceptions")[0].GetProperty("Type").GetString());
        Check.Equal("second independent cause",branches[1].GetProperty("Message").GetString());
        using var outside=JsonDocument.Parse(rows[1]);Check.Equal(0,outside.RootElement.GetProperty("Scopes").GetArrayLength());
        Check.Equal(provider.RunId,row.GetProperty("RunId").GetString());Check.Equal(Environment.ProcessId,row.GetProperty("ProcessId").GetInt32());
        Check.True(row.GetProperty("ThreadId").GetInt32()>0);Check.True(row.GetProperty("MonotonicFrequency").GetInt64()>0);
        if(OperatingSystem.IsWindows())Check.True(row.GetProperty("NativeThreadId").GetUInt32()>0);
        Check.Equal(4L,provider.AcceptedRecords);Check.Equal(4L,provider.WrittenRecords);
        Check.Throws<ObjectDisposedException>(()=>log.LogInformation("unaccepted after shutdown"));
    }
    private static async Task RunIdentity()
    {
        string folder=Folder("identity"),id=Guid.NewGuid().ToString("N");var first=RuntimeLogging.Create(folder,runId:id);
        first.CreateLogger("Round").LogInformation("first round");await first.DisposeAsync();
        byte[] before=File.ReadAllBytes(first.EventsPath);
        Check.Equal(id,first.RunId);Check.Throws<IOException>(()=>new RuntimeLogging(folder,runId:id));
        Check.Bytes(before,File.ReadAllBytes(first.EventsPath));
        var next=new RuntimeLogging(folder);next.CreateLogger("Round").LogInformation("second round");await next.DisposeAsync();
        Check.True(first.RunId!=next.RunId);Check.Bytes(before,File.ReadAllBytes(first.EventsPath));
        Check.Throws<ArgumentException>(()=>new RuntimeLogging(folder,runId:"../invalid"));
        using var run=JsonDocument.Parse(File.ReadAllText(Path.Combine(first.DirectoryPath,"run.json")));
        Check.Equal(id,run.RootElement.GetProperty("RunId").GetString());
        Check.True(run.RootElement.GetProperty("LossBoundary").GetString()!.Contains("Forced termination",StringComparison.Ordinal));
        string emergency=first.Fatal(Thrown("fatal after provider drained"),"test emergency");
        using var fatal=JsonDocument.Parse(File.ReadAllText(emergency));
        Check.Equal("test emergency",fatal.RootElement.GetProperty("Origin").GetString());
        Check.Equal("fatal after provider drained",fatal.RootElement.GetProperty("Exception").GetProperty("Message").GetString());
        Check.True(fatal.RootElement.GetProperty("Exception").GetProperty("StackTrace").GetString()!.Contains(nameof(Thrown),StringComparison.Ordinal));
        Check.Equal(1L,fatal.RootElement.GetProperty("AcceptedRecords").GetInt64());
    }
    private static async Task BackpressureDrain()
    {
        var stream=new ProbeStream(gateWrites:true);var provider=new RuntimeLogging(Folder("drain"),()=>stream,TimeProvider.System,TimeSpan.FromSeconds(1),1);
        var log=provider.CreateLogger("Drain");Task? producer=null;Task? shutdown=null;
        try
        {
            log.LogInformation("first {Padding}",new string('a',24000));await stream.WriteStarted.Task.WaitAsync(Deadline);
            log.LogInformation("second accepted");
            producer=Task.Run(()=>log.LogInformation("third waiting"));
            await Task.Delay(30);Check.True(!producer.IsCompleted,"A full bounded logger must apply backpressure");
            Check.Equal(2L,provider.AcceptedRecords);
            stream.Release.TrySetResult();await producer.WaitAsync(Deadline);
            shutdown=provider.DisposeAsync().AsTask();await shutdown.WaitAsync(Deadline);
            string[] rows=Rows(stream);Check.Equal(3,rows.Length);Check.Equal(3L,provider.AcceptedRecords);Check.Equal(3L,provider.WrittenRecords);
            Check.True(rows[0].Contains("first",StringComparison.Ordinal));Check.True(rows[1].Contains("second accepted",StringComparison.Ordinal));
            Check.True(rows[2].Contains("third waiting",StringComparison.Ordinal));Check.Equal(1,stream.Disposals);
            Check.True(provider.Completion.IsCompletedSuccessfully);
        }
        finally
        {
            stream.Release.TrySetResult();if(producer!=null)await producer.WaitAsync(Deadline);
            await (shutdown ?? provider.DisposeAsync().AsTask()).WaitAsync(Deadline);
        }
    }
    private static async Task WriteFailure()
    {
        var cause=new IOException("original runtime write failure");var secondary=new IOException("secondary cleanup flush failure");
        var stream=new ProbeStream(gateWrites:true,writeFailure:cause,flushFailure:secondary);
        var provider=new RuntimeLogging(Folder("write-failure"),()=>stream,TimeProvider.System,TimeSpan.FromSeconds(1),1);
        var log=provider.CreateLogger("Failure");Task? blocked=null;
        try
        {
            log.LogError("first {Padding}",new string('x',24000));await stream.WriteStarted.Task.WaitAsync(Deadline);
            log.LogInformation("second accepted");blocked=Task.Run(()=>log.LogInformation("third waits"));
            await Task.Delay(30);Check.True(!blocked.IsCompleted);
            stream.Release.TrySetResult();await SameFailure(cause,blocked);await SameFailure(cause,provider.Completion);
            Check.True(ReferenceEquals(cause,provider.Failure));Check.True(provider.EmergencyFailure is null);
            await SameFailure(cause,Task.Run(()=>log.LogInformation("after failure")));
            await SameFailure(cause,provider.DisposeAsync().AsTask());
            string[] fatals=Directory.GetFiles(provider.DirectoryPath,"fatal-*.json");Check.Equal(1,fatals.Length);
            using var fatal=JsonDocument.Parse(File.ReadAllText(fatals[0]));
            Check.Equal(cause.Message,fatal.RootElement.GetProperty("Exception").GetProperty("Message").GetString());
            Check.Equal(cause.HResult,fatal.RootElement.GetProperty("Exception").GetProperty("HResult").GetInt32());
            Check.Equal(2L,provider.AcceptedRecords);Check.Equal(1,stream.Disposals);
        }
        finally {stream.Release.TrySetResult();if(blocked!=null)await SameFailure(cause,blocked);await SameFailure(cause,provider.DisposeAsync().AsTask());}
    }
    private static async Task FlushFailure()
    {
        var cause=new IOException("original periodic runtime flush failure");var stream=new ProbeStream(flushFailure:cause);
        var provider=new RuntimeLogging(Folder("flush-failure"),()=>stream,TimeProvider.System,TimeSpan.FromMilliseconds(10),1);
        provider.CreateLogger("Flush").LogInformation("accepted buffered event");
        await SameFailure(cause,provider.Completion);await SameFailure(cause,provider.DisposeAsync().AsTask());
        Check.True(ReferenceEquals(cause,provider.Failure));Check.Equal(1,stream.Disposals);
        var original=Thrown("independent catastrophic error");string fatal=provider.Fatal(original,"test after flush failure");
        using var row=JsonDocument.Parse(File.ReadAllText(fatal));Check.Equal(original.ToString(),row.RootElement.GetProperty("Exception").GetProperty("FullText").GetString());
        Check.Equal(cause.Message,row.RootElement.GetProperty("RuntimeLogFailure").GetProperty("Message").GetString());
    }
    private static async Task OpenFailure()
    {
        string folder=Folder("open-failure");Directory.CreateDirectory(folder);string blocked=Path.Combine(folder,"locked-output.jsonl");
        using var held=new FileStream(blocked,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        var provider=new RuntimeLogging(folder,()=>new FileStream(blocked,FileMode.Append,FileAccess.Write,FileShare.Read),TimeProvider.System,TimeSpan.FromSeconds(1));
        await Check.ThrowsAsync<IOException>(()=>provider.Completion.WaitAsync(Deadline));Check.True(provider.Failure is IOException);
        var cause=provider.Failure!;await SameFailure(cause,Task.Run(()=>provider.CreateLogger("Open").LogInformation("cannot be accepted")));
        await SameFailure(cause,provider.DisposeAsync().AsTask());Check.Equal(0L,provider.AcceptedRecords);
        Check.Equal(1,Directory.GetFiles(provider.DirectoryPath,"fatal-*.json").Length);
        // Blocking the emergency directory is a real filesystem failure, and must remain observable.
        string directory=Path.GetFullPath(provider.DirectoryPath);string archive=directory+"-evidence";
        string allowed=Path.GetFullPath(folder)+Path.DirectorySeparatorChar;
        Check.True(directory.StartsWith(allowed,StringComparison.OrdinalIgnoreCase) && archive.StartsWith(allowed,StringComparison.OrdinalIgnoreCase));
        Directory.Move(directory,archive);File.WriteAllText(directory,"blocked");
        try {Check.Throws<IOException>(()=>provider.Fatal(Thrown("cannot write emergency"),"blocked emergency"));}
        finally {File.Delete(directory);Directory.Move(archive,directory);}
    }
    private static SessionSnapshot Snapshot(Guid owner,long revision)
    {
        var stats=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty);
        var character=new LocalCharacter(8,0,"Synthetic",1,1,0,revision,stats,38,2,100,200,1,0,"synthetic-resource");
        var account=new LocalAccountSnapshot("synthetic",owner,7,LocalEntryPhase.TownReady,[character],character);
        var definition=new LocalDungeonDefinition(17,1,0,2,3,new(2,3,29,[new(90,1,0)]));
        var dungeon=new LocalDungeonState(owner,7,8,LocalDungeonPhase.Ready,2,[17],definition,400);
        return new(true,1,"SyntheticPublished",ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalDungeonState),dungeon).Add(typeof(ChannelHandshakeState),new ChannelHandshakeState(3,Secret)));
    }
    private static async Task ContextPrivacy()
    {
        Guid owner=Guid.NewGuid();var state=Snapshot(owner,19);var context=RuntimeLogging.Context("test-run",owner,"frame-id","request-id",
            "127.0.0.1:1","127.0.0.1:2",1,4,77,state);byte[] raw=Enumerable.Range(0,32000).Select(i=>(byte)i).ToArray();
        string path=Path.Combine(Folder("context"),"frames.jsonl");var sink=new JsonLinesDiagnosticSink(path,1);
        await sink.RecordAsync(new(DateTimeOffset.UtcNow,"connection","Game","ClientToServer",1,4,raw,"TestFull",
            Payload:new("Decoded",77,false,raw,raw,"wire"),Context:context,Exception:DiagnosticException.Capture(Thrown("full context exception"))),default);
        await sink.DisposeAsync();string text=File.ReadAllText(path);Check.True(!text.Contains(Secret,StringComparison.Ordinal));
        using var document=JsonDocument.Parse(text);var row=document.RootElement;var session=row.GetProperty("Context").GetProperty("Session");
        Check.Equal(owner,session.GetProperty("Owner").GetGuid());Check.Equal(7L,session.GetProperty("Epoch").GetInt64());
        Check.Equal(8,session.GetProperty("Character").GetInt32());Check.Equal(19L,session.GetProperty("Revision").GetInt64());
        Check.Equal("Ready",session.GetProperty("DungeonPhase").GetString());Check.Equal(17,row.GetProperty("Context").GetProperty("Session").GetProperty("DungeonId").GetInt32());
        Check.Equal(29,session.GetProperty("DungeonMap").GetInt32());Check.Equal(1,session.GetProperty("DungeonMonsterCount").GetInt32());
        Check.Equal(3,session.GetProperty("ChannelStage").GetInt32());Check.Equal(3,session.GetProperty("ModuleTypes").GetArrayLength());
        Check.Equal(Convert.ToHexString(raw),row.GetProperty("RawHex").GetString());Check.Equal(Convert.ToHexString(raw),row.GetProperty("PlainBodyHex").GetString());
        Check.Equal(2,session.GetProperty("DungeonRoomX").GetInt32());Check.Equal(3,session.GetProperty("DungeonRoomY").GetInt32());
        var current=state.Get<LocalDungeonState>()! with {Room=new(4,5,79,[new(91,1,0),new(92,2,0)])};
        var moved=state with {Modules=state.Modules!.SetItem(typeof(LocalDungeonState),current).Remove(typeof(ChannelHandshakeState))};
        var projection=DiagnosticSessionState.Project(moved);
        Check.True(projection.ModuleTypes.SequenceEqual([typeof(LocalAccountSnapshot).FullName!,typeof(LocalDungeonState).FullName!]));
        Check.Equal(3,context.Session!.ModuleTypes.Length);
        Check.Equal<byte?>(4,projection.DungeonRoomX);Check.Equal<byte?>(5,projection.DungeonRoomY);
        Check.Equal<uint?>(79,projection.DungeonMap);Check.Equal<int?>(2,projection.DungeonMonsterCount);
    }
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    private static uint? NativeThreadId()=>OperatingSystem.IsWindows()?GetCurrentThreadId():null;

    private static async Task ContextStages()
    {
        await using var owner=new GameSession(1,new SyntheticExecutor());
        await owner.SubmitAsync(new ObserveFrameCommand("Synthetic"));
        var snapshot=owner.Snapshot;

        FrameDiagnosticContext Capture(SessionSnapshot state)
        {
            long before=Stopwatch.GetTimestamp();
            var context=RuntimeLogging.Context("stage-run",owner.Id,snapshot:state);
            long after=Stopwatch.GetTimestamp();
            Check.True(context.MonotonicTimestamp>=before && context.MonotonicTimestamp<=after);
            Check.Equal(Stopwatch.Frequency,context.MonotonicFrequency);
            Check.Equal(Environment.CurrentManagedThreadId,context.ThreadId);
            Check.Equal(NativeThreadId(),context.NativeThreadId);
            return context;
        }

        var first=Capture(snapshot);
        // Keep the original thread alive while the dedicated thread captures the same publication.
        var second=Task.Factory.StartNew(()=>Capture(snapshot),CancellationToken.None,
            TaskCreationOptions.LongRunning,TaskScheduler.Default).WaitAsync(Deadline).GetAwaiter().GetResult();
        Check.True(first.ThreadId!=second.ThreadId);
        if(OperatingSystem.IsWindows())Check.True(first.NativeThreadId!=second.NativeThreadId);
        Check.True(first.Session!.ModuleTypes==second.Session!.ModuleTypes);

        await owner.SubmitAsync(new ObserveFrameCommand("Synthetic"));
        var latest=Capture(owner.Snapshot).Session!;
        Check.Equal(2L,latest.ProcessedCommands);Check.Equal<long?>(20,latest.Revision);
        foreach(var recorded in new[]{first.Session!,second.Session!})
        {
            Check.Equal(1L,recorded.ProcessedCommands);Check.Equal<long?>(19,recorded.Revision);
        }
    }
    private static ServerOptions Options()=>new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=2,SendQueueCapacity=2,SessionQueueCapacity=1};
    private static RouteRegistry Routes(IFrameHandler handler)=>new([new(new(TransportKind.Game,PacketDirection.ClientToServer,0xFE,62000),handler)]);
    private static async Task<Socket> Client(int port)
    {var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};await socket.ConnectAsync(IPAddress.Loopback,port);return socket;}
    private static async Task Write(Socket socket,byte[] bytes)
    {int written=0;while(written<bytes.Length)written+=await socket.SendAsync(bytes.AsMemory(written),SocketFlags.None);}
    private static async Task ReadExactly(Socket socket,int size)
    {
        byte[] buffer=new byte[size];int read=0;using var timeout=new CancellationTokenSource(Deadline);
        while(read<size){int count=await socket.ReceiveAsync(buffer.AsMemory(read),SocketFlags.None,timeout.Token);if(count==0)throw new EndOfStreamException();read+=count;}
    }
    private sealed record SyntheticOutcome(ImmutableArray<IModuleState> StateChanges):IModuleOutcome {public string Status=>"SyntheticPublished";}
    private sealed class SyntheticExecutor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();var snapshot=Snapshot(context.SessionId,19+context.Snapshot.ProcessedCommands);
            return ValueTask.FromResult(new CommandEffect("SyntheticPublished",new SyntheticOutcome(snapshot.Modules!.Values.ToImmutableArray())));
        }
    }
    private sealed class ReplyHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            await context.Session.SubmitAsync(new ObserveFrameCommand("Synthetic"),token);
            await context.RecordResultAsync("SyntheticOwnerPublished",null);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0xFE,62001,0,[(byte)packet.Sequence]),token);
            return new("SyntheticReplyCompleted");
        }
    }
    private sealed class SlowReply:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Sequence==77)await Task.Delay(1050,token);
            return new("CompletedSlowTest");
        }
    }
    private static async Task SlowDispatch()
    {
        var provider=new RuntimeLogging(Folder("slow"));
        var memory=new MemorySink();
        var server=new TcpServer(Options(),Routes(new SlowReply()),memory,provider.CreateLogger("TCP"));
        try
        {
            await server.StartAsync();
            using var socket=await Client(server.GamePort);
            byte[] input=PacketCodec.EncodeGame(PacketDirection.ClientToServer,0xFE,62000,77,[1]);
            byte[] next=PacketCodec.EncodeGame(PacketDirection.ClientToServer,0xFE,62000,78,[2]);
            await Write(socket,input.Concat(next).ToArray());
            await Check.Eventually(()=>memory.Count("DispatchCompleted")==2);
        }
        finally {await server.DisposeAsync();await provider.DisposeAsync();}
        string line=File.ReadLines(provider.EventsPath).Single(s=>s.Contains("DispatchDelay ",StringComparison.Ordinal));
        Check.True(line.Contains("62000",StringComparison.Ordinal)&&line.Contains("QueueMs=",StringComparison.Ordinal)
            &&line.Contains("HandlerMs=",StringComparison.Ordinal));
    }
    private sealed class ErrorHandler(Exception cause):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {await context.Session.SubmitAsync(new ObserveFrameCommand("Synthetic"),token);throw cause;}
    }
    private sealed class DiagnosticTap(string path,bool gateSending=false):IDiagnosticSink,IAsyncDisposable
    {
        private readonly JsonLinesDiagnosticSink _file=new(path,64);private int _held;
        public MemorySink Memory {get;}=new();
        public ConcurrentQueue<(FrameTrace Trace,DateTimeOffset Utc,long Tick,int Managed,uint? Native)> Stages {get;}=new();
        public TaskCompletionSource Sending {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async ValueTask RecordAsync(FrameTrace trace,CancellationToken token)
        {
            if(gateSending && trace.Context?.RequestSequence is not null)
                Stages.Enqueue((trace,DateTimeOffset.UtcNow,Stopwatch.GetTimestamp(),Environment.CurrentManagedThreadId,NativeThreadId()));
            await Memory.RecordAsync(trace,token);await _file.RecordAsync(trace,token);
            if(gateSending && trace.Outcome=="Sending" && Interlocked.Exchange(ref _held,1)==0)
            {Sending.TrySetResult();await Release.Task.WaitAsync(Deadline);}
        }
        public ValueTask DisposeAsync()=>_file.DisposeAsync();
    }
    private static async Task TcpCorrelation()
    {
        string folder=Folder("tcp-correlation");var provider=new RuntimeLogging(folder);string path=Path.Combine(provider.DirectoryPath,"frames.jsonl");
        var tap=new DiagnosticTap(path,true);GameSession? owner=null;var server=new TcpServer(Options(),Routes(new ReplyHandler()),tap,
            provider.CreateLogger("TCP"),()=>owner=new GameSession(1,new SyntheticExecutor()),runId:provider.RunId);
        try
        {
            await server.StartAsync();using var socket=await Client(server.GamePort);
            byte[] first=PacketCodec.EncodeGame(PacketDirection.ClientToServer,0xFE,62000,77,[1]);
            byte[] second=PacketCodec.EncodeGame(PacketDirection.ClientToServer,0xFE,62000,78,[2]);
            var startUtc=DateTimeOffset.UtcNow;long startTick=Stopwatch.GetTimestamp();
            await Write(socket,first.Concat(second).ToArray());await tap.Sending.Task.WaitAsync(Deadline);
            await Check.Eventually(()=>tap.Memory.Count("SyntheticReplyCompleted")==2);
            Check.Equal(2L,owner!.Snapshot.ProcessedCommands);tap.Release.TrySetResult();await ReadExactly(socket,34);
            await Check.Eventually(()=>tap.Memory.Count("Sent")==2);await server.StopAsync();
            var received=tap.Memory.Traces.Where(t=>t.Outcome=="Received").ToArray();Check.Equal(2,received.Length);
            Check.True(received[0].Context!.TraceId!=received[1].Context!.TraceId);
            foreach(var input in received)
            {
                var inputContext=input.Context!;ushort sequence=input.Payload!.Sequence!.Value;
                var stages=tap.Stages.Where(s=>s.Trace.Context!.RequestSequence==sequence).ToDictionary(s=>s.Trace.Outcome);
                foreach(var stage in stages.Values)
                {
                    var context=stage.Trace.Context!;
                    Check.Equal(TimeSpan.Zero,stage.Trace.Time.Offset);
                    Check.True(stage.Trace.Time>=startUtc && stage.Trace.Time<=stage.Utc,stage.Trace.Outcome);
                    Check.True(context.MonotonicTimestamp>=startTick && context.MonotonicTimestamp<=stage.Tick,stage.Trace.Outcome);
                    Check.Equal(Stopwatch.Frequency,context.MonotonicFrequency);
                    Check.Equal(stage.Managed,context.ThreadId);Check.Equal(stage.Native,context.NativeThreadId);
                }
                // The send pump may record Sending before the dispatch pump records SendEnqueued.
                foreach(var (earlier,later) in new[]{("Received","DispatchStarted"),("DispatchStarted","DispatchCompleted"),
                    ("DispatchStarted","SendEnqueued"),("DispatchStarted","Sending"),("Sending","Sent")})
                {
                    Check.True(stages[later].Trace.Context!.MonotonicTimestamp>=stages[earlier].Tick,later);
                    Check.True(stages[later].Trace.Time>=stages[earlier].Utc,later);
                }
                Check.Equal(provider.RunId,inputContext.RunId);Check.Equal(owner.Id,inputContext.SessionId);
                Check.True(inputContext.LocalEndpoint!.Contains(':'));Check.True(inputContext.RemoteEndpoint!.Contains(':'));
                foreach(var trace in tap.Memory.Traces.Where(t=>t.Raw.AsSpan().SequenceEqual(input.Raw)))
                {Check.Equal(inputContext.TraceId,trace.Context!.TraceId);Check.Equal(sequence,trace.Context.RequestSequence);}
                var reply=tap.Memory.Traces.Single(t=>t.Outcome=="Sent" && t.Context!.RequestSequence==sequence);
                Check.Equal(inputContext.TraceId,reply.Context!.RequestTraceId);Check.True(reply.Context.TraceId!=inputContext.TraceId);
                Check.Equal<ushort?>(62000,reply.Context.RequestOpcode);Check.Equal<ushort?>(0,reply.Payload!.Sequence);
                Check.Equal(sequence==77?19L:20L,reply.Context.Session!.Revision);
                Check.Equal<long?>(20,reply.Context.CurrentSession!.Revision);
                var completed=tap.Memory.Traces.Single(t=>t.Outcome=="DispatchCompleted" && t.Context!.RequestSequence==sequence);
                using var detail=JsonDocument.Parse(completed.Detail!);
                Check.Equal("SyntheticReplyCompleted",detail.RootElement.GetProperty("Result").GetString());
                Check.Equal(1,detail.RootElement.GetProperty("QueuedPackets").GetInt32());
                Check.Equal<long?>(sequence==77 ? null : 19,completed.Context!.PreviousSession!.Revision);
                Check.Equal(sequence==77?19L:20L,completed.Context.Session!.Revision);
                Check.True(tap.Memory.Traces.Where(t=>t.Context!.TraceId==reply.Context.TraceId).All(t=>t.Context!.RequestTraceId==inputContext.TraceId));
            }
        }
        finally {tap.Release.TrySetResult();await server.DisposeAsync();await tap.DisposeAsync();await provider.DisposeAsync();}
        string frameText=File.ReadAllText(path),eventText=File.ReadAllText(provider.EventsPath);
        Check.True(!frameText.Contains(Secret,StringComparison.Ordinal));Check.True(!eventText.Contains(Secret,StringComparison.Ordinal));
        Check.True(eventText.Contains("RequestTraceId",StringComparison.Ordinal));Check.True(eventText.Contains("SyntheticReplyCompleted",StringComparison.Ordinal));
        // Full frame capture owns the byte evidence. The structured event pool
        // retains request outcomes without repeating each successful send stage.
        Check.True(frameText.Contains("\"Outcome\":\"SendEnqueued\"",StringComparison.Ordinal));
        Check.True(frameText.Contains("\"Outcome\":\"Sending\"",StringComparison.Ordinal));
        Check.True(frameText.Contains("\"Outcome\":\"Sent\"",StringComparison.Ordinal));
        Check.True(!eventText.Contains("SendEnqueued",StringComparison.Ordinal));
        Check.True(!eventText.Contains(" Sending ",StringComparison.Ordinal));
        Check.True(!eventText.Contains("\"Value\":\"Sent\"",StringComparison.Ordinal));
    }
    private static async Task TcpFailure()
    {
        string folder=Folder("tcp-failure");var provider=new RuntimeLogging(folder);string path=Path.Combine(provider.DirectoryPath,"frames.jsonl");
        var tap=new DiagnosticTap(path);var cause=Thrown("request handler fatal full cause");GameSession? owner=null;
        var server=new TcpServer(Options(),Routes(new ErrorHandler(cause)),tap,provider.CreateLogger("TCP"),
            ()=>owner=new GameSession(1,new SyntheticExecutor()),runId:provider.RunId);
        try
        {
            await server.StartAsync();using var socket=await Client(server.GamePort);
            byte[] raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,0xFE,62000,99,[4,5,6]);await Write(socket,raw);
            await Check.Eventually(()=>server.ActiveConnections==0 && tap.Memory.Count("ConnectionFailure")==1);
            var failure=tap.Memory.Traces.Single(t=>t.Outcome=="DispatchFailed");Check.Bytes(raw,failure.Raw);
            Check.Equal(cause.Message,failure.Exception!.Message);Check.True(failure.Exception.FullText.Contains(nameof(ErrorHandler)+".HandleAsync",StringComparison.Ordinal));
            Check.True(failure.Exception.FullText.Contains("inner disk cause",StringComparison.Ordinal));Check.Equal(cause.HResult,failure.Exception.HResult);
            Check.Equal(typeof(IOException).FullName,failure.Exception.InnerExceptions.Single().Type);
            Check.Equal<ushort?>(99,failure.Context!.RequestSequence);Check.Equal(owner!.Id,failure.Context.SessionId);
            Check.Equal(owner.Id,failure.Context.Session!.Owner);Check.Equal(19L,failure.Context.Session.Revision);
            var connectionFailure=tap.Memory.Traces.Single(t=>t.Outcome=="ConnectionFailure");
            Check.Equal(failure.Context.TraceId,connectionFailure.Context!.TraceId);Check.Equal(cause.ToString(),connectionFailure.Exception!.FullText);
            Check.Equal(0,tap.Memory.Count("Sent"));
        }
        finally {await server.DisposeAsync();await tap.DisposeAsync();await provider.DisposeAsync();}
        Check.True(!File.ReadAllText(path).Contains(Secret,StringComparison.Ordinal));
        Check.True(File.ReadAllText(provider.EventsPath).Contains("request handler fatal full cause",StringComparison.Ordinal));
    }
    private sealed class RejectHandler:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("SyntheticRejected","synthetic business rejection reason"));
    }
    private static async Task TcpRejection()
    {
        var memory=new MemorySink();await using var server=new TcpServer(Options(),Routes(new RejectHandler()),memory,NullLogger.Instance);
        await server.StartAsync();using var socket=await Client(server.GamePort);
        await Write(socket,PacketCodec.EncodeGame(PacketDirection.ClientToServer,0xFE,62000,101,[1])
            .Concat(PacketCodec.EncodeGame(PacketDirection.ClientToServer,0xFE,61999,102,[2])).ToArray());
        await Check.Eventually(()=>memory.Count("DispatchCompleted")==2);Check.Equal(1,memory.Count("SyntheticRejected"));
        Check.Equal(1,memory.Count("UnsupportedOpcode"));Check.Equal(0,memory.Count("Sent"));
        foreach(var row in memory.Traces.Where(t=>t.Outcome=="DispatchCompleted"))
        {
            using var detail=JsonDocument.Parse(row.Detail!);var fields=detail.RootElement;
            Check.Equal(row.Context!.RequestSequence==101 ? "SyntheticRejected" : "UnsupportedOpcode",fields.GetProperty("Result").GetString());
            Check.Equal(row.Context.RequestSequence==101 ? "synthetic business rejection reason" : "PENDING; no reply sent",fields.GetProperty("Reason").GetString());
            Check.Equal(0,fields.GetProperty("QueuedPackets").GetInt32());Check.Equal(0L,row.Context.Session!.ProcessedCommands);
            Check.True(row.Context.PreviousSession is not null);
        }
        using var timeout=new CancellationTokenSource(50);
        await Check.ThrowsAsync<OperationCanceledException>(async()=>await socket.ReceiveAsync(new byte[1],SocketFlags.None,timeout.Token));
        await server.StopAsync();
    }
    private sealed class FailureLogger(Exception cause,bool stopOnly=false):ILogger
    {
        public bool Fail {get;set;}
        public IDisposable? BeginScope<TState>(TState state) where TState:notnull=>null;
        public bool IsEnabled(LogLevel level)=>level!=LogLevel.None;
        public void Log<TState>(LogLevel level,EventId id,TState state,Exception? error,Func<TState,Exception?,string> format)
        {if(Fail && (!stopOnly || format(state,error).StartsWith("ServerStopped",StringComparison.Ordinal)))throw cause;}
    }
    private sealed class RecordingLifecycle(Exception? closeFailure=null):IConnectionLifecycle
    {
        public ConcurrentQueue<GameSession> Opened {get;}=new();
        public ConcurrentQueue<GameSession> Closed {get;}=new();
        public ConcurrentQueue<bool> ClosedAfterOwnerJoin {get;}=new();
        public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {Opened.Enqueue(context.Session);return ValueTask.CompletedTask;}
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)
        {
            Closed.Enqueue(session);ClosedAfterOwnerJoin.Enqueue(session.Completion.IsCompleted && !session.Snapshot.Active);
            if(closeFailure!=null)throw closeFailure;return ValueTask.CompletedTask;
        }
    }
    private sealed class FaultingSink(string outcome,Exception cause):IDiagnosticSink
    {
        private int _failed;
        public MemorySink Memory {get;}=new();
        public bool Failed=>Volatile.Read(ref _failed)!=0;
        public async ValueTask RecordAsync(FrameTrace trace,CancellationToken token)
        {
            await Memory.RecordAsync(trace,token);
            if(trace.Outcome==outcome)Interlocked.Exchange(ref _failed,1);
            if(Failed)throw cause;
        }
    }
    private static async Task TcpDiagnosticLifecycleFailure()
    {
        foreach(string stage in new[]{"Connected","SyntheticOwnerPublished"})
        {
            string folder=Folder("lifecycle-failure");var runtime=new RuntimeLogging(folder);
            var cause=Thrown("first capture failure at "+stage);
            Exception? secondary=stage=="Connected" ? null : new IOException("independent lifecycle release failure",new InvalidOperationException("full lifecycle inner cause"));
            var lifecycle=new RecordingLifecycle(secondary);var sink=new FaultingSink(stage,cause);GameSession? owner=null;
            var server=new TcpServer(Options(),Routes(new ReplyHandler()),sink,runtime.CreateLogger("LifecycleFailure"),
                ()=>owner=new GameSession(1,new SyntheticExecutor()),lifecycle,runId:runtime.RunId);
            using var errors=new StringWriter();TextWriter previous=Console.Error;Console.SetError(errors);
            try
            {
                await server.StartAsync();int channelPort=server.ChannelPort,gamePort=server.GamePort;
                using var socket=await Client(gamePort);
                if(stage!="Connected")await Write(socket,PacketCodec.EncodeGame(PacketDirection.ClientToServer,0xFE,62000,181,[7]));
                await Check.Eventually(()=>sink.Failed && server.ActiveConnections==0 && lifecycle.Closed.Count==1);
                Check.True(owner is not null && owner.Completion.IsCompleted && !owner.Snapshot.Active);
                Check.True(lifecycle.ClosedAfterOwnerJoin.Single());Check.Equal(stage=="Connected"?0:1,lifecycle.Opened.Count);
                Check.Equal(stage=="Connected"?0L:1L,owner!.Snapshot.ProcessedCommands);
                using(var timeout=new CancellationTokenSource(Deadline))Check.Equal(0,await socket.ReceiveAsync(new byte[1],SocketFlags.None,timeout.Token));
                await SameFailure(cause,server.StopAsync());
                using var channel=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);channel.Bind(new IPEndPoint(IPAddress.Loopback,channelPort));
                using var game=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);game.Bind(new IPEndPoint(IPAddress.Loopback,gamePort));
                if(secondary!=null)
                {
                    var cleanup=sink.Memory.Traces.Single(trace=>trace.Outcome=="ConnectionCleanupFailed" && trace.Exception?.Message==secondary.Message);
                    Check.Equal(secondary.ToString(),cleanup.Exception!.FullText);
                    Check.Equal(secondary.HResult,cleanup.Exception.HResult);Check.Equal("full lifecycle inner cause",cleanup.Exception.InnerExceptions.Single().Message);
                    Check.True(cleanup.Detail!.Contains(cause.Message,StringComparison.Ordinal));
                    Check.True(errors.ToString().Contains("ConnectionCleanupEvidenceFallback",StringComparison.Ordinal));
                    Check.True(errors.ToString().Contains("full lifecycle inner cause",StringComparison.Ordinal));
                }
            }
            finally
            {
                try {if(sink.Failed)await SameFailure(cause,server.DisposeAsync().AsTask());else await server.DisposeAsync();}
                finally {Console.SetError(previous);await runtime.DisposeAsync();}
            }
            string events=File.ReadAllText(runtime.EventsPath);
            Check.True(events.Contains(cause.Message,StringComparison.Ordinal));
            if(secondary!=null)Check.True(events.Contains("independent lifecycle release failure",StringComparison.Ordinal)
                && events.Contains("full lifecycle inner cause",StringComparison.Ordinal),"The independent healthy logger must preserve the secondary exception chain");
        }
    }
    private sealed class BackgroundLifecycle:IConnectionLifecycle
    {
        public SemaphoreSlim ProjectionGate {get;}=new(1,1);
        public TaskCompletionSource Ready {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SendRequested {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Sent {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task _background=Task.CompletedTask;
        public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {
            await ProjectionGate.WaitAsync(token);
            _background=SendNotification(context,token);Ready.TrySetResult();
        }
        private async Task SendNotification(RouteContext context,CancellationToken token)
        {
            try
            {
                await SendRequested.Task.WaitAsync(token);
                await context.RecordResultAsync("TimedBackgroundNotification",null);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0xFE,62002,0,[55]),token);
                Sent.TrySetResult();await Release.Task.WaitAsync(token);
            }
            finally {ProjectionGate.Release();}
        }
        public async ValueTask ClosedAsync(TransportKind transport,GameSession session)
        {Release.TrySetResult();try{await _background;}catch(OperationCanceledException){}}
    }
    private sealed class GatedReplyHandler(BackgroundLifecycle lifecycle):IFrameHandler
    {
        public TaskCompletionSource Waiting {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            Waiting.TrySetResult();await lifecycle.ProjectionGate.WaitAsync(token);
            try
            {
                await context.Session.SubmitAsync(new ObserveFrameCommand("foreground"),token);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0xFE,62001,0,[66]),token);
                return new("ForegroundReply");
            }
            finally {lifecycle.ProjectionGate.Release();}
        }
    }
    private static async Task TcpBackgroundCorrelation()
    {
        var lifecycle=new BackgroundLifecycle();var handler=new GatedReplyHandler(lifecycle);var memory=new MemorySink();
        var server=new TcpServer(Options(),Routes(handler),memory,NullLogger.Instance,lifecycle:lifecycle);
        try
        {
            await server.StartAsync();using var socket=await Client(server.GamePort);await lifecycle.Ready.Task.WaitAsync(Deadline);
            await Write(socket,PacketCodec.EncodeGame(PacketDirection.ClientToServer,0xFE,62000,191,[1]));await handler.Waiting.Task.WaitAsync(Deadline);
            lifecycle.SendRequested.TrySetResult();await lifecycle.Sent.Task.WaitAsync(Deadline);await ReadExactly(socket,17);
            await Check.Eventually(()=>memory.Traces.Any(trace=>trace.Outcome=="Sent" && trace.Opcode==62002));
            var input=memory.Traces.Single(trace=>trace.Outcome=="Received");
            foreach(var background in memory.Traces.Where(trace=>trace.Opcode==62002 || trace.Outcome=="TimedBackgroundNotification"))
            {
                Check.True(background.Context!.RequestTraceId is null && background.Context.RequestOpcode is null && background.Context.RequestSequence is null,
                    "A lifecycle notification cannot borrow the waiting foreground request's causal identity");
            }
            lifecycle.Release.TrySetResult();await ReadExactly(socket,17);await Check.Eventually(()=>memory.Count("DispatchCompleted")==1 && memory.Count("Sent")==2);
            var reply=memory.Traces.Single(trace=>trace.Outcome=="Sent" && trace.Opcode==62001);
            Check.Equal(input.Context!.TraceId,reply.Context!.RequestTraceId);Check.Equal<ushort?>(191,reply.Context.RequestSequence);
            Check.Equal<ushort?>(62000,reply.Context.RequestOpcode);
            var completed=memory.Traces.Single(trace=>trace.Outcome=="DispatchCompleted");
            using var detail=JsonDocument.Parse(completed.Detail!);Check.Equal(1,detail.RootElement.GetProperty("QueuedPackets").GetInt32());
            await server.StopAsync();
        }
        finally {lifecycle.SendRequested.TrySetResult();lifecycle.Release.TrySetResult();await server.DisposeAsync();lifecycle.ProjectionGate.Dispose();}
    }
    private static async Task TcpLoggingStopFailure()
    {
        var cause=new IOException("runtime logger unavailable during owned stop");var log=new FailureLogger(cause);
        var memory=new MemorySink();var sessions=new List<GameSession>();var lifecycle=new RecordingLifecycle();
        var server=new TcpServer(Options(),RouteRegistry.Foundation(),memory,log,()=>
        {var session=new GameSession(1,new FoundationExecutor());lock(sessions)sessions.Add(session);return session;},lifecycle);
        try
        {
            await server.StartAsync();int channelPort=server.ChannelPort,gamePort=server.GamePort;
            using var channel=await Client(channelPort);using var game=await Client(gamePort);
            await Check.Eventually(()=>memory.Count("Connected")==2);
            log.Fail=true;await SameFailure(cause,server.StopAsync());
            Check.Equal(0,server.ActiveConnections);Check.Equal(2L,server.ClosedConnections);
            lock(sessions)Check.True(sessions.Count==2 && sessions.All(s=>s.Completion.IsCompleted));
            Check.Equal(2,lifecycle.Closed.Count);Check.True(lifecycle.ClosedAfterOwnerJoin.All(joined=>joined));
            using var first=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);first.Bind(new IPEndPoint(IPAddress.Loopback,channelPort));
            using var second=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);second.Bind(new IPEndPoint(IPAddress.Loopback,gamePort));
        }
        finally {log.Fail=true;await SameFailure(cause,server.DisposeAsync().AsTask());}
    }
    internal static async Task CreateJunction(string link,string target,string allowed)
    {
        Check.True(Path.GetFullPath(link).StartsWith(allowed,StringComparison.OrdinalIgnoreCase)
            && Path.GetFullPath(target).StartsWith(allowed,StringComparison.OrdinalIgnoreCase),"Junction fixture stays inside its owned sandbox");
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);Directory.CreateDirectory(target);
        string shell=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"System32/WindowsPowerShell/v1.0/powershell.exe");
        var info=new ProcessStartInfo(shell)
        {UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true};
        info.ArgumentList.Add("-NoProfile");info.ArgumentList.Add("-Command");
        info.ArgumentList.Add("New-Item -ItemType Junction -Path '"+link.Replace("'","''")+"' -Target '"+target.Replace("'","''")+"' -ErrorAction Stop | Out-Null");
        using var process=Process.Start(info) ?? throw new InvalidOperationException("Cannot create isolated junction fixture");
        long started=process.StartTime.ToUniversalTime().Ticks;
        Task<string> output=process.StandardOutput.ReadToEndAsync(),error=process.StandardError.ReadToEndAsync();
        try {await process.WaitForExitAsync().WaitAsync(Deadline);}
        catch
        {
            if(!process.HasExited)
            {
                using var live=Process.GetProcessById(process.Id);
                Check.Equal(started,live.StartTime.ToUniversalTime().Ticks);
                Check.Equal(Path.GetFullPath(shell),Path.GetFullPath(live.MainModule!.FileName));
                live.Kill();await process.WaitForExitAsync().WaitAsync(Deadline);
            }
            throw;
        }
        Check.True(process.ExitCode==0,"Junction creation failed: "+await output+await error);
        Check.True((File.GetAttributes(link)&FileAttributes.ReparsePoint)!=0);
    }
    private static async Task TcpStartupCleanupFailure()
    {
        using var occupied=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        occupied.Bind(new IPEndPoint(IPAddress.Loopback,0));occupied.Listen(1);
        var cause=new IOException("secondary logger failure in startup cleanup");var log=new FailureLogger(cause,stopOnly:true){Fail=true};
        var options=Options();options.GamePort=((IPEndPoint)occupied.LocalEndPoint!).Port;
        var server=new TcpServer(options,RouteRegistry.Foundation(),new MemorySink(),log);
        try
        {
            try {await server.StartAsync();throw new InvalidOperationException("Expected original bind failure");}
            catch(AggregateException error)
            {Check.Equal(2,error.InnerExceptions.Count);Check.True(error.InnerExceptions[0] is SocketException);Check.True(ReferenceEquals(cause,error.InnerExceptions[1]));}
            Check.Equal(0,server.ActiveConnections);
            using var released=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            released.Bind(new IPEndPoint(IPAddress.Loopback,server.ChannelPort));
        }
        finally {await SameFailure(cause,server.DisposeAsync().AsTask());}
    }
    private static void RemoveJunction(string link,string allowed)
    {
        Check.True(Path.GetFullPath(link).StartsWith(allowed,StringComparison.OrdinalIgnoreCase));
        Check.True((File.GetAttributes(link)&FileAttributes.ReparsePoint)!=0,"Only the confirmed fixture link may be removed");
        Directory.Delete(link);
    }
    private static async Task JunctionPaths()
    {
        string folder=Path.GetFullPath(Folder("junction"));Directory.CreateDirectory(folder);
        string allowed=folder+Path.DirectorySeparatorChar,outside=Path.Combine(folder,"outside-owned-root");Directory.CreateDirectory(outside);
        foreach(string segment in new[]{"root","runtime","logs","server","run"})
        {
            string root=Path.Combine(folder,"owned-"+segment),runId=Guid.NewGuid().ToString("N");
            string link=segment switch
            {
                "root"=>root,"runtime"=>Path.Combine(root,"runtime"),"logs"=>Path.Combine(root,"runtime/logs"),
                "server"=>Path.Combine(root,"runtime/logs/server"),_=>Path.Combine(root,"runtime/logs/server",runId)
            };
            await CreateJunction(link,outside,allowed);
            try
            {
                Check.Throws<InvalidOperationException>(()=>new RuntimeLogging(root,runId:runId));
                Check.True(!Directory.EnumerateFileSystemEntries(outside).Any(),"A rejected junction must not receive even run directories");
            }
            finally {RemoveJunction(link,allowed);}
        }
        var provider=new RuntimeLogging(Path.Combine(folder,"owned-fatal"));await provider.DisposeAsync();
        string run=provider.DirectoryPath,archive=run+"-archive";
        Check.True(Path.GetFullPath(run).StartsWith(allowed,StringComparison.OrdinalIgnoreCase) && Path.GetFullPath(archive).StartsWith(allowed,StringComparison.OrdinalIgnoreCase));
        Directory.Move(run,archive);await CreateJunction(run,outside,allowed);
        try
        {
            Check.Throws<InvalidOperationException>(()=>provider.Fatal(Thrown("replaced emergency directory"),"junction swap"));
            Check.True(!Directory.EnumerateFileSystemEntries(outside).Any(),"Fatal must recheck the path after construction");
            Check.True(File.Exists(Path.Combine(archive,"run.json")) && File.Exists(Path.Combine(archive,"events.jsonl")));
        }
        finally {RemoveJunction(run,allowed);Directory.Move(archive,run);}
    }
    private static string[] Rows(ProbeStream stream)=>Encoding.UTF8.GetString(stream.Snapshot()).Split('\n',StringSplitOptions.RemoveEmptyEntries);
    private static async Task SameFailure(Exception expected,Task action)
    {
        try {await action.WaitAsync(Deadline);}catch(Exception actual){Check.True(ReferenceEquals(expected,actual),"Original logger failure must survive queue closure and cleanup");return;}
        throw new InvalidOperationException("Expected mandatory runtime logging failure");
    }
    private sealed class ProbeStream(bool gateWrites=false,Exception? writeFailure=null,Exception? flushFailure=null):Stream
    {
        private readonly MemoryStream _bytes=new();private int _disposals;
        public TaskCompletionSource WriteStarted {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Disposals=>Volatile.Read(ref _disposals);
        public byte[] Snapshot(){lock(_bytes)return _bytes.ToArray();}
        public override bool CanRead=>false;public override bool CanSeek=>false;public override bool CanWrite=>true;
        public override long Length=>throw new NotSupportedException();
        public override long Position {get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override void Flush()=>throw new InvalidOperationException("Logger writer must use async flush");
        public override Task FlushAsync(CancellationToken token)=>flushFailure is null ? Task.CompletedTask : Task.FromException(flushFailure);
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes,CancellationToken token=default)
        {
            WriteStarted.TrySetResult();if(gateWrites)await Release.Task.WaitAsync(Deadline,token);
            if(writeFailure!=null)throw writeFailure;lock(_bytes)_bytes.Write(bytes.Span);
        }
        public override Task WriteAsync(byte[] bytes,int offset,int count,CancellationToken token)=>WriteAsync(bytes.AsMemory(offset,count),token).AsTask();
        public override void Write(byte[] bytes,int offset,int count)=>throw new InvalidOperationException("Logger writer must use async write");
        public override ValueTask DisposeAsync(){Interlocked.Increment(ref _disposals);return ValueTask.CompletedTask;}
        public override int Read(byte[] bytes,int offset,int count)=>throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
    }
}
