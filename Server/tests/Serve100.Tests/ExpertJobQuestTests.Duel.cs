using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class ExpertJobQuestTests
{
    private static async Task GiveUpDuelMySql()
    {
        var bootstrap=new DuelExitProjectionOwner();await using var owner=new GameSession(8,bootstrap);
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(owner.Id,catalog:new Catalog());
        var material=new LocalItemTemplate(3037,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('A',64));
        var granted=LocalAssetsRules.PlanChange(f.Account,f.Assets,[],[new(material,100,new(0,0))],new(Gold:50000),nextCharacter:f.Account.Selected);
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.Apply(new LocalQuestAcceptCommand(2708),LocalGameplayStatus.Accepted);
        await f.Apply(new LocalQuestCompleteCommand(2708),LocalGameplayStatus.Completed);
        var profile=f.Account.Selected!.Gameplay;Check.True(profile.DuelSkills is null);
        var first=LocalSkillBuilds.InitializeDuel(profile);
        Check.True(first.DuelSkills!.Skills.SequenceEqual(profile.Skills));
        Check.True(first.DuelSkills.Skills.Any(row=>row.Id==193));
        var locks=Enumerable.Repeat((byte)0xA5,LocalSkillCommandLocks.Length).ToImmutableArray();
        var duel=first.DuelSkills with {Skills=[new(10,2,4),new(193,1,117),new(194,1,119)],Sp=83,Tp=7,CommandLocks=locks};
        await f.Save(f.Account.Selected with {Gameplay=first with {DuelSkills=duel}});
        var before=f.Account.Selected.Gameplay;long gold=f.Assets.Gold;string facts=await f.ReadFactsAsync();
        var catalog=new ExpertJobOperationTests.Catalog(2);
        catalog.Definition=catalog.Definition with {GiveUpCosts=[1000],GiveUpClearQuests=Ids.ToImmutableArray()};
        var executor=new LocalExpertJobExecutor(f.AssetsStore,catalog,new ExpertJobOperationTests.Templates(),ExpertJobOperationTests.Equipment,
            new ExpertJobOperationTests.Commerce(),new FoundationExecutor());
        var request=new LocalExpertJobCommand(72,LocalExpertJobOperation.GiveUp);
        await f.ExecuteMySqlAsync("CREATE TRIGGER reject_duel_expert_exit BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='duel expert exit rollback'");
        try
        {
            var rejected=await executor.ExecuteAsync(request,f.Context(),default);
            Check.True(rejected.Prepared is null);Check.Equal("Rejected",rejected.Outcome!.Status);
            Check.Equal(facts,await f.ReadFactsAsync());
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_duel_expert_exit");}
        var effect=await executor.ExecuteAsync(request,f.Context(),default);
        using(var prepared=effect.Prepared!)
        {
            Check.True(prepared is not null&&prepared.Commit() is null);
            var result=(LocalExpertJobOutcome)prepared!.Success.Outcome!;
            f.Account=result.Account;f.Assets=result.Assets!;
        }
        Check.Equal(gold-1000,f.Assets.Gold);
        var cold=await f.ColdMySqlStoreAsync();var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var after=restored.Selected!.Gameplay;
        Check.True(after.ExpertJob is null);
        Check.True(duel.Skills.Where(row=>row.Id!=193).SequenceEqual(after.DuelSkills!.Skills),
            "The committed and cold-restored duel page must retire only skill193");
        Check.Equal(duel.Sp,after.DuelSkills.Sp);Check.Equal(duel.Tp,after.DuelSkills.Tp);
        Check.Bytes(locks.ToArray(),after.DuelSkills.CommandLocks!.Value.ToArray());
        Check.True(before.Skills.Where(row=>row.Id!=193).SequenceEqual(after.Skills));
        Check.Equal(before.Progression.Sp,after.Progression.Sp);Check.Equal(before.Progression.Tp,after.Progression.Tp);
        bootstrap.States=[restored,f.Assets,new LocalChannelState(LocalChannelKind.FreeDuel)];
        await owner.SubmitAsync(new DuelExitProjectionCommand());
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(bytes,_)=>
            {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask);
        await LocalSkillsModule.ProjectAsync(context,73,restored.Selected,default);
        var projected=frames.Single(frame=>frame.Opcode==19);
        Check.Equal((byte)0,projected.Class);Check.Equal((ushort)73,projected.Sequence);
        Check.Bytes(LocalSkillsPackets.Skills(83,7,[new(4,10,2),new(119,194,1)]),projected.Body);
    }
    private sealed record DuelExitProjectionCommand:SessionCommand;
    private sealed record DuelExitProjection(ImmutableArray<IModuleState> StateChanges):IModuleOutcome
    {public string Status=>"DuelExitProjection";}
    private sealed class DuelExitProjectionOwner:ICommandExecutor
    {
        public ImmutableArray<IModuleState> States=[];
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>ValueTask.FromResult(new CommandEffect("DuelExitProjection",new DuelExitProjection(States)));
    }
}
