using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class WatcherLifecycleTests
{
    private sealed class CombatExperience:ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('9',64);
        public uint Reward(uint monster,uint player,uint kind,decimal multiplier)=>0;
    }
    private sealed class CombatDrops:ILocalDungeonDropCatalog
    {
        public string Hash=>new('8',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)=>[];
    }
    private sealed partial class Harness
    {
        public LocalDungeonSettlementState Settlement {get;private set;}=LocalDungeonSettlementState.Empty;
        public LocalTownRecovery? Recovery {get;private set;}
        public CommandContext CombatContext()
        {
            var states=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),Account)
                .Add(typeof(LocalAssetsSnapshot),Assets).Add(typeof(LocalDungeonState),Run)
                .Add(typeof(LocalDungeonSettlementState),Settlement);
            if(Actors is not null)states=states.Add(typeof(LocalDungeonActorSpace),Actors);
            if(Recovery is not null)states=states.Add(typeof(LocalTownRecovery),Recovery);
            return new(Account.OwnerGuid,new(true,0,null,states));
        }
        public LocalDungeonCombatExecutor Combat()=>new(Fixture.AssetsStore,new LocalGameplayRulesTests.QuestCatalog([]),
            new LocalGameplayRulesTests.ProgressionCatalog(),new CombatExperience(),new FoundationExecutor(),true,new CombatDrops());
        public LocalDungeonSettlementExecutor Results()=>new(Fixture.EntryStore,Fixture.AssetsStore,
            new LocalRevivalExecutor(Fixture.AssetsStore,new FoundationExecutor()));
        public async Task<IModuleOutcome> CommitOther(ICommandExecutor executor,SessionCommand command)
        {
            var effect=await executor.ExecuteAsync(command,CombatContext(),default);using var prepared=effect.Prepared;
            var failure=prepared?.Commit();var publication=failure??prepared?.Success??effect;
            Check.True(publication.Outcome is not null,"Watcher command omitted its outcome");
            if(failure is null)
                foreach(var state in publication.Outcome!.StateChanges)
                    switch(state)
                    {
                        case LocalAccountSnapshot account:Fixture.Account=account;break;
                        case LocalAssetsSnapshot assets:Fixture.Assets=assets;break;
                        case LocalDungeonState run:Run=run;break;
                        case LocalDungeonActorSpace actors:Actors=actors;break;
                        case LocalDungeonSettlementState settlement:Settlement=settlement;break;
                        case LocalTownRecovery recovery:Recovery=recovery;break;
                    }
            return publication.Outcome!;
        }
        public string CombatMemory()=>JsonSerializer.Serialize(new{Account,Assets,Run,Actors,Settlement,Recovery},Json);
        public async Task LoadBoss()
        {
            await Fund((Stone,54));await Select();
            Check.Equal(LocalDungeonStatus.EntryStarted,(await Commit(Enter())).Result);
            Check.Equal(LocalDungeonStatus.Loaded,(await Commit(new LocalDungeonLoadedCommand())).Result);
            Check.Equal(LocalDungeonStatus.RoomStarted,(await Commit(new LocalDungeonMoveCommand(1,0))).Result);
            Check.Equal(LocalDungeonStatus.Loaded,(await Commit(new LocalDungeonLoadedCommand())).Result);
            Check.Equal(100003443u,Run.Room!.MapId);Check.Equal(LocalDungeonPhase.Ready,Run.Phase);
            Check.True(Run.InitializedRooms.Contains((1,0)));Check.True(Run.ClearedRooms.Contains((0,0)));
            Check.True(Run.DeadActors.IsEmpty);Check.True(!Run.DungeonCleared);
        }
    }
    private static LocalDungeonDeathCommand CombatDeath(ushort actor,ushort owner,byte reason=0)
    {
        // Synthetic independent native74-byte/N0 vector. These are delegated
        // domain inputs, not captured game play or a claim of observed UI.
        var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);body[68]=reason;
        return new(actor,owner,body.ToImmutableArray());
    }
    private static LocalDungeonPlayResultCommand CombatPlay()=>new(0,new byte[42].ToImmutableArray());
    private static LocalDungeonSettlementExitCommand CombatExit(byte option,byte action=1)
        =>new(action,option,action==2?ImmutableArray.Create(action,option,(byte)1):ImmutableArray.Create(action,option));
    private static async Task<LocalDungeonCombatOutcome> CombatApply(Harness h,SessionCommand command)
        =>(LocalDungeonCombatOutcome)await h.CommitOther(h.Combat(),command);
    private static async Task<LocalDungeonSettlementOutcome> SettleApply(Harness h,SessionCommand command)
        =>(LocalDungeonSettlementOutcome)await h.CommitOther(h.Results(),command);

    private static async Task<ushort> ClearThroughCombat(Harness h,bool releasePrepared)
    {
        ushort boss=LocalDungeonNavigation.ActorBase(h.Run),dummy=checked((ushort)(boss+1));
        var destroy=CombatDeath(dummy,ushort.MaxValue,7);
        string ready=await h.Fixture.ReadFactsAsync();
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await SettleApply(h,CombatPlay())).Result);
        Check.Equal(LocalDungeonCombatStatus.Deferred,(await CombatApply(h,destroy)).Result);
        Check.Equal(ready,await h.Fixture.ReadFactsAsync());Check.Equal(0,LocalWatcherGaugeRules.Read(h.Account.Selected!.Gameplay));
        Check.True(h.Run.PendingBossCleanup.ContainsKey(dummy));Check.True(!h.Run.DeadActors.Contains(dummy));
        string pending=h.CombatMemory();
        Check.Equal(LocalDungeonCombatStatus.Deferred,(await CombatApply(h,destroy)).Result);
        Check.Equal(pending,h.CombatMemory());Check.Equal(ready,await h.Fixture.ReadFactsAsync());
        var hit=CombatDeath(boss,h.Account.Selected!.Id);
        if(releasePrepared)
        {
            var effect=await h.Combat().ExecuteAsync(hit,h.CombatContext(),default);
            Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"Watcher boss must prepare its common transaction");
            effect.Prepared!.Dispose();
            Check.Equal(ready,await h.Fixture.ReadFactsAsync());Check.Equal(pending,h.CombatMemory());
        }
        var killed=await CombatApply(h,hit);
        Check.True(killed.Result==LocalDungeonCombatStatus.Accepted,killed.Reason??"Watcher boss death was rejected");
        Check.Equal(1800,LocalWatcherGaugeRules.Read(h.Account.Selected!.Gameplay));
        Check.True(h.Run.DeadActors.Contains(boss));Check.True(!h.Run.DeadActors.Contains(dummy));Check.True(!h.Run.DungeonCleared);
        var gauge=LocalDungeonCombatRules.ReadCommittedDeath(h.Account,h.Assets,h.Run,h.Run.Room!,boss).WatcherGauge!;
        Check.Equal(h.Run.Definition!.Watcher!.Hash,gauge.Hash);Check.Equal(0,gauge.Before);Check.Equal(1800,gauge.Award);Check.Equal(1800,gauge.After);
        string bossFacts=await h.Fixture.ReadFactsAsync(),bossMemory=h.CombatMemory();
        Check.Equal(LocalDungeonCombatStatus.Replay,(await CombatApply(h,hit)).Result);
        Check.Equal(bossFacts,await h.Fixture.ReadFactsAsync());Check.Equal(bossMemory,h.CombatMemory());
        var clear=await CombatApply(h,new LocalDungeonDrainCleanupCommand(h.Run.RunId,dummy));
        Check.True(clear.Result==LocalDungeonCombatStatus.Accepted,clear.Reason??"Watcher terminal drain was rejected");
        Check.True(clear.DungeonClearCommitted&&h.Run.DungeonCleared);Check.True(h.Run.PendingBossCleanup.IsEmpty);
        Check.Equal(dummy,LocalWatcherRules.RequireClear(h.Account,h.Assets,h.Run));
        var terminalReceipt=h.Assets.Receipts[LocalDungeonCombatRules.DeathKey(h.Run,h.Run.Room!,dummy)];
        var terminalInput=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(terminalReceipt.Input)!;
        var terminalResult=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(terminalReceipt.Result)!;
        Check.Equal(LocalWatcherTerminalRules.Version,terminalInput.Version);Check.True(terminalInput.ScriptTerminal!.Watcher);
        Check.True(terminalInput.ScriptTerminal.PrerequisiteActors.SequenceEqual(new[]{boss}));
        Check.Equal(0u,terminalResult.ExperienceAward);Check.True(terminalResult.Drops.IsEmpty);Check.True(terminalResult.WatcherGauge is null);
        string cleared=await h.Fixture.ReadFactsAsync();var replay=await CombatApply(h,destroy);
        Check.Equal(LocalDungeonCombatStatus.Replay,replay.Result);Check.True(!replay.DungeonClearCommitted);
        Check.Equal(cleared,await h.Fixture.ReadFactsAsync());Check.Equal(1800,LocalWatcherGaugeRules.Read(h.Account.Selected!.Gameplay));
        return dummy;
    }

    private static async Task CombatNoResult()
    {
        foreach(byte option in new byte[]{0,1,2})
        {
            await using var h=await Harness.Create();await h.LoadBoss();await ClearThroughCombat(h,releasePrepared:option==0);
            string cleared=await h.Fixture.ReadFactsAsync();long revision=h.Account.Selected!.Revision;Guid run=h.Run.RunId;
            var result=await SettleApply(h,CombatPlay());Check.Equal(LocalDungeonSettlementStatus.NoResult,result.Result);
            Check.Equal(LocalDungeonRechallengeStatus.Allowed,result.Rechallenge!.Value);
            Check.True(result.Apply&&h.Settlement.ResultSent);
            var repeated=await SettleApply(h,CombatPlay());Check.Equal(LocalDungeonSettlementStatus.NoResult,repeated.Result);Check.True(!repeated.Apply);
            Check.Equal(LocalDungeonSettlementStatus.Scroll,(await SettleApply(h,new LocalDungeonCardScrollCommand())).Result);
            Check.Equal(LocalDungeonSettlementStatus.Layout,(await SettleApply(h,new LocalDungeonCardLayoutCommand())).Result);
            var skipped=await SettleApply(h,new LocalDungeonCardSkipCommand());
            Check.Equal(LocalDungeonSettlementStatus.CardSkipObserved,skipped.Result);
            Check.Equal(LocalDungeonRechallengeStatus.Allowed,skipped.Rechallenge!.Value);
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await SettleApply(h,new LocalDungeonFreeCardCommand())).Result);
            Check.True(!h.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(h.Run)));
            Check.Equal(cleared,await h.Fixture.ReadFactsAsync());Check.Equal(revision,h.Account.Selected.Revision);
            Check.Equal(LocalDungeonSettlementStatus.ChoicePreview,(await SettleApply(h,CombatExit(option,2))).Result);
            var exited=await SettleApply(h,CombatExit(option));Check.Equal(LocalDungeonSettlementStatus.Exited,exited.Result);
            Check.Equal(LocalDungeonPhase.Idle,h.Run.Phase);Check.Equal(LocalEntryPhase.TownReady,h.Account.Phase);
            Check.Equal((ushort)78,h.Account.Selected!.Town);Check.Equal((ushort)0,h.Account.Selected.Area);
            Check.Equal(1800,LocalWatcherGaugeRules.Read(h.Account.Selected.Gameplay));Check.Equal(27u,h.Count(h.Stone.TemplateId));
            Check.Equal(option,h.Settlement.ExitOption!.Value);Check.True(!h.Settlement.ResultSent);
            Check.Equal(option==2,h.Recovery?.Current(h.Account)==true);
            string returned=await h.Fixture.ReadFactsAsync();
            var retiredContext=h.CombatContext();string returnedMemory=h.CombatMemory();
            foreach(SessionCommand callback in new SessionCommand[]{new LocalDungeonCardLayoutCommand(),new LocalDungeonCardScrollCommand()})
            {
                for(int replayIndex=0;replayIndex<2;replayIndex++)
                {
                    var late=await h.Results().ExecuteAsync(callback,retiredContext,default);
                    Check.Equal(LocalDungeonSettlementStatus.RetiredWindow,((LocalDungeonSettlementOutcome)late.Outcome!).Result);
                    Check.True(late.Prepared is null);
                    var refreshed=late.Outcome.StateChanges.OfType<LocalAssetsSnapshot>().Single();
                    Check.Equal(1,late.Outcome.StateChanges.Length);
                    Check.True(refreshed.Current(h.Account));
                    Check.True(LocalItemRules.SameAssets(h.Assets,refreshed));
                    Check.True(ReferenceEquals(refreshed,((LocalDungeonSettlementOutcome)late.Outcome).Assets));
                }
            }
            Check.Equal(returnedMemory,h.CombatMemory());Check.Equal(returned,await h.Fixture.ReadFactsAsync());
            Check.Equal(LocalDungeonSettlementStatus.ExitReplay,(await SettleApply(h,CombatExit(option))).Result);
            Check.Equal(returned,await h.Fixture.ReadFactsAsync());
            Check.True(h.Assets.Receipts.ContainsKey(LocalWatcherRules.EntryKey(run)));
            await h.Reconnect();Check.Equal(1800,LocalWatcherGaugeRules.Read(h.Account.Selected!.Gameplay));Check.Equal(27u,h.Count(h.Stone.TemplateId));
            foreach(SessionCommand callback in new SessionCommand[]{new LocalDungeonCardLayoutCommand(),new LocalDungeonCardScrollCommand()})
            {
                var stale=await h.Results().ExecuteAsync(callback,retiredContext,default);
                Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)stale.Outcome!).Result);
                Check.True(stale.Prepared is null&&stale.Outcome.StateChanges.IsEmpty);
            }
        }
    }
    private static async Task MySqlCombat()
    {
        await using var h=await Harness.Create(true);await h.LoadBoss();
        ushort boss=LocalDungeonNavigation.ActorBase(h.Run),dummy=checked((ushort)(boss+1));
        Check.Equal(LocalDungeonCombatStatus.Deferred,(await CombatApply(h,CombatDeath(dummy,ushort.MaxValue,7))).Result);
        string ready=await h.Fixture.ReadFactsAsync(),memory=h.CombatMemory();
        await h.Fixture.ExecuteMySqlAsync("""
            CREATE TRIGGER fail_watcher_death BEFORE UPDATE ON local_entry_characters FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic Watcher death rollback'
            """);
        try
        {
            try{Check.Equal(LocalDungeonCombatStatus.Rejected,(await CombatApply(h,CombatDeath(boss,h.Account.Selected!.Id))).Result);}
            catch(LocalEntryPersistenceException){}
        }
        finally{await h.Fixture.ExecuteMySqlAsync("DROP TRIGGER fail_watcher_death");}
        Check.Equal(ready,await h.Fixture.ReadFactsAsync());Check.Equal(memory,h.CombatMemory());
        Check.Equal(0,LocalWatcherGaugeRules.Read(h.Account.Selected!.Gameplay));
        Check.True(!h.Run.DeadActors.Contains(boss)&&h.Run.PendingBossCleanup.ContainsKey(dummy));
        Check.True(!h.Assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(h.Run,h.Run.Room!,boss)));
        await ClearThroughCombat(h,releasePrepared:false);
        Check.Equal(LocalDungeonSettlementStatus.NoResult,(await SettleApply(h,CombatPlay())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await SettleApply(h,CombatExit(2))).Result);
        string returned=await h.Fixture.ReadFactsAsync();
        Check.Equal(LocalDungeonSettlementStatus.ExitReplay,(await SettleApply(h,CombatExit(2))).Result);
        Check.Equal(returned,await h.Fixture.ReadFactsAsync());
        await h.Reconnect();Check.Equal(1800,LocalWatcherGaugeRules.Read(h.Account.Selected!.Gameplay));
        Check.Equal(27u,h.Count(h.Stone.TemplateId));
        Check.Equal(2,h.Assets.Receipts.Count(p=>p.Key.StartsWith("dungeon-death:",StringComparison.Ordinal)));
    }
}
