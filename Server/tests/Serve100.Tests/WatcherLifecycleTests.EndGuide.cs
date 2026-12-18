using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class WatcherLifecycleTests
{
    private static IEnumerable<(string,Func<Task>)> EndGuideCases()
    {
        yield return("Terminal Guide gauge tickets fatigue rollback replay and cold read share admission",()=>TerminalEntry(false));
        yield return("Terminal Guide gauge threshold finite and reusable passes never waive gauge",TerminalRefusalsAndPasses);
        yield return("Terminal Guide uncertain COMMIT retires owner and recovers the exact joint debit",TerminalUnknownCommit);
        yield return("Terminal Guide guardian guarantee selected intrusion dummy pickup and no-card retry retain permanent facts",TerminalCombat);
    }
    private static async Task TerminalEntry(bool mysql)
    {
        await using var h=await Harness.Create(mysql,endGuide:true);await h.Fund((h.Stone,81));await h.Select();
        var enter=Enter(100002512);string before=await h.Fixture.ReadFactsAsync(),memory=h.Memory();
        var effect=await h.Entry().ExecuteAsync(enter,h.Context(),default);Check.True(effect.Prepared is not null);effect.Prepared!.Dispose();
        Check.Equal(before,await h.Fixture.ReadFactsAsync());Check.Equal(memory,h.Memory());
        if(mysql)
        {
            await h.Fixture.ExecuteMySqlAsync("CREATE TRIGGER fail_terminal_entry BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic terminal rollback'");
            try{try{Check.Equal(LocalDungeonStatus.Rejected,(await h.Commit(enter)).Result);}catch(LocalEntryPersistenceException){}}
            finally{await h.Fixture.ExecuteMySqlAsync("DROP TRIGGER fail_terminal_entry");}
            Check.Equal(before,await h.Fixture.ReadFactsAsync());Check.Equal(memory,h.Memory());
        }
        ushort fatigue=h.Account.Selected!.Gameplay.Progression.Fatigue;
        Check.Equal(LocalDungeonStatus.EntryStarted,(await h.Commit(enter)).Result);Check.Equal(200000,h.Account.Selected.Gameplay.WatcherGauge);
        Check.Equal(54u,h.Count(h.Stone.TemplateId));Check.Equal((ushort)(fatigue-8),h.Account.Selected.Gameplay.Progression.Fatigue);
        LocalWatcherRules.RequireEntry(h.Assets,h.Run);
        var receipt=h.Assets.Receipts[LocalWatcherRules.EntryKey(h.Run.RunId)];var proof=JsonSerializer.Deserialize<LocalWatcherEntryInput>(receipt.Input)!;
        Check.Equal(new LocalWatcherGaugeDebit(300000,100000,200000),proof.Gauge!);Check.Equal(LocalWatcherRules.EndGuidePolicy,proof.Policy);
        Check.True(proof.Reward.Guaranteed is not null);Check.Equal(100002512u,proof.Dungeon);
        var corrupt=h.Assets with {Receipts=h.Assets.Receipts.SetItem(receipt.Key,receipt with {Input=JsonSerializer.Serialize(proof with {Gauge=null})})};
        Check.Throws<InvalidDataException>(()=>LocalWatcherRules.RequireEntry(corrupt,h.Run));
        string paid=await h.Fixture.ReadFactsAsync();int draws=h.Equipment.Calls;
        Check.Equal(LocalDungeonStatus.EntryReplay,(await h.Commit(enter)).Result);Check.Equal(draws,h.Equipment.Calls);Check.Equal(paid,await h.Fixture.ReadFactsAsync());
        var stale=h.Run;await h.Reconnect();Check.Equal(200000,h.Account.Selected!.Gameplay.WatcherGauge);Check.Equal(54u,h.Count(h.Stone.TemplateId));
        await h.Reject(enter,stale:stale);await h.Select();Check.Equal(LocalDungeonStatus.EntryStarted,(await h.Commit(enter)).Result);
        Check.Equal(100000,h.Account.Selected.Gameplay.WatcherGauge);Check.Equal(27u,h.Count(h.Stone.TemplateId));
        Check.Equal(2,h.Assets.Receipts.Count(r=>r.Key.StartsWith("watcher-entry:",StringComparison.Ordinal)));
    }
    private static async Task TerminalRefusalsAndPasses()
    {
        await using(var h=await Harness.Create(endGuide:true,gauge:99999))
        {
            await h.Fund((h.Stone,27));await h.Select();await h.Reject(Enter(100002512));
            var effect=await h.Entry().ExecuteAsync(Enter(100002512),h.Context(),default);
            Check.Equal(LocalDungeonRejection.WatcherGaugeUnavailable,((LocalDungeonOutcome)effect.Outcome!).Rejection);
            await h.Fixture.Save(h.Account.Selected! with {Gameplay=h.Account.Selected.Gameplay with {WatcherGauge=100000}});
            await h.Reject(Enter(100002512),h.Entry(new Rewards(true),useDefaultEquipment:false));
            Check.Equal(LocalDungeonStatus.EntryStarted,(await h.Commit(Enter(100002512))).Result);Check.Equal(0,h.Account.Selected!.Gameplay.WatcherGauge);
        }
        foreach(bool reusable in new[]{false,true})
        {
            await using var h=await Harness.Create(endGuide:true,gauge:100000);await h.Fund((h.Stone,27),(h.Pass,1));
            if(reusable)await h.Fund((h.Reusable,1));await h.Select();
            Check.Equal(LocalDungeonStatus.EntryStarted,(await h.Commit(Enter(100002512))).Result);Check.Equal(0,h.Account.Selected!.Gameplay.WatcherGauge);
            Check.Equal(27u,h.Count(h.Stone.TemplateId));Check.Equal(reusable?1u:0u,h.Count(h.Pass.TemplateId));
            Check.Equal(reusable?1u:0u,h.Count(h.Reusable.TemplateId));
            string paid=await h.Fixture.ReadFactsAsync();Check.Equal(LocalDungeonStatus.EntryReplay,(await h.Commit(Enter(100002512))).Result);
            Check.Equal(paid,await h.Fixture.ReadFactsAsync());
            await h.Reconnect();await h.Select();await h.Reject(Enter(100002512));
        }
    }
    private static async Task TerminalUnknownCommit()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var boot=new IntruderHostBoot();await using var owner=new GameSession(8,boot);
            await using var h=await Harness.Create(owner:owner.Id,endGuide:true);await h.Fund((h.Stone,54));
            var store=new PotionTests.FaultStore(h.Fixture.AssetsStore){Next=fault};boot.Fixture=h;
            boot.Entry=new LocalDungeonExecutor(h.Fixture.EntryStore,new Towns(),new Dungeons(h.Definition),new FoundationExecutor(),store,
                quests:new LocalGameplayRulesTests.QuestCatalog([]),clientDelegatedCombat:true,watcherEquipment:h.Equipment);
            await owner.SubmitAsync(new ObserveFrameCommand("TerminalBoot"));await owner.SubmitAsync(new LocalDungeonSelectCommand(0));
            await Check.ThrowsAsync<IOException>(async()=>await owner.SubmitAsync(Enter(100002512)));
            await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.True(!owner.Snapshot.Active);
            Check.True(ReferenceEquals(store.Cause,owner.UncertainCommit!.Cause));Check.Equal(1,store.Disposals);
            Check.Equal(300000,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.WatcherGauge);
            await h.Reconnect();bool paid=fault==PotionTests.Fault.After;
            Check.Equal(paid?200000:300000,h.Account.Selected!.Gameplay.WatcherGauge);Check.Equal(paid?27u:54u,h.Count(h.Stone.TemplateId));
            Check.Equal(paid?1:0,h.Assets.Receipts.Count(r=>r.Key.StartsWith("watcher-entry:",StringComparison.Ordinal)));
        }
    }
    private sealed class TerminalRewards(uint draw,bool material=false):ILocalWatcherEquipmentCatalog
    {
        public string Hash=>new('A',64);
        public int Calls {get;private set;}
        public LocalWatcherReward Plan(LocalWatcherResources source,uint seed)
        {
            Calls++;var intruder=LocalWatcherRules.EndGuideIntrusion(draw);LocalWatcherRaidReward? raid=null;
            if(intruder is not null&&intruder.Code!=109013271)
            {
                byte group=LocalWatcherRules.RaidGroup(intruder.Code);uint id=LocalWatcherRules.RaidItems(group)[1];
                var reward=IntruderItem(false).Reward!;
                raid=material?new(group,50000,0,0,12500,new(0,new LocalItemTemplate(10316033,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('F',64)){PvfGiftItem=true}){StackCount=1,PvfDungeonReward=true})
                    :new(group,50000,12500,12500,12500,reward with {Template=reward.Template! with {TemplateId=id}});
            }
            var plan=new LocalWatcherReward(LocalWatcherRules.EndGuidePolicy,Hash,source.Hash,draw,intruder,
                intruder?.Code==109013271?IntruderItem(true):null){Guaranteed=IntruderItem(false),Raid=raid};
            LocalWatcherRules.Validate(source,plan);return plan;
        }
    }
    private static async Task TerminalCombat()
    {
        foreach(var (draw,material) in new (uint,bool)[]{(58000,false),(0,false),(52500,false),(0,true)})
        {
            await using var h=await Harness.Create(endGuide:true);await h.Fund((h.Stone,81));await h.Select();
            var rewards=new TerminalRewards(draw,material);var entry=h.Entry(rewards,useDefaultEquipment:false);
            Check.Equal(LocalDungeonStatus.EntryStarted,(await h.Commit(Enter(100002512),entry)).Result);
            await h.Commit(new LocalDungeonLoadedCommand());await h.Commit(new LocalDungeonMoveCommand(1,0));await h.Commit(new LocalDungeonLoadedCommand());
            var drops=IntruderDrops(h.Definition,IntruderItem(false).Reward!.Template!);
            var combat=new LocalDungeonCombatExecutor(h.Fixture.AssetsStore,new LocalGameplayRulesTests.QuestCatalog([]),
                new LocalGameplayRulesTests.ProgressionCatalog(),new CombatExperience(),new FoundationExecutor(),true,drops);
            async Task<LocalDungeonCombatOutcome> Kill(SessionCommand command)=>(LocalDungeonCombatOutcome)await h.CommitOther(combat,command);
            ushort boss=LocalDungeonNavigation.ActorBase(h.Run),dummy=(ushort)(boss+1),invader=(ushort)(boss+2);
            var destroy=CombatDeath(dummy,ushort.MaxValue,7);
            Check.Equal(LocalDungeonCombatStatus.Deferred,(await Kill(destroy)).Result);
            if(draw!=58000)Check.Equal(LocalDungeonCombatStatus.Rejected,(await Kill(CombatDeath(invader,h.Account.Selected!.Id))).Result);
            string before=await h.Fixture.ReadFactsAsync();var pending=await combat.ExecuteAsync(CombatDeath(boss,h.Account.Selected!.Id),h.CombatContext(),default);
            Check.True(pending.Prepared is not null,((LocalDungeonCombatOutcome?)pending.Outcome)?.Reason??"guardian must prepare");pending.Prepared!.Dispose();
            Check.Equal(before,await h.Fixture.ReadFactsAsync());Check.Equal(LocalDungeonCombatStatus.Accepted,(await Kill(CombatDeath(boss,h.Account.Selected!.Id))).Result);
            Check.Equal(1,h.Run.GroundDrops.Values.Count(d=>d.Reward.Template is not null));Check.Equal(200000,h.Account.Selected!.Gameplay.WatcherGauge);
            Check.Equal(LocalDungeonCombatStatus.Replay,(await Kill(CombatDeath(boss,h.Account.Selected.Id))).Result);Check.Equal(1,h.Run.GroundDrops.Values.Count(d=>d.Reward.Template is not null));
            if(draw!=58000)
            {
                Check.Equal(LocalDungeonCombatStatus.Deferred,(await Kill(destroy)).Result);
                var killed=await Kill(CombatDeath(invader,h.Account.Selected.Id));Check.True(killed.Result==LocalDungeonCombatStatus.Accepted,killed.Reason??"terminal intrusion must commit");
                Check.Equal(2,h.Run.GroundDrops.Values.Count(d=>d.Reward.Template is not null));
            }
            Check.Equal(LocalDungeonCombatStatus.Accepted,(await Kill(new LocalDungeonDrainCleanupCommand(h.Run.RunId,dummy))).Result);
            Check.Equal(dummy,LocalWatcherRules.RequireClear(h.Account,h.Assets,h.Run));
            var pickups=new LocalDungeonPickupExecutor(h.Fixture.AssetsStore,new FoundationExecutor());
            foreach(var ground in h.Run.GroundDrops.Values.ToArray())
            {
                var command=IntruderPickupCommand(ground.ObjectKey);var picked=(LocalDungeonPickupOutcome)await h.CommitOther(pickups,command);
                Check.True(picked.Result==LocalDungeonPickupStatus.Accepted,picked.Reason??"terminal reward pickup");
                Check.Equal(LocalDungeonPickupStatus.Replay,((LocalDungeonPickupOutcome)await h.CommitOther(pickups,command)).Result);
                if(ground.Reward.Template is null)continue; // Guardian keeps its independent ordinary gold channel.
                var item=LocalItemRules.All(h.Assets).Single(i=>i.Template.TemplateId==ground.Reward.Template.TemplateId);
                Check.True(item.InstanceId!=Guid.Empty);Check.Equal(ground.Reward.Mythology,item.Attributes.Mythology);
            }
            Check.True(h.Run.GroundDrops.IsEmpty);Check.Equal(LocalDungeonCombatStatus.Replay,(await Kill(destroy)).Result);
            var result=await SettleApply(h,CombatPlay());
            Check.Equal(LocalDungeonSettlementStatus.NoResult,result.Result);
            Check.Equal(LocalDungeonRechallengeStatus.Allowed,result.Rechallenge!.Value);
            var skipped=await SettleApply(h,new LocalDungeonCardSkipCommand());
            Check.Equal(LocalDungeonSettlementStatus.CardSkipObserved,skipped.Result);
            Check.Equal(LocalDungeonRechallengeStatus.Allowed,skipped.Rechallenge!.Value);
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await SettleApply(h,new LocalDungeonFreeCardCommand())).Result);
            Check.Equal(LocalDungeonSettlementStatus.Exited,(await SettleApply(h,CombatExit(1))).Result);
            Check.Equal(LocalDungeonSettlementStatus.ExitReplay,(await SettleApply(h,CombatExit(1))).Result);
            await h.Select();Check.Equal(LocalDungeonStatus.EntryStarted,(await h.Commit(Enter(100002512),entry)).Result);
            Check.Equal(100000,h.Account.Selected.Gameplay.WatcherGauge);Check.Equal(27u,h.Count(h.Stone.TemplateId));
            await h.Reconnect();Check.Equal(100000,h.Account.Selected!.Gameplay.WatcherGauge);
            Check.Equal(draw==58000||material?1:2,LocalItemRules.All(h.Assets).Count(i=>i.Template.Kind==LocalItemKind.Equipment));
            if(material)Check.Equal(1u,h.Count(10316033));
        }
    }
}
