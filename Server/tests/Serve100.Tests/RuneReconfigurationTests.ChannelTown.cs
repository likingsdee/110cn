using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class RuneReconfigurationTests
{
    private static async Task ChannelTownExecutor()
    {
        var source=LocalRuneReconfigurationCatalog.ParseSource(10317421,Resource,Hash);
        var target=RuneEquipmentTests.Item();var original=RuneEquipmentTests.Account(target);
        var empty=new LocalAssetsSnapshot(original.OwnerGuid,original.Epoch,original.Selected!.Id,original.Selected.Revision,[]);
        var granted=LocalAssetsRules.PlanGrant(original,empty,LocalGiftBoxRules.Grant(source,2,DateTimeOffset.UtcNow));
        var before=LocalItemRules.WithItems(granted,LocalItemRules.All(granted).Select(row=>row with {InstanceId=Guid.NewGuid()}));
        foreach(var(account,channel) in ChannelTownFeatureTestStore.Lobbies(original))
        {
            var store=new ChannelTownFeatureTestStore(before);
            var executor=new LocalRuneReconfigurationExecutor(store,new Catalog(source),new FoundationExecutor());
            var request=new LocalTalismanRerollCommand(1818,before.Items.Single().Slot,target.Slot,target.Template.TemplateId);
            var effect=await executor.ExecuteAsync(request,ChannelTownFeatureTestStore.Context(account,before,channel),default);
            Check.True(effect.Prepared is not null,$"C1818 rejected admitted {channel.Kind}/{channel.SpecialChannelId}: {(effect.Outcome as LocalRuneReconfigurationOutcome)?.Reason}");
            using var prepared=effect.Prepared!;
            var outcome=(LocalRuneReconfigurationOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalRuneReconfigurationStatus.Used,outcome.Result);Check.Equal(1,store.Prepares);
            Check.Equal(account.Phase,outcome.Account.Phase);
            Check.Equal(LocalTownRules.Point(account.Selected!),LocalTownRules.Point(outcome.Account.Selected!));
            Check.Equal(1u,outcome.Assets!.Items.Single().Count);
            Check.True(store.RunePlan!.TownScene is not null);
            LocalRuneReconfigurationRules.ValidatePlan(account,before,store.RunePlan);
            if(account.Phase==LocalEntryPhase.Selected)
                Check.Throws<InvalidDataException>(()=>LocalRuneReconfigurationRules.ValidatePlan(account,before,store.RunePlan with {TownScene=null}));
            Check.Throws<InvalidDataException>(()=>LocalRuneReconfigurationRules.ValidatePlan(account,before,store.RunePlan with
                {TownScene=store.RunePlan.TownScene! with {Owner=Guid.NewGuid()}}));
            var nextStore=new ChannelTownFeatureTestStore(outcome.Assets);
            var nextExecutor=new LocalRuneReconfigurationExecutor(nextStore,new Catalog(source),new FoundationExecutor());
            var replay=await nextExecutor.ExecuteAsync(request,ChannelTownFeatureTestStore.Context(outcome.Account,outcome.Assets,channel,outcome.Replay!),default);
            Check.Equal(LocalRuneReconfigurationStatus.Replay,((LocalRuneReconfigurationOutcome)replay.Outcome!).Result);
            var another=await nextExecutor.ExecuteAsync(request,ChannelTownFeatureTestStore.Context(outcome.Account,outcome.Assets,
                channel with {SelectionGeneration=8},outcome.Replay!),default);
            Check.True(another.Prepared is not null,"A new channel selection reused the previous talisman replay");another.Prepared!.Dispose();
            foreach(var invalid in new[]{channel with {Ready=false},channel with {PendingPlacement=true},channel with {Kind=LocalChannelKind.FreeDuel}})
            {
                var refused=await executor.ExecuteAsync(request,ChannelTownFeatureTestStore.Context(account,before,invalid),default);
                Check.Equal(LocalRuneReconfigurationStatus.Rejected,((LocalRuneReconfigurationOutcome)refused.Outcome!).Result);
            }
            foreach(var phase in new[]{LocalDungeonPhase.Loading,LocalDungeonPhase.Ready,LocalDungeonPhase.Selecting})
            {
                var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,phase,246,[],null,0);
                var refused=await executor.ExecuteAsync(request,ChannelTownFeatureTestStore.Context(account,before,channel,run),default);
                Check.Equal(LocalRuneReconfigurationStatus.Rejected,((LocalRuneReconfigurationOutcome)refused.Outcome!).Result);
            }
            var selected=await executor.ExecuteAsync(new LocalRuneReconfigurationCommand(507,request.SourceSlot,0,0,180,target.Slot,1),
                ChannelTownFeatureTestStore.Context(account,before,channel),default);
            Check.True(selected.Prepared is not null,"C507 selected-camp use rejected an admitted lobby");selected.Prepared!.Dispose();
        }
    }
}
