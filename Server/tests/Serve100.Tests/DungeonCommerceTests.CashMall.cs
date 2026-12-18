using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class DungeonCommerceTests
{
    private static async Task CashMallInDungeon()
    {
        foreach(bool shared in new[]{false,true})
        {
            var f=await Create(settle:false);
            var run=f.Run with {DungeonCleared=false,ClearedRooms=[],DeadActors=[],
                SharedPartyGeneration=shared?Guid.NewGuid():Guid.Empty};
            f.Modules=f.Modules.SetItem(typeof(LocalDungeonState),run)
                .SetItem(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town,true));
            var executor=new LocalPartyDungeonGuardExecutor(f.Commerce);
            var request=new LocalCashBuyCommand(61,99){AllowLivingDungeonPurchase=true};
            string saved=Facts(f.Database);var original=f.Assets;
            await Reject(request with {AllowLivingDungeonPurchase=false},f.Context());
            await Reject(new LocalNpcBuyCommand(62,10,1,1000,1000),f.Context());
            foreach(var invalid in new[]{run with {Phase=LocalDungeonPhase.Loading},
                run with {InitializedRooms=[]},run with {RunId=Guid.Empty},run with {Definition=null},
                run with {Room=run.Room! with {MapId=999}},run with {Death=new(0,0,0,1,"test")}})
                await Reject(request,f.Context(run:invalid));
            // Non-town (Selected) foreign owner / stale epoch run must still be rejected.
            foreach(var stale in new[]{run with {Owner=Guid.NewGuid()},run with {Epoch=run.Epoch+1}})
                await Reject(request,f.Context(account:f.Account with {Phase=LocalEntryPhase.Selected},run:stale));
            // Town-side Selecting UI (solo) and stale non-current run while TownReady must keep using town cash mall.
            if(!shared)
            {
                var selectingPreview=await executor.ExecuteAsync(request,f.Context(run:run with {Phase=LocalDungeonPhase.Selecting}),default);
                using(selectingPreview.Prepared)Check.True(selectingPreview.Prepared is not null,"Town Selecting UI must still allow town cash mall");
                var staleTownPreview=await executor.ExecuteAsync(request,f.Context(run:run with {Epoch=run.Epoch+1}),default);
                using(staleTownPreview.Prepared)Check.True(staleTownPreview.Prepared is not null,"Stale foreign run while TownReady must still allow town cash mall");
                Check.Equal(saved,Facts(f.Database));
            }
            await Reject(request,f.Context(recovery:new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,run.RunId)));
            var dead=f.Account.Selected! with {Gameplay=f.Account.Selected.Gameplay with
                {Progression=f.Account.Selected.Gameplay.Progression with {Hp=0}}};
            await Reject(request,f.Context(account:f.Account with {Selected=dead,Characters=[dead]}));
            var foreign=await executor.ExecuteAsync(request,f.Context(session:Guid.NewGuid()),default);
            Check.True(foreign.Prepared is null&&foreign.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.LeaseLost});
            var abandoned=await executor.ExecuteAsync(request,f.Context(),default);
            using(abandoned.Prepared)Check.True(abandoned.Prepared is not null,abandoned.Outcome?.ToString()??"Missing prepared purchase");
            Check.Equal(saved,Facts(f.Database));
            Sql(f.Database,"CREATE TRIGGER reject_dungeon_cash BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'cash rollback'); END;");
            var failed=await executor.ExecuteAsync(request,f.Context(),default);
            Check.True(failed.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.PersistenceFailure});
            Check.Equal(saved,Facts(f.Database));
            Check.True(LocalItemRules.SameAssets(original,await f.Store.ReadAssetsAsync(f.Account,default)));
            Sql(f.Database,"DROP TRIGGER reject_dungeon_cash");
            Check.Equal(LocalCommerceStatus.CashBought,(await Buy(request)).Result);
            Check.Equal(original.Cera-7,f.Assets.Cera);
            Check.Equal(original.Gold,f.Assets.Gold);
            Check.Equal(1L,LocalItemRules.All(f.Assets).Where(i=>i.Template.TemplateId==10).Sum(i=>(long)i.Count));
            saved=Facts(f.Database);
            Check.Equal(LocalCommerceStatus.Replayed,(await Buy(request)).Result);
            Check.Equal(saved,Facts(f.Database));
            await Reject(request,f.Context(run:run with {Phase=LocalDungeonPhase.Loading}));
            // The same sequence in another loaded room is a new purchase, not a stale replay.
            var other=run.Definition!.Rooms.Single(r=>r.X==1);
            run=run with {Room=other,InitializedRooms=run.InitializedRooms.Add((other.X,other.Y))};
            f.Modules=f.Modules.SetItem(typeof(LocalDungeonState),run);
            Check.Equal(LocalCommerceStatus.CashBought,(await Buy(request)).Result);
            Check.Equal(original.Cera-14,f.Assets.Cera);
            Check.Equal(2L,LocalItemRules.All(f.Assets).Where(i=>i.Template.TemplateId==10).Sum(i=>(long)i.Count));
            Check.True(ReferenceEquals(run,f.Run));
            var reopened=new SqliteStateStore(f.Database);await reopened.InitializeLocalEntryAsync(default);
            Check.True(LocalItemRules.SameAssets(f.Assets,await reopened.ReadAssetsAsync(f.Account,default)));

            async Task<LocalCommerceOutcome> Buy(LocalCashBuyCommand command)
                =>(LocalCommerceOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context(),default)).Outcome!;
            async Task Reject(LocalCommerceCommand command,CommandContext context)
            {
                var result=await executor.ExecuteAsync(command,context,default);
                Check.True(result.Prepared is null&&result.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected},result.Outcome?.ToString()??"Missing refusal");
                Check.True(result.Outcome!.StateChanges.IsEmpty);Check.Equal(saved,Facts(f.Database));
            }
        }
    }
}
