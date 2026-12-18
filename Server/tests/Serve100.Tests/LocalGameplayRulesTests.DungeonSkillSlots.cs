using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    private static async Task DungeonSkillSlotGuards()
    {
        await using var seeded=await Seed("DUNSLOTS",true,SlotProfile());var account=seeded.Account;
        using(var write=await seeded.Store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default))
        {write.Commit();account=write.Proposed;}
        var assets=await seeded.Store.ReadAssetsAsync(account,default);
        var executor=new LocalSkillsExecutor(seeded.Store,new SlotSkillsCatalog(),new ProgressionCatalog(),new FoundationExecutor());
        var definition=new LocalDungeonDefinition(3,1,0,0,0,new(0,0,1,[]));
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,2,[3],definition)
            {RunId=Guid.NewGuid()};
        var move=new LocalSkillSlotCommand(0,8,12);
        var allowed=await executor.ExecuteAsync(move,InRun(run),default);
        Check.True(allowed.Prepared is not null);
        using(allowed.Prepared!)Check.Equal(LocalGameplayStatus.Slotted,((LocalGameplayOutcome)allowed.Prepared!.Success.Outcome!).Result);
        // Disposing a plan must not change the live account or the database.
        Check.Equal((ushort)8,account.Selected.Gameplay.Skills.Single(s=>s.Id==10).Slot);
        foreach(var invalid in new[]{run with {Phase=LocalDungeonPhase.Loading},
            run with {Owner=Guid.NewGuid()},run with {Epoch=account.Epoch+1},run with {CharacterId=checked((ushort)(account.Selected.Id+1))},
            run with {RunId=Guid.Empty},run with {Definition=null},run with {Death=new(0,0,0,1,"synthetic")},run with {InCinematicLayer=true}})
            await Rejected(move,InRun(invalid));
        await Rejected(move,InRun(run,new(account.OwnerGuid,account.Epoch,account.Selected.Id,run.RunId)));
        await Rejected(new LocalSkillTrainCommand(new(0,0,[new(10,1,false)])),InRun(run));
        await Rejected(new LocalSkillResetCommand(0,0),InRun(run));
        await Rejected(new LocalSkillSlotCommand(0,102,12),InRun(run)); // Passive skill.
        await Rejected(new LocalSkillSlotCommand(0,8,12,-1,2),InRun(run)); // Duel training mode.
        var durable=await seeded.Store.ReadAssetsAsync(account,default);
        Check.Equal(assets.Revision,durable.Revision);
        CommandContext InRun(LocalDungeonState current,LocalTownRecovery? recovery=null)
        {
            var context=Context(account,assets);var modules=context.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),current);
            if(recovery is not null)modules=modules.SetItem(typeof(LocalTownRecovery),recovery);
            return context with {Snapshot=context.Snapshot with {Modules=modules}};
        }
        async Task Rejected(SessionCommand command,CommandContext context)
        {
            var effect=await executor.ExecuteAsync(command,context,default);Check.True(effect.Prepared is null);
            var outcome=(LocalGameplayOutcome)effect.Outcome!;Check.Equal(LocalGameplayStatus.Rejected,outcome.Result);
            Check.True(outcome.StateChanges.IsEmpty);
        }
    }
}
