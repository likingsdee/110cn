using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class WeaponRentalHostTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {yield return("Weapon rental Host initial N976 charge rent complete frames and lost-send replay preserve one payment",Replies);}
    private sealed record Boot:SessionCommand;
    private sealed record Loaded(LocalGmGameTests.Fixture F):IModuleOutcome
    {public string Status=>"RentalFixture";public ImmutableArray<IModuleState> StateChanges=>[F.Account,F.Assets];}
    private sealed class Bootstrap:ICommandExecutor
    {
        public LocalGmGameTests.Fixture Fixture=null!;public ICommandExecutor Inner=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Boot?ValueTask.FromResult(new CommandEffect("RentalFixture",new Loaded(Fixture))):Inner.ExecuteAsync(command,context,token);
    }
    private sealed class Entry:IFrameHandler
    {public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)=>ValueTask.FromResult(new RouteResult("EntryFixture"));}
    private static async Task Replies()
    {
        var bootstrap=new Bootstrap();await using var owner=new GameSession(8,bootstrap);
        await using var f=await LocalGmGameTests.NewMySql(owner.Id);await f.Save(f.Account.Selected!,f.Assets with {Gold=1000});
        bootstrap.Fixture=f;bootstrap.Inner=new LocalWeaponRentalExecutor(f.AssetsStore,new WeaponRentalTests.Catalog(),new FoundationExecutor());
        await owner.SubmitAsync(new Boot());
        var routes=LocalWeaponRentalModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,120),new Entry())])
            .ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        var frames=new List<WirePacket>();bool fail=false;
        var context=new RouteContext(owner,(raw,_)=>
        {
            var frame=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
            if(fail&&frame.Opcode==13){fail=false;throw new IOException("Synthetic rental inventory send failure");}
            frames.Add(frame);return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        async Task Call(ushort op,ushort sequence,string hex,string prefix="102030405060708090A0B0C0D0")
        {
            frames.Clear();var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,sequence,Convert.FromHexString((op is 993 or 994 ? prefix : "")+hex)),TransportKind.Game,PacketDirection.ClientToServer);
            await routes[op].HandleAsync(packet,context,default);
            Check.True(frames.All(p=>p.Sequence==sequence));
        }
        await Call(120,1,"");Check.Equal((ushort)976,frames.Single().Opcode);Check.Bytes(new byte[8],frames.Single().Body);
        var initialRevision=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision;
        await Check.ThrowsAsync<ProtocolException>(()=>Call(994,2,"0100000005000000",""));
        Check.Equal(initialRevision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        Check.Equal(1000L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        await Call(994,2,"0100000005000000");
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{994,13,976}));
        Check.Bytes(Convert.FromHexString("01010000000100000005000000"),frames[0].Body);
        Check.Equal(5u,owner.Snapshot.Get<LocalAssetsSnapshot>()!.RentalPoints);
        var chargeRevision=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision;
        await Call(994,2,"0100000005000000","FFEEDDCCBBAA99887766554433");Check.Equal(chargeRevision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        fail=true;await Check.ThrowsAsync<IOException>(()=>Call(993,3,"7B00000000000200"));
        var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Check.Equal(2u,committed.RentalPoints);Check.Equal(1,committed.Weapons.Length);
        await Call(993,3,"7B00000000000200");
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{993,13,976}));Check.Bytes(Convert.FromHexString("0100000000"),frames[0].Body);
        Check.Equal(committed.Revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        Check.Equal((byte)7,LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Single().Attributes.Reinforcement);
        await Call(994,4,"0100000090010000");Check.Bytes(Convert.FromHexString("000000"),frames[0].Body);
        Check.Equal((ushort)488,frames[^1].Opcode);Check.Equal(committed.Revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        // The native 16-bit sequence can be reused after a later business mutation.
        // It must not match an old durable purchase by sequence alone.
        await Call(994,2,"0100000005000000");
        Check.Equal(7u,owner.Snapshot.Get<LocalAssetsSnapshot>()!.RentalPoints);
        Check.Equal(0L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
    }
}
