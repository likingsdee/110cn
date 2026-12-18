using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private sealed class CardTestLifecycle:IConnectionLifecycle
    {
        public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)=>ValueTask.CompletedTask;
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)=>ValueTask.CompletedTask;
    }
    private sealed class CardClock:TimeProvider
    {
        public long Tick;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>Tick;
    }
    private static IEnumerable<(string,Func<Task>)> CardTimeoutCases()
    {
        yield return("Card timeout native four-second selection arms once after layout in all five farming dungeons",CardTimeoutFarming);
        yield return("Card timeout fences old runs owners manual races and SQL rollback without paid grants",CardTimeoutFences);
        yield return("Card timeout in Grandine preserves an unclaimed item when equipment bag is full",CardTimeoutFullBag);
        yield return("Card timeout carrying refusal preserves reward and permits manual retry without repeated automatic claims",CardTimeoutCapacity);
        yield return("Card timeout real TCP gold limit after manual refusal keeps heartbeat and town return alive",()=>FreeGoldTcp(true,blocked:true));
        yield return("Card timeout real TCP empty gold card preserves native participant and grants zero gold",()=>FreeGoldTcp(true,0));
        yield return("Card timeout real TCP automatically reveals free card without a client71 and releases its connection clock",()=>FreeGoldTcp(true));
    }
    private static async Task<Fixture> CardTimeoutFixture(string name,CardClock clock,uint dungeon=100000002,ILocalAssetCarryPolicy? carryPolicy=null,CardRewards? rewards=null)
    {
        var f=await Seed(name,carryPolicy:carryPolicy);
        try
        {
            f.Run=f.Run with {Definition=f.Run.Definition! with {Id=dungeon}};
            await Kill(f,402);await Kill(f,403);await Execute(f,Boss(),timeProvider:clock);
            await Execute(f,Play(),rewards:rewards??new CardRewards(),timeProvider:clock);
            Check.True(f.Settlement!.FreeCardOpenedAt is null);
            Check.Equal(LocalDungeonSettlementStatus.CardTimeoutSkipped,(await Execute(f,new LocalDungeonCardTimeoutCommand(f.Run.RunId,0),timeProvider:clock)).Result);
            await Execute(f,new LocalDungeonCardLayoutCommand(),timeProvider:clock);
            return f;
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    private static async Task CardTimeoutFarming()
    {
        foreach(uint dungeon in new uint[]{100000002,100000176,100000177,100000178,100000179,100000180,100000181})
        {
            var clock=new CardClock();await using var f=await CardTimeoutFixture("card-timer-"+dungeon,clock,dungeon);
            var command=new LocalDungeonCardTimeoutCommand(f.Run.RunId,0);
            long revision=f.Assets.Revision;clock.Tick=3999;
            Check.Equal(LocalDungeonSettlementStatus.CardTimeoutSkipped,(await Execute(f,command,timeProvider:clock)).Result);
            Check.Equal(revision,f.Assets.Revision);
            await Execute(f,new LocalDungeonCardLayoutCommand(),timeProvider:clock);
            Check.Equal(0L,f.Settlement!.FreeCardOpenedAt!.Value);clock.Tick=4000;
            Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,command,timeProvider:clock)).Result);
            Check.Equal(37L,f.Assets.Gold);Check.True(f.Settlement.EmptyCardRevealed);Check.True(!f.Settlement.PaidCardRevealed);
            revision=f.Assets.Revision;string receipts=JsonSerializer.Serialize(f.Assets.Receipts);
            Check.Equal(LocalDungeonSettlementStatus.CardTimeoutSkipped,(await Execute(f,command,timeProvider:clock)).Result);
            await Execute(f,Free(),timeProvider:clock);await Execute(f,Free(true),timeProvider:clock);
            Check.Equal(revision,f.Assets.Revision);Check.Equal(receipts,JsonSerializer.Serialize(f.Assets.Receipts));
        }
    }
    private static async Task CardTimeoutFences()
    {
        var clock=new CardClock();await using var f=await CardTimeoutFixture("card-timer-fences",clock);clock.Tick=4000;
        var command=new LocalDungeonCardTimeoutCommand(f.Run.RunId,0);long revision=f.Assets.Revision;
        foreach(var wrong in new[]{command with {RunId=Guid.NewGuid()},command with {OpenedAt=1}})
            Check.Equal(LocalDungeonSettlementStatus.CardTimeoutSkipped,(await Execute(f,wrong,timeProvider:clock)).Result);
        var current=f.Settlement!;f.Settlement=current with {Epoch=current.Epoch+1};
        Check.Equal(LocalDungeonSettlementStatus.CardTimeoutSkipped,(await Execute(f,command,timeProvider:clock)).Result);f.Settlement=current;
        await Sql(f,"CREATE TRIGGER card_timeout_abort BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='timeout rollback'");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,command,timeProvider:clock)).Result);
        Check.Equal(revision,f.Assets.Revision);Check.True(!f.Settlement.EmptyCardRevealed);
        await Sql(f,"DROP TRIGGER card_timeout_abort");
        await Execute(f,Free(),timeProvider:clock);revision=f.Assets.Revision;
        Check.Equal(LocalDungeonSettlementStatus.CardTimeoutSkipped,(await Execute(f,command,timeProvider:clock)).Result);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(37L,f.Assets.Gold);
    }
    private static async Task CardTimeoutFullBag()
    {
        var clock=new CardClock();
        var item=PaidItem();
        var reward=new CardRewards(frozen:new("SyntheticFreeGold/v1",new('C',64),37,[item]));
        await using var f=await CardTimeoutFixture("grandine-full-bag",clock,104,rewards:reward);
        int slots=LocalItemRules.BagLastSlot(item.Template,f.Assets)-item.Template.FirstBagSlot+1;
        var fill=Enumerable.Repeat(new LocalAssetGrant(item.Template,1,item.Attributes,item.Raw119,item.Detail),slots).ToImmutableArray();
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],fill,new()));
        var original=f.Assets;
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Free(),timeProvider:clock)).Result);
        clock.Tick=4000;
        var timeout=new LocalDungeonCardTimeoutCommand(f.Run.RunId,0){Client110Bridge=true};
        var blocked=await Execute(f,timeout,timeProvider:clock);
        Check.Equal(LocalDungeonSettlementStatus.CardTimeoutBlocked,blocked.Result);
        Check.True(f.Settlement!.FreeCardTimeoutBlocked&&!f.Settlement.EmptyCardRevealed);
        Check.Equal(original.Revision,f.Assets.Revision);
        Check.Equal(original.Gold,f.Assets.Gold);
        Check.Equal(LocalDungeonSettlementStatus.CardTimeoutSkipped,(await Execute(f,timeout,timeProvider:clock)).Result);
        var first=LocalItemRules.All(f.Assets).First(x=>x.Template.TemplateId==item.Template.TemplateId);
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[new(first.InstanceId,1,first)],[],new()));
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(),timeProvider:clock)).Result);
        Check.Equal(original.Gold+37,f.Assets.Gold);
        Check.Equal(slots,LocalItemRules.All(f.Assets).Count(x=>x.Template.TemplateId==item.Template.TemplateId));
        Check.Equal(LocalDungeonSettlementStatus.CardTimeoutSkipped,(await Execute(f,timeout,timeProvider:clock)).Result);
    }
    private static async Task CardTimeoutCapacity()
    {
        var clock=new CardClock();await using var f=await CardTimeoutFixture("card-timer-capacity",clock,carryPolicy:new PaidCarryPolicy(100));
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:100)));
        long revision=f.Assets.Revision;string receipts=JsonSerializer.Serialize(f.Assets.Receipts);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Free(),timeProvider:clock)).Result);
        Check.True(!f.Settlement!.FreeCardTimeoutBlocked);clock.Tick=4000;
        var command=new LocalDungeonCardTimeoutCommand(f.Run.RunId,0);
        var blocked=await Execute(f,command,timeProvider:clock);
        Check.Equal(LocalDungeonSettlementStatus.CardTimeoutBlocked,blocked.Result);
        Check.Equal(1,blocked.StateChanges.Length);Check.True(blocked.StateChanges[0] is LocalDungeonSettlementState);
        Check.True(f.Settlement!.FreeCardTimeoutBlocked);Check.True(!f.Settlement.EmptyCardRevealed);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(100L,f.Assets.Gold);
        Check.Equal(receipts,JsonSerializer.Serialize(f.Assets.Receipts));
        await Execute(f,new LocalDungeonCardLayoutCommand(),timeProvider:clock);clock.Tick=8000;
        Check.True(!LocalDungeonSettlementRules.CardTimeoutDue(f.Settlement,f.Run,clock));
        Check.Equal(LocalDungeonSettlementStatus.CardTimeoutSkipped,(await Execute(f,command,timeProvider:clock)).Result);
        // Freeing wallet space uses the normal asset transaction; the original
        // frozen reward can then be claimed exactly once through manual C71.
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:-100)));
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(),timeProvider:clock)).Result);
        Check.Equal(37L,f.Assets.Gold);revision=f.Assets.Revision;
        await Execute(f,Free(),timeProvider:clock);
        Check.Equal(37L,f.Assets.Gold);Check.Equal(revision,f.Assets.Revision);
        Check.Equal(1,f.Assets.Receipts.Keys.Count(key=>key.StartsWith("dungeon-free-card:",StringComparison.Ordinal)));
    }
}
