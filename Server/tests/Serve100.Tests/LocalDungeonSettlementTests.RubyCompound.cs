using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Microsoft.Extensions.Logging.Abstractions;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task<Fixture> RubyCompoundSeed(string name,Guid? owner=null)
    {
        var f=await RubyExtendedSeed(name,owner);
        try
        {
            for(int i=0;i<30;i++)
            {
                await RubyExtendedFloor(f);
                if(LocalRubyRoutes.Hidden(f.Run.Definition!.Id)&&LocalRubyTreasure.Read(f.Assets,DateTimeOffset.UtcNow).Boxes.Length>=3)return f;
            }
            throw new InvalidDataException("Synthetic Ruby progression did not reach its qualified composition room");
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    private static LocalRubyCompoundCommand RubyCompose(params int[] slots)
    {
        byte[] body=RubyExtensionTests.CompoundBody(slots);return new([..LocalRubyPackets.ReadCompound(body)],[..body]);
    }
    private static async Task<LocalRubyCompoundOutcome> RubyCompose(Fixture f,LocalRubyCompoundCommand request,ILocalAssetsStore? store=null)
        =>(LocalRubyCompoundOutcome)f.Apply(await RubyTreasures(f,store).ExecuteAsync(request,f.Context,default)).Outcome!;
    internal static async Task RubyCompound()
    {
        await using var f=await RubyCompoundSeed("ruby-compound");var request=RubyCompose(0,1,2);long revision=f.Assets.Revision;
        var original=LocalRubyTreasure.Read(f.Assets,DateTimeOffset.UtcNow);var oldRun=f.Run;var oldItems=LocalItemRules.All(f.Assets);
        f.Run=f.Run with {DungeonCleared=false};
        Check.Equal(LocalRubyCompoundStatus.Rejected,(await RubyCompose(f,request)).Result);f.Run=oldRun;
        Check.Equal(LocalRubyCompoundStatus.Rejected,(await RubyCompose(f,RubyCompose(0,1))).Result);
        Check.Equal(LocalRubyCompoundStatus.Rejected,(await RubyCompose(f,RubyCompose(0,1,99))).Result);
        var stale=await RubyTreasures(f).ExecuteAsync(request,f.Context with {SessionId=Guid.NewGuid()},default);
        Check.Equal(LocalRubyCompoundStatus.LeaseLost,((LocalRubyCompoundOutcome)stale.Outcome!).Result);
        await Sql(f,"CREATE TRIGGER abort_ruby_compound BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='compound rollback'");
        var rolled=await RubyCompose(f,request);Check.Equal(LocalRubyCompoundStatus.PersistenceFailure,rolled.Result);
        Check.Equal(revision,f.Assets.Revision);Check.True(original.Boxes.SequenceEqual(LocalRubyTreasure.Read(f.Assets,DateTimeOffset.UtcNow).Boxes));
        await Sql(f,"DROP TRIGGER abort_ruby_compound");
        var result=await RubyCompose(f,request);Check.Equal(LocalRubyCompoundStatus.Compounded,result.Result);
        var treasury=LocalRubyTreasure.Read(f.Assets,DateTimeOffset.UtcNow);Check.Equal(original.Boxes.Length+1,treasury.Boxes.Length);
        Check.True(treasury.Boxes.Take(3).All(id=>id==uint.MaxValue));Check.Equal(result.Product,treasury.Boxes[^1]);Check.Equal(original.Claimed,treasury.Claimed);
        Check.True(oldItems.Length==LocalItemRules.All(f.Assets).Length&&oldItems.All(item=>LocalItemRules.All(f.Assets).Any(other=>LocalItemRules.Same(item,other))));revision=f.Assets.Revision;
        string key=LocalRubyCompound.Key(f.Run.RubyEntry!.Week,f.Run.RubyEntry.Floor);var receipt=f.Assets.Receipts[key];
        Check.True(receipt.Grants.IsEmpty);Check.Equal(revision,receipt.Revision);
        Check.Equal(LocalRubyCompoundStatus.Replay,(await RubyCompose(f,request)).Result);Check.Equal(revision,f.Assets.Revision);
        Check.Equal(LocalRubyCompoundStatus.Rejected,(await RubyCompose(f,RubyCompose(2,1,0))).Result);Check.Equal(revision,f.Assets.Revision);
        var cold=await f.ColdStoreAsync();f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        Check.True(treasury.Boxes.SequenceEqual(LocalRubyTreasure.Read(f.Assets,DateTimeOffset.UtcNow).Boxes));
        Check.Equal(result.Product,(await RubyCompose(f,request)).Product);
        Check.True(LocalRubyTreasure.Read(f.Assets,DateTimeOffset.UtcNow.AddDays(7)).Boxes.IsEmpty);
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,ExitCommand(2))).Result);
        f.Apply(await new LocalRevivalExecutor(f.Store,new FoundationExecutor()).ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),f.Context,default));
        Check.Equal(LocalRubyCompoundStatus.Rejected,(await RubyCompose(f,request)).Result);
        Check.Equal(LocalRubyTreasureStatus.Projected,(await RubyClaim(f)).Result);

        Check.Equal(LocalRubyTreasureStatus.Claimed,(await RubyClaim(f,LocalRubyTreasure.VisibleSlots(treasury.Boxes).Length-1)).Result);
        Check.Equal(1U,LocalItemRules.All(f.Assets).Where(item=>item.Template.TemplateId==result.Product).Aggregate(0U,(sum,item)=>sum+item.Count));
        Check.Equal((byte)1,LocalRubyTreasure.Read(f.Assets,DateTimeOffset.UtcNow).Claimed);
        // Unknown COMMIT keeps the old owner unpublished; a cold read recovers
        // the actual frozen product and a replay cannot draw or consume again.
        await using var u=await RubyCompoundSeed("ruby-compound-unknown");long oldRevision=u.Assets.Revision;
        var cause=new IOException("Synthetic Ruby compound result lost after COMMIT");
        var effect=await RubyTreasures(u,new UnknownStore(u.Store,cause)).ExecuteAsync(request,u.Context,default);
        using(var write=effect.Prepared!)
        {try{write.Commit();throw new InvalidDataException("Unknown Ruby compound COMMIT was swallowed");}catch(IOException actual){Check.True(ReferenceEquals(cause,actual));}}
        Check.Equal(oldRevision,u.Assets.Revision);
        cold=await u.ColdStoreAsync();u.Account=await cold.ReadLocalEntryAsync(u.Account.OwnerGuid,u.Account.Epoch,default);u.Assets=await cold.ReadAssetsAsync(u.Account,default);
        var recovered=LocalRubyTreasure.Read(u.Assets,DateTimeOffset.UtcNow);oldRevision=u.Assets.Revision;
        Check.Equal(LocalRubyCompoundStatus.Replay,(await RubyCompose(u,request)).Result);Check.Equal(oldRevision,u.Assets.Revision);
        Check.True(recovered.Boxes.SequenceEqual(LocalRubyTreasure.Read(u.Assets,DateTimeOffset.UtcNow).Boxes));
    }
    internal static async Task RubyCompoundTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));var sink=new MemorySink();var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        await using var f=await RubyCompoundSeed("ruby-compound-tcp",owner.Id);
        TcpServer? server=null;using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        bootstrap.Fixture=f;bootstrap.Inner=new LocalRubyTreasureExecutor(f.Store,new RubyExtensionTests.Catalog(),new RubyExtensionTests.Templates(),new RubyTowns(),new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()));
        server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(LocalRubyTreasureModule.Routes(entry.Routes()),false),sink,NullLogger.Instance,()=>owner);
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};using var cancellation=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
            ushort seq=1;long revision=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision;
            await LocalEntryTests.Send(client,1875,RubyExtensionTests.CompoundBody(),seq);
            Check.Bytes(LocalRubyPackets.Treasury(LocalRubyTreasure.Read(f.Assets,DateTimeOffset.UtcNow).Boxes),(await LocalEntryTests.ReadExpected(client,0,1738,seq++)).Body);
            Check.Equal(revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
            await LocalEntryTests.Send(client,120,[],seq);await LocalEntryTests.ReadExpected(client,1,120,seq++);
            await LocalEntryTests.Send(client,1875,RubyExtensionTests.CompoundBody(0,1,2),seq);
            byte[] absolute=(await LocalEntryTests.ReadExpected(client,0,1738,seq)).Body;
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,1875,seq++)).Body);
            var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Check.True(assets.Revision>revision);revision=assets.Revision;
            var treasury=LocalRubyTreasure.Read(assets,DateTimeOffset.UtcNow);
            Check.Bytes(LocalRubyPackets.Treasury(treasury.Boxes,treasury.Claimed),absolute);
            await LocalEntryTests.Send(client,1875,RubyExtensionTests.CompoundBody(0,1,2),seq);
            Check.Bytes(absolute,(await LocalEntryTests.ReadExpected(client,0,1738,seq)).Body);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,1875,seq++)).Body);
            foreach(var body in new[]{RubyExtensionTests.CompoundBody(2,1,0),new byte[19],RubyExtensionTests.CompoundBody(0,0,1)})
            {await LocalEntryTests.Send(client,1875,body,seq);Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(client,1,1875,seq++)).Body);}
            Check.Equal(revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
            await LocalEntryTests.Send(client,120,[],seq);await LocalEntryTests.ReadExpected(client,1,120,seq);
        }
        catch(Exception error){throw new InvalidDataException(string.Join('\n',sink.Traces.Where(t=>t.Outcome=="DispatchFailed"||t.Outcome.Contains("Ruby",StringComparison.Ordinal)).Select(t=>t.Outcome+":"+t.Detail)),error);}
        finally{client.Dispose();await server.StopAsync();await server.DisposeAsync();}
    }
}
