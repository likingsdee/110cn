using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

// Synthetic prepared sources, actual bounded GameSession and real exact bindings.
// Execution is deferred by the user's all-phases instruction: these are NOT_RUN.
internal static partial class LocalRaidSharedPartyTests
{
    public static IEnumerable<(string,Func<Task>)> RuntimeCases()
    {
        foreach(var test in LocalRaidPhase2RuntimeTests.Cases())yield return test;
        yield return("Runtime preserves four argument CLR and rejects absent consumers",RuntimeNoServices);
        yield return("Runtime actual four member owner freezes one reservation and source",RuntimeReservation);
        yield return("Runtime confirmed admission and exact replay own one VM",RuntimeAdmission);
        yield return("Runtime committed formation owns Siroco combat parties and automatic confirmations",RuntimeConfirmedParty);
        yield return("Runtime one party run uses same seed layout and actor map with loading barrier",RuntimeBarrier);
        yield return("Siroco concurrent teams retain both map markers and a boss kill during another party revival",()=>RuntimeCampRecovery(true));
        yield return("Siroco boss death is replayed once after another party rolls back its coin debit",()=>RuntimeCampRecovery(false));
        yield return("Runtime source PartyMax atomically fences competing actual party",RuntimePartyMax);
        yield return("Runtime source room run old epoch and actual dispatch fences reject",RuntimeStale);
        yield return("Runtime same monster reported by two actual members publishes once",RuntimeMonsterOnce);
        yield return("Runtime disconnected pending member retains committed fee resolution",RuntimeDisconnect);
        yield return("Runtime only known outer rollback releases its exact reservation",RuntimeRollback);
        yield return("Runtime abort removes pending departed member and preserves clean recruiting for survivors",RuntimeAbortCleansDepartedMember);
        yield return("Runtime abort dissolves raid when leader departs during pending admission",RuntimeAbortDissolvesOnLeaderDeparture);
        yield return("Runtime pending admission skips background luck pet and crystal ticks",RuntimeDebitPendingSkipsBackgroundTicks);
        yield return("Runtime unconsumed typed effects reject before publication",RuntimeUnknownEffect);
        yield return("Runtime central due tick advances one VM with unchanged origin",RuntimeOneClock);
        yield return("Shared raid clock isolates a rejected and then faulting runtime while another raid advances",RuntimeClockIsolation);
        yield return("Shared raid countdown cannot reserve a first map until the opening clock releases it",RuntimeStartSelection);
        yield return("Runtime ended authority releases real membership and preserves exact terminal view",RuntimeEndedRelease);
        yield return("Runtime player life uses actual death tick and exact cycle",RuntimePlayerLife);
        yield return("Runtime actual dispatch sequence wraps without reopening a replay",RuntimeSequenceWrap);
        yield return("Runtime trusted dispatch ordinal permits large native sequence gaps",RuntimeDispatchOrdinal);
        yield return("Runtime self revival reserves one shared party budget until opaque commit",RuntimeRevivalBudget);
        yield return("Runtime unknown self coin commit retains pending budget",RuntimeRevivalUnknown);
        yield return("Runtime legitimate recruiting and unrelated raid reads return no runtime",RuntimeRecruitingRead);
        yield return("Runtime retired subparty leader transfers actual control and releases loaded survivors",RuntimeSurvivingLeader);
        yield return("Runtime enforces member retry cooldown and tolerates selecting dungeon or transition movement",RuntimeRetryAndMovement);
        yield return("Runtime shared Host module answers C117 boss confirmation C72 clear exit and retry cooldown notice",()=>RuntimeSharedModuleClearExit(false));
        yield return("Runtime C117 observes the exact death while phase settlement holds the player projection",()=>RuntimeSharedModuleClearExit(true));
        yield return("Runtime shared C41 allows living room ally to revive dead teammate spending payer coin and restoring target HP",RuntimeAllyRevival);
        yield return("Runtime RaidRewardsModule skips throttle under settlement gate and batch-claims multiple rewards with notice",()=>
            RuntimeRewardsModuleBatchAndSettlementGate(LocalDungeonPhase.Idle,2,"已发放攻坚战通关奖励。"));
        foreach(var phase in new[]{LocalDungeonPhase.Selecting,LocalDungeonPhase.Loading,LocalDungeonPhase.Ready})
            yield return($"Runtime RaidRewardsModule credits rewards and retry tickets silently while dungeon is {phase}",()=>
                RuntimeRewardsModuleBatchAndSettlementGate(phase,1,null));
        yield return("Runtime RaidRewardsModule reports returned tickets in town",()=>
            RuntimeRewardsModuleBatchAndSettlementGate(LocalDungeonPhase.Idle,0,"已返还攻坚战重试入场券。"));
        yield return("Runtime RaidRewardsModule reports both rewards and returned tickets in town",()=>
            RuntimeRewardsModuleBatchAndSettlementGate(LocalDungeonPhase.Idle,1,"已发放攻坚战通关奖励，并返还重试入场券。"));
        yield return("Runtime selects deterministic Siroco random maze variant by run seed and completes navigation",RuntimeRandomMazeVariantsBySeed);
        yield return("Runtime buffers early Siroco C39 terminal until C654 lowers HP 226 to 1 and credits sibling party",RuntimePendingSirocoTerminalRace);
        yield return("Runtime room and death forwarding reuse revision fenced player snapshots",RuntimeSnapshotReadBudget);
    }
    private static async Task RuntimeRandomMazeVariantsBySeed()
    {
        var setup=await RuntimeSetup(2,2);await using var f=setup.F;var p=setup.P;
        var startA=new LocalDungeonRoom(0,0,1001,[],1);var bossA=new LocalDungeonRoom(1,0,1002,[new(2001,100,3)],4);
        var startB=new LocalDungeonRoom(0,1,1003,[],1);var bossB=new LocalDungeonRoom(1,1,1004,[new(2001,100,3)],4);
        var variant0=new LocalRaidDungeonDefinition(6,0,101,new('A',64),new(101,95,0,1,0,startA){Rooms=[startA,bossA],ResourceHash=new('B',64),
            UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,DisableExperience=true,EntryFatigueCost=0,RoomFatigueCost=0},"LocalFirstDeclaredTuplePairAStartPairBBossAppendV1"){CoinLimit=2};
        var variant1=new LocalRaidDungeonDefinition(6,0,101,new('C',64),new(101,95,0,1,1,startB){Rooms=[startB,bossB],ResourceHash=new('D',64),
            UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,DisableExperience=true,EntryFatigueCost=0,RoomFatigueCost=0},"LocalFirstDeclaredTuplePairAStartPairBBossAppendV1"){CoinLimit=2};
        setup.Source.SetDungeon(101,variant0 with {Variants=[variant0,variant1]});
        await RuntimeActivate(f,p[0]);
        ushort seq0=1,seq1=1;
        // First verify natural run.Seed forwarding with no override.
        var r=(await f.Raids.ReadRuntimeAsync(p[0])).Runtime!;
        var naturalSelect=await f.Raids.SubmitRuntimeAsync(p[0],new LocalRaidSharedSelectInput(r.RaidId,r.Generation,101,seq0++));
        Check.Equal(LocalRaidSharedRuntimeStatus.Selected,naturalSelect.Result);
        Check.Equal(setup.Source.GetDungeon(6,0,101,naturalSelect.Run!.Seed),naturalSelect.Run.Prepared);
        var naturalEnter=await f.Raids.SubmitRuntimeAsync(p[0],new LocalRaidSharedEnterInput(RuntimeFence(naturalSelect.Runtime!,naturalSelect.Run),seq0++));
        Check.Equal(LocalRaidSharedRuntimeStatus.Entered,naturalEnter.Result);
        var naturalLoaded=await RuntimeLoad(f,naturalEnter,seq0++,seq1++);
        var naturalLeave0=await f.Raids.SubmitRuntimeAsync(p[0],new LocalRaidSharedReturnInput(RuntimeFence(naturalLoaded.Runtime!,naturalLoaded.Run!),seq0++));
        var naturalLeave1=await f.Raids.SubmitRuntimeAsync(p[1],new LocalRaidSharedReturnInput(RuntimeFence(naturalLeave0.Runtime!,naturalLeave0.Run!),seq1++));
        Check.Equal(LocalRaidSharedRuntimeStatus.Returned,naturalLeave1.Result);
        // Now deterministically verify both coordinate variant 0 and non-zero variant 1 end-to-end.
        foreach(var (forcedSeed,expected,bossX,bossY) in new[]{(0U,variant0,(byte)1,(byte)0),(1U,variant1,(byte)1,(byte)1)})
        {
            setup.Source.ForcedVariantSeed=forcedSeed;
            var current=(await f.Raids.ReadRuntimeAsync(p[0])).Runtime!;
            var selected=await f.Raids.SubmitRuntimeAsync(p[0],new LocalRaidSharedSelectInput(current.RaidId,current.Generation,101,seq0++));
            Check.Equal(LocalRaidSharedRuntimeStatus.Selected,selected.Result);
            Check.Equal(expected.SourceHash,selected.Run!.Prepared.SourceHash);
            Check.Equal(expected.Layout.ResourceHash,selected.Run.Prepared.Layout.ResourceHash);
            Check.Equal(expected.Layout.Start,selected.Run.Room);
            var entered=await f.Raids.SubmitRuntimeAsync(p[0],new LocalRaidSharedEnterInput(RuntimeFence(selected.Runtime!,selected.Run),seq0++));
            Check.Equal(LocalRaidSharedRuntimeStatus.Entered,entered.Result);
            var loaded=await RuntimeLoad(f,entered,seq0++,seq1++);
            var moved=await f.Raids.SubmitRuntimeAsync(p[0],new LocalRaidSharedMoveInput(RuntimeFence(loaded.Runtime!,loaded.Run!),bossX,bossY,seq0++));
            Check.Equal(LocalRaidSharedRuntimeStatus.Moved,moved.Result);
            var bossReady=await RuntimeLoad(f,moved,seq0++,seq1++);
            var killed=await f.Raids.SubmitRuntimeAsync(p[0],new LocalRaidSharedMonsterDeathInput(RuntimeFence(bossReady.Runtime!,bossReady.Run!),bossReady.Run!.ActorFirst,seq0++));
            Check.Equal(LocalRaidSharedRuntimeStatus.MonsterDied,killed.Result);
            Check.True(killed.Run!.Cleared);
            var ret0=await f.Raids.SubmitRuntimeAsync(p[0],new LocalRaidSharedReturnInput(RuntimeFence(killed.Runtime!,killed.Run),seq0++));
            Check.Equal(LocalRaidSharedRuntimeStatus.Returned,ret0.Result);
            Check.True(ret0.Run!.Members.All(member=>member.Life==LocalRaidSharedMemberLife.Exited));
            var ret1=await f.Raids.SubmitRuntimeAsync(p[1],new LocalRaidSharedReturnInput(RuntimeFence(ret0.Runtime!,ret0.Run!),seq1++));
            Check.Equal(LocalRaidSharedRuntimeStatus.ReturnReplay,ret1.Result);
        }
    }
    private static async Task RuntimePendingSirocoTerminalRace()
    {
        var terminalSource=new SirocoTerminalRuntimeSource();
        await using var f=new Fixture(runtimeServices:terminalSource);
        f.Catalog.Rules=f.Catalog.Rules with {NormalEntryCosts=[new(501,1)]};
        var p=await Roster(f,3);
        await Assign(f,p[0],p[0],1);await Assign(f,p[0],p[1],1);await Assign(f,p[0],p[2],2);
        for(int n=0;n<p.Length;n++)p[n]=await f.Change(p[n],waiting:true);
        await RuntimeActivate(f,p[0]);
        var initial=(await f.Raids.ReadRuntimeAsync(p[0])).Runtime!;
        // Advance central runtime cleanly to Phase 2 (StageIndex = 1) with HP 226 = 500.
        terminalSource.Clock.Tick+=1000;
        var phase2Outcome=await f.Raids.AdvanceRuntimeClockAsync(initial.RaidId);
        Check.Equal(LocalRaidSharedRuntimeStatus.ClockAdvanced,phase2Outcome.Result);
        var rt=phase2Outcome.Runtime!;
        Check.Equal((byte)1,rt.Stage.Scope.StageIndex);
        Check.Equal(500,rt.Stage.Symbols[226]);
        // Party 1 enters 100000269 boss scene; Party 2 enters 100000270 boss scene.
        var sel1=await f.Raids.SubmitRuntimeAsync(p[0],new LocalRaidSharedSelectInput(rt.RaidId,rt.Generation,100000269,1));
        var ent1=await f.Raids.SubmitRuntimeAsync(p[0],new LocalRaidSharedEnterInput(RuntimeFence(sel1.Runtime!,sel1.Run!),2));
        var rdy1=await RuntimeLoad(f,ent1,3,1);
        var sel2=await f.Raids.SubmitRuntimeAsync(p[2],new LocalRaidSharedSelectInput(rdy1.Runtime!.RaidId,rdy1.Runtime.Generation,100000270,1));
        var ent2=await f.Raids.SubmitRuntimeAsync(p[2],new LocalRaidSharedEnterInput(RuntimeFence(sel2.Runtime!,sel2.Run!),2));
        var rdy2=await RuntimeLoad(f,ent2,3,1);
        Check.Equal(LocalDungeonPhase.Ready,rdy2.Runtime!.Runs[sel1.Run!.PartyId].Phase);
        Check.Equal(LocalDungeonPhase.Ready,rdy2.Run!.Phase);

        static LocalRaidSharedSirocoTerminalInput MakeTerminal(LocalRaidSharedRunFence fence,uint nativeId,ushort owner,ushort seq)
        {
            var body=new byte[74];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body,nativeId);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);
            return new(fence,nativeId,new(owner,body.ToImmutableArray()),seq);
        }
        var fence1=RuntimeFence(rdy2.Runtime,rdy2.Runtime.Runs[sel1.Run.PartyId]);
        // Malformed C39 while HP > 1 is still immediately rejected without buffering.
        var badBody=MakeTerminal(fence1,0x12345678U,p[0].Uid,4) with {NativeIdentity=999};
        var rejectedBad=await f.Raids.SubmitRuntimeAsync(p[0],badBody);
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,rejectedBad.Result);
        Check.True((await f.Raids.ReadRuntimeAsync(p[0])).Run!.PendingSirocoTerminal is null);

        // Early valid C39 arrives while 226 == 500 (> 1): buffered as PendingSirocoTerminal instead of stranding the raid.
        var earlyReport=MakeTerminal(fence1,0x12345678U,p[0].Uid,5);
        var buffered=await f.Raids.SubmitRuntimeAsync(p[0],earlyReport);
        Check.Equal(LocalRaidSharedRuntimeStatus.MonsterDied,buffered.Result);
        Check.True(buffered.Changed);
        Check.True(!buffered.Run!.Cleared&&buffered.Run.SourceQualifiedTerminal is null&&buffered.Run.PendingSirocoTerminal is not null);
        Check.True(!buffered.Runtime!.Stage.Cleared&&buffered.Runtime.Phase==LocalRaidSharedRuntimePhase.Running);

        // Same C39 body from teammate is idempotent DeathReplay; conflicting body while original reporter is Ready is rejected.
        var replaySame=await f.Raids.SubmitRuntimeAsync(p[1],earlyReport with {Sequence=2});
        Check.Equal(LocalRaidSharedRuntimeStatus.DeathReplay,replaySame.Result);
        var conflicting=MakeTerminal(fence1,0x87654321U,p[1].Uid,3);
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,(await f.Raids.SubmitRuntimeAsync(p[1],conflicting)).Result);

        // Non-terminal C654 lowering 226 to 200 (> 1) keeps the run open and preserves PendingSirocoTerminal.
        var fence2=RuntimeFence(buffered.Runtime,buffered.Runtime.Runs[sel2.Run!.PartyId]);
        var partialHp=await f.Raids.SubmitRuntimeAsync(p[2],new LocalRaidSharedSourceSymbolInput(fence2,226,200,0,4));
        Check.Equal(LocalRaidSharedRuntimeStatus.SourceSymbolApplied,partialHp.Result);
        Check.Equal(200,partialHp.Runtime!.Stage.Symbols[226]);
        Check.True(!partialHp.Runtime.Stage.Cleared&&partialHp.Runtime.Runs[sel1.Run.PartyId].PendingSirocoTerminal is not null);

        // Original reporter p[0] exits before 226 reaches 1; surviving teammate p[1] can now replace the pending terminal witness.
        var p0Left=await f.Raids.SubmitRuntimeAsync(p[0],new LocalRaidSharedReturnInput(fence1,6));
        Check.Equal(LocalRaidSharedRuntimeStatus.Returned,p0Left.Result);
        var replacementReport=MakeTerminal(fence1,0x87654321U,p[1].Uid,4);
        var rebound=await f.Raids.SubmitRuntimeAsync(p[1],replacementReport);
        Check.Equal(LocalRaidSharedRuntimeStatus.MonsterDied,rebound.Result);
        Check.Equal(p[1],rebound.Run!.PendingSirocoTerminal!.Reporter);

        // Final C654 lowers 226 to 1: automatically redeems PendingSirocoTerminal, clears phase 2, and credits both parties!
        var finalHp=await f.Raids.SubmitRuntimeAsync(p[2],new LocalRaidSharedSourceSymbolInput(fence2,226,1,0,5));
        Check.Equal(LocalRaidSharedRuntimeStatus.SourceSymbolApplied,finalHp.Result);
        Check.True(finalHp.Changed);
        var ended=finalHp.Runtime!;
        Check.Equal(LocalRaidSharedRuntimePhase.Ended,ended.Phase);
        Check.True(ended.Stage.Cleared&&ended.CompletedPhases.ContainsKey(1));
        Check.Equal(1,ended.Stage.Symbols[226]);
        Check.Equal(1,ended.Stage.Symbols[231]);
        var finalRun1=ended.Runs[sel1.Run.PartyId];
        var finalRun2=ended.Runs[sel2.Run.PartyId];
        Check.True(finalRun1.Cleared&&finalRun1.PendingSirocoTerminal is null&&finalRun1.SourceQualifiedTerminal is not null);
        Check.Equal(0x87654321U,finalRun1.SourceQualifiedTerminal!.NativeIdentity);
        Check.True(!finalRun2.Cleared);
        Check.Equal(1U,ended.Participation.Clears(p[1].Uid,1,false));
        Check.Equal(1U,ended.Participation.Clears(p[2].Uid,1,false));
        Check.Equal(LocalRaidSharedClearBasis.SourceQualifiedSirocoTerminal,ended.Participation.ClearEvidence[new(ended.Stage.Scope.PhaseGeneration,finalRun1.RunId)].Basis);
        Check.Equal(LocalRaidSharedClearBasis.SharedSirocoFinalParticipationV1,ended.Participation.ClearEvidence[new(ended.Stage.Scope.PhaseGeneration,finalRun2.RunId)].Basis);
    }
    private static async Task RuntimeRetryAndMovement()
    {
        var setup=await RuntimeSetup(2,2);await using var f=setup.F;var p=setup.P;
        setup.Source.RetrySeconds=90;
        await RuntimeActivate(f,p[0]);
        var r=(await f.Raids.ReadRuntimeAsync(p[0])).Runtime!;
        var selected=await f.Raids.SubmitRuntimeAsync(p[0],new LocalRaidSharedSelectInput(r.RaidId,r.Generation,101,1));
        Check.Equal(LocalRaidSharedRuntimeStatus.Selected,selected.Result);
        var memory=new RaidPreyBattleClearFixture.Memory();
        var towns=new SyntheticRaidTowns();
        var entryExec=new LocalEntryExecutor(memory,null!,towns,null,null,f.Catalog);
        var sharedExec=new LocalRaidSharedPlayerExecutor(memory,memory,f.Raids,new SeedOrInnerExecutor(entryExec),towns,f.Catalog);
        await using var peerSession=new GameSession(8,sharedExec);
        var peerAccount=p[1].Session.Snapshot.Get<LocalAccountSnapshot>()! with {OwnerGuid=peerSession.Id};
        var peerAssets=new LocalAssetsSnapshot(peerSession.Id,1,p[1].Uid,peerAccount.Selected!.Revision,[]);
        memory.Account=peerAccount;memory.Assets=peerAssets;
        var peerIdentity=p[1] with {Session=peerSession,OwnerGuid=peerSession.Id};
        f.Participants.Players[peerSession]=peerIdentity;
        var raidState=new LocalRaidState(peerSession.Id,1,peerIdentity.Uid,1,r.RaidId,1,6,LocalRaidMode.Normal,LocalRaidPhase.Running,[82],2,p[0].Uid,[p[0].Uid,peerIdentity.Uid],f.Catalog.Rules.SourceHash){GroupNumber=1};
        var selectingDungeon=new LocalDungeonState(peerSession.Id,1,peerIdentity.Uid,LocalDungeonPhase.Selecting,0,[],selected.Run!.Prepared.Layout){RunId=selected.Run.RunId};
        var activeProj=new LocalRaidSharedPlayerProjection(peerIdentity,selected.SharedVersion,selected.Runtime,selected.Run,selected.Raid,selected.Party);
        await peerSession.SubmitAsync(new SeedModules([peerAccount,peerAssets,new LocalChannelState(LocalChannelKind.Siroco,true,new(83,2,900,260,5)){SelectionGeneration=1,LastTransition=new(peerIdentity.Uid,new(83,1,820,200,5),new(83,2,900,260,5),false)},raidState,selectingDungeon,activeProj]));
        var selectingMove=(LocalEntryOutcome)(await peerSession.SubmitAsync(new LocalPositionCommand(905,262,1))).Outcome!;
        Check.Equal(LocalEntryStatus.RaidMovementObserved,selectingMove.Status);
        await peerSession.SubmitAsync(new SeedModules([new LocalChannelState(LocalChannelKind.Siroco,true,new(83,2,900,260,5)){SelectionGeneration=1,LastTransition=null},LocalDungeonState.Empty]));
        var transitionMove=(LocalEntryOutcome)(await peerSession.SubmitAsync(new LocalPositionCommand(820,200,1))).Outcome!;
        Check.Equal(LocalEntryStatus.RaidMovementObserved,transitionMove.Status);
        var loadingDungeon=selectingDungeon with {Phase=LocalDungeonPhase.Loading};
        await peerSession.SubmitAsync(new SeedModules([new LocalChannelState(LocalChannelKind.Siroco,true,new(83,2,900,260,5)){SelectionGeneration=1},loadingDungeon]));
        var inFlight=(LocalEntryOutcome)(await peerSession.SubmitAsync(new LocalPositionCommand(905,262,1))).Outcome!;
        Check.Equal(LocalEntryStatus.DungeonMotionObserved,inFlight.Status);
        var recovery=LocalRaidSharedTownRecovery.Create(activeProj,loadingDungeon.RunId,peerAccount.Selected!.Revision,new(83,2,900,260,5));
        await peerSession.SubmitAsync(new SeedModules([new LocalChannelState(LocalChannelKind.Siroco,true,new(83,2,900,260,5)){SelectionGeneration=1},LocalDungeonState.Empty,recovery]));
        Check.Equal(LocalEntryStatus.RaidMovementObserved,((LocalEntryOutcome)(await peerSession.SubmitAsync(new LocalPositionCommand(902,261,1))).Outcome!).Status);
        var confirmed=(LocalTownRecoveryOutcome)(await peerSession.SubmitAsync(new LocalTownRecoveryConfirmedCommand())).Outcome!;
        Check.True(confirmed.Restored&&confirmed.SharedRaidRecovery!.Restored&&confirmed.SharedRaidRecovery.Current(peerSession.Id,peerSession.Snapshot));
        var secondMove=(LocalEntryOutcome)(await peerSession.SubmitAsync(new LocalPositionCommand(904,261,1))).Outcome!;
        Check.Equal(LocalEntryStatus.RaidMovementObserved,secondMove.Status);
        Check.True(secondMove.SharedRaidReturnRecovery is null&&peerSession.Snapshot.Get<LocalRaidSharedTownRecovery>()!.Restored);
        f.Participants.Players.Remove(peerSession);f.Participants.Players[p[1].Session]=p[1];
        var entered=await f.Raids.SubmitRuntimeAsync(p[0],new LocalRaidSharedEnterInput(RuntimeFence(selected.Runtime!,selected.Run!),2));
        Check.Equal(LocalRaidSharedRuntimeStatus.Entered,entered.Result);
        var loaded=await RuntimeLoad(f,entered,3,1);
        var left=await f.Raids.SubmitRuntimeAsync(p[0],new LocalRaidSharedReturnInput(RuntimeFence(loaded.Runtime!,loaded.Run!),4));
        Check.Equal(LocalRaidSharedRuntimeStatus.Returned,left.Result);
        var leftPeer=await f.Raids.SubmitRuntimeAsync(p[1],new LocalRaidSharedReturnInput(RuntimeFence(left.Runtime!,left.Run!),2));
        Check.Equal(LocalRaidSharedRuntimeStatus.Returned,leftPeer.Result);
        var blocked=await f.Raids.SubmitRuntimeAsync(p[0],new LocalRaidSharedSelectInput(r.RaidId,r.Generation,101,5));
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,blocked.Result);
        Check.Equal("A party member is still under source dungeon retry cooldown",blocked.Reason);
        setup.Source.Clock.Tick+=90_000;
        var allowed=await f.Raids.SubmitRuntimeAsync(p[0],new LocalRaidSharedSelectInput(r.RaidId,r.Generation,101,6));
        Check.Equal(LocalRaidSharedRuntimeStatus.Selected,allowed.Result);
    }
    private static async Task RuntimeSharedModuleClearExit(bool phaseClear)
    {
        var source=new RuntimeSource{RetrySeconds=90,CompletePhaseOnClear=phaseClear};
        await using var f=new Fixture(runtimeServices:source);
        f.Catalog.Rules=f.Catalog.Rules with {NormalEntryCosts=[new(501,1)]};
        var memory=new RaidPreyBattleClearFixture.Memory();
        var towns=new SyntheticRaidTowns();
        var entryExec=new LocalEntryExecutor(memory,null!,towns,null,null,f.Catalog);
        var sharedExec=new LocalRaidSharedPlayerExecutor(memory,memory,f.Raids,
            new LocalRaidExecutor(memory,f.Catalog,new SeedOrInnerExecutor(entryExec),null,f.Raids),towns,f.Catalog);
        await using var session=new GameSession(8,sharedExec);
        var character=new LocalCharacter(101,0,"LEADER",2,100,0,0,new(ImmutableDictionary<string,long>.Empty.Add("hp_max",100).Add("mp_max",80)),83,1,820,200,5,0,new('A',64))
            {Gameplay=new([],new(0,0,0,1,156,156,0,100,80),LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(8935,1)},true)};
        var account=new LocalAccountSnapshot("cloud:1",session.Id,1,LocalEntryPhase.TownReady,[character],character);
        var assets=new LocalAssetsSnapshot(session.Id,1,101,0,[]);
        memory.Account=account;memory.Assets=assets;
        var channel=new LocalChannelState(LocalChannelKind.Siroco,true,f.Catalog.Rules.WaitingPoint){SelectionGeneration=1};
        await session.SubmitAsync(new SeedModules([account,assets,channel,LocalDungeonState.Empty]));
        var leader=new LocalPlayerIdentity(session,account.Account,session.Id,1,101,1,67,67,1);
        f.Participants.Players[session]=leader;
        await session.SubmitAsync(new SeedModules([channel with {Position=f.Catalog.Rules.RecruitingPoint}]));
        await session.SubmitAsync(new LocalRaidCreateCommand(6,[82],0,0,0,7));
        await Assign(f,leader,leader,1);
        await session.SubmitAsync(new SeedModules([channel]));
        await RuntimeActivate(f,leader);
        var loaded=await RuntimeLoad(f,await RuntimeEnter(f,leader),3,1);
        var moved=await f.Raids.SubmitRuntimeAsync(leader,new LocalRaidSharedMoveInput(RuntimeFence(loaded.Runtime!,loaded.Run!),1,0,4));
        var ready=await RuntimeLoad(f,moved,5,1);
        await session.SubmitAsync(new LocalRaidSharedSyncCommand());
        var cleared=await f.Raids.SubmitRuntimeAsync(leader,new LocalRaidSharedMonsterDeathInput(RuntimeFence(ready.Runtime!,ready.Run!),ready.Run!.ActorFirst,6));
        Check.True(cleared.Run!.Cleared&&cleared.Run.ClearedAtTick==source.Clock.Tick);
        await session.SubmitAsync(new LocalRaidSharedSyncCommand());
        await using var players=new Serve100.Host.LocalPlayerConnections(4);
        await using var delivery=new Serve100.Host.LocalRaidRecruitDelivery(players,f.Raids,new DummyLifecycle());
        var module=new Serve100.Host.LocalRaidSharedModule(f.Raids,delivery,
            new(f.Raids,memory,memory,new SyntheticSharedAdmissionStore(),4),
            new(f.Raids,memory,memory,4));
        var dummyHandler=new DummyFrameHandler();
        var innerRoutes=new ushort[]{15,72,117}.Select(op=>new KeyValuePair<Serve100.Protocol.RouteKey,Serve100.Host.IFrameHandler>(
            new(Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ClientToServer,1,op),dummyHandler));
        var routes=module.Routes(innerRoutes).ToDictionary(pair=>pair.Key,pair=>pair.Value);
        var frames=new List<Serve100.Protocol.WirePacket>();
        var ctx=new Serve100.Host.RouteContext(session,(raw,_)=>{frames.Add(Serve100.Protocol.PacketCodec.Decode(raw,Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        byte[] bossBody=new byte[39];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bossBody,leader.Uid);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bossBody.AsSpan(2),cleared.Run.ActorFirst);
        var bossPacket=Serve100.Protocol.PacketCodec.Decode(Serve100.Protocol.PacketCodec.EncodeGame(Serve100.Protocol.PacketDirection.ClientToServer,1,117,20,bossBody),Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ClientToServer);
        await routes[new(Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ClientToServer,1,117)].HandleAsync(bossPacket,ctx,default);
        Check.Equal((ushort)115,frames.Single().Opcode);
        if(phaseClear)
        {
            Check.True(LocalRaidSharedSettlementGate.Pending(cleared.Runtime!));
            Check.True(!session.Snapshot.Get<LocalRaidSharedPlayerProjection>()!.Run!.DeadActors.Contains(cleared.Run.ActorFirst));
            Check.Bytes(Serve100.Protocol.LocalDungeonSettlementPackets.ObjectConfirmed(cleared.Run.ActorFirst),frames.Single().Body);
            frames.Clear();
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bossBody.AsSpan(2),checked((ushort)(cleared.Run.ActorFirst+1)));
            var unknown=Serve100.Protocol.PacketCodec.Decode(Serve100.Protocol.PacketCodec.EncodeGame(Serve100.Protocol.PacketDirection.ClientToServer,1,117,21,bossBody),Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ClientToServer);
            await routes[new(Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ClientToServer,1,117)].HandleAsync(unknown,ctx,default);
            Check.Bytes(Serve100.Protocol.LocalDungeonSettlementPackets.ConfirmationRejected(),frames.Single().Body);
            Check.True(ReferenceEquals(cleared.Runtime,f.Raids.Snapshot.Runtimes[cleared.Runtime!.RaidId]));
            var view=session.Snapshot.Get<LocalRaidSharedPlayerProjection>()!;
            var pending=cleared.Runtime!;
            var request=new LocalRaidRewardCompletionRequest(pending,0);
            var catalog=new RaidSyntheticRewardCatalog(pending.Reservation.Program);
            using var write=new RewardWrite(LocalRaidRewardRules.Complete(request,catalog));
            var settled=await f.Raids.ConfirmRuntimeRewardAsync(pending.RaidId,LocalRaidSharedCommittedReward.Commit(request,catalog,write));
            Check.True(view.CanAcknowledgePendingObject(settled.Runtime,cleared.Run.ActorFirst));
            Check.True(!(view with {Run=view.Run! with {RoomGeneration=view.Run.RoomGeneration+1}})
                .CanAcknowledgePendingObject(settled.Runtime,cleared.Run.ActorFirst));
            return;
        }
        Check.Bytes(Serve100.Protocol.LocalDungeonSettlementPackets.BossConfirmed(cleared.Run.ActorFirst),frames.Single().Body);
        frames.Clear();
        var exitPacket=Serve100.Protocol.PacketCodec.Decode(Serve100.Protocol.PacketCodec.EncodeGame(Serve100.Protocol.PacketDirection.ClientToServer,1,72,21,[1,0]),Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ClientToServer);
        await routes[new(Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ClientToServer,1,72)].HandleAsync(exitPacket,ctx,default);
        Check.Equal((ushort)72,frames.Single().Opcode);
        Check.Bytes(Serve100.Protocol.LocalDungeonSettlementPackets.Exit(1,0),frames.Single().Body);
        var afterClearExit=await f.Raids.ReadRuntimeAsync(leader);
        Check.Equal(LocalRaidSharedMemberLife.Exited,afterClearExit.Run!.Members.Single().Life);
        await session.SubmitAsync(new LocalRaidSharedForwardCommand(new LocalRaidSharedSelectInput(afterClearExit.Runtime!.RaidId,afterClearExit.Runtime.Generation,101,30)));
        var sel2=await f.Raids.ReadRuntimeAsync(leader);
        await session.SubmitAsync(new LocalRaidSharedForwardCommand(new LocalRaidSharedEnterInput(RuntimeFence(sel2.Runtime!,sel2.Run!),31)));
        var ent2=await f.Raids.ReadRuntimeAsync(leader);
        await session.SubmitAsync(new LocalRaidSharedForwardCommand(new LocalRaidSharedLoadedInput(RuntimeFence(ent2.Runtime!,ent2.Run!),32)));
        var load2=await f.Raids.ReadRuntimeAsync(leader);
        await session.SubmitAsync(new LocalRaidSharedForwardCommand(new LocalRaidSharedReturnInput(RuntimeFence(load2.Runtime!,load2.Run!),33)));
        await session.SubmitAsync(new LocalRaidSharedSyncCommand());
        frames.Clear();
        byte[] selectBody=new byte[6];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(selectBody,101);
        var selectPacket=Serve100.Protocol.PacketCodec.Decode(Serve100.Protocol.PacketCodec.EncodeGame(Serve100.Protocol.PacketDirection.ClientToServer,1,15,34,selectBody),Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ClientToServer);
        await routes[new(Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ClientToServer,1,15)].HandleAsync(selectPacket,ctx,default);
        Check.Equal(2,frames.Count);
        Check.Equal((ushort)15,frames[0].Opcode);
        Check.Equal((ushort)Serve100.Protocol.LocalServerNoticePackets.Opcode,frames[1].Opcode);
        Check.Bytes(Serve100.Protocol.LocalServerNoticePackets.Announcement("队伍中有成员处于该地下城的再次入场冷却时间内。"),frames[1].Body);
    }
    private static async Task RuntimeAllyRevival()
    {
        var source=new RuntimeSource();
        await using var f=new Fixture(runtimeServices:source);
        f.Catalog.Rules=f.Catalog.Rules with {NormalEntryCosts=[new(501,1)]};
        var store=new MultiAccountMemoryStore();
        var towns=new SyntheticRaidTowns();
        await using var players=new Serve100.Host.LocalPlayerConnections(8);
        await using var delivery=new Serve100.Host.LocalRaidRecruitDelivery(players,f.Raids,new DummyLifecycle());
        var sessions=new List<GameSession>();
        var identities=new LocalPlayerIdentity[2];
        var sentFrames=new[]{new List<Serve100.Protocol.WirePacket>(),new List<Serve100.Protocol.WirePacket>()};
        try
        {
            for(int i=0;i<2;i++)
            {
                int idx=i;
                var entryExec=new LocalEntryExecutor(store,null!,towns,null,null,f.Catalog);
                var sharedExec=new LocalRaidSharedPlayerExecutor(store,store,f.Raids,
                    new LocalRaidExecutor(store,f.Catalog,new SeedOrInnerExecutor(entryExec),null,f.Raids),towns,f.Catalog);
                var session=new GameSession(16,sharedExec);sessions.Add(session);
                ushort uid=checked((ushort)(201+i));
                var stats=new LocalCharacterStats(new[]{"hp_max","mp_max","strength","vitality","intelligence","spirit",
                    "fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit",
                    "hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"}
                    .ToImmutableDictionary(k=>k,k=>k=="hp_max"?100L:k=="mp_max"?80L:0L));
                var character=new LocalCharacter(uid,0,"ALLY"+i,2,100,0,0,stats,83,1,820,200,5,0,new('A',64))
                    {Gameplay=new([],new(0,0,0,1,156,156,0,i==0?75U:100U,i==0?60U:80U),LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(8935,1)},true)};
                var account=new LocalAccountSnapshot("cloud:"+(301+i),session.Id,1,LocalEntryPhase.TownReady,[character],character);
                var assets=new LocalAssetsSnapshot(session.Id,1,uid,0,[]){Coin=3};
                store.Put(account,assets);
                var recruitingChannel=new LocalChannelState(LocalChannelKind.Siroco,true,f.Catalog.Rules.RecruitingPoint){SelectionGeneration=1};
                await session.SubmitAsync(new SeedModules([account,assets,recruitingChannel,LocalDungeonState.Empty]));
                players.Register(session);
                var binding=players.BindAuthenticated(session,Serve100.Protocol.TransportKind.Game,account.Account,67,
                    (raw,guard,_)=>
                    {
                        if(guard?.Invoke()==false)throw new Serve100.Host.LocalPlayerProjectionStaleException();
                        lock(sentFrames[idx])sentFrames[idx].Add(Serve100.Protocol.PacketCodec.Decode(raw,Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ServerToClient));
                        return ValueTask.CompletedTask;
                    },()=>{});
                players.Admit(binding);
                Check.True(players.TryGetIdentity(session,out identities[i]));
                f.Participants.Players[session]=identities[i];
            }
            await sessions[0].SubmitAsync(new LocalRaidCreateCommand(6,[82],0,0,0,7));
            await sessions[1].SubmitAsync(new LocalRaidApplyCommand(identities[0].Uid,0,0));
            await sessions[0].SubmitAsync(new LocalRaidApproveCommand(identities[1].Uid));
            await Assign(f,identities[0],identities[0],1);
            await Assign(f,identities[0],identities[1],1);
            for(int i=0;i<2;i++)
            {
                await sessions[i].SubmitAsync(new SeedModules([new LocalChannelState(LocalChannelKind.Siroco,true,f.Catalog.Rules.WaitingPoint){SelectionGeneration=1}]));
                players.TryGetIdentity(sessions[i],out identities[i]);
                f.Participants.Players[sessions[i]]=identities[i];
            }
            await RuntimeActivate(f,identities[0]);
            var entered=await RuntimeEnter(f,identities[0],1);
            var loaded=await RuntimeLoad(f,entered,3,1);
            var moved=await f.Raids.SubmitRuntimeAsync(identities[0],new LocalRaidSharedMoveInput(RuntimeFence(loaded.Runtime!,loaded.Run!),1,0,4));
            var ready=await RuntimeLoad(f,moved,5,2);

            var module=new Serve100.Host.LocalRaidSharedModule(f.Raids,delivery,
                new(f.Raids,store,store,new SyntheticSharedAdmissionStore(),4),
                new(f.Raids,store,store,4));
            var wrappedDelivery=delivery.Routes(module.Routes(new ushort[]{39,40,41}.Select(op=>new KeyValuePair<Serve100.Protocol.RouteKey,Serve100.Host.IFrameHandler>(
                new(Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ClientToServer,1,op),new DummyFrameHandler()))))
                .ToDictionary(pair=>pair.Key.Opcode,pair=>pair.Value);

            var directReplies=new[]{new List<Serve100.Protocol.WirePacket>(),new List<Serve100.Protocol.WirePacket>()};
            Serve100.Host.RouteContext RouteCtx(int idx)=>new(sessions[idx],
                (raw,_)=>{directReplies[idx].Add(Serve100.Protocol.PacketCodec.Decode(raw,Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
                (_,_)=>ValueTask.CompletedTask){ChannelId=67,NativeChannelInformation=true,NativePartyNotices=true,NativeTownProfile140=true};

            // Prime delivery receipts in the loaded boss room for both peers.
            for(int i=0;i<2;i++)
            {
                var syncPkt=Serve100.Protocol.PacketCodec.Decode(Serve100.Protocol.PacketCodec.EncodeGame(Serve100.Protocol.PacketDirection.ClientToServer,1,41,10,[0,0]),Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ClientToServer);
                await wrappedDelivery[41].HandleAsync(syncPkt,RouteCtx(i),default);
                directReplies[i].Clear();
            }
            for(int t=0;t<40&&(!HasOpcode(sentFrames[0],37)||!HasOpcode(sentFrames[1],37));t++)await Task.Delay(10);
            lock(sentFrames[0])sentFrames[0].Clear();lock(sentFrames[1])sentFrames[1].Clear();

            // Teammate 1 dies via C40; sync sets their durable HP to 0.
            byte[] deathBody=new byte[6];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(deathBody.AsSpan(4),identities[1].Uid);
            var deathPkt=Serve100.Protocol.PacketCodec.Decode(Serve100.Protocol.PacketCodec.EncodeGame(Serve100.Protocol.PacketDirection.ClientToServer,1,40,11,deathBody),Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ClientToServer);
            await wrappedDelivery[40].HandleAsync(deathPkt,RouteCtx(1),default);
            Check.Equal(0U,(await store.ReadLocalEntryAsync(sessions[1].Id,1,default)).Selected!.Gameplay.Progression.Hp);

            // Living target or unknown target must be rejected without spending any coin.
            foreach(ushort invalidTarget in new ushort[]{identities[0].Uid,999})
            {
                directReplies[0].Clear();
                byte[] badBody=new byte[2];System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(badBody,invalidTarget);
                var badPkt=Serve100.Protocol.PacketCodec.Decode(Serve100.Protocol.PacketCodec.EncodeGame(Serve100.Protocol.PacketDirection.ClientToServer,1,41,12,badBody),Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ClientToServer);
                await wrappedDelivery[41].HandleAsync(badPkt,RouteCtx(0),default);
                Check.Bytes(Serve100.Protocol.LocalRevivalPackets.Rejected(),directReplies[0].Single(p=>p.Class==1&&p.Opcode==41).Body);
            }
            Check.Equal(3L,(await store.ReadAssetsAsync(await store.ReadLocalEntryAsync(sessions[0].Id,1,default),default)).Coin);

            // Competing reservation while another member's pending claim is open is rejected.
            var currentRead=await f.Raids.ReadRuntimeAsync(identities[0]);
            var manualClaim=await f.Raids.ReserveRevivalAsync(identities[0],RuntimeFence(currentRead.Runtime!,currentRead.Run!),identities[1].Uid,Guid.NewGuid());
            Check.Equal(LocalRaidSharedRuntimeStatus.RevivalReserved,manualClaim.Result);
            var competing=await f.Raids.ReserveRevivalAsync(identities[1],RuntimeFence(manualClaim.Runtime!,manualClaim.Run!),identities[1].Uid,Guid.NewGuid());
            Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,competing.Result);
            await f.Raids.AbortRevivalAsync(manualClaim.RevivalClaim!.ClaimId,LocalRaidSharedRevivalRollback.Uncommitted(manualClaim.RevivalClaim),default);

            // Living payer 0 (HP=75/100, MP=60/80, Coin=3) revives dead teammate 1 via C41.
            directReplies[0].Clear();lock(sentFrames[0])sentFrames[0].Clear();lock(sentFrames[1])sentFrames[1].Clear();
            byte[] reviveBody=new byte[2];System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(reviveBody,identities[1].Uid);
            var revivePkt=Serve100.Protocol.PacketCodec.Decode(Serve100.Protocol.PacketCodec.EncodeGame(Serve100.Protocol.PacketDirection.ClientToServer,1,41,15,reviveBody),Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ClientToServer);
            await wrappedDelivery[41].HandleAsync(revivePkt,RouteCtx(0),default);

            Check.Bytes(Serve100.Protocol.LocalRevivalPackets.Accepted(identities[1].Uid),directReplies[0].Single(p=>p.Class==1&&p.Opcode==41).Body);
            Check.Bytes(Serve100.Protocol.LocalRevivalPackets.Coin(2),directReplies[0].Single(p=>p.Class==0&&p.Opcode==14).Body);

            var payerDurable=await store.ReadLocalEntryAsync(sessions[0].Id,1,default);
            var payerStock=await store.ReadAssetsAsync(payerDurable,default);
            Check.Equal(2L,payerStock.Coin);
            Check.Equal(75U,payerDurable.Selected!.Gameplay.Progression.Hp);
            Check.Equal(60U,payerDurable.Selected.Gameplay.Progression.Mp);
            Check.True(payerStock.Receipts.Values.Any(r=>r.Result==LocalRaidSharedRevivalRules.AllyResult));

            // Both room members receive N32 State(target.Uid, true) and target restores durable HP/MP in its own queue.
            byte[] expectedN32=Serve100.Protocol.LocalRevivalPackets.State(identities[1].Uid,true);
            for(int t=0;t<60&&(!HasFrame(sentFrames[0],32,expectedN32)||!HasFrame(sentFrames[1],32,expectedN32));t++)await Task.Delay(10);
            Check.True(HasFrame(sentFrames[0],32,expectedN32)&&HasFrame(sentFrames[1],32,expectedN32));

            var targetDurable=await store.ReadLocalEntryAsync(sessions[1].Id,1,default);
            var targetStock=await store.ReadAssetsAsync(targetDurable,default);
            Check.Equal(3L,targetStock.Coin);
            Check.Equal(100U,targetDurable.Selected!.Gameplay.Progression.Hp);
            Check.Equal(80U,targetDurable.Selected.Gameplay.Progression.Mp);

            var budget=(await f.Raids.ReadRuntimeAsync(identities[0])).Run!.RevivalBudget!;
            Check.Equal(1,budget.Used);Check.Equal(0,budget.Pending);

            // Duplicate C41 on the same death cycle replies Rejected without spending a second coin.
            directReplies[0].Clear();
            var replayPkt=Serve100.Protocol.PacketCodec.Decode(Serve100.Protocol.PacketCodec.EncodeGame(Serve100.Protocol.PacketDirection.ClientToServer,1,41,16,reviveBody),Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ClientToServer);
            await wrappedDelivery[41].HandleAsync(replayPkt,RouteCtx(0),default);
            Check.Bytes(Serve100.Protocol.LocalRevivalPackets.Rejected(),directReplies[0].Single(p=>p.Class==1&&p.Opcode==41).Body);
            Check.Equal(2L,(await store.ReadAssetsAsync(await store.ReadLocalEntryAsync(sessions[0].Id,1,default),default)).Coin);

            // Revived teammate 1 can immediately report boss death C39 in the shared room.
            ushort bossActor=(await f.Raids.ReadRuntimeAsync(identities[1])).Run!.ActorFirst;
            byte[] killBody=new byte[74];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(killBody,bossActor);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(killBody.AsSpan(4),identities[1].Uid);
            var killPkt=Serve100.Protocol.PacketCodec.Decode(Serve100.Protocol.PacketCodec.EncodeGame(Serve100.Protocol.PacketDirection.ClientToServer,1,39,17,killBody),Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ClientToServer);
            await wrappedDelivery[39].HandleAsync(killPkt,RouteCtx(1),default);
            Check.True((await f.Raids.ReadRuntimeAsync(identities[1])).Run!.Cleared);
        }
        finally
        {
            foreach(var s in sessions)await s.DisposeAsync();
        }
        static bool HasOpcode(List<Serve100.Protocol.WirePacket> list,ushort op){lock(list)return list.Any(p=>p.Class==0&&p.Opcode==op);}
        static bool HasFrame(List<Serve100.Protocol.WirePacket> list,ushort op,byte[] body){lock(list)return list.Any(p=>p.Class==0&&p.Opcode==op&&p.Body.AsSpan().SequenceEqual(body));}
    }

    private static async Task RuntimeRewardsModuleBatchAndSettlementGate(LocalDungeonPhase dungeonPhase,int stageRewardCount,string? expectedNotice)
    {
        var cleared=await ClearedRewardFixture();
        await using var f=cleared.F;
        var leaderIdentity=cleared.Players[0];
        var pendingRuntime=f.Raids.Snapshot.Runtimes[cleared.Runtime.RaidId];
        Check.True(LocalRaidSharedSettlementGate.Pending(pendingRuntime));

        var store=new SyntheticRewardClaimStore();
        await using var players=new Serve100.Host.LocalPlayerConnections(4);
        await using var delivery=new Serve100.Host.LocalRaidRecruitDelivery(players,f.Raids,new DummyLifecycle());
        var claimExec=new LocalRaidRewardClaimExecutor(store,store,store,new SeedOrInnerExecutor(new FoundationExecutor()));
        await using var claimSession=new GameSession(16,claimExec);
        var stats=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty.Add("hp_max",100).Add("mp_max",80).Add("inventory_limit",100000));
        var character=new LocalCharacter(leaderIdentity.Uid,0,"REWARDER",2,100,0,0,stats,83,1,820,200,5,0,new('A',64))
            {Gameplay=new([],new(0,0,0,1,156,156,0,100,80),LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(8935,1)},true)};
        var account=new LocalAccountSnapshot(leaderIdentity.Account,claimSession.Id,1,LocalEntryPhase.TownReady,[character],character);
        var assets=new LocalAssetsSnapshot(claimSession.Id,1,character.Id,0,[]);
        store.Account=account;store.Assets=assets;
        await claimSession.SubmitAsync(new SeedModules([account,assets,new LocalChannelState(LocalChannelKind.Siroco,true,f.Catalog.Rules.RecruitingPoint){SelectionGeneration=1}]));
        var empty=await claimSession.SubmitAsync(new LocalRaidRewardClaimNextCommand());
        Check.Equal(LocalRaidRewardClaimStatus.None,((LocalRaidRewardClaimOutcome)empty.Outcome!).Result);
        Check.Equal(0,store.AssetReads);
        Check.Equal(0,store.PageReads);

        // Rebind participant session to claimSession on a pending-settlement runtime to verify gate bypass.
        var catalog=new RaidSyntheticRewardCatalog(pendingRuntime.Reservation.Program);
        var completion0=LocalRaidRewardRules.Complete(new(pendingRuntime,0),catalog);
        var reboundRaid=pendingRuntime.Reservation.Raid with {Members=pendingRuntime.Reservation.Raid.Members.SetItem(0,
            pendingRuntime.Reservation.Raid.Members[0] with {Identity=leaderIdentity with {Session=claimSession,OwnerGuid=claimSession.Id}})};
        var gateCatalog=new Catalog();
        var gateParticipants=new Participants();
        gateParticipants.Players[claimSession]=reboundRaid.Members[0].Identity;
        await using var gateRaids=new LocalRaidRecruiting(gateCatalog,gateParticipants,8,8);
        await using var gateDelivery=new Serve100.Host.LocalRaidRecruitDelivery(players,f.Raids,new DummyLifecycle());

        // First verify HasPendingSettlement directly on the real cleared runtime's leader session.
        Check.True(gateDelivery.HasPendingSettlement(leaderIdentity.Session));
        var rewardsModule=new Serve100.Host.LocalRaidRewardsModule(gateDelivery);
        var route=rewardsModule.Routes([new KeyValuePair<Serve100.Protocol.RouteKey,Serve100.Host.IFrameHandler>(
            new(Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ClientToServer,1,35),new DummyFrameHandler())]).Single().Value;

        // Put leaderIdentity.Session into TownReady and send C35 while SettlementGate is pending: must not throttle next packet!
        var leaderAcc=leaderIdentity.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        await leaderIdentity.Session.SubmitAsync(new Seed(leaderAcc,new(LocalChannelKind.Siroco,true,f.Catalog.Rules.RecruitingPoint){SelectionGeneration=1}));
        var leaderFrames=new List<Serve100.Protocol.WirePacket>();
        var leaderCtx=new Serve100.Host.RouteContext(leaderIdentity.Session,(raw,_)=>{leaderFrames.Add(Serve100.Protocol.PacketCodec.Decode(raw,Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var c35=Serve100.Protocol.PacketCodec.Decode(Serve100.Protocol.PacketCodec.EncodeGame(Serve100.Protocol.PacketDirection.ClientToServer,1,35,1,[]),Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ClientToServer);
        await route.HandleAsync(c35,leaderCtx,default);
        Check.Equal(0,leaderFrames.Count);

        // Settle the runtime so HasPendingSettlement becomes false.
        using var settleWrite=new SyntheticRewardCompletionWrite(completion0);
        var rewardProof=LocalRaidSharedCommittedReward.Commit(new(pendingRuntime,0),catalog,settleWrite);
        await f.Raids.ConfirmRuntimeRewardAsync(pendingRuntime.RaidId,rewardProof);
        Check.True(!gateDelivery.HasPendingSettlement(leaderIdentity.Session));

        // Exercise ordinary dungeon actions with earlier entitlements belonging to this same player.
        if(dungeonPhase!=LocalDungeonPhase.Idle)
            await claimSession.SubmitAsync(new SeedModules([new LocalChannelState(LocalChannelKind.Town,true,null),
                new LocalDungeonState(account.OwnerGuid,account.Epoch,character.Id,dungeonPhase,2,[3U]){RunId=Guid.NewGuid()}]));
        var clearedSecond=await ClearedRewardFixture();
        await using var fSecond=clearedSecond.F;
        var pendingSecond=fSecond.Raids.Snapshot.Runtimes[clearedSecond.Runtime.RaidId];
        var completion1=LocalRaidRewardRules.Complete(new(pendingSecond,0),new RaidSyntheticRewardCatalog(pendingSecond.Reservation.Program));
        var orderedCompletions=new[]{completion0,completion1}.OrderBy(c=>c.RaidId.ToString("N"),StringComparer.Ordinal).ToArray();
        foreach(var comp in orderedCompletions.Take(stageRewardCount))
            store.Entitlements.Add(new(comp.RaidId,account.Account,character.Id,[comp],ImmutableHashSet<byte>.Empty));
        foreach(var comp in orderedCompletions.Skip(stageRewardCount))
        {
            var ticket=LocalGiftBoxRules.Grant(RaidSyntheticRewardCatalog.RewardTemplate(501),1,comp.CompletedAt);
            store.Entitlements.Add(new(comp.RaidId,account.Account,character.Id,[],ImmutableHashSet<byte>.Empty)
                {Retry=new([ticket],new(),[]),RetryManifest="synthetic failed attempt"});
        }

        var claimFrames=new List<Serve100.Protocol.WirePacket>();
        var recorded=new List<string>();
        var claimCtx=new Serve100.Host.RouteContext(claimSession,
            (raw,_)=>{claimFrames.Add(Serve100.Protocol.PacketCodec.Decode(raw,Serve100.Protocol.TransportKind.Game,Serve100.Protocol.PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (kind,_)=>{recorded.Add(kind);return ValueTask.CompletedTask;});
        await route.HandleAsync(c35,claimCtx,default);

        Check.Equal(2,recorded.Count(k=>k=="RaidRewardClaimed"));
        Check.Equal(2,store.Commits);
        Check.Equal(2,store.Assets.Receipts.Count);
        Check.True(!store.Entitlements.Any(LocalRaidRewardRules.HasPending));
        var bag=claimFrames.Single(p=>p.Class==0&&p.Opcode==13&&p.Body[0]==0);
        Check.Bytes(Serve100.Host.LocalAssetsModule.BagPacket(store.Assets),bag.Body);
        var announcements=claimFrames.Where(p=>p.Class==0&&p.Opcode==Serve100.Protocol.LocalServerNoticePackets.Opcode).ToArray();
        if(expectedNotice is null)
            Check.Equal(0,announcements.Length);
        else
            Check.Bytes(Serve100.Protocol.LocalServerNoticePackets.Announcement(expectedNotice),announcements.Single().Body);

        // Next immediate packet is throttled for 1000ms because the queue returned None outside SettlementGate.
        int readsBefore=store.PageReads;
        claimFrames.Clear();
        await route.HandleAsync(c35,claimCtx,default);
        Check.Equal(readsBefore,store.PageReads);
        Check.Equal(0,claimFrames.Count);
        var replay=await claimSession.SubmitAsync(new LocalRaidRewardClaimNextCommand());
        Check.Equal(LocalRaidRewardClaimStatus.None,((LocalRaidRewardClaimOutcome)replay.Outcome!).Result);
        Check.Equal(2,store.Commits);
    }

    private sealed class SyntheticRewardCompletionWrite(LocalRaidRewardCompletion completion):IPreparedLocalRaidRewardCompletion
    {
        public LocalRaidRewardCompletion Completion=>completion;public bool Replay=>false;
        public void Commit(){}public void Dispose(){}
    }
    private sealed class MultiAccountMemoryStore:ILocalEntryStore,ILocalAssetsStore
    {
        public int EntryReads,AssetReads,CharacterChecks,RevisionChecks;
        private readonly object _gate=new();
        private readonly Dictionary<Guid,LocalAccountSnapshot> _accounts=[];
        private readonly Dictionary<Guid,LocalAssetsSnapshot> _assets=[];
        public void Put(LocalAccountSnapshot account,LocalAssetsSnapshot assets){lock(_gate){_accounts[account.OwnerGuid]=account;_assets[account.OwnerGuid]=assets;}}
        public Task InitializeLocalEntryAsync(CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {lock(_gate){EntryReads++;var acc=_accounts[owner];if(acc.Epoch!=epoch)throw new LocalEntryLeaseException();return Task.FromResult(acc);}}
        public Task<bool> IsLocalEntryCurrentAsync(LocalAccountSnapshot expected,CancellationToken token)
        {lock(_gate){RevisionChecks++;return Task.FromResult(_accounts.TryGetValue(expected.OwnerGuid,out var actual)
            &&actual.Account==expected.Account&&actual.Epoch==expected.Epoch&&actual.Phase==expected.Phase
            &&actual.Selected?.Id==expected.Selected?.Id&&actual.Selected?.Revision==expected.Selected?.Revision
            &&actual.AssetRevision==expected.AssetRevision);}}
        public Task ValidateLocalCharacterAsync(LocalAccountSnapshot expected,CancellationToken token)
        {lock(_gate){CharacterChecks++;if(!_accounts.TryGetValue(expected.OwnerGuid,out var actual)
            ||actual.Account!=expected.Account||actual.Epoch!=expected.Epoch||actual.Phase!=expected.Phase
            ||actual.Selected?.Id!=expected.Selected?.Id||actual.Selected?.Revision!=expected.Selected?.Revision)
                throw new LocalEntryLeaseException();return Task.CompletedTask;}}
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
        {lock(_gate){AssetReads++;var acc=_accounts[expected.OwnerGuid];if(acc.Epoch!=expected.Epoch||acc.Selected?.Id!=expected.Selected?.Id)throw new LocalEntryLeaseException();return Task.FromResult(_assets[expected.OwnerGuid]);}}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            lock(_gate)
            {
                var current=_accounts[expected.OwnerGuid];
                if(current.Epoch!=expected.Epoch||current.Selected?.Revision!=before.Revision)throw new LocalEntryPersistenceException("stale",new IOException());
                long nextRev=checked(before.Revision+1);
                var materialized=next with
                {
                    Revision=nextRev,
                    Receipts=next.Receipts.ToImmutableDictionary(p=>p.Key,p=>p.Value.Revision==0?p.Value with {Revision=nextRev}:p.Value)
                };
                var proposedAccount=LocalAssetsRules.ProposedGameplayAccount(expected,before,character,materialized);
                return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new PreparedWrite(this,expected.OwnerGuid,before.Revision,proposedAccount,materialized));
            }
        }
        private sealed class PreparedWrite(MultiAccountMemoryStore owner,Guid id,long expectedRevision,LocalAccountSnapshot acc,LocalAssetsSnapshot stk):IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>acc;public LocalAssetsSnapshot ProposedAssets=>stk;
            public void Commit()
            {
                lock(owner._gate)
                {
                    if(owner._accounts[id].Selected?.Revision!=expectedRevision)throw new LocalEntryPersistenceException("conflict",new IOException());
                    owner._accounts[id]=acc;owner._assets[id]=stk;
                }
            }
            public void Dispose(){}
        }
    }
    private sealed class SyntheticRewardClaimStore:ILocalEntryStore,ILocalAssetsStore,ILocalRaidRewardStore
    {
        public LocalAccountSnapshot Account=null!;
        public LocalAssetsSnapshot Assets=null!;
        public readonly List<LocalRaidRewardEntitlement> Entitlements=[];
        public int Commits,PageReads,AssetReads;
        public Task<bool> HasPendingRaidRewardAsync(LocalAccountSnapshot account,CancellationToken token)
            =>Task.FromResult(Entitlements.Any(LocalRaidRewardRules.HasPending));
        public Task InitializeLocalEntryAsync(CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)=>Task.FromResult(Account);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
        {AssetReads++;return Task.FromResult(Assets);}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalRaidRewardCompletion> PrepareSharedRaidCompletionAsync(LocalRaidRewardCompletionRequest request,CancellationToken token)=>throw new NotSupportedException();
        public Task<LocalRaidRewardCompletion?> ReadSharedRaidCompletionAsync(Guid raidId,byte stageIndex,CancellationToken token)=>throw new NotSupportedException();
        public Task<ImmutableArray<LocalRaidRewardEntitlement>> ReadSharedRaidRewardsAsync(LocalAccountSnapshot expected,CancellationToken token)
        {
            PageReads++;
            return Task.FromResult(Entitlements.Where(LocalRaidRewardRules.HasPending).ToImmutableArray());
        }
        public ValueTask<IPreparedLocalAssetsWrite> PrepareSharedRaidRewardClaimAsync(LocalRaidRewardClaim claim,CancellationToken token)
        {
            long nextRev=checked(claim.Before.Revision+1);
            var items=claim.Assets.Items.Select(item=>item.InstanceId==Guid.Empty?item with {InstanceId=Guid.NewGuid()}:item).ToImmutableArray();
            var materialized=claim.Assets with {Revision=nextRev,Items=items};
            var pendingReceipt=materialized.Receipts[claim.ReceiptKey];
            var grants=LocalReceiptChanges.MaterializedGrants(pendingReceipt,materialized,LocalAssetMutations.Granted(claim.Before,materialized));
            materialized=materialized with {Receipts=materialized.Receipts.SetItem(claim.ReceiptKey,pendingReceipt with {Revision=nextRev,Grants=grants})};
            var proposedAcc=LocalAssetsRules.ProposedGameplayAccount(claim.Account,claim.Before,claim.Account.Selected!,materialized);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new ClaimWrite(this,claim.Entitlement.RaidId,claim.StageIndex,proposedAcc,materialized));
        }
        public ValueTask<IPreparedLocalRaidAttemptClose> PrepareSharedRaidFailureAsync(LocalRaidSharedRuntime runtime,CancellationToken token)=>throw new NotSupportedException();
        public Task<string?> ReadSharedRaidFailureAsync(LocalRaidSharedRuntime runtime,CancellationToken token)=>throw new NotSupportedException();
        private sealed class ClaimWrite(SyntheticRewardClaimStore store,Guid raidId,byte phase,LocalAccountSnapshot acc,LocalAssetsSnapshot stk):IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>acc;public LocalAssetsSnapshot ProposedAssets=>stk;
            public void Commit()
            {
                store.Commits++;store.Account=acc;store.Assets=stk;
                int idx=store.Entitlements.FindIndex(e=>e.RaidId==raidId);
                var entitlement=store.Entitlements[idx];
                store.Entitlements[idx]=phase==byte.MaxValue?entitlement with {RetryClaimed=true}
                    :entitlement with {ClaimedPhases=entitlement.ClaimedPhases.Add(phase)};
            }
            public void Dispose(){}
        }
    }

    private static async Task RuntimeSurvivingLeader()
    {
        var setup=await RuntimeSetup(8);await using var f=setup.F;var p=setup.P;
        await RuntimeActivate(f,p[0]);var entry=await RuntimeEnter(f,p[4]);
        var fence=RuntimeFence(entry.Runtime!,entry.Run!);
        foreach(var member in p.Skip(5))
            Check.Equal(LocalRaidSharedRuntimeStatus.Loaded,(await f.Raids.SubmitRuntimeAsync(member,new LocalRaidSharedLoadedInput(fence,1))).Result);
        await f.Raids.RetireAsync(p[4]);
        var current=await f.Raids.ReadRuntimeAsync(p[5]);
        Check.Equal(p[5],current.Run!.Leader);Check.Equal(LocalDungeonPhase.Ready,current.Run.Phase);
        Check.Equal(LocalRaidSharedMemberLife.Exited,current.Run.Members.Single(member=>member.Identity==p[4]).Life);
        Check.Equal(LocalRaidSharedMemberLife.Ready,current.Run.Members.Single(member=>member.Identity==p[5]).Life);
        Check.Equal(entry.Run!.RunId,current.Run.RunId);Check.Equal(entry.Run.Seed,current.Run.Seed);
    }
    private static async Task RuntimeRecruitingRead()
    {
        var setup=await RuntimeSetup(2);await using var f=setup.F;var p=setup.P;
        var before=f.Raids.Snapshot;
        foreach(var player in p)
        {
            var read=await f.Raids.ReadRuntimeAsync(player);
            Check.Equal(LocalRaidSharedRuntimeStatus.Read,read.Result);Check.True(read.Runtime is null);
        }
        Check.True(ReferenceEquals(before,f.Raids.Snapshot));
        var outsider=await f.Player(9);await f.Join([outsider]);
        await RuntimeActivate(f,p[0]);
        var unrelated=await f.Raids.ReadRuntimeAsync(outsider);
        Check.Equal(LocalRaidSharedRuntimeStatus.Read,unrelated.Result);Check.True(unrelated.Runtime is null);
    }
    private static async Task RuntimeNoServices()
    {
        Check.True(typeof(LocalRaidRecruiting).GetConstructor([typeof(ILocalRaidLobbyCatalog),typeof(ILocalRaidParticipants),typeof(int),typeof(int)]) is not null);
        await using var f=new Fixture();var p=await Roster(f,1);var before=f.Raids.Snapshot;
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,(await f.Raids.ReserveRuntimeAsync(p[0],Guid.NewGuid())).Result);
        Check.True(ReferenceEquals(before,f.Raids.Snapshot));
    }
    private static async Task<(Fixture F,LocalPlayerIdentity[] P,RuntimeSource Source)> RuntimeSetup(int count=4,int partySize=4)
    {
        var source=new RuntimeSource();var f=new Fixture(runtimeServices:source);
        f.Catalog.Rules=f.Catalog.Rules with {NormalEntryCosts=[new(501,1)]};var p=await Roster(f,count);
        for(int n=0;n<p.Length;n++)await Assign(f,p[0],p[n],(uint)(n/partySize+1));
        for(int n=0;n<p.Length;n++)p[n]=await f.Change(p[n],waiting:true);
        return(f,p,source);
    }
    private static LocalRaidSharedAdmissionRequest RuntimeRequest(LocalRaidSharedRuntimeReservation r)
    {
        var ticket=new LocalItemTemplate(501,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new('C',64));
        var members=r.Raid.Members.Select(member=>
        {
            var i=member.Identity;var a=i.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var stock=new LocalAssetsSnapshot(i.OwnerGuid,i.Epoch,i.Uid,a.Selected!.Revision,[])
                {Items=[new(Guid.NewGuid(),ticket,3,0,57,new(0,0),new byte[119].ToImmutableArray(),[])]};
            return new LocalRaidSharedAdmissionMember(i,a,stock,i.Session.Snapshot.Get<LocalChannelState>()!);
        }).ToImmutableArray();return new(r.Raid,r.Parties,r.Lobby,r.Program,r.InitializationImage,members);
    }
    private static async Task<LocalRaidSharedRuntimeOutcome> RuntimeActivate(Fixture f,LocalPlayerIdentity leader)
    {
        var reserved=await f.Raids.ReserveRuntimeAsync(leader,Guid.NewGuid());
        Check.True(reserved.Result==LocalRaidSharedRuntimeStatus.Reserved,reserved.Reason??"Expected a reserved runtime");
        var request=RuntimeRequest(reserved.Reservation!);using var write=new RuntimePrepared(request);
        var proof=LocalRaidSharedCommittedAdmission.Commit(request,write);Check.Equal(1,write.Commits);
        var result=await f.Raids.FinalizeRuntimeAsync(reserved.Reservation!.ReservationId,proof);
        Check.Equal(LocalRaidSharedRuntimeStatus.Activated,result.Result);return result;
    }
    private static LocalRaidSharedRunFence RuntimeFence(LocalRaidSharedRuntime r,LocalRaidSharedRun run)=>new(r.RaidId,r.Generation,
        r.Stage.Scope.PhaseGeneration,run.PartyId,run.RunId,run.RoomGeneration,r.Stage.Scope.SourceIdentity,run.Prepared.Layout.ResourceHash);
    private static async Task<LocalRaidSharedRuntimeOutcome> RuntimeEnter(Fixture f,LocalPlayerIdentity leader,ushort sequence=1)
    {
        var r=(await f.Raids.ReadRuntimeAsync(leader)).Runtime!;
        var selected=await f.Raids.SubmitRuntimeAsync(leader,new LocalRaidSharedSelectInput(r.RaidId,r.Generation,101,sequence));
        Check.Equal(LocalRaidSharedRuntimeStatus.Selected,selected.Result);
        var result=await f.Raids.SubmitRuntimeAsync(leader,new LocalRaidSharedEnterInput(RuntimeFence(selected.Runtime!,selected.Run!),checked((ushort)(sequence+1))));
        Check.Equal(LocalRaidSharedRuntimeStatus.Entered,result.Result);return result;
    }
    private static async Task<LocalRaidSharedRuntimeOutcome> RuntimeLoad(Fixture f,LocalRaidSharedRuntimeOutcome entry,ushort leaderSequence,ushort peerSequence)
    {
        var result=entry;foreach(var member in entry.Run!.Members.Where(member=>member.Life!=LocalRaidSharedMemberLife.Exited))
        {
            result=await f.Raids.SubmitRuntimeAsync(member.Identity,new LocalRaidSharedLoadedInput(RuntimeFence(result.Runtime!,result.Run!),
                member.Identity==entry.Run.Leader?leaderSequence:peerSequence));Check.Equal(LocalRaidSharedRuntimeStatus.Loaded,result.Result);
        }
        return result;
    }
    private static async Task RuntimeReservation()
    {
        var s=await RuntimeSetup();await using var f=s.F;var id=Guid.NewGuid();var result=await f.Raids.ReserveRuntimeAsync(s.P[0],id);
        Check.True(result.Result==LocalRaidSharedRuntimeStatus.Reserved,result.Reason??"Expected a reserved runtime");var runtime=result.Runtime!;
        Check.Equal(LocalRaidPhase.Preparing,result.Raid!.Phase);Check.Equal(4,result.Party!.Members.Length);
        Check.Equal(runtime.Generation,runtime.Stage.Scope.Epoch);Check.True(runtime.Stage.Scope.Owner!=s.P[0].OwnerGuid);
        Check.True(runtime.Reservation.Raid.Members.Select(member=>member.Identity).SequenceEqual(s.P));
        var before=f.Raids.Snapshot;Check.Equal(LocalRaidSharedRuntimeStatus.ReservationReplay,(await f.Raids.ReserveRuntimeAsync(s.P[0],id)).Result);
        Check.True(ReferenceEquals(before,f.Raids.Snapshot));Check.Equal(LocalRaidRecruitStatus.Rejected,(await Assign(f,s.P[0],s.P[1],2)).Status);
    }
    private static async Task RuntimeAdmission()
    {
        var s=await RuntimeSetup();await using var f=s.F;var reserve=await f.Raids.ReserveRuntimeAsync(s.P[0],Guid.NewGuid());
        var request=RuntimeRequest(reserve.Reservation!);using var write=new RuntimePrepared(request);var proof=LocalRaidSharedCommittedAdmission.Commit(request,write);
        var activated=await f.Raids.FinalizeRuntimeAsync(reserve.Reservation!.ReservationId,proof);
        Check.Equal(LocalRaidPhase.Running,activated.Raid!.Phase);Check.Equal(LocalRaidSharedRuntimePhase.Running,activated.Runtime!.Phase);
        Check.True(activated.Runtime.Admission is not null);Check.True(ReferenceEquals(reserve.Runtime!.Stage,activated.Runtime.Stage));
        var before=f.Raids.Snapshot;Check.Equal(LocalRaidSharedRuntimeStatus.ActivationReplay,(await f.Raids.FinalizeRuntimeAsync(reserve.Reservation.ReservationId,proof)).Result);
        Check.True(ReferenceEquals(before,f.Raids.Snapshot));foreach(var player in s.P)
        {var read=await f.Raids.ReadRuntimeAsync(player);Check.Equal(activated.SharedVersion,read.SharedVersion);Check.Equal(activated.Party!.PartyId,read.Party!.PartyId);}
    }
    private static async Task RuntimeConfirmedParty()
    {
        var setup=await RuntimeSetup(3,2);await using var f=setup.F;
        var leader=setup.P[0];var peer=setup.P[1];var solo=setup.P[2];
        Check.True(f.Raids.ConfirmedCombatParty(peer) is null);
        Check.Equal(LocalRaidRecruitStatus.PartyConfirmed,(await f.Raids.AutoConfirmAsync(peer,new(leader.Uid))).Status);
        Check.True(f.Raids.ConfirmedCombatParty(peer) is null);
        var reserved=await f.Raids.ReserveRuntimeAsync(leader,Guid.NewGuid());
        Check.True(f.Raids.ConfirmedCombatParty(peer) is null);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.AutoConfirmAsync(peer,new(leader.Uid))).Status);
        var request=RuntimeRequest(reserved.Reservation!);using var write=new RuntimePrepared(request);
        var activated=await f.Raids.FinalizeRuntimeAsync(reserved.Reservation!.ReservationId,LocalRaidSharedCommittedAdmission.Commit(request,write));
        var before=f.Raids.Snapshot;
        var party=f.Raids.ConfirmedCombatParty(peer)!;
        Check.True(ReferenceEquals(activated.Party,party));
        Check.True(party.Members.Select(row=>row.Identity).SequenceEqual(new[]{leader,peer}));
        Check.Equal(solo,f.Raids.ConfirmedCombatParty(solo)!.Members.Single().Identity);
        for(int n=0;n<2;n++)
        {
            var confirm=(LocalRaidOutcome)(await peer.Session.SubmitAsync(new LocalRaidPartyAutoConfirmCommand(leader.Uid))).Outcome!;
            Check.Equal(LocalRaidRecruitStatus.PartyConfirmed,confirm.Recruiting!.Status);Check.True(confirm.StateChanges.IsEmpty);
        }
        var singleton=(LocalRaidOutcome)(await solo.Session.SubmitAsync(AutoCreate(2))).Outcome!;
        Check.Equal(LocalRaidRecruitStatus.PartyReplay,singleton.Recruiting!.Status);Check.True(singleton.StateChanges.IsEmpty);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.AutoConfirmAsync(peer,new(solo.Uid))).Status);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.AutoConfirmAsync(leader,new(leader.Uid))).Status);
        Check.True(ReferenceEquals(before,f.Raids.Snapshot));
        var rebound=await f.Change(peer,epoch:2,binding:2);
        Check.True(f.Raids.ConfirmedCombatParty(peer) is null&&f.Raids.ConfirmedCombatParty(rebound) is null);
        Check.Equal(leader,f.Raids.ConfirmedCombatParty(leader)!.Members.Single().Identity);
        Check.Equal(LocalRaidRecruitStatus.Rejected,(await f.Raids.AutoConfirmAsync(peer,new(leader.Uid))).Status);
        await f.Raids.LeaveAsync(leader,leader.Uid);
        Check.True(f.Raids.ConfirmedCombatParty(leader) is null);
        Check.Equal(solo,f.Raids.ConfirmedCombatParty(solo)!.Members.Single().Identity);
        await f.Raids.LeaveAsync(solo,solo.Uid);
        Check.True(f.Raids.ConfirmedCombatParty(solo) is null);
    }
    private static async Task RuntimeBarrier()
    {
        var s=await RuntimeSetup();await using var f=s.F;await RuntimeActivate(f,s.P[0]);var entry=await RuntimeEnter(f,s.P[0]);
        foreach(var player in s.P){var read=await f.Raids.ReadRuntimeAsync(player);Check.Equal(entry.Run!.RunId,read.Run!.RunId);Check.Equal(entry.Run.Seed,read.Run.Seed);Check.Equal(entry.Run.ActorFirst,read.Run.ActorFirst);}
        var first=await f.Raids.SubmitRuntimeAsync(s.P[0],new LocalRaidSharedLoadedInput(RuntimeFence(entry.Runtime!,entry.Run!),3));
        Check.Equal(LocalDungeonPhase.Loading,first.Run!.Phase);var before=f.Raids.Snapshot;
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,(await f.Raids.SubmitRuntimeAsync(s.P[0],new LocalRaidSharedMoveInput(RuntimeFence(first.Runtime!,first.Run),1,0,4))).Result);
        Check.True(ReferenceEquals(before,f.Raids.Snapshot));var loaded=first;
        foreach(var player in s.P.Skip(1))loaded=await f.Raids.SubmitRuntimeAsync(player,new LocalRaidSharedLoadedInput(RuntimeFence(loaded.Runtime!,loaded.Run!),1));
        Check.Equal(LocalDungeonPhase.Ready,loaded.Run!.Phase);
        var moved=await f.Raids.SubmitRuntimeAsync(s.P[0],new LocalRaidSharedMoveInput(RuntimeFence(loaded.Runtime!,loaded.Run),1,0,4));
        Check.Equal(LocalRaidSharedRuntimeStatus.Moved,moved.Result);Check.Equal(entry.Run!.RunId,moved.Run!.RunId);
        Check.Equal(entry.Run.ActorFirst,moved.Run.ActorFirst);Check.Equal(2L,moved.Run.RoomGeneration);
    }
    private static async Task RuntimeCampRecovery(bool commit)
    {
        var s=await RuntimeSetup(4,2);await using var f=s.F;
        s.Source.SecondMap=true;
        var members=s.P;
        var admitted=await RuntimeActivate(f,members[0]);
        // Start with two teams, split a member into a new team after admission.
        async Task<LocalRaidRecruitStatus> Move(int who,uint team)=>
            (await f.Raids.ManageAsync(members[0],new(0,members[who].Uid,team,true))).Status;
        Check.Equal(LocalRaidRecruitStatus.GroupChanged,await Move(1,3));
        var entry=await RuntimeEnter(f,members[1]);
        var first=await RuntimeLoad(f,entry,3,1);
        Check.Equal(LocalRaidRecruitStatus.Rejected,await Move(1,2));
        Check.Equal(LocalRaidRecruitStatus.Rejected,await Move(3,3));
        var moved=await f.Raids.SubmitRuntimeAsync(members[1],new LocalRaidSharedMoveInput(RuntimeFence(first.Runtime!,first.Run!),1,0,4));
        var boss=await RuntimeLoad(f,moved,5,2);
        var second=await f.Raids.SubmitRuntimeAsync(members[2],new LocalRaidSharedSelectInput(admitted.Runtime!.RaidId,admitted.Runtime.Generation,102,1));
        Check.True(second.Result==LocalRaidSharedRuntimeStatus.Selected,second.Reason??"second map");
        var entered=await f.Raids.SubmitRuntimeAsync(members[2],new LocalRaidSharedEnterInput(RuntimeFence(second.Runtime!,second.Run!),2));
        var loaded=await RuntimeLoad(f,entered,3,1);
        var occupancy=LocalRaidSharedFrames.MapOccupancy(loaded.Runtime!);
        var allGroups=LocalRaidSharedFrames.MapGroups110(loaded.Runtime!);
        Check.Equal((byte)2,allGroups[0]);
        Check.Equal(1+12*2+2*3,allGroups.Length);
        var markers=RaidPhase2HostProjectionTests.ReadParticipation(occupancy.Single().Body);
        Check.True(markers.Single(row=>row.Kind==2&&row.Dungeon==101).Members.SequenceEqual(new[]{members[1].Uid}));
        Check.True(markers.Single(row=>row.Kind==2&&row.Dungeon==102).Members.SequenceEqual(new[]{members[2].Uid,members[3].Uid}));
        var dead=await f.Raids.SubmitRuntimeAsync(members[2],new LocalRaidSharedPlayerDeathInput(RuntimeFence(loaded.Runtime!,loaded.Run!),4));
        var made=await ReserveRuntimeCoin(f,members[2],dead);
        var claim=made.Dead.RevivalClaim!;
        var death=new LocalRaidSharedMonsterDeathInput(RuntimeFence(boss.Runtime!,boss.Run!),boss.Run!.ActorFirst,6);
        var kill=f.Raids.SubmitRuntimeAsync(members[1],death);
        await Task.Delay(50);
        Check.True(!kill.IsCompleted,"cross-party coin debit swallowed boss death");
        if(commit)
        {
            using var write=new RuntimePreparedRevival(made.Plan);
            var proof=LocalRaidSharedCommittedRevival.Commit(made.Plan,write);
            var confirmed=await f.Raids.ConfirmRevivalAsync(claim.ClaimId,proof);
            Check.Equal(LocalRaidSharedRuntimeStatus.Revived,confirmed.Result);
        }
        else
        {
            var rolled=await f.Raids.AbortRevivalAsync(claim.ClaimId,LocalRaidSharedRevivalRollback.Uncommitted(claim));
            Check.Equal(LocalRaidSharedRuntimeStatus.RevivalAborted,rolled.Result);
        }
        var cleared=await kill.WaitAsync(TimeSpan.FromSeconds(4));
        Check.True(cleared.Result==LocalRaidSharedRuntimeStatus.MonsterDied&&cleared.Run!.Cleared,cleared.Reason??"boss clear missing");
        Check.Equal(1,cleared.Run!.DeadActors.Count);
        Check.Equal(commit?1:0,cleared.Runtime!.Runs[claim.Fence.PartyId].RevivalBudget!.Used);
        Check.Equal(LocalRaidSharedRuntimeStatus.DeathReplay,(await f.Raids.SubmitRuntimeAsync(members[1],death with {Sequence=7})).Result);
        var back=await f.Raids.SubmitRuntimeAsync(members[1],new LocalRaidSharedReturnInput(RuntimeFence(cleared.Runtime!,cleared.Run!),8));
        Check.Equal(LocalRaidSharedRuntimeStatus.Returned,back.Result);
        var after=RaidPhase2HostProjectionTests.ReadParticipation(LocalRaidSharedFrames.MapOccupancy(back.Runtime!).Single().Body);
        Check.Bytes(new Serve100.Protocol.PacketWriter(17).U8(1).U16(loaded.Run!.GroupNumber).U8(2)
            .U16(members[2].Uid).U16(members[3].Uid).U32(0).U32(uint.MaxValue).U8(0).Bytes(),
            LocalRaidSharedFrames.MapGroups110(back.Runtime!));
        Check.True(after.Any(row=>row.Kind==0&&row.Dungeon==101)&&after.Single(row=>row.Kind==2).Dungeon==102);
        Check.Equal(LocalRaidRecruitStatus.GroupChanged,await Move(1,1));
        Check.True(ReferenceEquals(admitted.Reservation,back.Reservation));
        Check.Equal(2,f.Raids.ConfirmedCombatParty(members[0])!.Members.Length);
    }

    private static async Task RuntimePartyMax()
    {
        var s=await RuntimeSetup(4,2);await using var f=s.F;await RuntimeActivate(f,s.P[0]);var first=await RuntimeEnter(f,s.P[0]);
        var selected=await f.Raids.SubmitRuntimeAsync(s.P[2],new LocalRaidSharedSelectInput(first.Runtime!.RaidId,first.Runtime.Generation,101,1));
        var before=f.Raids.Snapshot;Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,(await f.Raids.SubmitRuntimeAsync(s.P[2],new LocalRaidSharedEnterInput(RuntimeFence(selected.Runtime!,selected.Run!),2))).Result);
        Check.True(ReferenceEquals(before,f.Raids.Snapshot));Check.Equal(first.Run!.ActorHighWater,f.Raids.Snapshot.ChannelRuntimeActorIndices[67]);
    }
    private static async Task RuntimeStale()
    {
        var s=await RuntimeSetup();await using var f=s.F;await RuntimeActivate(f,s.P[0]);var entry=await RuntimeEnter(f,s.P[0]);var fence=RuntimeFence(entry.Runtime!,entry.Run!);var before=f.Raids.Snapshot;
        foreach(var bad in new[]{fence with {RunId=Guid.NewGuid()},fence with {RoomGeneration=2},fence with {RuntimeGeneration=fence.RuntimeGeneration+1},fence with {SourceIdentity=new('0',64)}})
            Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,(await f.Raids.SubmitRuntimeAsync(s.P[1],new LocalRaidSharedLoadedInput(bad,1))).Result);
        Check.True(ReferenceEquals(before,f.Raids.Snapshot));Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,(await f.Raids.SubmitRuntimeAsync(s.P[0],new LocalRaidSharedLoadedInput(fence,ushort.MaxValue))).Result);
        var old=s.P[1];var replacement=await f.Change(old,epoch:2,binding:2);
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,(await f.Raids.SubmitRuntimeAsync(old,new LocalRaidSharedLoadedInput(fence,1))).Result);
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,(await f.Raids.ReadRuntimeAsync(replacement)).Result);
    }
    private static async Task RuntimeMonsterOnce()
    {
        var s=await RuntimeSetup();await using var f=s.F;await RuntimeActivate(f,s.P[0]);var loaded=await RuntimeLoad(f,await RuntimeEnter(f,s.P[0]),3,1);
        var moved=await f.Raids.SubmitRuntimeAsync(s.P[0],new LocalRaidSharedMoveInput(RuntimeFence(loaded.Runtime!,loaded.Run!),1,0,4));
        var ready=await RuntimeLoad(f,moved,5,2);var first=await f.Raids.SubmitRuntimeAsync(s.P[0],new LocalRaidSharedMonsterDeathInput(RuntimeFence(ready.Runtime!,ready.Run!),ready.Run!.ActorFirst,6));
        Check.Equal(LocalRaidSharedRuntimeStatus.MonsterDied,first.Result);Check.True(first.Run!.Cleared);var before=f.Raids.Snapshot;
        Check.Equal(LocalRaidSharedRuntimeStatus.DeathReplay,(await f.Raids.SubmitRuntimeAsync(s.P[1],new LocalRaidSharedMonsterDeathInput(RuntimeFence(first.Runtime!,first.Run),first.Run.ActorFirst,3))).Result);
        Check.True(ReferenceEquals(before,f.Raids.Snapshot));Check.Equal(1,first.Run.DeadActors.Count);
    }
    private static async Task RuntimeDisconnect()
    {
        var s=await RuntimeSetup();await using var f=s.F;var reserved=await f.Raids.ReserveRuntimeAsync(s.P[0],Guid.NewGuid());var request=RuntimeRequest(reserved.Reservation!);
        f.Participants.Players.Remove(s.P[1].Session);await f.Raids.RetireAsync(s.P[1]);
        Check.Equal(LocalRaidSharedRuntimePhase.DebitPending,f.Raids.Snapshot.Runtimes.Values.Single().Phase);Check.Equal(4,f.Raids.Snapshot.Memberships.Count);
        using var write=new RuntimePrepared(request);var result=await f.Raids.FinalizeRuntimeAsync(reserved.Reservation!.ReservationId,LocalRaidSharedCommittedAdmission.Commit(request,write));
        Check.Equal(LocalRaidSharedRuntimeStatus.Activated,result.Result);Check.True(result.Runtime!.RetiredBindings.Contains(s.P[1]));
        var entry=await RuntimeEnter(f,s.P[0]);Check.Equal(LocalRaidSharedMemberLife.Exited,entry.Run!.Members.Single(member=>member.Identity==s.P[1]).Life);
    }
    private static async Task RuntimeRollback()
    {
        var s=await RuntimeSetup();await using var f=s.F;var reserved=await f.Raids.ReserveRuntimeAsync(s.P[0],Guid.NewGuid());var request=RuntimeRequest(reserved.Reservation!);
        using(var unknown=new RuntimePrepared(request){Failure=new IOException("uncertain COMMIT")})
            await Check.ThrowsAsync<IOException>(()=>Task.Run(()=>LocalRaidSharedCommittedAdmission.Commit(request,unknown)));
        Check.Equal(LocalRaidSharedRuntimePhase.DebitPending,f.Raids.Snapshot.Runtimes.Values.Single().Phase);
        using var failed=new RuntimePrepared(request){Failure=new LocalEntryPersistenceException("synthetic",new IOException())};
        LocalRaidSharedAdmissionRollback? proof=null;try{LocalRaidSharedCommittedAdmission.Commit(request,failed);}catch(LocalRaidSharedAdmissionRolledBackException error){proof=error.Proof;}
        Check.True(proof is not null);var result=await f.Raids.AbortRuntimeAsync(reserved.Reservation!.ReservationId,proof!);
        Check.Equal(LocalRaidSharedRuntimeStatus.Aborted,result.Result);Check.Equal(0,f.Raids.Snapshot.Runtimes.Count);Check.Equal(LocalRaidPhase.Recruiting,result.Raid!.Phase);
    }
    private static async Task RuntimeAbortCleansDepartedMember()
    {
        var s=await RuntimeSetup();await using var f=s.F;
        int leaderPartyBefore=f.Raids.FindParty(s.P[0])!.Members.Length;
        bool sameParty=f.Raids.FindParty(s.P[0])!.PartyId==f.Raids.FindParty(s.P[1])!.PartyId;
        var reserved=await f.Raids.ReserveRuntimeAsync(s.P[0],Guid.NewGuid());
        f.Participants.Players.Remove(s.P[1].Session);
        await f.Raids.RetireAsync(s.P[1]);
        Check.Equal(LocalRaidSharedRuntimePhase.DebitPending,f.Raids.Snapshot.Runtimes.Values.Single().Phase);
        var aborted=await f.Raids.AbortRuntimeAsync(reserved.Reservation!.ReservationId,LocalRaidSharedAdmissionRollback.Uncommitted(reserved.Reservation!));
        Check.Equal(LocalRaidSharedRuntimeStatus.Aborted,aborted.Result);
        Check.Equal(0,f.Raids.Snapshot.Runtimes.Count);
        Check.Equal(LocalRaidPhase.Recruiting,aborted.Raid!.Phase);
        Check.Equal(3,aborted.Raid.Members.Length);
        Check.True(aborted.Raid.Members.All(m=>m.Identity!=s.P[1]));
        Check.True(!f.Raids.Snapshot.Memberships.ContainsKey(s.P[1].Account));
        Check.Equal(3,f.Raids.Snapshot.Memberships.Count);
        Check.True(f.Raids.FindRaid(s.P[0]) is {Phase:LocalRaidPhase.Recruiting} survivor&&survivor.Members.Length==3);
        Check.Equal(sameParty?leaderPartyBefore-1:leaderPartyBefore,f.Raids.FindParty(s.P[0])!.Members.Length);
        Check.Equal(3,f.Raids.Snapshot.Parties.Values.Sum(party=>party.Members.Length));
        Check.True(f.Raids.Snapshot.Parties.Values.All(party=>party.Members.All(m=>m.Identity!=s.P[1])));
        // Late idempotent retirement of already-cleaned departed binding must not disturb the surviving raid.
        var lateRetire=await f.Raids.RetireAsync(s.P[1]);
        Check.Equal(LocalRaidRecruitStatus.RetireReplay,lateRetire.Status);
        // Survivors can immediately reserve and activate again without relogging.
        var retry=await f.Raids.ReserveRuntimeAsync(s.P[0],Guid.NewGuid());
        Check.Equal(LocalRaidSharedRuntimeStatus.Reserved,retry.Result);
    }
    private static async Task RuntimeAbortDissolvesOnLeaderDeparture()
    {
        var s=await RuntimeSetup();await using var f=s.F;
        var reserved=await f.Raids.ReserveRuntimeAsync(s.P[0],Guid.NewGuid());
        f.Participants.Players.Remove(s.P[0].Session);
        await f.Raids.RetireAsync(s.P[0]);
        var aborted=await f.Raids.AbortRuntimeAsync(reserved.Reservation!.ReservationId,LocalRaidSharedAdmissionRollback.Uncommitted(reserved.Reservation!));
        Check.Equal(LocalRaidSharedRuntimeStatus.Aborted,aborted.Result);
        Check.True(aborted.Raid is null);
        Check.Equal(0,f.Raids.Snapshot.Runtimes.Count);
        Check.Equal(0,f.Raids.Snapshot.Raids.Count);
        Check.Equal(0,f.Raids.Snapshot.Memberships.Count);
        Check.Equal(0,f.Raids.Snapshot.Parties.Count);
        // Surviving member is not soft-locked and can immediately create a new raid after returning to recruiting point.
        var survivor=s.P[1];
        var account=survivor.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var channel=survivor.Session.Snapshot.Get<LocalChannelState>()! with {Position=f.Catalog.Rules.RecruitingPoint};
        await survivor.Session.SubmitAsync(new Seed(account,channel));
        var created=await f.Raids.CreateAsync(survivor,new LocalRaidCreateCommand(6,[82,65,73,68],0,0,0,7));
        Check.Equal(LocalRaidRecruitStatus.Created,created.Status);
    }
    private static async Task RuntimeDebitPendingSkipsBackgroundTicks()
    {
        var s=await RuntimeSetup(1);await using var f=s.F;
        var leader=s.P[0];
        var reserved=await f.Raids.ReserveRuntimeAsync(leader,Guid.NewGuid());
        Check.Equal(LocalRaidSharedRuntimeStatus.Reserved,reserved.Result);
        int innerCalls=0;
        var executor=new LocalRaidSharedPlayerExecutor(f.Store,new RuntimeUnusedAssets(),f.Raids,
            new DelegateExecutor((cmd,ctx,tok)=>{innerCalls++;throw new InvalidOperationException("Background tick reached inner executor during DebitPending");}));
        var ctx=new CommandContext(leader.Session.Id,leader.Session.Snapshot);
        var luck=await executor.ExecuteAsync(new LocalDungeonLuckTickCommand(leader.Uid,0),ctx,CancellationToken.None);
        Check.Equal("Skipped",luck.Outcome!.Status);
        var pet=await executor.ExecuteAsync(new LocalPetClockCommand(false),ctx,CancellationToken.None);
        Check.True(pet.Outcome is LocalPetCareOutcome {Apply:false,Failed:false});
        var crystal=await executor.ExecuteAsync(new LocalCrystalCycleTickCommand(leader.Uid,0),ctx,CancellationToken.None);
        Check.True(crystal.Outcome is LocalCrystalCycleOutcome {Status:"Skipped",Assets:null});
        Check.Equal(0,innerCalls);
    }
    private sealed class DelegateExecutor(Func<SessionCommand,CommandContext,CancellationToken,ValueTask<CommandEffect>> run):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>run(command,context,token);
    }
    private sealed class RuntimeUnusedAssets:ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)=>throw new NotSupportedException();
    }
    private static async Task RuntimeUnknownEffect()
    {
        var s=await RuntimeSetup();await using var f=s.F;s.Source.RejectEffects=true;var before=f.Raids.Snapshot;
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,(await f.Raids.ReserveRuntimeAsync(s.P[0],Guid.NewGuid())).Result);Check.True(ReferenceEquals(before,f.Raids.Snapshot));
    }
    private static async Task RuntimeStartSelection()
    {
        var setup=await RuntimeSetup();await using var f=setup.F;var leader=setup.P[0];
        setup.Source.DelayStart=true;
        var runtime=(await RuntimeActivate(f,leader)).Runtime!;
        var select=new LocalRaidSharedSelectInput(runtime.RaidId,runtime.Generation,101,1);
        long deadline=runtime.Mechanics.SharedSource!.StartAtTick!.Value;
        setup.Source.Clock.Tick=deadline-1;
        Check.Equal(LocalRaidSharedRuntimeStatus.ClockSkipped,(await f.Raids.AdvanceRuntimeClockAsync(runtime.RaidId)).Result);
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,(await f.Raids.SubmitRuntimeAsync(leader,select)).Result);
        Check.True(f.Raids.Snapshot.Runtimes[runtime.RaidId].Runs.IsEmpty);
        setup.Source.Clock.Tick=deadline;
        Check.Equal(LocalRaidSharedRuntimeStatus.ClockAdvanced,(await f.Raids.AdvanceRuntimeClockAsync(runtime.RaidId)).Result);
        await RuntimeEnter(f,leader,2);
    }
    private static async Task RuntimeOneClock()
    {
        var s=await RuntimeSetup();await using var f=s.F;await RuntimeActivate(f,s.P[0]);var entry=await RuntimeEnter(f,s.P[0]);s.Source.Clock.Tick+=2000;
        var tick=await f.Raids.AdvanceRuntimeClockAsync(entry.Runtime!.RaidId);Check.Equal(LocalRaidSharedRuntimeStatus.ClockAdvanced,tick.Result);
        Check.Equal(entry.Runtime.Stage.Version+1,tick.Runtime!.Stage.Version);Check.Equal(entry.Runtime.Origin,tick.Runtime.Origin);
        Check.Equal(LocalRaidSharedRuntimeStatus.ClockSkipped,(await f.Raids.AdvanceRuntimeClockAsync(entry.Runtime.RaidId)).Result);
    }
    private static async Task RuntimeEndedRelease()
    {
        var s=await RuntimeSetup();await using var f=s.F;await RuntimeActivate(f,s.P[0]);var entry=await RuntimeEnter(f,s.P[0]);
        f.Participants.Players.Remove(s.P[0].Session);await f.Raids.RetireAsync(s.P[0]);
        Check.Equal(0,f.Raids.Snapshot.Memberships.Count);Check.Equal(0,f.Raids.Snapshot.Raids.Count);Check.Equal(0,f.Raids.Snapshot.Parties.Count);
        var terminal=await f.Raids.ReadRuntimeAsync(s.P[1]);Check.Equal(LocalRaidSharedRuntimeStatus.Read,terminal.Result);
        Check.Equal(LocalRaidSharedRuntimePhase.Ended,terminal.Runtime!.Phase);Check.True(terminal.Raid is null);
        Check.Equal(LocalRaidSharedMemberLife.Exited,terminal.Run!.Members.Single(member=>member.Identity==s.P[1]).Life);
        var account=s.P[1].Session.Snapshot.Get<LocalAccountSnapshot>()!;
        await s.P[1].Session.SubmitAsync(new Seed(account,s.P[1].Session.Snapshot.Get<LocalChannelState>()! with {Position=f.Catalog.Rules.RecruitingPoint}));
        var created=await f.Raids.CreateAsync(s.P[1],new(6,[78,69,87],0,0,0,7));Check.Equal(LocalRaidRecruitStatus.Created,created.Status);
        Check.True(created.Raid!.RaidId!=entry.Runtime!.RaidId);
        var fresh=await f.Raids.ReadRuntimeAsync(s.P[1]);Check.Equal(LocalRaidSharedRuntimeStatus.Read,fresh.Result);Check.True(fresh.Runtime is null);
        await f.Raids.RetireAsync(s.P[0]);Check.Equal(created.Raid.RaidId,f.Raids.FindRaid(s.P[1])!.RaidId);
    }
    private static async Task RuntimePlayerLife()
    {
        var s=await RuntimeSetup();await using var f=s.F;await RuntimeActivate(f,s.P[0]);var ready=await RuntimeLoad(f,await RuntimeEnter(f,s.P[0]),3,1);
        s.Source.Clock.Tick+=10;var dead=await f.Raids.SubmitRuntimeAsync(s.P[0],new LocalRaidSharedPlayerDeathInput(RuntimeFence(ready.Runtime!,ready.Run!),4));
        Check.Equal(LocalRaidSharedRuntimeStatus.PlayerDied,dead.Result);var member=dead.Run!.Members.Single(member=>member.Identity==s.P[0]);
        Check.Equal((long?)s.Source.Clock.Tick,member.DeathAtTick);Check.Equal(1U,member.DeathCycle);Check.Equal(LocalRaidSharedMemberLife.Dead,member.Life);
        var before=f.Raids.Snapshot;Check.Equal(LocalRaidSharedRuntimeStatus.DeathReplay,(await f.Raids.SubmitRuntimeAsync(s.P[0],new LocalRaidSharedPlayerDeathInput(RuntimeFence(dead.Runtime!,dead.Run),5))).Result);
        Check.True(ReferenceEquals(before,f.Raids.Snapshot));var returned=await f.Raids.SubmitRuntimeAsync(s.P[0],new LocalRaidSharedReturnInput(RuntimeFence(dead.Runtime!,dead.Run),6));
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,returned.Result);
        var moved=await f.Raids.SubmitRuntimeAsync(s.P[1],new LocalRaidSharedMoveInput(RuntimeFence(dead.Runtime!,dead.Run!),1,0,2));
        Check.Equal(LocalRaidSharedRuntimeStatus.Moved,moved.Result);
        var loaded=moved;
        foreach(var living in moved.Run!.Members.Where(row=>row.Life==LocalRaidSharedMemberLife.Loading))
            loaded=await f.Raids.SubmitRuntimeAsync(living.Identity,new LocalRaidSharedLoadedInput(RuntimeFence(moved.Runtime!,moved.Run),3));
        Check.Equal(LocalDungeonPhase.Ready,loaded.Run!.Phase);Check.Equal(LocalRaidSharedMemberLife.Dead,loaded.Run.Members.Single(member=>member.Identity==s.P[0]).Life);
        var spectator=await f.Raids.SubmitRuntimeAsync(s.P[0],new LocalRaidSharedLoadedInput(RuntimeFence(loaded.Runtime!,loaded.Run),7));
        Check.Equal(LocalRaidSharedRuntimeStatus.LoadReplay,spectator.Result);
    }
    private static async Task RuntimeSequenceWrap()
    {
        var s=await RuntimeSetup();await using var f=s.F;await RuntimeActivate(f,s.P[0]);var entry=await RuntimeEnter(f,s.P[0],65534);
        var input=new LocalRaidSharedLoadedInput(RuntimeFence(entry.Runtime!,entry.Run!),0);
        var loaded=await f.Raids.SubmitRuntimeAsync(s.P[0],input);Check.Equal(LocalRaidSharedRuntimeStatus.Loaded,loaded.Result);
        var before=f.Raids.Snapshot;Check.Equal(LocalRaidSharedRuntimeStatus.LoadReplay,(await f.Raids.SubmitRuntimeAsync(s.P[0],input)).Result);
        Check.True(ReferenceEquals(before,f.Raids.Snapshot));
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,(await f.Raids.SubmitRuntimeAsync(s.P[0],new LocalRaidSharedSourceSymbolInput(input.Fence,202,1,0,0))).Result);
    }
    private static async Task RuntimeDispatchOrdinal()
    {
        var s=await RuntimeSetup();await using var f=s.F;await RuntimeActivate(f,s.P[0]);var entry=await RuntimeEnter(f,s.P[0]);
        var input=new LocalRaidSharedLoadedInput(RuntimeFence(entry.Runtime!,entry.Run!),ushort.MaxValue){DispatchOrdinal=50_000};
        var result=await f.Raids.SubmitRuntimeAsync(s.P[0],input);Check.Equal(LocalRaidSharedRuntimeStatus.Loaded,result.Result);
        var before=f.Raids.Snapshot;Check.Equal(LocalRaidSharedRuntimeStatus.LoadReplay,(await f.Raids.SubmitRuntimeAsync(s.P[0],input)).Result);
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,(await f.Raids.SubmitRuntimeAsync(s.P[0],input with {DispatchOrdinal=49_999,Sequence=0})).Result);
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,(await f.Raids.SubmitRuntimeAsync(s.P[0],input with {DispatchOrdinal=0})).Result);
        Check.True(ReferenceEquals(before,f.Raids.Snapshot));
    }
    private static async Task<(LocalRaidSharedRuntimeOutcome Dead,LocalRaidSharedRevivalPlan Plan)> RuntimeRevivalPlan(Fixture f,LocalPlayerIdentity[] players)
    {
        await RuntimeActivate(f,players[0]);var ready=await RuntimeLoad(f,await RuntimeEnter(f,players[0]),3,1);
        var dead=await f.Raids.SubmitRuntimeAsync(players[0],new LocalRaidSharedPlayerDeathInput(RuntimeFence(ready.Runtime!,ready.Run!),4));
        return await ReserveRuntimeCoin(f,players[0],dead);
    }
    private static async Task<(LocalRaidSharedRuntimeOutcome Dead,LocalRaidSharedRevivalPlan Plan)> ReserveRuntimeCoin(
        Fixture f,LocalPlayerIdentity member,LocalRaidSharedRuntimeOutcome dead)
    {
        var account=member.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var character=account.Selected! with {Stats=new(ImmutableDictionary<string,long>.Empty.Add("hp_max",100).Add("mp_max",80)),
            Gameplay=account.Selected!.Gameplay with {Progression=account.Selected.Gameplay.Progression with {Hp=0}}};
        account=account with {Selected=character,Characters=[character]};f.Store.Accounts[member.OwnerGuid]=account;
        await member.Session.SubmitAsync(new Seed(account,member.Session.Snapshot.Get<LocalChannelState>()!));
        var reserved=await f.Raids.ReserveRevivalAsync(member,RuntimeFence(dead.Runtime!,dead.Run!),Guid.NewGuid());
        Check.Equal(LocalRaidSharedRuntimeStatus.RevivalReserved,reserved.Result);Check.Equal(0,reserved.Run!.RevivalBudget!.Used);Check.Equal(1,reserved.Run.RevivalBudget.Pending);
        var stock=new LocalAssetsSnapshot(member.OwnerGuid,member.Epoch,member.Uid,character.Revision,[]){Coin=3};
        return(reserved,LocalRaidSharedRevivalRules.Plan(reserved.RevivalClaim!,account,stock));
    }
    private static async Task RuntimeRevivalBudget()
    {
        var s=await RuntimeSetup();await using var f=s.F;var made=await RuntimeRevivalPlan(f,s.P);var claim=made.Dead.RevivalClaim!;
        Check.Equal(LocalRaidSharedRuntimeStatus.RevivalReservationReplay,(await f.Raids.ReserveRevivalAsync(s.P[0],claim.Fence,Guid.NewGuid())).Result);
        s.Source.Clock.Tick+=2000;Check.Equal(LocalRaidSharedRuntimeStatus.ClockSkipped,(await f.Raids.AdvanceRuntimeClockAsync(claim.Fence.RaidId)).Result);
        using var write=new RuntimePreparedRevival(made.Plan);var proof=LocalRaidSharedCommittedRevival.Commit(made.Plan,write);
        var confirmed=await f.Raids.ConfirmRevivalAsync(claim.ClaimId,proof);Check.Equal(LocalRaidSharedRuntimeStatus.Revived,confirmed.Result);
        Check.Equal(1,confirmed.Run!.RevivalBudget!.Used);Check.Equal(0,confirmed.Run.RevivalBudget.Pending);
        var member=confirmed.Run.Members.Single(member=>member.Identity==s.P[0]);Check.Equal(LocalRaidSharedMemberLife.Ready,member.Life);Check.True(member.DeathAtTick is null);Check.Equal(1U,member.DeathCycle);
        var before=f.Raids.Snapshot;Check.Equal(LocalRaidSharedRuntimeStatus.RevivalReplay,(await f.Raids.ConfirmRevivalAsync(claim.ClaimId,proof)).Result);Check.True(ReferenceEquals(before,f.Raids.Snapshot));
    }
    private static async Task RuntimeRevivalUnknown()
    {
        var s=await RuntimeSetup();await using var f=s.F;var made=await RuntimeRevivalPlan(f,s.P);var original=new IOException("uncertain coin COMMIT");
        using var write=new RuntimePreparedRevival(made.Plan){Failure=original};
        try{LocalRaidSharedCommittedRevival.Commit(made.Plan,write);throw new InvalidOperationException("Expected uncertain coin commit");}
        catch(IOException error){Check.True(ReferenceEquals(original,error));}
        var read=await f.Raids.ReadRuntimeAsync(s.P[0]);Check.Equal(1,read.Run!.RevivalBudget!.Pending);Check.Equal(0,read.Run.RevivalBudget.Used);
    }
    private sealed class RuntimePrepared(LocalRaidSharedAdmissionRequest request):IPreparedLocalRaidSharedAdmissionWrite
    {
        public LocalRaidSharedAdmissionReceipt Receipt {get;}=LocalRaidSharedAdmissionRules.Plan(request).Receipt;
        public bool Replay=>false;public ImmutableArray<LocalRaidSharedAdmissionPreparedMember> Members=>[];public int Commits;public Exception? Failure;
        public void Commit(){Commits++;if(Failure is {} error)throw error;}public void Dispose() { }
    }
    private sealed class RuntimeTime:TimeProvider
    {public long Tick=100;public override long TimestampFrequency=>1000;public override long GetTimestamp()=>Tick;public override DateTimeOffset GetUtcNow()=>new DateTimeOffset(2026,11,13,0,0,0,TimeSpan.Zero).AddMilliseconds(Tick);}
    private sealed class RuntimePreparedRevival:IPreparedLocalAssetsWrite
    {
        public RuntimePreparedRevival(LocalRaidSharedRevivalPlan plan)
        {
            ProposedAccount=LocalAssetsRules.ProposedGameplayAccount(plan.BeforeAccount,plan.BeforeAssets,plan.Character,plan.Assets);
            string key=LocalRaidSharedRevivalRules.Key(plan.Claim);ProposedAssets=plan.Assets with {Revision=plan.BeforeAssets.Revision+1,
                Receipts=plan.Assets.Receipts.SetItem(key,plan.Assets.Receipts[key] with {Revision=plan.BeforeAssets.Revision+1})};
        }
        public LocalAccountSnapshot ProposedAccount {get;}public LocalAssetsSnapshot ProposedAssets {get;}public Exception? Failure;
        public void Commit(){if(Failure is {} error)throw error;}public void Dispose() { }
    }
    private sealed class SeedOrInnerExecutor(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed seed?ValueTask.FromResult(new CommandEffect("Seed",new Seeded(seed)))
                :command is SeedModules modules?ValueTask.FromResult(new CommandEffect("Seed",new ModulesSeeded(modules.Modules)))
                :inner.ExecuteAsync(command,context,token);
    }
    private sealed class SyntheticRaidTowns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==83&&area is 1 or 2&&x<=2000&&y<=1000;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>town_ok(from,to);
        private static bool town_ok(LocalTownPoint a,LocalTownPoint b)=>a.Town==b.Town;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private sealed class DummyLifecycle:Serve100.Host.IConnectionLifecycle
    {
        public ValueTask OpenedAsync(Serve100.Protocol.TransportKind t,Serve100.Host.RouteContext c,CancellationToken token)=>ValueTask.CompletedTask;
        public ValueTask ClosedAsync(Serve100.Protocol.TransportKind t,GameSession s)=>ValueTask.CompletedTask;
    }
    private sealed class DummyFrameHandler:Serve100.Host.IFrameHandler
    {
        public ValueTask<Serve100.Host.RouteResult> HandleAsync(Serve100.Protocol.WirePacket p,Serve100.Host.RouteContext c,CancellationToken t)=>ValueTask.FromResult(new Serve100.Host.RouteResult("Inner"));
    }
    private sealed class SyntheticSharedAdmissionStore:ILocalRaidSharedAdmissionStore
    {
        public ValueTask<IPreparedLocalRaidSharedAdmissionWrite> PrepareSharedRaidAdmissionAsync(LocalRaidSharedAdmissionRequest request,CancellationToken token)=>throw new NotSupportedException();
        public Task<LocalRaidSharedAdmissionReceipt?> ReadSharedRaidAdmissionAsync(LocalRaidSharedAdmissionRequest request,CancellationToken token)=>throw new NotSupportedException();
    }
    private sealed class RuntimeSource:ILocalRaidSharedRuntimeServices
    {
        public readonly RuntimeTime Clock=new();public TimeProvider Time=>Clock;public bool RejectEffects;public bool CompletePhaseOnClear;public int? RetrySeconds;private StageProgram? _program;
        public bool SecondMap;
        private StageProgram program=>_program??=MakeRuntimeProgram(RetrySeconds,SecondMap);
        private readonly Dictionary<uint,LocalRaidDungeonDefinition> prepared=[];
        public bool DelayStart;
        public Action<Guid>? BeforeClock;
        public uint? ForcedVariantSeed;
        public void SetDungeon(uint dungeon,LocalRaidDungeonDefinition definition)=>prepared[dungeon]=definition;
        public StageProgram GetProgram(byte type)=>type==6?program:throw new InvalidDataException("Synthetic source absent");
        public LocalRaidDungeonDefinition GetDungeon(byte type,byte stage,uint dungeon)
        {
            if(prepared.TryGetValue(dungeon,out var value))return value;
            var first=new LocalDungeonRoom(0,0,1001,[]);var boss=new LocalDungeonRoom(1,0,1002,[new(2001,100,3)]);
            value=new(type,stage,dungeon,new('9',64),new(dungeon,95,0,1,0,first){Rooms=[first,boss],ResourceHash=new('8',64),UsesOrdinaryRewards=false,
                UsesOrdinaryMonsterDrops=false,DisableExperience=true,EntryFatigueCost=0,RoomFatigueCost=0},null){CoinLimit=2};prepared.Add(dungeon,value);return value;
        }
        public LocalRaidDungeonDefinition GetDungeon(byte type,byte stage,uint dungeon,uint seed)
            =>GetDungeon(type,stage,dungeon).ForSeed(ForcedVariantSeed??seed);
        public bool Supports(LocalRaidSharedRuntimeEventKind kind,StageProgram source,LocalRaidDungeonDefinition? dungeon)=>source==program&&kind!=LocalRaidSharedRuntimeEventKind.SourceSymbol;
        public LocalRaidMechanicsPlanner CreatePlanner(LocalRaidSharedPlanningContext c)=>new(c.Program,c.Stage,c.Mechanics,c.EvidenceId,c.TimestampFrequency,c.Utc.ToUnixTimeSeconds());
        public ImmutableArray<StageOwnerFact> Facts(LocalRaidSharedPlanningContext c)=>c.Kind switch
        {
            LocalRaidSharedRuntimeEventKind.Enter=>[new StageOwnerDungeonOccurrence(StageDungeonEventKind.Entered,new(101))],
            LocalRaidSharedRuntimeEventKind.MapEntered=>[new StageOwnerMapEntered(new(checked((int)c.ProposedRun!.Room.MapId)))],
            LocalRaidSharedRuntimeEventKind.Clock or LocalRaidSharedRuntimeEventKind.Revival=>[new StageClockFact()],
            LocalRaidSharedRuntimeEventKind.Clear=>[new StageOwnerSymbolValue(program.Stages[0].Dungeons[0].HpBinding!.Symbol,0),new StageOwnerDungeonOccurrence(StageDungeonEventKind.Cleared,new(101))],
            _=>[]
        };
        public bool Consumes(StageRuntimeRequest r)=>!RejectEffects&&(r is StageInitializedRequest or StageSymbolChangedRequest or StageSymbolPresenceRecordedRequest
            or StageStorageOnlySymbolRequest or StageDomainSymbolValueRequest or StageDungeonStateChangedRequest or StageDomainDungeonStateValueRequest or StageTimerScheduledRequest or StageTimerResetRequest);
        public LocalRaidSharedSourceMaterialization MaterializeExternal(LocalRaidSharedPlanningContext c,StageExecutionPlan p,LocalRaidMechanicsSnapshot m)
        {
            if(c.Kind==LocalRaidSharedRuntimeEventKind.Clock)BeforeClock?.Invoke(c.Stage.Scope.RaidId);
            if(c.Kind==LocalRaidSharedRuntimeEventKind.Activation)
                m=m with {SharedSource=new(p.Scope,0,c.Tick,long.MaxValue,null,null,null,ImmutableDictionary<Guid,ImmutableArray<OzmaDomainEffect>>.Empty)
                    {StartAtTick=DelayStart?c.Tick+program.Common.StartDelayTimeRaw*c.TimestampFrequency:null,PreparationStarted=!DelayStart}};
            if(c.Kind==LocalRaidSharedRuntimeEventKind.Clock&&m.SharedSource?.StartAtTick is {} due&&c.Tick>=due)
                m=m with {SharedSource=m.SharedSource with {StartAtTick=null,PreparationStarted=true}};
            if(RetrySeconds is >0 and int retry&&c.Kind==LocalRaidSharedRuntimeEventKind.Return&&c.BeforeRun is {Cleared:false}&&c.Member is {} left&&m.SharedSource is {} src)
            {
                string key=LocalRaidSharedSourceServices.RetryCooldownKey(program.Stages[0].Dungeons[0],left.Uid)!;
                m=m with {SharedSource=src with {MemberRetryUntilTicks=src.MemberRetryUntilTicks.SetItem(key,c.Tick+retry*c.TimestampFrequency)}};
            }
            return new(CompletePhaseOnClear&&c.Kind==LocalRaidSharedRuntimeEventKind.Clear?p.After with {Cleared=true}:p.After,m,
                c.Runtime?.Runs??ImmutableDictionary<Guid,LocalRaidSharedRun>.Empty,
                CompletePhaseOnClear&&c.Kind==LocalRaidSharedRuntimeEventKind.Clear?LocalRaidSharedRuntimePhase.Ended:LocalRaidSharedRuntimePhase.Running,[]);
        }
        public long? NextDue(LocalRaidSharedRuntime r)=>r.Mechanics.SharedSource?.StartAtTick;
        private static StageProgram MakeRuntimeProgram(int? retrySeconds,bool secondMap)
        {
            var at=new StageSourceSpan("runtime-synthetic.etc",1,100,new('E',64));var hp=new StageSymbol(2,"fixture HP");var hp2=new StageSymbol(3,"second HP");
            var dungeon=new StageDungeonDefinition(new(101),null,new(hp,5),StageDungeonState.Open,1,null,retrySeconds,null,null,at);
            var timer=new StageTimerKey(StageTimerFamily.Ordinary,1,1);var rule=new StageRule(0,new StageDungeonEvent(StageDungeonEventKind.Entered,dungeon.Id,at),[],[new StageSetTimer(timer,1,at)],at);
            var stage=new StageDefinition(0,"synthetic",new("fixture.img",0),null,
                secondMap?[dungeon,dungeon with {Id=new(102),HpBinding=new(hp2,5)}]:[dungeon],[],[],[rule],[],[],[],at);
            var source=new StageResourceIdentity(at.ResourcePath,new('1',64),new('2',64),at.ResourcePath+".symbol",new('3',64),new('4',64)){Archive=new(new('5',64),123)};
            var symbols=ImmutableDictionary<string,StageSymbol>.Empty.Add(hp.Name,hp);
            return new(6,source,secondMap?symbols.Add(hp2.Name,hp2):symbols,new(2,[1800,1800],null,300,3,[0,0,0,0],null,16,8,1,[83,2],300,[]),new(null,[],[],[],[],[]),[stage,stage with {WireIndex=1}],[]);
        }
    }
    private sealed class SirocoTerminalRuntimeSource:ILocalRaidSharedRuntimeServices,ILocalRaidSharedSirocoTerminalServices,ILocalRaidStageCatalog,ILocalRaidDungeonCatalog
    {
        public readonly RuntimeTime Clock=new();
        public TimeProvider Time=>Clock;
        private readonly StageProgram _program;
        private readonly SirocoBossFormSourceBindings _forms;
        private readonly ImmutableDictionary<(byte Stage,uint Id),LocalRaidDungeonDefinition> _dungeons;
        private readonly LocalRaidSharedSourceServices _qualifier;
        public SirocoTerminalRuntimeSource()
        {
            var at=new StageSourceSpan("siroco-terminal-race.etc",1,200,new('E',64));
            var archive=new StageArchiveIdentity(new('5',64),1000);
            var hp0=new StageSymbol(50,"101 DGN HP");
            var hp=new StageSymbol(226,"SIROCO HP");
            var die=new StageSymbol(231,"SIROCO DIE");
            var origin=new StageSymbol(224,"ORIGIN TYPE");
            var slots=Enumerable.Range(0,3).Select(i=>new SirocoBossDungeonSourceBinding(new(100000269+i),new(221+i,$"TRUECOFFIN{i+1} TYPE"))).ToImmutableArray();
            var damages=Enumerable.Range(0,3).Select(i=>new StageSymbol(227+i,$"TRUECOFFIN{i+1} DAMAGE")).ToArray();
            var symbols=slots.Select(s=>s.TypeSymbol).Append(origin).Append(hp).Append(die).Append(hp0).Concat(damages).ToImmutableDictionary(s=>s.Name);
            var stage0=new StageDefinition(0,"p0",new("f.img",0),null,[new(new(101),null,new(hp0,1),StageDungeonState.Open,1,null,null,null,null,at)],[],[],[],[],[],[],at);
            var setBossType=new StageSirocoSetBossType(at with {StartLine=10,EndLine=12});
            var formRule=new StageRule(0,new StageMapEnteredEvent(new(999999),at),[],[setBossType],at);
            var clearRule=new StageRule(1,new StageDungeonEvent(StageDungeonEventKind.Cleared,new(100000269),at),[],[new StageClearPhase(at)],at);
            var p2Dungeons=slots.Select(s=>new StageDungeonDefinition(s.Dungeon,"truecoffin",new(hp,10000),StageDungeonState.Open,1,null,null,null,null,at)).ToImmutableArray();
            var stage1=new StageDefinition(1,"p1",new("f.img",0),null,p2Dungeons,[],[],[formRule,clearRule],[],[],[],at);
            var res=new StageResourceIdentity(at.ResourcePath,new('1',64),new('2',64),at.ResourcePath+".symbol",new('3',64),new('4',64)){Archive=archive};
            _program=new(6,res,symbols,new(2,[1800,1800],null,0,0,[0,0,0,0],null,16,8,1,[83,2],300,[]),
                new(null,[],slots.Select((s,i)=>new StageSharedHpBinding(s.Dungeon,damages[i],true,at)).ToImmutableArray(),[],[],[]),[stage0,stage1],[]);
            int[] monsters=[109011149,109011279,109011144];int[] maps=[2,0,1];
            var formRows=Enumerable.Range(0,3).Select(i=>new SirocoBossFormSourceBinding(i,monsters[i],[maps[i],1],new(archive,$"monster/f{i}.mob",new((char)('A'+i),64)))).ToImmutableArray();
            _forms=SirocoBossFormSourceBindings.Freeze(_program,new(archive,"monster/dummy/Proc.act",new('D',64)),slots,formRows);
            LocalRaidDungeonDefinition BossDef(byte stg,uint id,uint mapId,char h)
            {
                var room=new LocalDungeonRoom(0,0,mapId,[new(109011200,100,3)]);
                return new(6,stg,id,new(h,64),new(id,95,0,0,0,room){Rooms=[room],ResourceHash=new((char)(h+1),64),
                    UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,EntryFatigueCost=0,RoomFatigueCost=0},null);
            }
            _dungeons=new[]
            {
                BossDef(0,101,1001,'6'),BossDef(1,100000269,100000862,'8'),BossDef(1,100000270,100000864,'A'),BossDef(1,100000271,100000866,'C')
            }.ToImmutableDictionary(d=>(d.StageIndex,d.Dungeon));
            _qualifier=new(this,this,_=>_forms,_=>null,Clock);
        }
        public bool TryGetOrdinary(byte type,out StageProgram value){value=_program;return type==6;}
        public bool TryGetOrdinary(byte type,byte stage,uint dungeon,out LocalRaidDungeonDefinition value)=>_dungeons.TryGetValue((stage,dungeon),out value!);
        public StageProgram GetProgram(byte type)=>_program;
        public LocalRaidDungeonDefinition GetDungeon(byte type,byte stage,uint dungeon)=>_dungeons[(stage,dungeon)];
        public bool Supports(LocalRaidSharedRuntimeEventKind kind,StageProgram program,LocalRaidDungeonDefinition? dungeon)=>program==_program;
        public LocalRaidMechanicsPlanner CreatePlanner(LocalRaidSharedPlanningContext c)
            =>new(c.Program,c.Stage,c.Mechanics,c.EvidenceId,c.TimestampFrequency,c.Utc.ToUnixTimeSeconds(),_forms);
        public LocalRaidSharedSirocoTerminalWitness QualifySirocoTerminal(LocalRaidSharedPlanningContext c,LocalRaidSharedSirocoTerminalInput i)
            =>_qualifier.QualifySirocoTerminal(c,i);
        public void PreQualifyPendingSirocoTerminal(LocalRaidSharedPlanningContext c,LocalRaidSharedSirocoTerminalInput i)
            =>_qualifier.PreQualifyPendingSirocoTerminal(c,i);
        public ImmutableArray<StageOwnerFact> Facts(LocalRaidSharedPlanningContext c)=>c.Kind switch
        {
            LocalRaidSharedRuntimeEventKind.SirocoTerminal=>_qualifier.Facts(c),
            LocalRaidSharedRuntimeEventKind.Enter=>[new StageOwnerDungeonOccurrence(StageDungeonEventKind.Entered,new(checked((int)c.ProposedRun!.Prepared.Dungeon)))],
            LocalRaidSharedRuntimeEventKind.Clock=>[new StageClockFact()],
            LocalRaidSharedRuntimeEventKind.SourceSymbol when c.SourceSymbol is {Key:226}=>[new StageOwnerSymbolValue(_program.Symbols["SIROCO HP"],checked((int)c.SourceSymbol.Value))],
            _=>[]
        };
        public bool Consumes(StageRuntimeRequest r)=>r is StageInitializedRequest or StageSymbolChangedRequest or StageSymbolPresenceRecordedRequest
            or StageDungeonStateChangedRequest or StagePhaseClearedRequest or LocalRaidSirocoFormEffect;
        public LocalRaidSharedSourceMaterialization MaterializeExternal(LocalRaidSharedPlanningContext c,StageExecutionPlan p,LocalRaidMechanicsSnapshot m)
        {
            var runs=LocalRaidSharedSourceServices.Runs(c);
            if(c.Kind==LocalRaidSharedRuntimeEventKind.Activation)
                m=m with {SharedSource=new(p.Scope,0,c.Tick,long.MaxValue,null,null,null,ImmutableDictionary<Guid,ImmutableArray<OzmaDomainEffect>>.Empty){PreparationStarted=true}};
            if(c.Kind==LocalRaidSharedRuntimeEventKind.Clock&&p.Scope.StageIndex==0)
            {
                var scope1=p.Scope with {StageIndex=1,PhaseGeneration=p.Scope.PhaseGeneration+1};
                var fresh=StageRuntimeKernel.Create(_program,scope1) with {ClockTick=c.Tick,Version=1};
                var formState=SirocoBossFormPlanner.Create(_forms,scope1,12345,SirocoBossFormPolicy.LocalPermutationAndRotateV1());
                var assigned=new SirocoBossFormPlanner().Plan(_forms,formState,new(scope1,0,Guid.NewGuid(),12345,_program.Stages[1].Rules[0].OrderedActions[0]),SirocoBossFormPolicy.LocalPermutationAndRotateV1()).After;
                var syms=assigned.SymbolValues.SetItem(226,500).SetItem(231,0);
                fresh=fresh with {Symbols=syms};
                var m1=new LocalRaidMechanicsSnapshot(scope1,m.Members){SirocoForms=assigned,
                    SharedSource=new(scope1,0,c.Tick,long.MaxValue,null,null,null,ImmutableDictionary<Guid,ImmutableArray<OzmaDomainEffect>>.Empty){PreparationStarted=true}};
                return new(fresh,m1,ImmutableDictionary<Guid,LocalRaidSharedRun>.Empty,LocalRaidSharedRuntimePhase.Running,
                    [new LocalRaidSharedPhaseEffect(p.Scope,c.EvidenceId,1,c.Tick)]);
            }
            if(p.OrderedRequests.Any(r=>r is StagePhaseClearedRequest))
            {
                var effects=ImmutableArray.CreateBuilder<LocalRaidSharedSourceEffect>();
                foreach(var run in runs.Values.Where(r=>r.Occupies).ToArray())
                {
                    var fence=new LocalRaidSharedRunFence(c.Runtime!.RaidId,c.Runtime.Generation,p.Scope.PhaseGeneration,run.PartyId,run.RunId,run.RoomGeneration,p.Scope.SourceIdentity,run.Prepared.Layout.ResourceHash);
                    runs=runs.SetItem(run.PartyId,run with {Phase=LocalDungeonPhase.Idle,PendingSirocoTerminal=null,
                        Members=run.Members.Select(mem=>mem with {Life=LocalRaidSharedMemberLife.Exited}).ToImmutableArray()});
                    effects.Add(new LocalRaidSharedKickEffect(p.Scope,c.EvidenceId,new(checked((int)run.Prepared.Dungeon)),StageKickPolicy.NoPenalty,[fence]));
                }
                effects.Add(new LocalRaidSharedPhaseEffect(p.Scope,c.EvidenceId,null,c.Tick));
                effects.Add(new LocalRaidSharedEndedEffect(p.Scope,c.EvidenceId,LocalRaidSharedEndReason.Completed));
                return new(p.After with {Symbols=p.After.Symbols.SetItem(231,1)},m,runs,LocalRaidSharedRuntimePhase.Ended,effects.ToImmutable());
            }
            return new(p.After,m,runs,LocalRaidSharedRuntimePhase.Running,[]);
        }
        public long? NextDue(LocalRaidSharedRuntime r)=>r.Stage.Scope.StageIndex==0?r.Origin.StartedAtTick+1000:null;
    }
}

internal static class LocalRaidSharedRuntimeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()=>LocalRaidSharedPartyTests.RuntimeCases();
}
