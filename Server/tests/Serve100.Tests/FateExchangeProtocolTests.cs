using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

// Independent synthetic field vectors, not original packet captures or UI
// observations. Native AF044: C->S class1/op707 sender2FBA540 (U32,4B);
// S->C class1/op707 callback33C3CF0 (four I32 groups,17+8*N), common
// failure3A41FDD/3A4201E (U8+U16,3B), dispatch3A40930/3A43430.
internal static class FateExchangeProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Fate exchange707 native4/reference8 preserve complete bodies and legal sentinel shape",Requests);
        yield return("Fate exchange707 independent four-group signed counts and mandatory three-byte failure",Replies);
        yield return("Fate exchange707 Host query keeps account-only sorted projection and publishes no state",Projected);
        yield return("Fate exchange707 Host refusal and known failure stay scoped while a retired lease exits",Refused);
    }

    private static Task Requests()
    {
        byte[] native=Convert.FromHexString("0589D717");
        var first=LocalFateExchangePackets.ReadCounts707(native);
        Check.Equal(400001285U,first.Npc);Check.Equal(LocalFateExchangeCountsRequestShape.Native4,first.Shape);
        Check.Bytes(native,first.CompleteBody.ToArray());native[0]=0;
        Check.Equal((byte)5,first.CompleteBody[0]);
        byte[] reference=Convert.FromHexString("0689D71700000000");
        var second=LocalFateExchangePackets.ReadCounts707(reference);
        Check.Equal(400001286U,second.Npc);Check.Equal(LocalFateExchangeCountsRequestShape.Reference8,second.Shape);
        Check.Bytes(reference,second.CompleteBody.ToArray());reference[7]=1;
        Check.Equal((byte)0,second.CompleteBody[7]);
        foreach(string hex in new[]{"FFFFFFFF","FFFFFFFF00000000","00000000"})
        {
            byte[] body=Convert.FromHexString(hex);var request=LocalFateExchangePackets.ReadCounts707(body);
            Check.Equal(hex.StartsWith("FF",StringComparison.Ordinal)?uint.MaxValue:0U,request.Npc);
            Check.Bytes(body,request.CompleteBody.ToArray());
        }
        foreach(int width in new[]{0,1,2,3,5,6,7,9,12})
            Check.Throws<ProtocolException>(()=>LocalFateExchangePackets.ReadCounts707(new byte[width]));
        foreach(int offset in Enumerable.Range(4,4))
        {
            byte[] bad=Convert.FromHexString("0589D71700000000");bad[offset]=1;
            Check.Throws<ProtocolException>(()=>LocalFateExchangePackets.ReadCounts707(bad));
        }
        Check.Throws<ProtocolException>(()=>LocalFateExchangePackets.ReadNativeCounts707(new byte[8]));
        Check.Throws<ProtocolException>(()=>LocalFateExchangePackets.ReadReferenceCounts707(new byte[4]));
        return Task.CompletedTask;
    }

    private static Task Replies()
    {
        Check.Bytes(Convert.FromHexString("0100000000000000000000000000000000"),LocalFateExchangePackets.Counts707([]));
        // Character-new0, character-legacy0, account-new2 sorted by product,
        // then account-legacy0. Literal expected bytes do not use PacketWriter.
        byte[] expected=Convert.FromHexString("01000000000000000002000000502A351D01000000522A351D0000000000000000");
        Check.Bytes(expected,LocalFateExchangePackets.Counts707([(490023506,0),(490023504,1)]));
        Check.Bytes(Convert.FromHexString("01000000000000000007000000"+
            "502A351D01000000522A351D00000000532A351D01000000552A351D00000000"+
            "562A351D010000005A2A351D000000005B2A351D0100000000000000"),
            LocalFateExchangeModule.CountsBody([new(490023515,1),new(490023514,0),new(490023510,1),
                new(490023509,0),new(490023507,1),new(490023506,0),new(490023504,1)]));
        Check.Bytes(Convert.FromHexString("01000000000000000001000000FFFFFF7FFFFFFF7F00000000"),
            LocalFateExchangePackets.Counts707([((uint)int.MaxValue,int.MaxValue)]));
        Check.Bytes([0,0,0],LocalFateExchangePackets.Failure707());
        Check.Bytes([0,0x34,0x12],LocalFateExchangePackets.Failure707(0x1234));
        Check.Bytes([0,255,255],LocalFateExchangePackets.Failure707(ushort.MaxValue));
        foreach(var invalid in new (uint,int)[][]{[(0,0)],[(0x80000000,0)],[(uint.MaxValue,0)],[(1,-1)],[(1,0),(1,1)]})
            Check.Throws<ProtocolException>(()=>LocalFateExchangePackets.Counts707(invalid));
        Check.Throws<ProtocolException>(()=>LocalFateExchangePackets.Counts707(Enumerable.Range(1,8).Select(i=>((uint)i,0)).ToArray()));
        Check.Bytes(LocalFateExchangePackets.Counts707([(1u,0)]),LocalFateExchangeModule.CountsBody([new(1,0)]));
        Check.Throws<ProtocolException>(()=>LocalFateExchangeModule.CountsBody([new(1,0){Group=4}]));
        Check.Throws<ProtocolException>(()=>LocalFateExchangeModule.CountsBody(default(ImmutableArray<LocalFateExchangeCount>)));
        return Task.CompletedTask;
    }

    private static async Task Projected()
    {
        var counts=ImmutableArray.Create(new LocalFateExchangeCount(490023506,0),new LocalFateExchangeCount(490023504,1));
        var executor=new QueryExecutor(LocalFateExchangeQueryStatus.Projected,counts);
        await using var owner=new GameSession(4,executor);
        var frames=new List<byte[]>();var records=new List<(string Name,string? Detail)>();
        var context=Context(owner,frames,records);var route=LocalFateExchangeModule.Routes().Single();
        Check.Equal(new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,707),route.Key);
        Check.Equal(1,LocalFateExchangeModule.Routes().Count());
        byte[] request=Convert.FromHexString("0589D717");
        var result=await route.Value.HandleAsync(Packet(request,42),context,CancellationToken.None);
        Check.Equal("LocalFateExchangeProjected",result.Outcome);Check.Equal(400001285U,executor.Last!.Npc);
        Check.Equal(1,executor.Calls);Check.Equal(1,frames.Count);Check.True(owner.Snapshot.Active);
        Check.Equal(0,owner.Snapshot.Modules?.Count??0);Check.Equal(0,executor.LastOutcome!.StateChanges.Length);
        byte[] expected=Convert.FromHexString("01000000000000000002000000502A351D01000000522A351D0000000000000000");
        Check.Bytes(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,707,42,expected),frames[0]);
        Check.Bytes(expected,LocalFateExchangeModule.CountsBody(counts));
        Check.Equal("LocalFateExchangeProjected",records.Single().Name);
        using var detail=JsonDocument.Parse(records.Single().Detail!);
        Check.Equal("Native4",detail.RootElement.GetProperty("Shape").GetString());
        Check.Equal(4,detail.RootElement.GetProperty("BodyLength").GetInt32());
    }

    private static async Task Refused()
    {
        foreach(var status in new[]{LocalFateExchangeQueryStatus.Rejected,LocalFateExchangeQueryStatus.PersistenceFailure})
        {
            var executor=new QueryExecutor(status,[]);await using var owner=new GameSession(4,executor);
            var frames=new List<byte[]>();var records=new List<(string Name,string? Detail)>();
            var context=Context(owner,frames,records);var handler=LocalFateExchangeModule.Routes().Single().Value;
            foreach(string hex in new[]{"FFFFFFFF","FFFFFFFF00000000"})
            {
                await handler.HandleAsync(Packet(Convert.FromHexString(hex),7),context,CancellationToken.None);
                Check.Equal(uint.MaxValue,executor.Last!.Npc);
                Check.Bytes(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,707,7,[0,0,0]),frames[^1]);
                Check.True(owner.Snapshot.Active);Check.Equal(0,owner.Snapshot.Modules?.Count??0);
            }
            Check.Equal(2,executor.Calls);Check.True(records.All(row=>row.Name=="LocalFateExchange"+status));
            using var reference=JsonDocument.Parse(records[1].Detail!);
            Check.Equal("Reference8",reference.RootElement.GetProperty("Shape").GetString());
            await handler.HandleAsync(Packet([0],8),context,CancellationToken.None);
            Check.Equal(2,executor.Calls);Check.Bytes(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,707,8,[0,0,0]),frames[^1]);
            Check.True(owner.Snapshot.Active);
        }
        var retired=new QueryExecutor(LocalFateExchangeQueryStatus.LeaseLost,[]);
        await using var oldOwner=new GameSession(4,retired);
        var none=new List<byte[]>();var diagnostic=new List<(string Name,string? Detail)>();
        bool threw=false;
        try{await LocalFateExchangeModule.Routes().Single().Value.HandleAsync(Packet([0,0,0,0],9),Context(oldOwner,none,diagnostic),CancellationToken.None);}
        catch(ProtocolException){threw=true;}
        Check.True(threw);Check.Equal(0,none.Count);Check.Equal("LocalFateExchangeLeaseLost",diagnostic.Single().Name);
        Check.Equal(0,oldOwner.Snapshot.Modules?.Count??0);
    }

    private static WirePacket Packet(byte[] body,ushort sequence)=>new(TransportKind.Game,PacketDirection.ClientToServer,1,707,sequence,false,body,[]);
    private static RouteContext Context(GameSession owner,List<byte[]> frames,List<(string Name,string? Detail)> records)=>new(owner,
        (frame,_)=>{frames.Add(frame);return ValueTask.CompletedTask;},
        (name,detail)=>{records.Add((name,detail));return ValueTask.CompletedTask;});
    private sealed class QueryExecutor(LocalFateExchangeQueryStatus status,ImmutableArray<LocalFateExchangeCount> counts) : ICommandExecutor
    {
        public int Calls { get; private set; }
        public LocalFateExchangeQueryCommand? Last { get; private set; }
        public LocalFateExchangeQueryOutcome? LastOutcome { get; private set; }
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();Last=command as LocalFateExchangeQueryCommand??throw new InvalidOperationException("Expected pure exchange query");
            Calls++;LastOutcome=new(status,LocalAccountSnapshot.Empty(context.SessionId),counts,"synthetic scoped outcome");
            return ValueTask.FromResult(new CommandEffect("SyntheticFateExchangeQuery",LastOutcome));
        }
    }
}
