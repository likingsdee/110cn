using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CommitDiagnosticTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("TCP unknown COMMIT before MySQL commit preserves original request diagnostic and recovery",()=>Run(false,false));
        yield return("TCP unknown COMMIT after MySQL commit preserves original request diagnostic and recovery",()=>Run(true,false));
        yield return("TCP peer disconnect during unknown COMMIT before MySQL commit preserves terminal evidence",()=>Run(false,true));
        yield return("TCP peer disconnect during unknown COMMIT after MySQL commit preserves terminal evidence",()=>Run(true,true));
    }
    private sealed class UnexpectedCommitFault(string message) : InvalidOperationException(message);
    private static async Task Run(bool after,bool peerDisconnect)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlCounterTests.ActivateAsync(database.Factory,["foundation","counter"],token);
        ICounterStore store=new MySqlStateStore(lease);
        await store.InitializeCounterAsync(token);
        await using var f=await Fixture.Create(store,after,peerDisconnect);using var client=await Client(f.Server.GamePort);
        await CounterTests.Exchange(client,new(17,0,0,0,0));var old=f.Sessions.Single();var before=old.Snapshot;
        byte[] request=CounterTests.Frame(new(17,1,42,0,7),77);
        byte[] followup=CounterTests.Frame(new(17,1,43,1,99),78);
        await CounterTests.Write(client,peerDisconnect?request:request.Concat(followup).ToArray());
        try
        {
            await f.Fault.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if(peerDisconnect)
            {
                client.LingerState=new(true,0);client.Dispose();
                // Force close to compete with the held publication gate before the commit fault.
                await Check.Eventually(()=>f.Server.ClosingConnections==1);
            }
        }
        finally {f.Fault.Release.Set();}
        await old.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        await Check.Eventually(()=>f.Server.ActiveConnections==0 && f.Sink.Memory.Count("CommitOutcomeUnknown")==1);
        client.Dispose();Check.True(!old.Snapshot.Active);
        await Check.ThrowsAsync<OperationCanceledException>(async()=>await old.SubmitAsync(new CounterCommand(17,1,43,1,99)));
        Check.Equal(before.Get<CounterSnapshot>(),old.Snapshot.Get<CounterSnapshot>());
        var fault=old.UncertainCommit!;Check.True(ReferenceEquals(f.Fault.Cause,fault.Cause));Check.Equal("Commit",fault.Phase);Check.Equal("Unknown",fault.Result);
        var trace=f.Sink.Memory.Traces.Single(t=>t.Outcome=="CommitOutcomeUnknown");
        Check.Bytes(request,trace.Raw);Check.Equal("ClientToServer",trace.Direction);Check.Equal("Game",trace.Transport);
        Check.Equal<byte?>(0xFE,trace.Class);Check.Equal<ushort?>(0xFF01,trace.Opcode);
        using(var detail=JsonDocument.Parse(trace.Detail!))
        {
            var value=detail.RootElement;Check.Equal("Commit",value.GetProperty("Phase").GetString());Check.Equal("Unknown",value.GetProperty("CommitResult").GetString());
            Check.Equal(old.Id,value.GetProperty("SessionId").GetGuid());Check.Equal(77,value.GetProperty("Sequence").GetInt32());
            Check.Equal(42UL,value.GetProperty("Command").GetProperty("RequestId").GetUInt64());
            Check.Equal(17U,value.GetProperty("Command").GetProperty("CounterId").GetUInt32());
            Check.Equal(0UL,value.GetProperty("Command").GetProperty("ExpectedRevision").GetUInt64());
            Check.Equal(7,value.GetProperty("Command").GetProperty("Delta").GetInt32());
            Check.Equal(typeof(UnexpectedCommitFault).FullName,value.GetProperty("ExceptionType").GetString());
            Check.True(value.GetProperty("Exception").GetString()!.Contains(f.Fault.Cause!.Message,StringComparison.Ordinal));
            Check.True(value.GetProperty("Exception").GetString()!.Contains("FaultWrite.Commit",StringComparison.Ordinal));
        }
        Check.Equal(0,f.Sink.Memory.Count("TestCounterCommitted"));Check.Equal(0,f.Sink.Memory.Count("TestCounterPersistenceFailure"));
        Check.Equal(1,f.Sink.Memory.Count("Sent"));Check.Equal(0,f.Sink.Memory.Count("ConnectionFailure"));
        ICounterStore cold=new MySqlStateStore(lease);
        long durable=after?7:0;Check.Equal(durable,(await cold.ReadCounterAsync(17,token))!.Value);
        Check.Equal(after?1L:0L,await MySqlCounterTests.ReceiptCountAsync(database.Factory,token));
        using(var replacement=await Client(f.Server.GamePort))
        {
            var opened=await CounterTests.Exchange(replacement,new(17,0,0,0,0));Check.Equal(durable,opened.Value);
            if(after)
            {
                var duplicate=await CounterTests.Exchange(replacement,new(17,1,42,0,7));Check.Equal((byte)CounterStatus.Duplicate,duplicate.Status);
                Check.Equal(1L,await MySqlCounterTests.ReceiptCountAsync(database.Factory,token));
            }
            var changed=await CounterTests.Exchange(replacement,new(17,1,43,after?1UL:0UL,1));
            Check.Equal((byte)CounterStatus.Committed,changed.Status);Check.Equal(durable+1,changed.Value);
        }
        Check.Equal(before.Get<CounterSnapshot>(),old.Snapshot.Get<CounterSnapshot>());
        Check.Equal(after?2L:1L,await MySqlCounterTests.ReceiptCountAsync(database.Factory,token));
        await f.DisposeAsync();
        using var persisted=JsonDocument.Parse(File.ReadLines(f.TracePath).Single(l=>l.Contains("CommitOutcomeUnknown",StringComparison.Ordinal)));
        var row=persisted.RootElement;Check.Equal(trace.Connection,row.GetProperty("Connection").GetString());
        Check.Equal(Convert.ToHexString(request),row.GetProperty("RawHex").GetString());Check.Equal(trace.Detail,row.GetProperty("Detail").GetString());
        await lease.DisposeAsync();
        await using var db=await database.Factory.OpenAsync(token,dedicated:true);
        using var exclusive=new MySqlCommand("SELECT IS_FREE_LOCK(@lock)",db);
        exclusive.Parameters.AddWithValue("@lock",MySqlSchemaMigrations.LockName(database.Factory));
        Check.Equal(1L,Convert.ToInt64(await exclusive.ExecuteScalarAsync(token)));
    }
    private static async Task<Socket> Client(int port)
    {var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};await socket.ConnectAsync(IPAddress.Loopback,port);return socket;}
    private sealed class Fixture : IAsyncDisposable
    {
        public required TcpServer Server {get;init;}
        public required FaultStore Fault {get;init;}
        public required DiagnosticTap Sink {get;init;}
        public required string TracePath {get;init;}
        public ConcurrentQueue<GameSession> Sessions {get;}=new();
        private int _disposed;
        public static async Task<Fixture> Create(ICounterStore store,bool after,bool hold)
        {
            string folder=Path.Combine(Program.Work,"commit-diagnostic-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            string trace=Path.Combine(folder,"frames.jsonl");var fault=new FaultStore(store,after,hold);var sink=new DiagnosticTap(trace);Fixture? fixture=null;
            var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=1,SendQueueCapacity=1,SessionQueueCapacity=1},
                RouteRegistry.Foundation(CounterModule.Routes(true)),sink,NullLogger.Instance,
                ()=>{var session=new GameSession(1,new CounterExecutor(fault));fixture!.Sessions.Enqueue(session);return session;});
            fixture=new(){Server=server,Fault=fault,Sink=sink,TracePath=trace};
            try {await server.StartAsync();return fixture;}
            catch {await fixture.DisposeAsync();throw;}
        }
        public async ValueTask DisposeAsync()
        {
            if(Interlocked.Exchange(ref _disposed,1)!=0)return;
            Fault.Release.Set();
            try {await Server.DisposeAsync();}
            finally
            {
                try {await Sink.DisposeAsync();}
                finally {Fault.Release.Dispose();}
            }
        }
    }
    private sealed class DiagnosticTap(string path) : IDiagnosticSink,IAsyncDisposable
    {
        private readonly JsonLinesDiagnosticSink _file=new(path,1);
        public MemorySink Memory {get;}=new();
        public async ValueTask RecordAsync(FrameTrace trace,CancellationToken token)
        {await Memory.RecordAsync(trace,token);await _file.RecordAsync(trace,token);}
        public ValueTask DisposeAsync()=>_file.DisposeAsync();
    }
    private sealed class FaultStore(ICounterStore inner,bool after,bool hold) : ICounterStore
    {
        private int _once;
        private readonly bool _after=after;
        public TaskCompletionSource Started {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release {get;}=new(!hold);
        public UnexpectedCommitFault? Cause {get;private set;}
        public Task InitializeCounterAsync(CancellationToken token)=>inner.InitializeCounterAsync(token);
        public Task<CounterSnapshot?> ReadCounterAsync(uint id,CancellationToken token)=>inner.ReadCounterAsync(id,token);
        public ValueTask<IPreparedCounterWrite> PrepareOpenAsync(uint id,Guid owner,CancellationToken token)=>inner.PrepareOpenAsync(id,owner,token);
        public async ValueTask<IPreparedCounterWrite> PrepareAddAsync(CounterSnapshot expected,CounterSnapshot next,CancellationToken token)
        {
            var write=await inner.PrepareAddAsync(expected,next,token);
            return Interlocked.Exchange(ref _once,1)==0?new FaultWrite(write,this):write;
        }
        private sealed class FaultWrite(IPreparedCounterWrite inner,FaultStore owner) : IPreparedCounterWrite
        {
            public CounterSnapshot Proposed=>inner.Proposed;
            public void Commit()
            {
                owner.Started.TrySetResult();
                if(!owner.Release.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException("Test commit gate timed out");
                if(owner._after)inner.Commit();
                owner.Cause=new UnexpectedCommitFault(owner._after?"test exception after actual MySQL COMMIT":"test exception before actual MySQL COMMIT");
                throw owner.Cause;
            }
            public void Dispose()=>inner.Dispose();
        }
    }
}
