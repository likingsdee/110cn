using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class MySqlRaidTests
{
    private sealed class SirocoQuestRewards(StageProgram program):ILocalRaidSourceRewardCatalog
    {
        private readonly RewardCatalog basic=new(program);
        public LocalRaidRewardSource Get(byte type)
        {
            var source=basic.Get(type);
            return source with {Reset=source.Reset with {UnlimitedChallenges=true},
                Phases=[source.Phases[0],source.Phases[0] with {StageIndex=1}]};
        }
        public LocalGiftBoxDefinition GetBooster(uint id)=>basic.GetBooster(id);
    }

    private static async Task SirocoQuest()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var quests=new LocalQuestCatalog(provider);quests.Prepare([8746,12312]);
        var items=new LocalPvfItemTemplates(provider);
        new LocalCommerceCatalog(provider).PrepareGiftBoxes([490018347u],items);
        items.Prepare([490018347u]);
        await using var f=await Fixture.Create(1,p=>new SirocoQuestRewards(p),twoStages:true);
        var first=f.Request.Members.Single();var now=f.Request.InitializationImage.ActivatedAtUtc;
        var cursor=LocalQuestAcceptReplay.Empty;
        var executor=new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),
            items.Get,new Idle(),clock:()=>now);
        async Task<LocalGameplayOutcome> Send(SessionCommand cmd,LocalGameplayStatus expected,params IModuleState[] extra)
        {
            var current=await Refresh(f,first);
            IModuleState[] states=[current.ExpectedAccount,current.BeforeAssets,cursor,current.Channel,..extra];
            var ctx=new CommandContext(first.Identity.OwnerGuid,new(true,0,null,states.ToImmutableDictionary(s=>s.GetType())));
            var effect=await executor.ExecuteAsync(cmd,ctx,default);using var write=effect.Prepared;
            var result=(LocalGameplayOutcome)(write?.Success??effect).Outcome!;
            Check.True(result.Result==expected,$"{cmd}: {result.Result} {result.Reason}");
            Check.True(write?.Commit() is null);cursor=result.QuestReplay??cursor;return result;
        }
        async Task<LocalRaidSharedRuntime> Start()
        {
            f.Request=Request(f,await Refresh(f,first),now);
            return await CommittedRewardRuntime(f);
        }
        async Task Settle(LocalRaidSharedRuntime runtime,byte phase,bool commit)
        {
            var original=runtime.CompletedPhases[0];
            var capture=original with {Stage=original.Stage with {Scope=original.Stage.Scope with {StageIndex=phase,PhaseGeneration=phase+1}},
                CompletedAt=now.AddMinutes(1+phase)};
            var settled=runtime with {CompletedPhases=runtime.CompletedPhases.SetItem(phase,capture)};
            using var write=await f.Store.PrepareSharedRaidCompletionAsync(new(settled,phase),default);
            if(commit)write.Commit();
        }
        var historical=await Start();await Settle(historical,0,true);await Settle(historical,1,true);
        now=now.AddHours(1);
        var runtime=await Start();
        var room=new LocalDungeonRoom(0,0,1,[]);var layout=new LocalDungeonDefinition(101,1,0,0,0,room);
        var party=f.Request.Parties.Single();
        var entered=new LocalRaidSharedRun(party.PartyId,party.Index,1,first.Identity,Guid.NewGuid(),
            new(6,0,101,f.Request.Raid.SourceHash,layout,null),1,402,402,LocalDungeonPhase.Loading,room,1,true,false,
            [new(first.Identity,0,LocalRaidSharedMemberLife.Loading)],[],[]);
        var shared=new LocalRaidSharedPlayerProjection(first.Identity,2,runtime with {Phase=LocalRaidSharedRuntimePhase.Running,
            Runs=runtime.Runs.Add(party.PartyId,entered)},entered,f.Request.Raid with {Phase=LocalRaidPhase.Running},party);
        var run=new LocalDungeonState(first.Identity.OwnerGuid,first.Identity.Epoch,first.Identity.Uid,LocalDungeonPhase.Loading,
            0,[101],layout){RunId=entered.RunId,Room=room};
        var accept=new LocalQuestAcceptCommand(8746);var claim=new LocalQuestCompleteCommand(8746);
        await Send(accept,LocalGameplayStatus.Rejected,run,shared);
        var before=await Refresh(f,first);var c=before.ExpectedAccount.Selected!;
        using(var change=await f.Store.PrepareGameplayChangeAsync(before.ExpectedAccount,before.BeforeAssets,c with
            {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(12312,1)}}},before.BeforeAssets,default))change.Commit();
        await Send(accept,LocalGameplayStatus.Rejected,run);
        await Send(accept,LocalGameplayStatus.Rejected,run with {RunId=Guid.NewGuid()},shared);
        var accepted=await Send(accept,LocalGameplayStatus.Accepted,run,shared);
        Check.Equal(2u|(2u<<9),accepted.Remaining);
        var duplicate=await Send(accept,LocalGameplayStatus.Accepted,run,shared);
        Check.Equal(accepted.Account.Selected!.Revision,duplicate.Account.Selected!.Revision);
        await Send(new LocalQuestTriggerCommand(8746,0,1),LocalGameplayStatus.Rejected,run,shared);
        await Send(claim,LocalGameplayStatus.Rejected,run,shared);
        await Send(claim,LocalGameplayStatus.Rejected);
        await Settle(runtime,0,false);
        await Send(new LocalDailyQuestRefreshCommand(true),LocalGameplayStatus.Unchanged);
        await Settle(runtime,0,true);await Settle(runtime,0,true);
        var one=await Send(new LocalDailyQuestRefreshCommand(true),LocalGameplayStatus.Initialized);
        Check.True(one.Account.Selected!.Gameplay.Quests.Active[8746].Remaining.SequenceEqual(new uint[]{1,2}));
        await Settle(runtime,1,true);var second=await Start();await Settle(second,0,true);
        await Send(claim,LocalGameplayStatus.Rejected);await Settle(second,1,true);
        var paid=await Send(claim,LocalGameplayStatus.Completed);
        Check.Equal(1u,paid.Assets!.Items.Single(r=>r.Template.TemplateId==490018347).Count);
        await Send(claim,LocalGameplayStatus.Completed);
        Check.Equal((ushort)0,(await Send(accept,LocalGameplayStatus.Rejected)).Error);
        now=now.AddDays(1);
        var again=await Send(accept,LocalGameplayStatus.Accepted);
        Check.Equal(2u|(2u<<9),again.Remaining);
        await Send(claim,LocalGameplayStatus.Rejected);
    }
}
