using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

// Resource parser and cross-owner snapshot prerequisites for shared scenes.
internal static class RaidSharedPrerequisiteTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Shared raid native create variables retain Type10 numeric operands and reject ambiguity",Constants);
        yield return("Shared raid source coin budget distinguishes absent zero malformed and repeated declarations",CoinLimits);
        yield return("Two actual prepared owners can read immutable peer snapshots without opposing commit locks",PeerSnapshots);
    }
    private static Task Constants()
    {
        var strings=new Dictionary<int,string>{{10,"c:pattern"},{20,"246"},{30,"c:unrelated"},{40,"o:expression+1"}};
        static byte[] Raw(params (byte Type,int Value)[] tokens)
        {
            var bytes=new byte[tokens.Length*5];
            for(int index=0;index<tokens.Length;index++)
            {bytes[index*5]=tokens[index].Type;BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(index*5+1),tokens[index].Value);}
            return bytes;
        }
        var decoded=PvfResourceProvider.DecodeRequiredNativeConstants(Raw((6,10),(10,20),(6,30),(10,40)),index=>strings[index],["c:pattern"]);
        Check.Equal(246,decoded["c:pattern"]);
        foreach(var raw in new[]{Raw((6,10),(2,246)),Raw((6,10),(10,40)),Raw((6,10),(10,20),(6,10),(10,20)),Raw((6,30),(10,20)),new byte[3]})
            Check.Throws<InvalidDataException>(()=>PvfResourceProvider.DecodeRequiredNativeConstants(raw,index=>strings[index],["c:pattern"]));
        return Task.CompletedTask;
    }
    private static Task CoinLimits()
    {
        Check.Equal<int?>(null,LocalRaidDungeonCatalog.ParseCoinLimit("[name]\n`no budget`\n"));
        Check.Equal<int?>(0,LocalRaidDungeonCatalog.ParseCoinLimit("[coin limit]\n0\n"));
        Check.Equal<int?>(6,LocalRaidDungeonCatalog.ParseCoinLimit("[coin limit]\n6\n"));
        foreach(string text in new[]{"[coin limit]\n-1\n","[coin limit]\n256\n","[coin limit]\n`6`\n","[coin limit]\n6 7\n","[coin limit]\n6\n[coin limit]\n6\n","[coin limit]\n"})
            Check.Throws<InvalidDataException>(()=>LocalRaidDungeonCatalog.ParseCoinLimit(text));
        return Task.CompletedTask;
    }
    private sealed record Probe:SessionCommand;
    private sealed record Published(int Value):IModuleState;
    private sealed record Publication(bool Accepted):IModuleOutcome
    {
        public string Status=>Accepted?"Committed":"FenceBlocked";
        public ImmutableArray<IModuleState> StateChanges=>Accepted?[new Published(1)]:[];
    }
    private sealed class Executor(Barrier barrier,ConcurrentBag<Task<SessionSnapshot>> reads):ICommandExecutor
    {
        public GameSession Peer=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>ValueTask.FromResult(new CommandEffect("PeerSnapshot",Prepared:new Prepared(this,barrier,reads)));
        private sealed class Prepared(Executor owner,Barrier barrier,ConcurrentBag<Task<SessionSnapshot>> reads):IPreparedCommandEffect
        {
            public CommandEffect Success=>new("PeerSnapshot",new Publication(true));
            public CommandEffect? Commit()
            {
                if(!barrier.SignalAndWait(TimeSpan.FromSeconds(3)))throw new TimeoutException("The other actual owner did not enter Commit");
                var read=Task.Factory.StartNew(()=>owner.Peer.Snapshot,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
                reads.Add(read);
                return read.Wait(TimeSpan.FromSeconds(1))?null:new("PeerSnapshot",new Publication(false));
            }
            public void Dispose(){ }
        }
    }
    private static async Task PeerSnapshots()
    {
        using var barrier=new Barrier(2);var reads=new ConcurrentBag<Task<SessionSnapshot>>();
        var first=new Executor(barrier,reads);var second=new Executor(barrier,reads);
        await using var a=new GameSession(2,first);await using var b=new GameSession(2,second);first.Peer=b;second.Peer=a;
        var results=await Task.WhenAll(a.SubmitAsync(new Probe()),b.SubmitAsync(new Probe())).WaitAsync(TimeSpan.FromSeconds(6));
        await Task.WhenAll(reads).WaitAsync(TimeSpan.FromSeconds(2));
        foreach(var result in results)Check.Equal("Committed",result.Status);
        Check.Equal(1,a.Snapshot.Get<Published>()!.Value);Check.Equal(1,b.Snapshot.Get<Published>()!.Value);
        Check.True(a.Snapshot.Active&&b.Snapshot.Active);
    }
}
