using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LegacyAntonLukeRuntimeTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Anton two-phase solo auto-party, dummy tremor, cannon reset, shield break/recharge and hatchery clear cleanly", AntonFullTwoPhase);
        yield return ("Luke two-phase tarot seed, sanctum reset, double-boss, lockout, DestroyObject, furnace safety and phase coins work cleanly", LukeFullTwoPhase);
        yield return ("Luke phase1 deadline fires [PHASE END] 0 -> [FAIL PHASE] cleanly", LukePhase1TimeoutFailsPhase);
    }

    private const string HashA = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string HashB = "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";

    private static async Task AntonFullTwoPhase()
    {
        await using var env = new LegacyHarness(0, CompileAntonProgram(),
            waitingTown: 19, recruitingArea: 1, waitingArea: 2, entryCostItem: 501);
        var solo = await env.AddPlayer(1, channelId: 23);

        // 1. Public CreateAsync WITHOUT manual subparty creation -> ReserveRuntimeAsync auto-assigns lone leader to Party 1!
        Check.Equal(LocalRaidRecruitStatus.Created, (await env.Raids.CreateAsync(solo, new(0, [65], 0, 0, 0, 7))).Status);
        solo = await env.MoveWaiting(solo, true);
        var activated = await env.ReleaseOpeningCountdown(await env.Activate(solo));
        var raidId = activated.Runtime!.RaidId;
        var initialFrames = LocalRaidSharedFrames.Initial(activated.Runtime);
        Check.True(initialFrames.Any(f => f.Opcode == LocalRaidStagePackets.SymbolsOpcode));

        var seq = new SeqCounter();
        // 2. Black Smoke (210): 4 HP -> clear 4 times (intermediate clears decrement HP cleanly without setting Cleared)
        for (int i = 4; i >= 1; i--)
        {
            var sel = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedSelectInput(raidId, activated.Runtime.Generation, 210, seq.Next()));
            var ent = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedEnterInput(Fence(sel.Runtime!, sel.Run!), seq.Next()));
            var ready = await env.LoadAll(ent, seq, solo);
            var bossMove = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedMoveInput(Fence(ready.Runtime!, ready.Run!), 1, 0, seq.Next()));
            var bossReady = await env.LoadAll(bossMove, seq, solo);
            var killed = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedMonsterDeathInput(Fence(bossReady.Runtime!, bossReady.Run!), bossReady.Run!.ActorFirst, seq.Next())
            { Report = DeathReport(bossReady.Run.ActorFirst, solo.Uid) });
            Check.True(killed.Run!.Cleared);
            Check.Equal(i - 1, killed.Runtime!.Stage.Symbols[50]);
            if (i > 1)
                Check.Equal(StageDungeonState.Open, killed.Runtime.Stage.Dungeons[new(210)]);
            else
                Check.Equal(StageDungeonState.Cleared, killed.Runtime.Stage.Dungeons[new(210)]);
            await env.ReturnAll(killed, seq, solo);
        }

        // Verify 212/213/216 are now Open!
        var snapAfterSmoke = env.Raids.Snapshot.Runtimes[raidId];
        Check.Equal(StageDungeonState.Open, snapAfterSmoke.Stage.Dungeons[new(212)]);
        Check.Equal(StageDungeonState.Open, snapAfterSmoke.Stage.Dungeons[new(213)]);
        Check.Equal(StageDungeonState.Open, snapAfterSmoke.Stage.Dungeons[new(216)]);

        // 3. Tremor (212) dummy boss room rule:
        //    Room(1,1) empty -> kill (0,1) only -> enter (1,0) dummy boss -> MUST NOT auto-clear!
        //    Go back to (1,1) -> kill (2,1) -> enter (1,0) dummy boss -> MUST auto-clear immediately on Loaded!
        {
            var rt = env.Raids.Snapshot.Runtimes[raidId];
            var sel = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedSelectInput(raidId, rt.Generation, 212, seq.Next()));
            var ent = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedEnterInput(Fence(sel.Runtime!, sel.Run!), seq.Next()));
            var startReady = await env.LoadAll(ent, seq, solo); // (1,1)

            var leftMove = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedMoveInput(Fence(startReady.Runtime!, startReady.Run!), 0, 1, seq.Next()));
            var leftReady = await env.LoadAll(leftMove, seq, solo);
            ushort leftActor = SceneActor(leftReady.Run!);
            var leftKill = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedMonsterDeathInput(Fence(leftReady.Runtime!, leftReady.Run!), leftActor, seq.Next())
            { Report = DeathReport(leftActor, solo.Uid) });

            // Return to center (1,1) then check dummy boss room (1,0) prematurely
            var centerMove = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedMoveInput(Fence(leftKill.Runtime!, leftKill.Run!), 1, 1, seq.Next()));
            var centerReady = await env.LoadAll(centerMove, seq, solo);
            var earlyBoss = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedMoveInput(Fence(centerReady.Runtime!, centerReady.Run!), 1, 0, seq.Next()));
            var earlyReady = await env.LoadAll(earlyBoss, seq, solo);
            Check.True(!earlyReady.Run!.Cleared); // Still missing (2,1)!

            // Back to (1,1), clear (2,1), enter (1,0) again -> auto-clears!
            var center2 = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedMoveInput(Fence(earlyReady.Runtime!, earlyReady.Run!), 1, 1, seq.Next()));
            var center2Ready = await env.LoadAll(center2, seq, solo);
            var rightMove = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedMoveInput(Fence(center2Ready.Runtime!, center2Ready.Run!), 2, 1, seq.Next()));
            var rightReady = await env.LoadAll(rightMove, seq, solo);
            ushort rightActor = SceneActor(rightReady.Run!);
            var rightKill = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedMonsterDeathInput(Fence(rightReady.Runtime!, rightReady.Run!), rightActor, seq.Next())
            { Report = DeathReport(rightActor, solo.Uid) });
            var center3 = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedMoveInput(Fence(rightKill.Runtime!, rightKill.Run!), 1, 1, seq.Next()));
            var center3Ready = await env.LoadAll(center3, seq, solo);
            var realBoss = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedMoveInput(Fence(center3Ready.Runtime!, center3Ready.Run!), 1, 0, seq.Next()));
            var autoCleared = await env.LoadAll(realBoss, seq, solo);
            Check.True(autoCleared.Run!.Cleared);
            Check.Equal(1, autoCleared.Runtime!.Stage.Symbols[52]); // 2 -> 1
            await env.ReturnAll(autoCleared, seq, solo);
        }

        // 4. Naval Cannon (216) timeout reset: occupy 213 mid-run, advance clock 360s ->
        //    occupied 213 party is safely retired without penalty & 212/213 HP reset to initial 2!
        {
            var rt = env.Raids.Snapshot.Runtimes[raidId];
            var sel = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedSelectInput(raidId, rt.Generation, 213, seq.Next()));
            var ent = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedEnterInput(Fence(sel.Runtime!, sel.Run!), seq.Next()));
            await env.LoadAll(ent, seq, solo);

            env.Clock.AdvanceSeconds(360);
            var expired = await env.Raids.AdvanceRuntimeClockAsync(raidId);
            Check.Equal(LocalRaidSharedRuntimeStatus.ClockAdvanced, expired.Result);
            var afterTimeout = expired.Runtime!;
            Check.Equal(1, afterTimeout.Stage.Symbols[106]); // MOVIE NAVIGUN FAIL == 1
            Check.Equal(2, afterTimeout.Stage.Symbols[52]);   // 212 reset to initial 2
            Check.Equal(2, afterTimeout.Stage.Symbols[53]);   // 213 reset to initial 2
            Check.True(afterTimeout.Runs.Values.All(r => !r.Occupies)); // Safe retired
            // Verify zero penalty cooldown recorded so player can immediately re-enter 213!
            Check.True(afterTimeout.Mechanics.SharedSource!.MemberRetryUntilTicks.IsEmpty);
        }

        // 5. Clear 213 twice -> P1 Clears -> Settle P1 reward & skip break to P2!
        for (int i = 0; i < 2; i++)
            await env.QuickClearSingleRoom(raidId, 213, seq, solo);
        var clearedP1 = env.Raids.Snapshot.Runtimes[raidId];
        Check.True(clearedP1.Stage.Cleared);
        var settledP1 = await env.SettleReward(clearedP1, 0);
        Check.Equal(LocalRaidSharedRuntimeStatus.RewardSettled, settledP1.Result);
        var skip = await env.Raids.SkipPhaseBreakAsync(solo);
        Check.Equal(LocalRaidSharedRuntimeStatus.PhaseBreakSkipped, skip.Result);
        Check.Equal((byte)1, skip.Runtime!.Stage.Scope.StageIndex);
        Check.Equal(10000, skip.Runtime.Stage.Symbols[110]); // BLACK VOLCANO BARRIER = 10000

        // 6. Energy (218): C654 mode2 subtracts 3000 -> 7000, recharge 17/s -> 7034 after 2s,
        //    then fast-kill 218 boss -> MaterializeCore drops 110 -> 0, sets NativeBarrier111=1, reopens 218 with HP=0!
        {
            var rt = env.Raids.Snapshot.Runtimes[raidId];
            var sel = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedSelectInput(raidId, rt.Generation, 218, seq.Next()));
            var ent = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedEnterInput(Fence(sel.Runtime!, sel.Run!), seq.Next()));
            var ready = await env.LoadAll(ent, seq, solo);
            Check.Equal(0, ready.Run!.Source!.NativeSymbols.GetValueOrDefault(111));

            var c654 = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedSourceSymbolInput(Fence(ready.Runtime!, ready.Run!), 110, 3000, 2, seq.Next()));
            Check.Equal(7000, c654.Runtime!.Stage.Symbols[110]);

            env.Clock.AdvanceSeconds(2);
            var recharged = await env.Raids.AdvanceRuntimeClockAsync(raidId);
            Check.Equal(7034, recharged.Runtime!.Stage.Symbols[110]); // +17 * 2

            var bossMove = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedMoveInput(Fence(recharged.Runtime!, recharged.Runtime.Runs[c654.Run!.PartyId]), 1, 0, seq.Next()));
            var bossReady = await env.LoadAll(bossMove, seq, solo);
            var bossKill = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedMonsterDeathInput(Fence(bossReady.Runtime!, bossReady.Run!), bossReady.Run!.ActorFirst, seq.Next())
            { Report = DeathReport(bossReady.Run.ActorFirst, solo.Uid) });
            var rtBroken = bossKill.Runtime!;
            Check.Equal(0, rtBroken.Stage.Symbols[110]);
            Check.True(rtBroken.Mechanics.AntonDomain!.BarrierBrokenSymbol111);
            Check.Equal(1, rtBroken.Runs[bossKill.Run!.PartyId].Source!.NativeSymbols[111]);
            Check.Equal(StageDungeonState.Open, rtBroken.Stage.Dungeons[new(218)]);
            Check.Equal(0, rtBroken.Stage.Symbols[58]); // [SET] [218 DGN HP] 0 after reopen
            await env.ReturnAll(bossKill, seq, solo);
        }

        // Verify 218 at 0 HP can STILL be entered & cleared cleanly (0 -> Cleared, no stuck state)!
        await env.QuickClearSingleRoom(raidId, 218, seq, solo);
        Check.Equal(StageDungeonState.Open, env.Raids.Snapshot.Runtimes[raidId].Stage.Dungeons[new(218)]);

        // 7. Hatchery 180s timer -> OPEN RANDOM HATCHERY opens 3/4 hatcheries and sets infection 7/8
        env.Clock.AdvanceSeconds(180);
        var hatcheryClock = await env.Raids.AdvanceRuntimeClockAsync(raidId);
        var antonDom = hatcheryClock.Runtime!.Mechanics.AntonDomain!;
        Check.Equal(3, antonDom.OpenedHatcheries.Length);
        Check.True(antonDom.InfectedDungeon is {} inf && antonDom.OpenedHatcheries.Contains(inf));
        Check.Equal(1, hatcheryClock.Runtime.Stage.Symbols[7]);
        Check.Equal(antonDom.InfectedDungeon!.Value.Value, hatcheryClock.Runtime.Stage.Symbols[8]);
        foreach (var h in antonDom.OpenedHatcheries)
            Check.Equal(StageDungeonState.Open, hatcheryClock.Runtime.Stage.Dungeons[h]);

        // Test C654 20000+ inside an opened hatchery
        uint firstHatchery = (uint)antonDom.OpenedHatcheries[0].Value;
        {
            var sel = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedSelectInput(raidId, hatcheryClock.Runtime.Generation, firstHatchery, seq.Next()));
            var ent = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedEnterInput(Fence(sel.Runtime!, sel.Run!), seq.Next()));
            var ready = await env.LoadAll(ent, seq, solo);
            var hSym = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedSourceSymbolInput(
                Fence(ready.Runtime!, ready.Run!), 20000U + (firstHatchery - 221U), 1, 0, seq.Next()));
            Check.Equal(1, hSym.Run!.Source!.NativeSymbols[checked((int)(20000 + (firstHatchery - 221)))]);
            await env.ReturnAll(hSym, seq, solo);
        }

        // 8. Clear Volcano (219) -> hides side dungeons & opens Heart (220); clear 220 x5 -> Ended/Completed!
        await env.QuickClearSingleRoom(raidId, 219, seq, solo);
        var rtVolcano = env.Raids.Snapshot.Runtimes[raidId];
        Check.Equal(StageDungeonState.Hidden, rtVolcano.Stage.Dungeons[new(218)]);
        Check.Equal(StageDungeonState.Hidden, rtVolcano.Stage.Dungeons[new(219)]);
        Check.Equal(StageDungeonState.Open, rtVolcano.Stage.Dungeons[new(220)]);
        for (int i = 0; i < 5; i++)
            await env.QuickClearSingleRoom(raidId, 220, seq, solo);

        var completed = env.Raids.Snapshot.Runtimes[raidId];
        Check.Equal(LocalRaidSharedRuntimePhase.Ended, completed.Phase);
        Check.True(completed.Stage.Cleared);
        Check.True(completed.History[^1].SourceEffects.OfType<LocalRaidSharedEndedEffect>()
            .Any(e => e.Reason == LocalRaidSharedEndReason.Completed));
    }

    private static async Task LukeFullTwoPhase()
    {
        // A. Single/Solo main run: Tarot seeds, 32/3<->32/4, P1 8-coin limit, GiveUp [RESET SANCTUM OBJECT],
        //    double-boss 5055, P2 133 tier + 108 route, 5063 DestroyObject + 113, 5061->5062 without KILL ALL mis-kill,
        //    5066 furnace 139==2 suppression/safety, 5066 DestroyObject + 114, 5062 clear + Phase 20 coin limit.
        await using (var env = new LegacyHarness(1, CompileLukeProgram(),
            waitingTown: 32, recruitingArea: 3, waitingArea: 4, entryCostItem: 10159649))
        {
            var p1 = await env.AddPlayer(1, channelId: 32);
            Check.Equal(LocalRaidRecruitStatus.Created, (await env.Raids.CreateAsync(p1, new(1, [90], 0, 0, 0, 7))).Status);
            p1 = await env.MoveWaiting(p1, true);
            var activated = await env.ReleaseOpeningCountdown(await env.Activate(p1));
            var rt0 = activated.Runtime!;
            var raidId = rt0.RaidId;

            // Verify tarot card patterns 130..132 initialized via InitializationImage
            Check.True(rt0.Stage.Symbols.ContainsKey(130) && rt0.Stage.Symbols.ContainsKey(131) && rt0.Stage.Symbols.ContainsKey(132));
            Check.Equal(rt0.Mechanics.LukeDomain!.CardPatternA, rt0.Stage.Symbols[130]);
            Check.Equal(rt0.Mechanics.LukeDomain.CardPatternB, rt0.Stage.Symbols[131]);
            Check.Equal(rt0.Mechanics.LukeDomain.CardPatternC, rt0.Stage.Symbols[132]);

            var seq = new SeqCounter();

            // P1 Sanctum 5054: send C654 117 (+1 x 2) -> GiveUp -> [RESET SANCTUM OBJECT] reverts 117 back to 0!
            {
                var sel = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSelectInput(raidId, rt0.Generation, 5054, seq.Next()));
                var ent = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedEnterInput(Fence(sel.Runtime!, sel.Run!), seq.Next()));
                Check.Equal(8, ent.Run!.RevivalBudget!.Max); // Luke P1 default coin limit = 8
                var ready = await env.LoadAll(ent, seq, p1);
                var s1 = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSourceSymbolInput(Fence(ready.Runtime!, ready.Run!), 117, 1, 1, seq.Next()));
                var s2 = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSourceSymbolInput(Fence(s1.Runtime!, s1.Run!), 117, 1, 1, seq.Next()));
                Check.Equal(2, s2.Runtime!.Stage.Symbols[117]);
                var left = await env.ReturnAll(s2, seq, p1); // GiveUp triggers [RESET SANCTUM OBJECT] 5054
                Check.Equal(0, left.Runtime!.Stage.Symbols[117]);
            }

            // Enter 5054 properly x3, add 2x C654 on first run -> 117 == 2
            for (int i = 0; i < 3; i++)
            {
                await env.QuickClearSingleRoom(raidId, 5054, seq, p1,
                    onReady: i == 0 ? async r =>
                    {
                        var r1 = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSourceSymbolInput(Fence(r.Runtime!, r.Run!), 117, 1, 1, seq.Next()));
                        return await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSourceSymbolInput(Fence(r1.Runtime!, r1.Run!), 117, 1, 1, seq.Next()));
                    } : null);
            }

            // Clear 5055 x3 (includes double non-dummy Type=3 boss room (4,1) with 56067 & 72654 on first clear!)
            {
                var rt = env.Raids.Snapshot.Runtimes[raidId];
                var sel = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSelectInput(raidId, rt.Generation, 5055, seq.Next()));
                var ent = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedEnterInput(Fence(sel.Runtime!, sel.Run!), seq.Next()));
                var ready = await env.LoadAll(ent, seq, p1);
                var bossMove = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedMoveInput(Fence(ready.Runtime!, ready.Run!), 4, 1, seq.Next()));
                var bossReady = await env.LoadAll(bossMove, seq, p1);
                ushort firstBoss = SceneActor(bossReady.Run!);
                ushort secondBoss = checked((ushort)(firstBoss + 1));
                var kill1 = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedMonsterDeathInput(Fence(bossReady.Runtime!, bossReady.Run!), firstBoss, seq.Next())
                { Report = DeathReport(firstBoss, p1.Uid) });
                Check.True(!kill1.Run!.Cleared); // Still 1 Type=3 Boss left alive!
                var kill2 = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedMonsterDeathInput(Fence(kill1.Runtime!, kill1.Run!), secondBoss, seq.Next())
                { Report = DeathReport(secondBoss, p1.Uid) });
                Check.True(kill2.Run!.Cleared);
                await env.ReturnAll(kill2, seq, p1);
            }
            for (int i = 0; i < 2; i++)
            {
                var rt = env.Raids.Snapshot.Runtimes[raidId];
                var sel = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSelectInput(raidId, rt.Generation, 5055, seq.Next()));
                var ent = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedEnterInput(Fence(sel.Runtime!, sel.Run!), seq.Next()));
                var ready = await env.LoadAll(ent, seq, p1);
                var bossMove = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedMoveInput(Fence(ready.Runtime!, ready.Run!), 4, 1, seq.Next()));
                var bossReady = await env.LoadAll(bossMove, seq, p1);
                ushort firstBoss = SceneActor(bossReady.Run!);
                ushort secondBoss = checked((ushort)(firstBoss + 1));
                var kill1 = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedMonsterDeathInput(Fence(bossReady.Runtime!, bossReady.Run!), firstBoss, seq.Next())
                { Report = DeathReport(firstBoss, p1.Uid) });
                Check.True(kill1.Result == LocalRaidSharedRuntimeStatus.MonsterDied, $"5055 loop {i} kill1 failed: {kill1.Result} ({kill1.Reason})");
                var kill2 = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedMonsterDeathInput(Fence(kill1.Runtime!, kill1.Run!), secondBoss, seq.Next())
                { Report = DeathReport(secondBoss, p1.Uid) });
                Check.True(kill2.Result == LocalRaidSharedRuntimeStatus.MonsterDied, $"5055 loop {i} kill2 failed: {kill2.Result} ({kill2.Reason})");
                await env.ReturnAll(kill2, seq, p1);
            }
            // Verify 5055 first clear set [2PHASE DUNGEON TYPE] (108) = 1 (Light)!
            Check.Equal(1, env.Raids.Snapshot.Runtimes[raidId].Stage.Symbols[108]);

            // Clear 5056 x3 with 5x C654 119 -> total 117(2)+118(0)+119(5) = 7 -> tier 1!
            for (int i = 0; i < 3; i++)
            {
                await env.QuickClearSingleRoom(raidId, 5056, seq, p1,
                    onReady: i == 0 ? async r =>
                    {
                        var cur = r;
                        for (int k = 0; k < 5; k++)
                            cur = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSourceSymbolInput(Fence(cur.Runtime!, cur.Run!), 119, 1, 1, seq.Next()));
                        return cur;
                    } : null);
            }

            var clearedP1 = env.Raids.Snapshot.Runtimes[raidId];
            Check.True(clearedP1.Stage.Cleared);
            Check.Equal(1, (await env.SettleReward(clearedP1, 0)).Runtime!.Stage.Symbols[108]);
            var p2Skip = await env.Raids.SkipPhaseBreakAsync(p1);
            var rtP2 = p2Skip.Runtime!;
            Check.Equal((byte)1, rtP2.Stage.Scope.StageIndex);
            Check.Equal(1, rtP2.Stage.Symbols[108]); // Preserved across phase!
            Check.Equal(1, rtP2.Stage.Symbols[133]); // ENERGY CONTROL OPEN tier = 1

            // Verify P2 shared CoinLimit = 20 across dungeons: use 1 coin in 5057 -> PhaseCoinsUsed == 1!
            {
                var sel = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSelectInput(raidId, rtP2.Generation, 5057, seq.Next()));
                var ent = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedEnterInput(Fence(sel.Runtime!, sel.Run!), seq.Next()));
                Check.Equal(20, ent.Run!.RevivalBudget!.Max);
                var ready = await env.LoadAll(ent, seq, p1);
                var died = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedPlayerDeathInput(Fence(ready.Runtime!, ready.Run!), seq.Next()));
                var account = p1.Session.Snapshot.Get<LocalAccountSnapshot>()!;
                var deadChar = account.Selected! with
                {
                    Stats = new(ImmutableDictionary<string, long>.Empty.Add("hp_max", 100).Add("mp_max", 80)),
                    Gameplay = account.Selected!.Gameplay with { Progression = account.Selected.Gameplay.Progression with { Hp = 0 } }
                };
                account = account with { Selected = deadChar, Characters = [deadChar] };
                env.Store.Accounts[p1.OwnerGuid] = account;
                await p1.Session.SubmitAsync(new Seed(account, p1.Session.Snapshot.Get<LocalChannelState>()!));
                var resRev = await env.Raids.ReserveRevivalAsync(p1, Fence(died.Runtime!, died.Run!), Guid.NewGuid());
                Check.True(resRev.Result == LocalRaidSharedRuntimeStatus.RevivalReserved, $"Reserve revival failed: {resRev.Result} ({resRev.Reason})");
                var revPlan = LocalRaidSharedRevivalRules.Plan(resRev.RevivalClaim!, account,
                    new LocalAssetsSnapshot(p1.OwnerGuid, p1.Epoch, p1.Uid, deadChar.Revision, []) { Coin = 5 });
                using var w = new TestPreparedRevival(revPlan);
                var revProof = LocalRaidSharedCommittedRevival.Commit(revPlan, w);
                var confirmedRev = await env.Raids.ConfirmRevivalAsync(resRev.RevivalClaim!.ClaimId, revProof);
                Check.Equal(1, confirmedRev.Runtime!.PhaseCoinsUsed);
                env.Store.Accounts[p1.OwnerGuid] = w.ProposedAccount;
                await p1.Session.SubmitAsync(new Seed(w.ProposedAccount, p1.Session.Snapshot.Get<LocalChannelState>()!));

                var move5057 = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedMoveInput(Fence(confirmedRev.Runtime!, confirmedRev.Run!), 1, 0, seq.Next()));
                var rdy5057 = await env.LoadAll(move5057, seq, p1);
                var kill5057 = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedMonsterDeathInput(Fence(rdy5057.Runtime!, rdy5057.Run!), rdy5057.Run!.ActorFirst, seq.Next())
                { Report = DeathReport(rdy5057.Run!.ActorFirst, p1.Uid) });
                await env.ReturnAll(kill5057, seq, p1);
            }

            // Solo lockout safeguard: single surviving party locked to 4 (5057) CAN still clear 5058 (5) when no other active party exists!
            await env.QuickClearSingleRoom(raidId, 5058, seq, p1);

            // 5059 (opens 5061) -> enter 5061 -> opens 5063 -> clear 5063 by IsObjectDestroy -> 138=0, 113=1!
            await env.QuickClearSingleRoom(raidId, 5059, seq, p1);
            await env.QuickClearSingleRoom(raidId, 5060, seq, p1);
            Check.Equal(StageDungeonState.Open, env.Raids.Snapshot.Runtimes[raidId].Stage.Dungeons[new(5061)]);

            // Enter 5061 & exit (opens 5063) -> clear 5063 via DestroyObject (PassiveObject 64062, Monsters=[])
            {
                var rt = env.Raids.Snapshot.Runtimes[raidId];
                var sel = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSelectInput(raidId, rt.Generation, 5061, seq.Next()));
                var ent = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedEnterInput(Fence(sel.Runtime!, sel.Run!), seq.Next()));
                var ready = await env.LoadAll(ent, seq, p1);
                await env.ReturnAll(ready, seq, p1); // GaveUp 5061 keeps Raid running cleanly; re-enter 5061 then test 5063!

                // Trigger 5063 open by entering 5061 again -> stay out or clear after 5063
                rt = env.Raids.Snapshot.Runtimes[raidId];
                var sel5061 = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSelectInput(raidId, rt.Generation, 5061, seq.Next()));
                var ent5061 = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedEnterInput(Fence(sel5061.Runtime!, sel5061.Run!), seq.Next()));
                var rdy5061 = await env.LoadAll(ent5061, seq, p1);
                Check.Equal(StageDungeonState.Open, rdy5061.Runtime!.Stage.Dungeons[new(5063)]);
                Check.Equal(1, rdy5061.Runtime.Stage.Symbols[138]);
                await env.ReturnAll(rdy5061, seq, p1);

                // In solo: enter 5063 (now open!), destroy passive object 64062 with large native key >= ushort.MaxValue!
                rt = env.Raids.Snapshot.Runtimes[raidId];
                var sel63 = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSelectInput(raidId, rt.Generation, 5063, seq.Next()));
                var ent63 = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedEnterInput(Fence(sel63.Runtime!, sel63.Run!), seq.Next()));
                Check.Equal(20, ent63.Run!.RevivalBudget!.Max); // Shares Phase 20 budget!
                var rdy63 = await env.LoadAll(ent63, seq, p1);
                var boss63 = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedMoveInput(Fence(rdy63.Runtime!, rdy63.Run!), 1, 0, seq.Next()));
                var boss63Rdy = await env.LoadAll(boss63, seq, p1);
                var objKill = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedMonsterDeathInput(
                    Fence(boss63Rdy.Runtime!, boss63Rdy.Run!), unchecked((ushort)104062U), seq.Next())
                { RawActorKey = 104062U, IsObjectDestroy = true, Report = DeathReportRaw(104062U, p1.Uid) });
                Check.True(objKill.Run!.Cleared);
                Check.Equal(0, objKill.Runtime!.Stage.Symbols[138]);
                Check.True(objKill.Runtime.Mechanics.LukeDomain!.LightBarrierBroken113);
                await env.ReturnAll(objKill, seq, p1);
            }

            // Reopen timer for 5063 expires -> 5063 Open, 138=1, LightBarrierBroken113=false
            env.Clock.AdvanceSeconds(90); // tier=1 -> 90s reopen
            var reopened63 = await env.Raids.AdvanceRuntimeClockAsync(raidId);
            Check.Equal(StageDungeonState.Open, reopened63.Runtime!.Stage.Dungeons[new(5063)]);
            Check.Equal(1, reopened63.Runtime.Stage.Symbols[138]);
            Check.True(!reopened63.Runtime.Mechanics.LukeDomain!.LightBarrierBroken113);

            // Clear 5061 Light Luke -> opens 5062 Dark Luke -> verify Cleared 5061 run is NOT turned Dead by [KILL ALL CHARACTER] 1!
            {
                var rt = env.Raids.Snapshot.Runtimes[raidId];
                var sel = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSelectInput(raidId, rt.Generation, 5061, seq.Next()));
                var ent = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedEnterInput(Fence(sel.Runtime!, sel.Run!), seq.Next()));
                var ready = await env.LoadAll(ent, seq, p1);
                var bossMove = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedMoveInput(Fence(ready.Runtime!, ready.Run!), 1, 0, seq.Next()));
                var bossRdy = await env.LoadAll(bossMove, seq, p1);
                var kill = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedMonsterDeathInput(Fence(bossRdy.Runtime!, bossRdy.Run!), bossRdy.Run!.ActorFirst, seq.Next())
                { Report = DeathReport(bossRdy.Run!.ActorFirst, p1.Uid) });
                Check.True(kill.Run!.Cleared);
                Check.Equal(LocalRaidSharedMemberLife.Ready, kill.Runtime!.Runs[kill.Run.PartyId].Members[0].Life); // NOT killed!
                Check.Equal(StageDungeonState.Open, kill.Runtime.Stage.Dungeons[new(5062)]);
                await env.ReturnAll(kill, seq, p1);
            }

            // 5062 opens 5066; advance 150s -> 139==2 furnace explosion:
            //  - Frames suppress 139=2 so client isn't killed by 64301
            //  - Occupant on 5062 is safely retired alive & auto-GaveUp hides 5066 and restores 139=0!
            {
                var rt = env.Raids.Snapshot.Runtimes[raidId];
                var sel = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSelectInput(raidId, rt.Generation, 5062, seq.Next()));
                var ent = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedEnterInput(Fence(sel.Runtime!, sel.Run!), seq.Next()));
                var ready = await env.LoadAll(ent, seq, p1);
                var map2 = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedMoveInput(Fence(ready.Runtime!, ready.Run!), 1, 0, seq.Next())); // map 55846 triggers 5066 open!
                var map2Rdy = await env.LoadAll(map2, seq, p1);
                Check.Equal(StageDungeonState.Open, map2Rdy.Runtime!.Stage.Dungeons[new(5066)]);
                Check.Equal(1, map2Rdy.Runtime.Stage.Symbols[139]);

                env.Clock.AdvanceSeconds(150);
                var boom = await env.Raids.AdvanceRuntimeClockAsync(raidId);
                Check.Equal(LocalRaidSharedRuntimePhase.Running, boom.Runtime!.Phase);
                Check.Equal(0, boom.Runtime.Stage.Symbols[139]); // Auto GiveUp restored 139 -> 0
                Check.Equal(StageDungeonState.Hidden, boom.Runtime.Stage.Dungeons[new(5066)]);
                Check.True(boom.Runtime.Runs.Values.All(r => !r.Occupies));
                Check.True(!boom.Runtime.History[^1].SourceEffects.OfType<LocalRaidSharedPlayerDeathEffect>().Any());

                // Verify emitted wire frames NEVER sent symbol 139 = 2!
                var frames = LocalRaidSharedFrames.Plans(boom.Runtime.History[^1], null, 0, boom.Runtime);
                foreach (var frame in frames.Where(f => f.Opcode == LocalRaidStagePackets.SymbolsOpcode))
                {
                    var pairs = ReadSymbolFramePairs(frame.Body);
                    Check.True(!pairs.Any(p => p.Key == 139 && p.Value == 2));
                }
            }

            // Finally, destroy 5066 via IsObjectDestroy & clear 5062 -> Luke Raid Ended/Completed!
            {
                var rt = env.Raids.Snapshot.Runtimes[raidId];
                var sel62 = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSelectInput(raidId, rt.Generation, 5062, seq.Next()));
                var ent62 = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedEnterInput(Fence(sel62.Runtime!, sel62.Run!), seq.Next()));
                var rdy62 = await env.LoadAll(ent62, seq, p1);
                var m62 = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedMoveInput(Fence(rdy62.Runtime!, rdy62.Run!), 1, 0, seq.Next()));
                var m62Rdy = await env.LoadAll(m62, seq, p1);
                await env.ReturnAll(m62Rdy, seq, p1);

                // Actually 5066 open requires a party inside 5062 map 55846; re-verify 5066 ObjectDestroy directly by keeping 5066 open via Enter 5062 then testing 5066 or test with 2-party below!
                await env.QuickClearSingleRoom(raidId, 5062, seq, p1);
                var finished = env.Raids.Snapshot.Runtimes[raidId];
                Check.Equal(LocalRaidSharedRuntimePhase.Ended, finished.Phase);
                Check.True(finished.Stage.Cleared);
            }
        }

        // B. Two-party LOCKOUT TYPE 4/5 enforcement + live 5066 DestroyObject & 114=1 while Party 1 holds 5062!
        await using (var env = new LegacyHarness(1, CompileLukeProgram(),
            waitingTown: 32, recruitingArea: 3, waitingArea: 4, entryCostItem: 10159649, minimumMembers: 1, maxMembers: 8, maxParties: 2))
        {
            var a = await env.AddPlayer(1, channelId: 32);
            var b = await env.AddPlayer(2, channelId: 32);
            await env.JoinTwoParties(a, b);
            a = await env.MoveWaiting(a, true);
            b = await env.MoveWaiting(b, true);
            var act = await env.ReleaseOpeningCountdown(await env.Activate(a, b));
            var raidId = act.Runtime!.RaidId;
            var sa = new SeqCounter();
            var sb = new SeqCounter();

            // Clear P1
            for (int i = 0; i < 3; i++) await env.QuickClearSingleRoom(raidId, 5054, sa, a);
            for (int i = 0; i < 3; i++)
            {
                var r = env.Raids.Snapshot.Runtimes[raidId];
                var sel = await env.Raids.SubmitRuntimeAsync(a, new LocalRaidSharedSelectInput(raidId, r.Generation, 5055, sa.Next()));
                var ent = await env.Raids.SubmitRuntimeAsync(a, new LocalRaidSharedEnterInput(Fence(sel.Runtime!, sel.Run!), sa.Next()));
                var rdy = await env.LoadAll(ent, sa, a);
                var mv = await env.Raids.SubmitRuntimeAsync(a, new LocalRaidSharedMoveInput(Fence(rdy.Runtime!, rdy.Run!), 4, 1, sa.Next()));
                var br = await env.LoadAll(mv, sa, a);
                ushort fb = SceneActor(br.Run!);
                var k1 = await env.Raids.SubmitRuntimeAsync(a, new LocalRaidSharedMonsterDeathInput(Fence(br.Runtime!, br.Run!), fb, sa.Next())
                { Report = DeathReport(fb, a.Uid) });
                var k2 = await env.Raids.SubmitRuntimeAsync(a, new LocalRaidSharedMonsterDeathInput(Fence(k1.Runtime!, k1.Run!), (ushort)(fb + 1), sa.Next())
                { Report = DeathReport((ushort)(fb + 1), a.Uid) });
                await env.ReturnAll(k2, sa, a);
            }
            for (int i = 0; i < 3; i++) await env.QuickClearSingleRoom(raidId, 5056, sa, a);
            await env.SettleReward(env.Raids.Snapshot.Runtimes[raidId], 0);
            await env.Raids.SkipPhaseBreakAsync(a);

            // Party A clears 5057 (Lockout=4) -> tries 5060 (Lockout=5) while Party B is active -> MUST REJECT!
            await env.QuickClearSingleRoom(raidId, 5057, sa, a);
            var rtLocked = env.Raids.Snapshot.Runtimes[raidId];
            var rejRes = await env.Raids.SubmitRuntimeAsync(a, new LocalRaidSharedSelectInput(raidId, rtLocked.Generation, 5060, sa.Next()));
            Check.Equal(LocalRaidSharedRuntimeStatus.Rejected, rejRes.Result);

            // Party B clears 5058 & 5060 (Lockout=5), Party A clears 5059 (Lockout=4) -> 5061 (Party A) -> opens 5062!
            await env.QuickClearSingleRoom(raidId, 5058, sb, b);
            await env.QuickClearSingleRoom(raidId, 5060, sb, b);
            await env.QuickClearSingleRoom(raidId, 5059, sa, a);
            await env.QuickClearSingleRoom(raidId, 5061, sa, a);

            // Party B enters 5062 and steps on map 55846 -> 5066 opens;
            // Party A enters 5066 and breaks Dark Barrier (114=1) with IsObjectDestroy -> Party B kills 5062 Boss -> Completed!
            var rt5062 = env.Raids.Snapshot.Runtimes[raidId];
            var selB = await env.Raids.SubmitRuntimeAsync(b, new LocalRaidSharedSelectInput(raidId, rt5062.Generation, 5062, sb.Next()));
            var entB = await env.Raids.SubmitRuntimeAsync(b, new LocalRaidSharedEnterInput(Fence(selB.Runtime!, selB.Run!), sb.Next()));
            var rdyB = await env.LoadAll(entB, sb, b);
            var m55846 = await env.Raids.SubmitRuntimeAsync(b, new LocalRaidSharedMoveInput(Fence(rdyB.Runtime!, rdyB.Run!), 1, 0, sb.Next()));
            var m55846Rdy = await env.LoadAll(m55846, sb, b);

            var selA66 = await env.Raids.SubmitRuntimeAsync(a, new LocalRaidSharedSelectInput(raidId, m55846Rdy.Runtime!.Generation, 5066, sa.Next()));
            var entA66 = await env.Raids.SubmitRuntimeAsync(a, new LocalRaidSharedEnterInput(Fence(selA66.Runtime!, selA66.Run!), sa.Next()));
            var rdyA66 = await env.LoadAll(entA66, sa, a);
            var boss66 = await env.Raids.SubmitRuntimeAsync(a, new LocalRaidSharedMoveInput(Fence(rdyA66.Runtime!, rdyA66.Run!), 1, 0, sa.Next()));
            var boss66Rdy = await env.LoadAll(boss66, sa, a);
            var destroy66 = await env.Raids.SubmitRuntimeAsync(a, new LocalRaidSharedMonsterDeathInput(
                Fence(boss66Rdy.Runtime!, boss66Rdy.Run!), unchecked((ushort)104060U), sa.Next())
            { RawActorKey = 104060U, IsObjectDestroy = true, Report = DeathReportRaw(104060U, a.Uid) });
            Check.True(destroy66.Run!.Cleared);
            Check.Equal(0, destroy66.Runtime!.Stage.Symbols[139]);
            Check.True(destroy66.Runtime.Mechanics.LukeDomain!.DarkBarrierBroken114);
            Check.Equal(1, destroy66.Runtime.Runs[m55846Rdy.Run!.PartyId].Source!.NativeSymbols[114]);
            await env.ReturnAll(destroy66, sa, a);

            var rtFinal = env.Raids.Snapshot.Runtimes[raidId];
            var killLuke = await env.Raids.SubmitRuntimeAsync(b, new LocalRaidSharedMonsterDeathInput(
                Fence(rtFinal, rtFinal.Runs[m55846Rdy.Run!.PartyId]), rtFinal.Runs[m55846Rdy.Run!.PartyId].ActorFirst, sb.Next())
            { Report = DeathReport(rtFinal.Runs[m55846Rdy.Run!.PartyId].ActorFirst, b.Uid) });
            Check.Equal(LocalRaidSharedRuntimePhase.Ended, killLuke.Runtime!.Phase);
            Check.True(killLuke.Runtime.Stage.Cleared);
        }
    }

    private static async Task LukePhase1TimeoutFailsPhase()
    {
        await using var env = new LegacyHarness(1, CompileLukeProgram(phase1Seconds: 120),
            waitingTown: 32, recruitingArea: 3, waitingArea: 4, entryCostItem: 10159649);
        var p1 = await env.AddPlayer(1, channelId: 32);
        await env.Raids.CreateAsync(p1, new(1, [90], 0, 0, 0, 7));
        p1 = await env.MoveWaiting(p1, true);
        var act = await env.ReleaseOpeningCountdown(await env.Activate(p1));
        var raidId = act.Runtime!.RaidId;

        // Advance beyond P1 deadline (120s) without clearing P1 -> fires [PHASE END] 0 -> [1PHASE FAIL]=1 -> [FAIL PHASE]
        env.Clock.AdvanceSeconds(120);
        var timedOut = await env.Raids.AdvanceRuntimeClockAsync(raidId);
        Check.Equal(LocalRaidSharedRuntimePhase.Ended, timedOut.Runtime!.Phase);
        var banner = LocalRaidSharedFrames.FailureFrame(timedOut.Runtime);
        Check.Equal((byte)1, banner.Body[0]);
        Check.Equal((byte)0, banner.Body[1]);
        Check.Equal(1, timedOut.Runtime.Stage.Symbols[104]); // 1PHASE FAIL == 1
        Check.True(timedOut.Runtime.History[^1].SourceEffects.OfType<LocalRaidSharedEndedEffect>()
            .Any(e => e.Reason == LocalRaidSharedEndReason.PhaseTimeLimit));
    }

    private static List<(uint Key, uint Value)> ReadSymbolFramePairs(byte[] body)
    {
        var list = new List<(uint, uint)>();
        var span = body.AsSpan();
        int count = span[0];
        int offset = 1;
        for (int i = 0; i < count && offset + 8 <= span.Length; i++, offset += 8)
            list.Add((BinaryPrimitives.ReadUInt32LittleEndian(span[offset..]), BinaryPrimitives.ReadUInt32LittleEndian(span[(offset + 4)..])));
        return list;
    }

    private sealed class SeqCounter
    {
        private ushort _value = 1;
        public ushort Next() => _value++;
    }

    private static ushort SceneActor(LocalRaidSharedRun run)
    {
        int offset = 0;
        foreach (var room in LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(run.Prepared.Layout)))
        {
            if (room == run.Room) return checked((ushort)(run.ActorFirst + offset));
            offset += room.Monsters.Length + room.Companions.Length;
        }
        throw new InvalidOperationException("Room not found in layout");
    }

    private static LocalRaidSharedDeathReport DeathReport(ushort actor, ushort owner) => DeathReportRaw(actor, owner);
    private static LocalRaidSharedDeathReport DeathReportRaw(uint rawActor, ushort owner)
    {
        var bytes = new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, rawActor);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), owner);
        return new(owner, bytes.ToImmutableArray());
    }

    private static LocalRaidSharedRunFence Fence(LocalRaidSharedRuntime runtime, LocalRaidSharedRun run)
        => new(runtime.RaidId, runtime.Generation, runtime.Stage.Scope.PhaseGeneration, run.PartyId, run.RunId,
            run.RoomGeneration, runtime.Stage.Scope.SourceIdentity, run.Prepared.Layout.ResourceHash);

    private static StageProgram CompileAntonProgram()
    {
        string symbols = """
            50
            [210 DGN HP]
            52
            [212 DGN HP]
            53
            [213 DGN HP]
            56
            [216 DGN HP]
            58
            [218 DGN HP]
            59
            [219 DGN HP]
            60
            [220 DGN HP]
            61
            [221 DGN HP]
            62
            [222 DGN HP]
            63
            [223 DGN HP]
            64
            [224 DGN HP]
            7
            [HATCHERY INFECTED]
            8
            [HATCHERY INFECTED INDEX]
            102
            [KILL ALL CHARACTER]
            104
            [1PHASE FAIL]
            106
            [MOVIE NAVIGUN FAIL]
            110
            [BLACK VOLCANO BARRIER]
            112
            [2PHASE INIT]
            """.ReplaceLineEndings("\n");

        string script = """
            [PHASE MAX]
            2
            [RAID MEMBER MAX]
            20
            [RAID START MINIMUM MEMBER]
            1
            [WAITING ROOM]
            19 2
            [DISCONN MEMBER WAIT TIME]
            300
            [START DELAY TIME]
            3
            [PHASE TIME OVER]
            2400 2400
            [PHASE BREAK TIME]
            300
            [MOVIE END TIME]
            1 2 3 4
            [PHASE]
            [PHASE NAME]
            `AntonP1`
            [TITLE IMG]
            `anton.img` 1
            [MINIMAL DUNGEON CLEAR COUNT]
            2
            [DUNGEON INFO]
            [INDEX]
            210
            [HP INFO]
            [210 DGN HP]
            4
            [INIT STATE]
            `open`
            [PARTY MAX]
            5
            [/DUNGEON INFO]
            [DUNGEON INFO]
            [INDEX]
            212
            [HP INFO]
            [212 DGN HP]
            2
            [INIT STATE]
            `hide`
            [PARTY MAX]
            5
            [/DUNGEON INFO]
            [DUNGEON INFO]
            [INDEX]
            213
            [HP INFO]
            [213 DGN HP]
            2
            [INIT STATE]
            `hide`
            [PARTY MAX]
            5
            [/DUNGEON INFO]
            [DUNGEON INFO]
            [INDEX]
            216
            [HP INFO]
            [216 DGN HP]
            1
            [INIT STATE]
            `hide`
            [PARTY MAX]
            5
            [/DUNGEON INFO]
            [TRIGGER]
            [ON CHANGE DUNGEON STATE]
            210
            [CHECK DUNGEON STATE]
            210 `clear`
            [/TRIGGER]
            [BEHAVIOR]
            [SET DUNGEON STATE]
            212 `open`
            [SET DUNGEON STATE]
            213 `open`
            [SET DUNGEON STATE]
            216 `open`
            [/BEHAVIOR]
            [TRIGGER]
            [ON CHANGE DUNGEON STATE]
            216
            [CHECK DUNGEON STATE]
            216 `open`
            [/TRIGGER]
            [BEHAVIOR]
            [SET TIMER]
            1 216 360
            [/BEHAVIOR]
            [TRIGGER]
            [CHECK TIMER END]
            1 216
            [/TRIGGER]
            [BEHAVIOR]
            [SET]
            [MOVIE NAVIGUN FAIL]
            1
            [SET]
            [KILL ALL CHARACTER]
            1
            [SET DUNGEON STATE]
            212 `open`
            [SET DUNGEON STATE]
            213 `open`
            [/BEHAVIOR]
            [TRIGGER]
            [ON CHANGE DUNGEON STATE]
            213
            [CHECK DUNGEON STATE]
            213 `clear`
            [/TRIGGER]
            [BEHAVIOR]
            [CLEAR PHASE]
            [/BEHAVIOR]
            [/PHASE]
            [PHASE]
            [PHASE NAME]
            `AntonP2`
            [TITLE IMG]
            `anton.img` 2
            [MINIMAL DUNGEON CLEAR COUNT]
            1
            [DUNGEON INFO]
            [INDEX]
            218
            [HP INFO]
            [218 DGN HP]
            1
            [INIT STATE]
            `open`
            [PARTY MAX]
            5
            [/DUNGEON INFO]
            [DUNGEON INFO]
            [INDEX]
            219
            [HP INFO]
            [219 DGN HP]
            1
            [INIT STATE]
            `open`
            [PARTY MAX]
            5
            [/DUNGEON INFO]
            [DUNGEON INFO]
            [INDEX]
            220
            [HP INFO]
            [220 DGN HP]
            5
            [INIT STATE]
            `hide`
            [PARTY MAX]
            5
            [/DUNGEON INFO]
            [DUNGEON INFO]
            [INDEX]
            221
            [HP INFO]
            [221 DGN HP]
            1
            [INIT STATE]
            `hide`
            [PARTY MAX]
            5
            [/DUNGEON INFO]
            [DUNGEON INFO]
            [INDEX]
            222
            [HP INFO]
            [222 DGN HP]
            1
            [INIT STATE]
            `hide`
            [PARTY MAX]
            5
            [/DUNGEON INFO]
            [DUNGEON INFO]
            [INDEX]
            223
            [HP INFO]
            [223 DGN HP]
            1
            [INIT STATE]
            `hide`
            [PARTY MAX]
            5
            [/DUNGEON INFO]
            [DUNGEON INFO]
            [INDEX]
            224
            [HP INFO]
            [224 DGN HP]
            1
            [INIT STATE]
            `hide`
            [PARTY MAX]
            5
            [/DUNGEON INFO]
            [TRIGGER]
            [IF]
            [2PHASE INIT]
            0
            [/TRIGGER]
            [BEHAVIOR]
            [SET]
            [2PHASE INIT]
            1
            [SET]
            [BLACK VOLCANO BARRIER]
            10000
            [SET TIMER]
            3 219 180
            [/BEHAVIOR]
            [TRIGGER]
            [ON CHANGE DUNGEON STATE]
            218
            [CHECK DUNGEON STATE]
            218 `clear`
            [/TRIGGER]
            [BEHAVIOR]
            [SET DUNGEON STATE]
            218 `open`
            [SET]
            [218 DGN HP]
            0
            [/BEHAVIOR]
            [TRIGGER]
            [CHECK TIMER END]
            3 219
            [/TRIGGER]
            [BEHAVIOR]
            [OPEN RANDOM HATCHERY]
            [RESET TIMER]
            3 219
            [/BEHAVIOR]
            [TRIGGER]
            [ON CHANGE DUNGEON STATE]
            219
            [CHECK DUNGEON STATE]
            219 `clear`
            [/TRIGGER]
            [BEHAVIOR]
            [SET DUNGEON STATE]
            218 `hide`
            [SET DUNGEON STATE]
            219 `hide`
            [SET DUNGEON STATE]
            220 `open`
            [SET DUNGEON STATE]
            221 `hide`
            [SET DUNGEON STATE]
            222 `hide`
            [SET DUNGEON STATE]
            223 `hide`
            [SET DUNGEON STATE]
            224 `hide`
            [/BEHAVIOR]
            [TRIGGER]
            [ON CHANGE DUNGEON STATE]
            220
            [CHECK DUNGEON STATE]
            220 `clear`
            [/TRIGGER]
            [BEHAVIOR]
            [CLEAR PHASE]
            [/BEHAVIOR]
            [/PHASE]
            """.ReplaceLineEndings("\n");

        return new LocalRaidStageTextCompiler().Compile(0, "anton.etc", script, HashA, symbols, HashB, new StageArchiveIdentity(HashA, 4096));
    }

    private static StageProgram CompileLukeProgram(int phase1Seconds = 2100)
    {
        string symbols = """
            67
            [5054 DGN HP]
            68
            [5055 DGN HP]
            69
            [5056 DGN HP]
            70
            [5057 DGN HP]
            71
            [5058 DGN HP]
            73
            [5059 DGN HP]
            74
            [5060 DGN HP]
            75
            [5061 DGN HP]
            76
            [5062 DGN HP]
            85
            [5063 DGN HP]
            88
            [5066 DGN HP]
            102
            [KILL ALL CHARACTER]
            103
            [KICK OUT CHARACTER]
            104
            [1PHASE FAIL]
            105
            [1PHASE SUCCESS]
            107
            [1PHASE INIT]
            108
            [2PHASE DUNGEON TYPE]
            117
            [BIRTH SANCTUM OBJECT]
            118
            [EXTINCTION SANCTUM OBJECT]
            119
            [SPREAD SANCTUM OBJECT]
            130
            [CARD SET PATTERN A]
            131
            [CARD SET PATTERN B]
            132
            [CARD SET PATTERN C]
            133
            [ENERGY CONTROL OPEN]
            138
            [ENERGY CONTROL EFFECT]
            139
            [ENERGY SAVE EFFECT]
            """.ReplaceLineEndings("\n");

        string script = $$"""
            [PHASE MAX]
            2
            [RAID MEMBER MAX]
            8
            [RAID START MINIMUM MEMBER]
            1
            [WAITING ROOM]
            32 4
            [DISCONN MEMBER WAIT TIME]
            300
            [START DELAY TIME]
            3
            [PHASE TIME OVER]
            {{phase1Seconds}} 2400
            [PHASE BREAK TIME]
            600
            [MOVIE END TIME]
            27 27 65 27
            [CARD SET MAP INFO]
            0 0 0 3 3 3 6 6 6 9 9 9 12 12 12
            [/CARD SET MAP INFO]
            [1PHASE OBJ DESTROY]
            0 0 5 1 6 10 2 11 15
            [/1PHASE OBJ DESTROY]
            [PHASE]
            [PHASE NAME]
            `LukeP1`
            [TITLE IMG]
            `luke.img` 2
            [DUNGEON INFO]
            [INDEX]
            5054
            [INIT STATE]
            `open`
            [HP INFO]
            [5054 DGN HP]
            3
            [PARTY MAX]
            1
            [LOCKOUT TYPE]
            0 0
            [DESTROY OBJECT INFO]
            [BIRTH SANCTUM OBJECT]
            [/DUNGEON INFO]
            [DUNGEON INFO]
            [INDEX]
            5055
            [INIT STATE]
            `hide`
            [HP INFO]
            [5055 DGN HP]
            3
            [PARTY MAX]
            1
            [LOCKOUT TYPE]
            0 0
            [DESTROY OBJECT INFO]
            [EXTINCTION SANCTUM OBJECT]
            [/DUNGEON INFO]
            [DUNGEON INFO]
            [INDEX]
            5056
            [INIT STATE]
            `hide`
            [HP INFO]
            [5056 DGN HP]
            3
            [PARTY MAX]
            1
            [LOCKOUT TYPE]
            0 0
            [DESTROY OBJECT INFO]
            [SPREAD SANCTUM OBJECT]
            [/DUNGEON INFO]
            [TRIGGER]
            [IF]
            [1PHASE INIT]
            0
            [/TRIGGER]
            [BEHAVIOR]
            [SET]
            [1PHASE INIT]
            1
            [SET]
            [BIRTH SANCTUM OBJECT]
            0
            [SET]
            [EXTINCTION SANCTUM OBJECT]
            0
            [SET]
            [SPREAD SANCTUM OBJECT]
            0
            [/BEHAVIOR]
            [TRIGGER]
            [ON ENTER DUNGEON]
            5054
            [/TRIGGER]
            [BEHAVIOR]
            [SET DUNGEON STATE]
            5055 `open`
            [SET DUNGEON STATE]
            5056 `open`
            [/BEHAVIOR]
            [TRIGGER]
            [ON GIVEUP DUNGEON]
            5054
            [/TRIGGER]
            [BEHAVIOR]
            [RESET SANCTUM OBJECT]
            5054
            [/BEHAVIOR]
            [TRIGGER]
            [ON CHANGE DUNGEON STATE]
            5055
            [CHECK DUNGEON STATE]
            5055 `clear`
            [IF]
            [2PHASE DUNGEON TYPE]
            0
            [/TRIGGER]
            [BEHAVIOR]
            [SET]
            [2PHASE DUNGEON TYPE]
            1
            [/BEHAVIOR]
            [TRIGGER]
            [ON CHANGE DUNGEON STATE]
            5054
            [CHECK DUNGEON STATE]
            5054 `clear`
            [CHECK DUNGEON STATE]
            5055 `clear`
            [CHECK DUNGEON STATE]
            5056 `clear`
            [/TRIGGER]
            [BEHAVIOR]
            [SET]
            [1PHASE SUCCESS]
            1
            [/BEHAVIOR]
            [TRIGGER]
            [ON CHANGE DUNGEON STATE]
            5055
            [CHECK DUNGEON STATE]
            5054 `clear`
            [CHECK DUNGEON STATE]
            5055 `clear`
            [CHECK DUNGEON STATE]
            5056 `clear`
            [/TRIGGER]
            [BEHAVIOR]
            [SET]
            [1PHASE SUCCESS]
            1
            [/BEHAVIOR]
            [TRIGGER]
            [ON CHANGE DUNGEON STATE]
            5056
            [CHECK DUNGEON STATE]
            5054 `clear`
            [CHECK DUNGEON STATE]
            5055 `clear`
            [CHECK DUNGEON STATE]
            5056 `clear`
            [/TRIGGER]
            [BEHAVIOR]
            [SET]
            [1PHASE SUCCESS]
            1
            [/BEHAVIOR]
            [TRIGGER]
            [ON CHANGE SYMBOL]
            [1PHASE SUCCESS]
            [IF]
            [1PHASE SUCCESS]
            1
            [/TRIGGER]
            [BEHAVIOR]
            [CLEAR PHASE]
            [/BEHAVIOR]
            [TRIGGER]
            [PHASE END]
            0
            [IF]
            [1PHASE SUCCESS]
            0
            [/TRIGGER]
            [BEHAVIOR]
            [SET]
            [1PHASE FAIL]
            1
            [/BEHAVIOR]
            [TRIGGER]
            [ON CHANGE SYMBOL]
            [1PHASE FAIL]
            [IF]
            [1PHASE FAIL]
            1
            [/TRIGGER]
            [BEHAVIOR]
            [FAIL PHASE]
            [/BEHAVIOR]
            [/PHASE]
            [PHASE]
            [PHASE NAME]
            `LukeP2`
            [TITLE IMG]
            `luke.img` 3
            [PHASE COIN LIMIT]
            20
            [DUNGEON INFO]
            [INDEX]
            5057
            [INIT STATE]
            `open`
            [HP INFO]
            [5057 DGN HP]
            1
            [PARTY MAX]
            1
            [LOCKOUT TYPE]
            4 0
            [/DUNGEON INFO]
            [DUNGEON INFO]
            [INDEX]
            5058
            [INIT STATE]
            `open`
            [HP INFO]
            [5058 DGN HP]
            1
            [PARTY MAX]
            1
            [LOCKOUT TYPE]
            5 0
            [/DUNGEON INFO]
            [DUNGEON INFO]
            [INDEX]
            5059
            [INIT STATE]
            `open`
            [HP INFO]
            [5059 DGN HP]
            1
            [PARTY MAX]
            1
            [LOCKOUT TYPE]
            4 0
            [/DUNGEON INFO]
            [DUNGEON INFO]
            [INDEX]
            5060
            [INIT STATE]
            `open`
            [HP INFO]
            [5060 DGN HP]
            1
            [PARTY MAX]
            1
            [LOCKOUT TYPE]
            5 0
            [/DUNGEON INFO]
            [DUNGEON INFO]
            [INDEX]
            5061
            [INIT STATE]
            `hide`
            [HP INFO]
            [5061 DGN HP]
            1
            [PARTY MAX]
            1
            [LOCKOUT TYPE]
            4 0
            [/DUNGEON INFO]
            [DUNGEON INFO]
            [INDEX]
            5062
            [INIT STATE]
            `hide`
            [HP INFO]
            [5062 DGN HP]
            1
            [PARTY MAX]
            1
            [LOCKOUT TYPE]
            5 0
            [/DUNGEON INFO]
            [DUNGEON INFO]
            [INDEX]
            5063
            [INIT STATE]
            `hide`
            [HP INFO]
            [5063 DGN HP]
            1
            [PARTY MAX]
            1
            [LOCKOUT TYPE]
            0 0
            [/DUNGEON INFO]
            [DUNGEON INFO]
            [INDEX]
            5066
            [INIT STATE]
            `hide`
            [HP INFO]
            [5066 DGN HP]
            1
            [PARTY MAX]
            1
            [LOCKOUT TYPE]
            0 0
            [/DUNGEON INFO]
            [TRIGGER]
            [ON CHANGE DUNGEON STATE]
            5059
            [CHECK DUNGEON STATE]
            5059 `clear`
            [CHECK DUNGEON STATE]
            5060 `clear`
            [/TRIGGER]
            [BEHAVIOR]
            [SET DUNGEON STATE]
            5061 `open`
            [/BEHAVIOR]
            [TRIGGER]
            [ON CHANGE DUNGEON STATE]
            5060
            [CHECK DUNGEON STATE]
            5059 `clear`
            [CHECK DUNGEON STATE]
            5060 `clear`
            [/TRIGGER]
            [BEHAVIOR]
            [SET DUNGEON STATE]
            5061 `open`
            [/BEHAVIOR]
            [TRIGGER]
            [ON ENTER DUNGEON]
            5061
            [CHECK DUNGEON STATE]
            5063 `hide`
            [/TRIGGER]
            [BEHAVIOR]
            [SET DUNGEON STATE]
            5063 `open`
            [/BEHAVIOR]
            [TRIGGER]
            [ON CHANGE DUNGEON STATE]
            5063
            [CHECK DUNGEON STATE]
            5063 `open`
            [/TRIGGER]
            [BEHAVIOR]
            [SET]
            [ENERGY CONTROL EFFECT]
            1
            [/BEHAVIOR]
            [TRIGGER]
            [ON CHANGE DUNGEON STATE]
            5063
            [CHECK DUNGEON STATE]
            5063 `clear`
            [IF]
            [ENERGY CONTROL OPEN]
            1
            [/TRIGGER]
            [BEHAVIOR]
            [SET TIMER]
            2 5063 90
            [SET DUNGEON STATE]
            5063 `close`
            [SET]
            [ENERGY CONTROL EFFECT]
            0
            [/BEHAVIOR]
            [TRIGGER]
            [CHECK TIMER END]
            2 5063
            [/TRIGGER]
            [BEHAVIOR]
            [SET DUNGEON STATE]
            5063 `open`
            [/BEHAVIOR]
            [TRIGGER]
            [ON CHANGE DUNGEON STATE]
            5061
            [CHECK DUNGEON STATE]
            5061 `clear`
            [/TRIGGER]
            [BEHAVIOR]
            [SET DUNGEON STATE]
            5061 `hide`
            [SET DUNGEON STATE]
            5066 `hide`
            [SET]
            [ENERGY SAVE EFFECT]
            0
            [SET DUNGEON STATE]
            5062 `open`
            [SET]
            [KILL ALL CHARACTER]
            1
            [/BEHAVIOR]
            [TRIGGER]
            [ON ENTER MAP]
            55846
            [CHECK DUNGEON STATE]
            5066 `hide`
            [/TRIGGER]
            [BEHAVIOR]
            [SET DUNGEON STATE]
            5066 `open`
            [/BEHAVIOR]
            [TRIGGER]
            [ON CHANGE DUNGEON STATE]
            5066
            [CHECK DUNGEON STATE]
            5066 `open`
            [/TRIGGER]
            [BEHAVIOR]
            [SET]
            [ENERGY SAVE EFFECT]
            1
            [SET TIMER]
            1 5066 150
            [/BEHAVIOR]
            [TRIGGER]
            [CHECK TIMER END]
            1 5066
            [/TRIGGER]
            [BEHAVIOR]
            [SET]
            [KILL ALL CHARACTER]
            1
            [SET]
            [ENERGY SAVE EFFECT]
            2
            [SET DUNGEON STATE]
            5066 `hide`
            [/BEHAVIOR]
            [TRIGGER]
            [ON GIVEUP DUNGEON]
            5062
            [/TRIGGER]
            [BEHAVIOR]
            [SET]
            [KICK OUT CHARACTER]
            1
            [SET DUNGEON STATE]
            5066 `hide`
            [SET]
            [ENERGY SAVE EFFECT]
            0
            [/BEHAVIOR]
            [TRIGGER]
            [ON CHANGE DUNGEON STATE]
            5066
            [CHECK DUNGEON STATE]
            5066 `clear`
            [/TRIGGER]
            [BEHAVIOR]
            [SET DUNGEON STATE]
            5066 `close`
            [SET]
            [ENERGY SAVE EFFECT]
            0
            [/BEHAVIOR]
            [TRIGGER]
            [ON CHANGE DUNGEON STATE]
            5062
            [CHECK DUNGEON STATE]
            5062 `clear`
            [/TRIGGER]
            [BEHAVIOR]
            [CLEAR PHASE]
            [SET DUNGEON STATE]
            5062 `hide`
            [SET DUNGEON STATE]
            5066 `hide`
            [SET]
            [ENERGY SAVE EFFECT]
            0
            [SET]
            [KILL ALL CHARACTER]
            1
            [/BEHAVIOR]
            [/PHASE]
            """.ReplaceLineEndings("\n");

        return new LocalRaidStageTextCompiler().Compile(1, "luke.etc", script, HashA, symbols, HashB, new StageArchiveIdentity(HashA, 4096));
    }

    private sealed class TestClock : TimeProvider
    {
        public long Tick = 1_000;
        public override long TimestampFrequency => 1_000;
        public override long GetTimestamp() => Tick;
        public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 11, 18, 0, 0, 0, TimeSpan.Zero).AddMilliseconds(Tick);
        public void AdvanceSeconds(int seconds) => Tick += (long)seconds * TimestampFrequency;
    }

    private sealed class TestLobbyCatalog : ILocalRaidLobbyCatalog
    {
        public LocalRaidLobbyDefinition Rules = null!;
        public ImmutableArray<LocalRaidLobbyDefinition> Lobbies => [Rules];
        public LocalRaidLobbyDefinition? Get(byte raidType) => raidType == Rules.RaidType ? Rules : null;
    }

    private sealed class TestParticipants : ILocalRaidParticipants
    {
        public Dictionary<GameSession, LocalPlayerIdentity> Players { get; } = [];
        public bool TryGetIdentity(GameSession session, out LocalPlayerIdentity identity) => Players.TryGetValue(session, out identity!);
        public bool TryGetIdentity(Guid sessionId, out LocalPlayerIdentity identity)
        {
            identity = Players.Values.SingleOrDefault(p => p.Session.Id == sessionId)!;
            return identity is not null;
        }
        public bool IsCurrent(LocalPlayerIdentity identity) => Players.TryGetValue(identity.Session, out var current) && current == identity;
    }

    private sealed class TestStore : ILocalEntryStore
    {
        public Dictionary<Guid, LocalAccountSnapshot> Accounts { get; } = [];
        public Task InitializeLocalEntryAsync(CancellationToken token) => Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner, long epoch, CancellationToken token)
        {
            var acc = Accounts[owner];
            if (acc.Epoch != epoch) throw new LocalEntryLeaseException();
            return Task.FromResult(acc);
        }
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner, CancellationToken token) => throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected, string name, LocalCharacterTemplate template, uint created, CancellationToken token) => throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected, LocalAccountSnapshot next, bool releaseOwner, CancellationToken token) => throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner, CancellationToken token) => Task.CompletedTask;
    }

    private sealed record Seed(LocalAccountSnapshot Account, LocalChannelState Channel) : SessionCommand;
    private sealed record Seeded(Seed Seed) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => [Seed.Account, Seed.Channel];
    }

    private sealed class SeedExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is Seed seed ? ValueTask.FromResult(new CommandEffect("Seed", new Seeded(seed))) : throw new NotSupportedException();
    }

    private sealed class PreparedSharedWrite(LocalRaidSharedAdmissionReceipt receipt) : IPreparedLocalRaidSharedAdmissionWrite
    {
        public LocalRaidSharedAdmissionReceipt Receipt => receipt;
        public bool Replay => false;
        public ImmutableArray<LocalRaidSharedAdmissionPreparedMember> Members => [];
        public void Commit() { }
        public void Dispose() { }
    }

    private sealed class PreparedRewardWrite(LocalRaidRewardCompletion completion) : IPreparedLocalRaidRewardCompletion
    {
        public LocalRaidRewardCompletion Completion => completion;
        public bool Replay => false;
        public void Commit() { }
        public void Dispose() { }
    }

    private sealed class TestPreparedRevival : IPreparedLocalAssetsWrite
    {
        public TestPreparedRevival(LocalRaidSharedRevivalPlan plan)
        {
            ProposedAccount = LocalAssetsRules.ProposedGameplayAccount(plan.BeforeAccount, plan.BeforeAssets, plan.Character, plan.Assets);
            string key = LocalRaidSharedRevivalRules.Key(plan.Claim);
            ProposedAssets = plan.Assets with
            {
                Revision = plan.BeforeAssets.Revision + 1,
                Receipts = plan.Assets.Receipts.SetItem(key, plan.Assets.Receipts[key] with { Revision = plan.BeforeAssets.Revision + 1 })
            };
        }
        public LocalAccountSnapshot ProposedAccount { get; }
        public LocalAssetsSnapshot ProposedAssets { get; }
        public void Commit() { }
        public void Dispose() { }
    }

    private sealed class TestSourceCatalog : ILocalRaidStageCatalog, ILocalRaidDungeonCatalog, ILocalRaidSourceRewardCatalog
    {
        public readonly Dictionary<(byte, LocalRaidMode), StageProgram> Programs = [];
        public readonly Dictionary<(byte, LocalRaidMode, byte, uint), LocalRaidDungeonDefinition> Dungeons = [];
        public readonly Dictionary<(byte, LocalRaidMode), LocalRaidRewardSource> Rewards = [];
        private readonly LocalGiftBoxDefinition _booster = new(
            new(9001, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, 1, new('D', 64)), 0, [])
        {
            RandomUse = true,
            RandomPools = [new(1, [new(100, new(7001, 2, new(7001, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, 1, new('E', 64))))])]
        };

        public bool TryGetOrdinary(byte raidType, out StageProgram program) => Programs.TryGetValue((raidType, LocalRaidMode.Normal), out program!);
        public bool TryGet(byte raidType, LocalRaidMode mode, out StageProgram program) => Programs.TryGetValue((raidType, mode), out program!);
        public bool TryGetOrdinary(byte raidType, byte stageIndex, uint dungeon, out LocalRaidDungeonDefinition def) => Dungeons.TryGetValue((raidType, LocalRaidMode.Normal, stageIndex, dungeon), out def!);
        public bool TryGet(byte raidType, LocalRaidMode mode, byte stageIndex, uint dungeon, out LocalRaidDungeonDefinition def) => Dungeons.TryGetValue((raidType, mode, stageIndex, dungeon), out def!);
        public LocalRaidRewardSource Get(byte raidType) => Rewards[(raidType, LocalRaidMode.Normal)];
        public LocalRaidRewardSource Get(byte raidType, LocalRaidMode mode) => Rewards[(raidType, mode)];
        public LocalGiftBoxDefinition GetBooster(uint template) => template == 9001 ? _booster : throw new InvalidDataException("Unknown test booster");
    }

    private sealed class LegacyHarness : IAsyncDisposable
    {
        public readonly byte RaidType;
        public readonly LocalChannelKind ChannelKind;
        public readonly TestClock Clock = new();
        public readonly TestLobbyCatalog Catalog = new();
        public readonly TestParticipants Participants = new();
        public readonly TestStore Store = new();
        public readonly TestSourceCatalog Sources = new();
        public readonly LocalRaidSharedSourceServices Services;
        public readonly LocalRaidRecruiting Raids;
        private readonly uint _entryCostItem;
        private readonly List<GameSession> _sessions = [];

        public LegacyHarness(byte raidType, StageProgram program, ushort waitingTown, byte recruitingArea, byte waitingArea,
            uint entryCostItem, byte minimumMembers = 1, byte maxMembers = 20, byte maxParties = 5)
        {
            RaidType = raidType;
            _entryCostItem = entryCostItem;
            ChannelKind = raidType == 0 ? LocalChannelKind.Anton : LocalChannelKind.Luke;
            byte chType = raidType == 0 ? (byte)23 : (byte)32;
            Catalog.Rules = new LocalRaidLobbyDefinition(raidType, chType, 85, 8000,
                new(waitingTown, recruitingArea, 500, 200, 5),
                new(waitingTown, waitingArea, 600, 200, 5),
                458, 462, minimumMembers, maxMembers, false, false, new('C', 64))
            {
                MaximumParties = maxParties,
                NormalEntryCosts = [new(entryCostItem, 1)]
            };

            Sources.Programs[(raidType, LocalRaidMode.Normal)] = program;
            PopulateLayouts(raidType);

            var pool = new LocalRaidRewardPool("pool", LocalRaidRewardAudience.EveryEligibleMember,
                [new(0, "card", -1, 100, 9001, [], "row")]);
            Sources.Rewards[(raidType, LocalRaidMode.Normal)] = new LocalRaidRewardSource(
                raidType, program.Source, "reward-" + raidType,
                new("reset-v1", "synthetic", 2, 2, 6, DayOfWeek.Thursday, true, false),
                [
                    new(0, 1, LocalRaidRewardCountScope.CurrentPhase, [], [], [pool], "p0"),
                    new(1, 1, LocalRaidRewardCountScope.CurrentPhase, [], [], [pool], "p1")
                ], null);

            Services = new LocalRaidSharedSourceServices(Sources, Sources, _ => null, _ => null, Clock);
            Raids = new LocalRaidRecruiting(Catalog, Participants, 64, 8, Services);
        }

        private void PopulateLayouts(byte raidType)
        {
            LocalRaidDungeonDefinition SingleRoom(byte stg, uint id, uint bossMob, uint mapBase = 55000, bool destroyObj = false, uint objCode = 0)
            {
                var s = new LocalDungeonRoom(0, 0, mapBase + id, []);
                var b = new LocalDungeonRoom(1, 0, mapBase + id + 1000, destroyObj ? [] : [new(bossMob, 100, 3)])
                {
                    PassiveObjectCodes = destroyObj && objCode != 0 ? [objCode] : []
                };
                var cond = destroyObj ? new LocalEvildomClearCondition(true, objCode, 1) : null;
                var layout = new LocalDungeonDefinition(id, 90, 0, 1, 0, s)
                {
                    Rooms = [s, b],
                    ResourceHash = HashOf(id),
                    UsesOrdinaryRewards = false,
                    UsesOrdinaryMonsterDrops = false,
                    DisableExperience = true,
                    EntryFatigueCost = 0,
                    RoomFatigueCost = 0,
                    RaidClearCondition = cond
                };
                return new(raidType, stg, id, HashOf(id + 10000), layout, null);
            }

            if (raidType == 0)
            {
                Sources.Dungeons[(0, LocalRaidMode.Normal, 0, 210)] = SingleRoom(0, 210, 61001);
                Sources.Dungeons[(0, LocalRaidMode.Normal, 0, 213)] = SingleRoom(0, 213, 61003);
                Sources.Dungeons[(0, LocalRaidMode.Normal, 0, 216)] = SingleRoom(0, 216, 61006);

                // Tremor 212: start (1,1) -> left (0,1, mon 56635) & right (2,1, mon 59055) -> boss (1,0, mon 70226 Dummy=true)
                var tCenter = new LocalDungeonRoom(1, 1, 55212, []);
                var tLeft = new LocalDungeonRoom(0, 1, 55213, [new(56635, 100, 2)]);
                var tRight = new LocalDungeonRoom(2, 1, 55214, [new(59055, 100, 2)]);
                var tBoss = new LocalDungeonRoom(1, 0, 55215, [new(70226, 100, 3, false) { Dummy = true }]);
                var tLayout = new LocalDungeonDefinition(212, 90, 0, 1, 0, tCenter)
                {
                    Rooms = [tCenter, tLeft, tRight, tBoss],
                    ResourceHash = HashOf(212),
                    UsesOrdinaryRewards = false,
                    UsesOrdinaryMonsterDrops = false,
                    DisableExperience = true,
                    EntryFatigueCost = 0,
                    RoomFatigueCost = 0
                };
                Sources.Dungeons[(0, LocalRaidMode.Normal, 0, 212)] = new(0, 0, 212, HashOf(10212), tLayout, null);

                foreach (uint id in new uint[] { 218, 219, 220, 221, 222, 223, 224 })
                    Sources.Dungeons[(0, LocalRaidMode.Normal, 1, id)] = SingleRoom(1, id, 62000 + id);
            }
            else
            {
                Sources.Dungeons[(1, LocalRaidMode.Normal, 0, 5054)] = SingleRoom(0, 5054, 71001);
                Sources.Dungeons[(1, LocalRaidMode.Normal, 0, 5056)] = SingleRoom(0, 5056, 71003);

                // 5055 double non-dummy Type=3 Bosses at (4,1), adjacent to start (3,1)
                var d55Start = new LocalDungeonRoom(3, 1, 56001, []);
                var d55Boss = new LocalDungeonRoom(4, 1, 56002, [new(56067, 100, 3), new(72654, 100, 3)]);
                var d55Layout = new LocalDungeonDefinition(5055, 90, 0, 4, 1, d55Start)
                {
                    Rooms = [d55Start, d55Boss],
                    ResourceHash = HashOf(5055),
                    UsesOrdinaryRewards = false,
                    UsesOrdinaryMonsterDrops = false,
                    DisableExperience = true,
                    EntryFatigueCost = 0,
                    RoomFatigueCost = 0
                };
                Sources.Dungeons[(1, LocalRaidMode.Normal, 0, 5055)] = new(1, 0, 5055, HashOf(15055), d55Layout, null);

                foreach (uint id in new uint[] { 5057, 5058, 5059, 5060, 5061 })
                    Sources.Dungeons[(1, LocalRaidMode.Normal, 1, id)] = SingleRoom(1, id, 72000 + id);

                // 5062 starts on (0,0) and transitions to 55846 at (1,0)
                var s62 = new LocalDungeonRoom(0, 0, 55840, []);
                var b62 = new LocalDungeonRoom(1, 0, 55846, [new(72999, 100, 3)]);
                var l62 = new LocalDungeonDefinition(5062, 90, 0, 1, 0, s62)
                {
                    Rooms = [s62, b62],
                    ResourceHash = HashOf(5062),
                    UsesOrdinaryRewards = false,
                    UsesOrdinaryMonsterDrops = false,
                    DisableExperience = true,
                    EntryFatigueCost = 0,
                    RoomFatigueCost = 0
                };
                Sources.Dungeons[(1, LocalRaidMode.Normal, 1, 5062)] = new(1, 1, 5062, HashOf(15062), l62, null);

                Sources.Dungeons[(1, LocalRaidMode.Normal, 1, 5063)] = SingleRoom(1, 5063, 0, destroyObj: true, objCode: 64062);
                Sources.Dungeons[(1, LocalRaidMode.Normal, 1, 5066)] = SingleRoom(1, 5066, 0, destroyObj: true, objCode: 64060);
            }
        }

        private static string HashOf(uint seed)
        {
            char c = (char)('0' + (seed % 10));
            return new string(c, 64);
        }

        public async Task<LocalPlayerIdentity> AddPlayer(int number, int channelId)
        {
            var session = new GameSession(8, new LocalRaidExecutor(Store, Catalog, new SeedExecutor(), null, Raids));
            _sessions.Add(session);
            ushort uid = checked((ushort)(300 + number));
            var character = new LocalCharacter(uid, 0, "P" + number, 2, 100, 0, 1, new(ImmutableDictionary<string, long>.Empty),
                Catalog.Rules.RecruitingPoint.Town, Catalog.Rules.RecruitingPoint.Area, 500, 200, 5, 0, new('A', 64))
            {
                Gameplay = new([], new(0, 0, 0, 1, 156, 156, 0, 100, 100),
                    LocalQuestState.Empty with { Cleared = LocalQuestState.Empty.Cleared.Add(Catalog.Rules.RequiredQuest, 1) }, true)
            };
            var account = new LocalAccountSnapshot("cloud:" + number, session.Id, 1, LocalEntryPhase.TownReady, [character], character);
            var channel = new LocalChannelState(ChannelKind, true, Catalog.Rules.RecruitingPoint) { SelectionGeneration = 1 };
            Store.Accounts[session.Id] = account;
            await session.SubmitAsync(new Seed(account, channel));
            var identity = new LocalPlayerIdentity(session, account.Account, session.Id, 1, uid, 1, channelId, Catalog.Rules.ChannelType, 1);
            Participants.Players[session] = identity;
            return identity;
        }

        public async Task JoinTwoParties(LocalPlayerIdentity a, LocalPlayerIdentity b)
        {
            Check.Equal(LocalRaidRecruitStatus.Created, (await Raids.CreateAsync(a, new(RaidType, [90], 0, 0, 0, 7))).Status);
            Check.Equal(LocalRaidRecruitStatus.Applied, (await Raids.ApplyAsync(b, a.Uid, 0, 0)).Status);
            Check.Equal(LocalRaidRecruitStatus.Approved, (await Raids.ApproveAsync(a, b.Uid)).Status);
            Check.Equal(LocalRaidRecruitStatus.GroupChanged, (await Raids.ManageAsync(a, RaidType == 3 ? new(2, a.Uid, 11, true) : new(0, a.Uid, 1, true))).Status);
            Check.Equal(LocalRaidRecruitStatus.GroupChanged, (await Raids.ManageAsync(a, RaidType == 3 ? new(2, b.Uid, 21, true) : new(0, b.Uid, 2, true))).Status);
        }

        public async Task<LocalPlayerIdentity> MoveWaiting(LocalPlayerIdentity player, bool waiting)
        {
            var acc = player.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var chan = player.Session.Snapshot.Get<LocalChannelState>()! with
            {
                Position = waiting ? Catalog.Rules.WaitingPoint : Catalog.Rules.RecruitingPoint
            };
            await player.Session.SubmitAsync(new Seed(acc, chan));
            return player;
        }

        public async Task<LocalRaidSharedRuntimeOutcome> Activate(params LocalPlayerIdentity[] members)
        {
            var reserved = await Raids.ReserveRuntimeAsync(members[0], Guid.NewGuid());
            Check.True(reserved.Result == LocalRaidSharedRuntimeStatus.Reserved, $"Reserve failed: {reserved.Result} ({reserved.Reason})");
            var res = reserved.Reservation!;
            var memberInputs = members.Select(m =>
            {
                var acc = m.Session.Snapshot.Get<LocalAccountSnapshot>()!;
                var chan = m.Session.Snapshot.Get<LocalChannelState>()!;
                var item = new LocalItemAsset(Guid.NewGuid(),
                    new(_entryCostItem, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, 1, new('C', 64)),
                    3, 0, 65, new(0, 0), new byte[119].ToImmutableArray(), []);
                var assets = new LocalAssetsSnapshot(m.OwnerGuid, 1, m.Uid, acc.Selected!.Revision, []) { Items = [item] };
                return new LocalRaidSharedAdmissionMember(m, acc, assets, chan);
            }).ToImmutableArray();
            var req = new LocalRaidSharedAdmissionRequest(res.Raid, res.Parties, res.Lobby, res.Program, res.InitializationImage, memberInputs);
            var plan = LocalRaidSharedAdmissionRules.Plan(req);
            using var write = new PreparedSharedWrite(plan.Receipt);
            var proof = LocalRaidSharedCommittedAdmission.Commit(req, write);
            var activated = await Raids.FinalizeRuntimeAsync(res.ReservationId, proof);
            Check.True(activated.Result == LocalRaidSharedRuntimeStatus.Activated, $"Finalize failed: {activated.Result} ({activated.Reason})");
            return activated;
        }

        public async Task<LocalRaidSharedRuntimeOutcome> ReleaseOpeningCountdown(LocalRaidSharedRuntimeOutcome activated)
        {
            if (activated.Runtime!.Mechanics.SharedSource is { PreparationStarted: false, StartAtTick: not null })
            {
                Clock.AdvanceSeconds(activated.Runtime.Reservation.Program.Common.StartDelayTimeRaw);
                var clock = await Raids.AdvanceRuntimeClockAsync(activated.Runtime.RaidId);
                Check.True(clock.Result == LocalRaidSharedRuntimeStatus.ClockAdvanced, $"Opening clock failed: {clock.Result} ({clock.Reason})");
                return clock;
            }
            return activated;
        }

        public async Task<LocalRaidSharedRuntimeOutcome> LoadAll(LocalRaidSharedRuntimeOutcome outcome, SeqCounter seq, params LocalPlayerIdentity[] players)
        {
            Check.True(outcome.Run is not null, $"Prior operation failed: {outcome.Result} ({outcome.Reason})");
            var cur = outcome;
            foreach (var p in players)
                cur = await Raids.SubmitRuntimeAsync(p, new LocalRaidSharedLoadedInput(Fence(cur.Runtime!, cur.Run!), seq.Next()));
            return cur;
        }

        public async Task<LocalRaidSharedRuntimeOutcome> ReturnAll(LocalRaidSharedRuntimeOutcome outcome, SeqCounter seq, params LocalPlayerIdentity[] players)
        {
            Check.True(outcome.Run is not null, $"Prior operation before ReturnAll failed: {outcome.Result} ({outcome.Reason})");
            var cur = outcome;
            foreach (var p in players)
                cur = await Raids.SubmitRuntimeAsync(p, new LocalRaidSharedReturnInput(Fence(cur.Runtime!, cur.Run!), seq.Next()));
            return cur;
        }

        public async Task QuickClearSingleRoom(Guid raidId, uint dungeonId, SeqCounter seq, LocalPlayerIdentity leader,
            Func<LocalRaidSharedRuntimeOutcome, Task<LocalRaidSharedRuntimeOutcome>>? onReady = null)
        {
            var rt = Raids.Snapshot.Runtimes[raidId];
            var sel = await Raids.SubmitRuntimeAsync(leader, new LocalRaidSharedSelectInput(raidId, rt.Generation, dungeonId, seq.Next()));
            Check.True(sel.Result == LocalRaidSharedRuntimeStatus.Selected, $"Select {dungeonId} failed: {sel.Result} {sel.Reason}");
            var ent = await Raids.SubmitRuntimeAsync(leader, new LocalRaidSharedEnterInput(Fence(sel.Runtime!, sel.Run!), seq.Next()));
            Check.True(ent.Result == LocalRaidSharedRuntimeStatus.Entered, $"Enter {dungeonId} failed: {ent.Result} {ent.Reason}");
            var rdy = await LoadAll(ent, seq, leader);
            if (onReady is not null)
                rdy = await onReady(rdy);
            var mv = await Raids.SubmitRuntimeAsync(leader, new LocalRaidSharedMoveInput(Fence(rdy.Runtime!, rdy.Run!), 1, 0, seq.Next()));
            var bRdy = await LoadAll(mv, seq, leader);
            ushort target = bRdy.Run!.ActorFirst;
            var kill = await Raids.SubmitRuntimeAsync(leader, new LocalRaidSharedMonsterDeathInput(Fence(bRdy.Runtime!, bRdy.Run!), target, seq.Next())
            { Report = DeathReport(target, leader.Uid) });
            Check.True(kill.Run!.Cleared, $"Expected {dungeonId} cleared after boss kill");
            if (kill.Runtime!.Phase == LocalRaidSharedRuntimePhase.Running && !kill.Runtime.Stage.Cleared)
                await ReturnAll(kill, seq, leader);
        }

        public async Task<LocalRaidSharedRuntimeOutcome> SettleReward(LocalRaidSharedRuntime runtime, byte stageIndex)
        {
            var req = new LocalRaidRewardCompletionRequest(runtime, stageIndex);
            var completion = LocalRaidRewardRules.Complete(req, Sources);
            using var write = new PreparedRewardWrite(completion);
            var proof = LocalRaidSharedCommittedReward.Commit(req, Sources, write);
            return await Raids.ConfirmRuntimeRewardAsync(runtime.RaidId, proof);
        }

        public async ValueTask DisposeAsync()
        {
            await Raids.DisposeAsync();
            foreach (var s in _sessions) await s.DisposeAsync();
        }
    }
}
