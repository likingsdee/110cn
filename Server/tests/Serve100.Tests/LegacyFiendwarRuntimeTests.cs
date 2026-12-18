using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LegacyFiendwarRuntimeTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Fiendwar normal two-party radar, battery pause/shift, enemy merge, timeout & overrun imprison, dual rosen pattern & clear work cleanly", FiendwarNormalMechanicsAndDualRosenFlow);
        yield return ("Fiendwar single-party mirror rosen state sync and [FAIL FIENDWAR] termination work cleanly", FiendwarSinglePartyBossMirrorAndFailFlow);
        yield return ("Fiendwar guide mode routes 0 and 1 initialize SINGLE RAID TYPE and clear 5356 cleanly", FiendwarGuideBothRoutesFlow);
        yield return ("Fiendwar C1 op1510..1518 and 1542 packet builders and board delta match native wire format cleanly", FiendwarBoardProtocolAndFramesTests);
    }

    private const string HashA = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string HashB = "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";

    private static async Task FiendwarNormalMechanicsAndDualRosenFlow()
    {
        await using var env = new FiendwarHarness(CompileFiendwarProgram(LocalRaidMode.Normal));
        var p1 = await env.AddPlayer(1, channelId: 45);
        var p2 = await env.AddPlayer(2, channelId: 45);

        await env.JoinTwoParties(p1, p2);
        p1 = await env.MoveWaiting(p1, true);
        p2 = await env.MoveWaiting(p2, true);
        var activated = await env.ReleaseOpeningCountdown(await env.Activate(p1, p2));
        var raidId = activated.Runtime!.RaidId;
        var seq = new SeqCounter();

        // 1. Verify initialization + initial board snapshot & packets
        var rtInit = env.Raids.Snapshot.Runtimes[raidId];
        var fwInit = rtInit.Mechanics.FiendwarDomain!;
        Check.True(fwInit.Enemies.ContainsKey(14));
        Check.True(fwInit.Enemies.ContainsKey(9));
        Check.True(fwInit.Enemies.ContainsKey(6));
        Check.True(fwInit.Monsters.Count > 0);
        Check.True(fwInit.MerchantArea > 0);
        Check.Equal(0, rtInit.Stage.Symbols[81]); // radar not cleared
        Check.Equal(1, rtInit.Stage.Symbols[86]); // top command active
        Check.Equal(1, rtInit.Stage.Symbols[87]); // mid command active
        Check.Equal(1, rtInit.Stage.Symbols[88]); // bot command active

        // Initial board frames before radar: enemies/monsters must mask Kind=0 while facilities expose real kind
        var snapFrames = LocalRaidSharedFrames.Initial(rtInit);
        Check.True(snapFrames.Any(f => f.Opcode == LocalRaidFiendwarPackets.ClearBoardOpcode));
        Check.True(snapFrames.Any(f => f.Opcode == LocalRaidFiendwarPackets.StateOpcode));
        Check.True(snapFrames.Any(f => f.Opcode == LocalRaidFiendwarPackets.MerchantOpcode));
        var enemyPacket = snapFrames.First(f => f.Opcode == LocalRaidFiendwarPackets.BoardEnemiesOpcode).Body;
        var parsedEnemies = ParseEnemies(enemyPacket);
        var enemy14Wire = parsedEnemies.Single(r => r.Area == 14);
        Check.Equal((sbyte)0, enemy14Wire.Kind); // masked before radar
        var radar15Wire = parsedEnemies.Single(r => r.Area == 15);
        Check.Equal(FiendwarDomainPlanner.KindRadar, radar15Wire.Kind); // facility stays visible

        // 2. Movement validation: non-adjacent jump rejected; valid pathing allowed; entering command-adjacent before breaking fails boss selection
        var jumpRefused = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedFiendwarMoveAreaInput(raidId, rtInit.Generation, 15, seq.Next()));
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected, jumpRefused.Result);

        // Advance clock to test warning_enemy at t=10 before battery pause
        env.Clock.AdvanceSeconds(10);
        var warnAdv = await env.Raids.AdvanceRuntimeClockAsync(raidId);
        Check.Equal(LocalRaidSharedRuntimeStatus.ClockAdvanced, warnAdv.Result);
        Check.True(warnAdv.Runtime!.Mechanics.FiendwarDomain!.WarningAreas.Contains(14));

        // 3. P1 walks 2 -> 3 -> 6 (defeat enemy 6) -> 9? Wait: walk 2 -> 5 -> 15 (Radar) to clear Radar, then 17 (Battery)
        // Map walk for test: 2->3->6->9->14->15->17->27->28->29->31
        await env.MoveBoard(p1, 3, seq);
        // Area 6 has an enemy, cannot select dungeon 291100340 from Area 3
        var remoteSelect = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSelectInput(raidId, env.Runtime(raidId).Generation, 291100340, seq.Next()));
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected, remoteSelect.Result);

        // Move P1 onto Area 6 and defeat enemy 6
        await env.MoveBoard(p1, 6, seq);
        Check.Equal("user_enemy", FiendwarDomainPlanner.AreaStateRaw(env.Runtime(raidId).Reservation.Program, env.Runtime(raidId).Mechanics.FiendwarDomain!, 6));
        await env.QuickClearArea(raidId, 291100340, seq, p1);
        Check.True(!env.Runtime(raidId).Mechanics.FiendwarDomain!.Enemies.ContainsKey(6));

        // Move P2 onto Area 5 -> wait: test battle LimitTimeRaw timeout (Area 14 has LimitTimeRaw = 5s)
        // P1 reaches Radar 15 via 6 -> 9 -> 14 (skip battle? wait 9 and 14 have enemies, let's clear 9 and 14? Wait: first test Battery Pause & Merge BEFORE killing 14!)
        // Instead, P2 is in Party 2: move P2 along 2 -> 5 -> 15 (Radar) and clear Radar!
        await env.MoveBoard(p2, 5, seq);
        await env.MoveBoard(p2, 15, seq);
        var beforeRevealStage = env.Runtime(raidId).Stage;
        var beforeRevealFw = env.Runtime(raidId).Mechanics.FiendwarDomain!;
        await env.QuickClearArea(raidId, 291100349, seq, p2);
        var afterRevealRt = env.Runtime(raidId);
        Check.Equal(1, afterRevealRt.Stage.Symbols[81]);
        Check.True(afterRevealRt.Mechanics.FiendwarDomain!.CapturedFacilities.Contains(15));
        // Delta packet after radar must reveal unmasked Kind for Enemy 14!
        var revealDelta = LocalRaidSharedFrames.FiendwarBoardDelta(afterRevealRt, beforeRevealStage, beforeRevealFw,
            afterRevealRt.Stage, afterRevealRt.Mechanics.FiendwarDomain!, p1.Uid);
        var revealed14 = revealDelta.Where(f => f.Opcode == LocalRaidFiendwarPackets.BoardEnemiesOpcode)
            .SelectMany(f => ParseEnemies(f.Body))
            .Last(r => r.Op == LocalRaidFiendwarPackets.BoardAdd && r.Area == 14);
        Check.True(revealed14.Kind > 0);

        // 4. P2 clears Battery 17 -> activates 82=1 -> pauses enemy 14 march timer!
        await env.MoveBoard(p2, 17, seq);
        await env.QuickClearArea(raidId, 291100351, seq, p2);
        var batRt = env.Runtime(raidId);
        Check.Equal(1, batRt.Stage.Symbols[82]);
        Check.True(batRt.Mechanics.FiendwarDomain!.BatteryPausedAtTick is not null);
        // move_enemy on 14 was scheduled at t=0 for duration 15s (now at t=10s -> 5s left).
        // Advance 20s while battery active (activate_battery lasts 30s -> until t=40s).
        // During pause, enemy 14 must NOT move!
        env.Clock.AdvanceSeconds(20); // t=30s
        var pausedClock = await env.Raids.AdvanceRuntimeClockAsync(raidId);
        Check.True(pausedClock.Runtime!.Mechanics.FiendwarDomain!.Enemies.ContainsKey(14));
        Check.Equal(1, pausedClock.Runtime.Stage.Symbols[82]);

        // Advance another 10s (t=40s) -> activate_battery expires -> 82 becomes 0 -> move_enemy 14 shifts by 30s -> remaining 5s (due at t=45s)
        env.Clock.AdvanceSeconds(10); // t=40s
        var unpausedClock = await env.Raids.AdvanceRuntimeClockAsync(raidId);
        Check.Equal(0, unpausedClock.Runtime!.Stage.Symbols[82]);
        Check.True(unpausedClock.Runtime.Mechanics.FiendwarDomain!.BatteryPausedAtTick is null);
        Check.True(unpausedClock.Runtime.Mechanics.FiendwarDomain.Enemies.ContainsKey(14)); // still 5s remaining!

        // Wait 5s (t=45s) -> enemy 14 moves into 9 and MERGES with enemy 9 (Difficulty 2+1 => 3)!
        uint prevDiff9 = unpausedClock.Runtime.Mechanics.FiendwarDomain.Enemies[9].Difficulty;
        env.Clock.AdvanceSeconds(5); // t=45s
        var marchedClock = await env.Raids.AdvanceRuntimeClockAsync(raidId);
        var fwAfterMarch = marchedClock.Runtime!.Mechanics.FiendwarDomain!;
        Check.True(!fwAfterMarch.Enemies.ContainsKey(14));
        Check.True(fwAfterMarch.Enemies.ContainsKey(9));
        Check.Equal(Math.Min(FiendwarDomainPlanner.MaxDifficulty, prevDiff9 + 1), fwAfterMarch.Enemies[9].Difficulty);

        // 5. Battle LimitTimeRaw timeout + DIE IMPRISON TIME (20s) test on P1 at Area 9 (LimitTimeRaw = 8s):
        // P1 moves 6 -> 9 (enemy difficulty 3 waiting there) and enters battle!
        await env.MoveBoard(p1, 9, seq);
        var selTimeout = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSelectInput(raidId, env.Runtime(raidId).Generation, 291100343, seq.Next()));
        Check.Equal(LocalRaidSharedRuntimeStatus.Selected, selTimeout.Result);
        var entTimeout = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedEnterInput(Fence(selTimeout.Runtime!, selTimeout.Run!), seq.Next()));
        var rdyTimeout = await env.LoadAll(entTimeout, seq, p1);
        Check.True(rdyTimeout.Runtime!.Mechanics.FiendwarDomain!.Engaged.ContainsKey(9));

        // Capture delta when battle times out after 8s!
        var preFailStage = env.Runtime(raidId).Stage;
        var preFailFw = env.Runtime(raidId).Mechanics.FiendwarDomain!;
        env.Clock.AdvanceSeconds(8);
        var timeoutClock = await env.Raids.AdvanceRuntimeClockAsync(raidId);
        var postFailRt = timeoutClock.Runtime!;
        var postFailFw = postFailRt.Mechanics.FiendwarDomain!;
        Check.True(!postFailFw.Engaged.ContainsKey(9));
        Check.Equal(1, postFailFw.MemberDeaths[p1.Uid]);
        Check.Equal(2, postFailFw.MemberAreas[p1.Uid]); // sent back to base Area 2!
        var failDelta = LocalRaidSharedFrames.FiendwarBoardDelta(postFailRt, preFailStage, preFailFw, postFailRt.Stage, postFailFw, p1.Uid);
        Check.True(failDelta.Any(f => f.Opcode == LocalRaidFiendwarPackets.ImprisonNoticeOpcode));

        // Imprisonment lasts 20s: trying to leave base at +10s is rejected!
        env.Clock.AdvanceSeconds(10);
        var jailedMove = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedFiendwarMoveAreaInput(raidId, postFailRt.Generation, 5, seq.Next()));
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected, jailedMove.Result);

        // After full 20s imprisonment, P1 can leave base cleanly!
        env.Clock.AdvanceSeconds(10);
        await env.Raids.AdvanceRuntimeClockAsync(raidId);
        await env.MoveBoard(p1, 5, seq);

        // 6. Test clearing the 3 Command Centers (86/87/88):
        // P1 reaches 27 (Top Command) via 5->15->17->27; P2 is at 17 -> 27 -> 28 -> 29
        await env.MoveBoard(p1, 15, seq);
        await env.MoveBoard(p1, 17, seq);
        await env.MoveBoard(p1, 27, seq);

        // Attempting Boss 291100364 while Command Centers still stand must fail
        var prematureBoss = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSelectInput(raidId, env.Runtime(raidId).Generation, 291100364, seq.Next()));
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected, prematureBoss.Result);

        await env.QuickClearArea(raidId, 291100361, seq, p1); // Top Command down -> 86=0
        Check.Equal(0, env.Runtime(raidId).Stage.Symbols[86]);

        await env.MoveBoard(p2, 27, seq);
        await env.MoveBoard(p2, 28, seq);
        await env.QuickClearArea(raidId, 291100362, seq, p2); // Mid Command down -> 87=0
        Check.Equal(0, env.Runtime(raidId).Stage.Symbols[87]);

        await env.MoveBoard(p2, 29, seq);
        await env.QuickClearArea(raidId, 291100363, seq, p2); // Bot Command down -> 88=0 -> [DELETE ALL ENEMY] + Bosses Open!
        var bossOpenRt = env.Runtime(raidId);
        Check.Equal(0, bossOpenRt.Stage.Symbols[88]);
        Check.Equal(1, bossOpenRt.Stage.Symbols[125]); // MOVIE COMMAND CENTER ON = 1
        Check.Equal(0, bossOpenRt.Mechanics.FiendwarDomain!.Enemies.Count); // [DELETE ALL ENEMY] cleared all wandering legions!
        Check.Equal(StageDungeonState.Open, bossOpenRt.Stage.Dungeons[new(291100364)]);
        Check.Equal(StageDungeonState.Open, bossOpenRt.Stage.Dungeons[new(291100339)]);
        Check.Equal(1, bossOpenRt.Stage.Symbols[92]);
        Check.Equal(1, bossOpenRt.Stage.Symbols[93]);

        // 7. Enter Dual Rosen from adjacent Command Centers (P1 at 27 -> 291100364; P2 at 29 -> 291100339)
        var sTop = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSelectInput(raidId, bossOpenRt.Generation, 291100364, seq.Next()));
        var eTop = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedEnterInput(Fence(sTop.Runtime!, sTop.Run!), seq.Next()));
        var rTop = await env.LoadAll(eTop, seq, p1);
        rTop = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedMoveInput(Fence(rTop.Runtime!, rTop.Run!), 1, 0, seq.Next()));
        rTop = await env.LoadAll(rTop, seq, p1);

        var sBot = await env.Raids.SubmitRuntimeAsync(p2, new LocalRaidSharedSelectInput(raidId, env.Runtime(raidId).Generation, 291100339, seq.Next()));
        var eBot = await env.Raids.SubmitRuntimeAsync(p2, new LocalRaidSharedEnterInput(Fence(sBot.Runtime!, sBot.Run!), seq.Next()));
        var rBot = await env.LoadAll(eBot, seq, p2);
        rBot = await env.Raids.SubmitRuntimeAsync(p2, new LocalRaidSharedMoveInput(Fence(rBot.Runtime!, rBot.Run!), 1, 0, seq.Next()));
        rBot = await env.LoadAll(rBot, seq, p2);

        // Both report C654 key 92=4, 93=4 -> triggers [BOSS PATTERN INIT] -> assigns two distinct planets 5..8!
        var pTopInit = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSourceSymbolInput(Fence(rTop.Runtime!, rTop.Run!), 92, 4, 0, seq.Next()));
        Check.Equal(LocalRaidSharedRuntimeStatus.SourceSymbolApplied, pTopInit.Result);
        var pBotInit = await env.Raids.SubmitRuntimeAsync(p2, new LocalRaidSharedSourceSymbolInput(Fence(rBot.Runtime!, rBot.Run!), 93, 4, 0, seq.Next()));
        Check.Equal(LocalRaidSharedRuntimeStatus.SourceSymbolApplied, pBotInit.Result);

        var assignedRt = env.Runtime(raidId);
        int topPlanet = assignedRt.Stage.Symbols[92];
        int botPlanet = assignedRt.Stage.Symbols[93];
        Check.True(topPlanet is >= 5 and <= 8);
        Check.True(botPlanet is >= 5 and <= 8);
        Check.True(topPlanet != botPlanet);

        // Move both teams to groggy state 9 via C654, then kill Rosen on both sides -> 10/10 -> Stage.Cleared!
        rTop = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedSourceSymbolInput(Fence(rTop.Runtime!, env.Runtime(raidId).Runs[rTop.Run!.PartyId]), 92, 9, 0, seq.Next()));
        rBot = await env.Raids.SubmitRuntimeAsync(p2, new LocalRaidSharedSourceSymbolInput(Fence(rBot.Runtime!, env.Runtime(raidId).Runs[rBot.Run!.PartyId]), 93, 9, 0, seq.Next()));

        var liveTopRun = env.Runtime(raidId).Runs[rTop.Run!.PartyId];
        var kTop = await env.Raids.SubmitRuntimeAsync(p1, new LocalRaidSharedMonsterDeathInput(Fence(env.Runtime(raidId), liveTopRun), liveTopRun.ActorFirst, seq.Next())
        { Report = DeathReport(liveTopRun.ActorFirst, p1.Uid) });
        Check.True(kTop.Run!.Cleared);
        Check.Equal(10, kTop.Runtime!.Stage.Symbols[92]);
        Check.True(!kTop.Runtime.Stage.Cleared);

        var liveBotRun = env.Runtime(raidId).Runs[rBot.Run!.PartyId];
        var kBot = await env.Raids.SubmitRuntimeAsync(p2, new LocalRaidSharedMonsterDeathInput(Fence(env.Runtime(raidId), liveBotRun), liveBotRun.ActorFirst, seq.Next())
        { Report = DeathReport(liveBotRun.ActorFirst, p2.Uid) });
        Check.True(kBot.Run!.Cleared);
        Check.Equal(10, kBot.Runtime!.Stage.Symbols[93]);
        Check.True(kBot.Runtime.Stage.Cleared);
        Check.Equal(LocalRaidSharedRuntimePhase.Ended, kBot.Runtime.Phase);
    }

    private static async Task FiendwarSinglePartyBossMirrorAndFailFlow()
    {
        // Part A: Single-party normal run -> mirror bot rosen 4 & 10 automatically
        {
            await using var env = new FiendwarHarness(CompileFiendwarProgram(LocalRaidMode.Normal));
            var solo = await env.AddPlayer(1, channelId: 45);
            var cr = await env.Raids.CreateAsync(solo, new(2, [70], 0, 0, 0, 7));
            Check.True(cr.Status == LocalRaidRecruitStatus.Created, $"Create normal failed: {cr.Status} - {cr.Reason}");
            solo = await env.MoveWaiting(solo, true);
            var activated = await env.ReleaseOpeningCountdown(await env.Activate(solo));
            var raidId = activated.Runtime!.RaidId;
            var seq = new SeqCounter();

            await env.MoveBoard(solo, 5, seq);
            await env.MoveBoard(solo, 15, seq);
            await env.MoveBoard(solo, 17, seq);
            await env.MoveBoard(solo, 27, seq);
            await env.QuickClearArea(raidId, 291100361, seq, solo); // 86=0
            await env.MoveBoard(solo, 28, seq);
            await env.QuickClearArea(raidId, 291100362, seq, solo); // 87=0
            await env.MoveBoard(solo, 29, seq);
            await env.QuickClearArea(raidId, 291100363, seq, solo); // 88=0 -> Bosses open

            var rtOpen = env.Runtime(raidId);
            var sel = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedSelectInput(raidId, rtOpen.Generation, 291100339, seq.Next()));
            var ent = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedEnterInput(Fence(sel.Runtime!, sel.Run!), seq.Next()));
            var rdy = await env.LoadAll(ent, seq, solo);
            rdy = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedMoveInput(Fence(rdy.Runtime!, rdy.Run!), 1, 0, seq.Next()));
            rdy = await env.LoadAll(rdy, seq, solo);

            // Set BOT BOSS STATE (93) = 4 -> Periodic clock mirrors TOP (92) = 4 and triggers BOSS PATTERN INIT!
            await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedSourceSymbolInput(Fence(rdy.Runtime!, rdy.Run!), 93, 4, 0, seq.Next()));
            env.Clock.AdvanceSeconds(1);
            var mirrorClock = await env.Raids.AdvanceRuntimeClockAsync(raidId);
            Check.Equal(4, mirrorClock.Runtime!.Stage.Symbols[92]);
            // Kill bot boss -> top mirrors 10 and clears raid!
            var curRun = env.Runtime(raidId).Runs[rdy.Run!.PartyId];
            await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedSourceSymbolInput(Fence(env.Runtime(raidId), curRun), 93, 9, 0, seq.Next()));
            curRun = env.Runtime(raidId).Runs[curRun.PartyId];
            var kill = await env.Raids.SubmitRuntimeAsync(solo, new LocalRaidSharedMonsterDeathInput(Fence(env.Runtime(raidId), curRun), curRun.ActorFirst, seq.Next())
            { Report = DeathReport(curRun.ActorFirst, solo.Uid) });
            Check.True(kill.Runtime!.Stage.Cleared);
            Check.Equal(10, kill.Runtime.Stage.Symbols[92]);
            Check.Equal(10, kill.Runtime.Stage.Symbols[93]);
            Check.Equal(LocalRaidSharedRuntimePhase.Ended, kill.Runtime.Phase);
        }

        // Part B: [FAIL FIENDWAR] when enemy breaches area 3
        {
            await using var env = new FiendwarHarness(CompileFiendwarProgram(LocalRaidMode.Normal));
            var solo = await env.AddPlayer(1, channelId: 45);
            var cr = await env.Raids.CreateAsync(solo, new(2, [70], 0, 0, 0, 7));
            Check.True(cr.Status == LocalRaidRecruitStatus.Created, $"Create normal failed: {cr.Status} - {cr.Reason}");
            solo = await env.MoveWaiting(solo, true);
            var activated = await env.ReleaseOpeningCountdown(await env.Activate(solo));
            var raidId = activated.Runtime!.RaidId;
            // Enemy in 6 (marches to 3 when timer fires at t=25s) -> area 3 enemy triggers [FAIL FIENDWAR] -> Ended!
            env.Clock.AdvanceSeconds(25);
            var failClock = await env.Raids.AdvanceRuntimeClockAsync(raidId);
            Check.Equal(LocalRaidSharedRuntimePhase.Ended, failClock.Runtime!.Phase);
            Check.True(!failClock.Runtime.Stage.Cleared);
            Check.True(failClock.Runtime.History.Any(h => h.SourceEffects.OfType<LocalRaidSharedEndedEffect>().Any(e => e.Reason == LocalRaidSharedEndReason.PhaseTimeLimit)));
        }
    }

    private static async Task FiendwarGuideBothRoutesFlow()
    {
        bool seenRoute0 = false, seenRoute1 = false;
        for (int attempt = 0; attempt < 64 && !(seenRoute0 && seenRoute1); attempt++)
        {
            await using var env = new FiendwarHarness(CompileFiendwarProgram(LocalRaidMode.Guide), LocalRaidMode.Guide);
            var solo = await env.AddPlayer(1, channelId: 45);
            var crg = await env.Raids.CreateAsync(solo, new(2, [71], 1, 0, 0, 7));
            Check.True(crg.Status == LocalRaidRecruitStatus.Created, $"Create guide failed: {crg.Status} - {crg.Reason}");
            solo = await env.MoveWaiting(solo, true);
            var activated = await env.ReleaseOpeningCountdown(await env.Activate(solo));
            var raidId = activated.Runtime!.RaidId;
            var rt = env.Runtime(raidId);
            var fw = rt.Mechanics.FiendwarDomain!;
            int route = fw.SingleGuideRoute;
            Check.Equal(route, rt.Stage.Symbols[129]); // SINGLE RAID TYPE
            Check.Equal(StageDungeonState.Open, rt.Stage.Dungeons[new(5356)]); // Kind=13 on Area 43 opened 5356 automatically!
            Check.Equal(33, fw.MemberAreas[solo.Uid]);
            Check.True(fw.Enemies.ContainsKey(route == 0 ? 35 : 36));
            Check.True(!fw.Enemies.ContainsKey(route == 0 ? 36 : 35));

            if ((route == 0 && !seenRoute0) || (route == 1 && !seenRoute1))
            {
                var seq = new SeqCounter();
                int[] path = route == 0 ? [34, 35, 36, 37, 38, 40, 42, 43] : [34, 35, 36, 37, 39, 41, 42, 43];
                foreach (int nextArea in path)
                    await env.MoveBoard(solo, nextArea, seq);

                await env.QuickClearArea(raidId, 5356, seq, solo);
                var finalRt = env.Runtime(raidId);
                Check.True(finalRt.Stage.Cleared);
                Check.Equal(LocalRaidSharedRuntimePhase.Ended, finalRt.Phase);
                if (route == 0) seenRoute0 = true;
                else seenRoute1 = true;
            }
        }
        Check.True(seenRoute0 && seenRoute1, "Failed to hit both Fiendwar guide routes 0 and 1");
    }

    private static Task FiendwarBoardProtocolAndFramesTests()
    {
        byte[] state = LocalRaidFiendwarPackets.State(2, 1);
        Check.True(state.SequenceEqual(new byte[] { 2, 1, 0 }));
        byte[] merchant = LocalRaidFiendwarPackets.Merchant(18);
        Check.True(merchant.SequenceEqual(new byte[] { 18 }));
        byte[] imprison = LocalRaidFiendwarPackets.ImprisonNotice(2, 45);
        Check.Equal(5, imprison.Length);
        Check.Equal((byte)2, imprison[0]);
        Check.Equal(45u, BinaryPrimitives.ReadUInt32LittleEndian(imprison.AsSpan(1, 4)));

        var users = LocalRaidFiendwarPackets.Users([new(LocalRaidFiendwarPackets.BoardAdd, 14, 301u, 1700000020u)]).Single();
        Check.Equal(1 + 13, users.Length);
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(users.AsSpan(1, 4)));
        Check.Equal((byte)14, users[5]);
        Check.Equal(301u, BinaryPrimitives.ReadUInt32LittleEndian(users.AsSpan(6, 4)));
        Check.Equal(1700000020u, BinaryPrimitives.ReadUInt32LittleEndian(users.AsSpan(10, 4)));

        var enemies = LocalRaidFiendwarPackets.Enemies([new(14, 7u, 5, LocalRaidFiendwarPackets.BoardAdd, 3u)]).Single();
        Check.Equal(1 + 14, enemies.Length);
        Check.Equal((byte)14, enemies[1]);
        Check.Equal(7u, BinaryPrimitives.ReadUInt32LittleEndian(enemies.AsSpan(2, 4)));
        Check.Equal((byte)5, enemies[6]);
        Check.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(enemies.AsSpan(11, 4)));

        var syms = LocalRaidFiendwarPackets.Symbols([new(81u, 1u), new(92u, 10u)]).Single();
        Check.Equal(1 + 2 * 8, syms.Length);
        Check.Equal((byte)2, syms[0]);
        Check.Equal(81u, BinaryPrimitives.ReadUInt32LittleEndian(syms.AsSpan(1, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(syms.AsSpan(5, 4)));
        return Task.CompletedTask;
    }

    private static List<LocalRaidFiendwarEnemyRecord> ParseEnemies(byte[] body)
    {
        int count = body[0];
        var list = new List<LocalRaidFiendwarEnemyRecord>(count);
        for (int i = 0; i < count; i++)
        {
            var span = body.AsSpan(1 + i * 14, 14);
            list.Add(new(span[0], BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(1, 4)), unchecked((sbyte)span[5]),
                BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(6, 4)), BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(10, 4))));
        }
        return list;
    }

    private static StageProgram CompileFiendwarProgram(LocalRaidMode mode)
    {
        const string symbols = """
            50
            [2 AREA STATE]
            51
            [3 AREA STATE]
            130
            [4 AREA STATE]
            52
            [5 AREA STATE]
            53
            [6 AREA STATE]
            54
            [9 AREA STATE]
            55
            [14 AREA STATE]
            56
            [15 AREA STATE]
            57
            [17 AREA STATE]
            58
            [27 AREA STATE]
            59
            [28 AREA STATE]
            60
            [29 AREA STATE]
            61
            [30 AREA STATE]
            62
            [31 AREA STATE]
            81
            [RADAR STATE]
            82
            [BATTERY STATE]
            86
            [TOP COMMAND CENTER STATE]
            87
            [MID COMMAND CENTER STATE]
            88
            [BOT COMMAND CENTER STATE]
            92
            [TOP BOSS STATE]
            93
            [BOT BOSS STATE]
            94
            [BOSS PATTERN STATE]
            97
            [ALIVE MONSTER COUNT]
            105
            [FIENDWAR INIT]
            125
            [MOVIE COMMAND CENTER ON]
            129
            [SINGLE RAID TYPE]
            131
            [33 AREA STATE]
            132
            [34 AREA STATE]
            133
            [35 AREA STATE]
            134
            [36 AREA STATE]
            135
            [37 AREA STATE]
            136
            [38 AREA STATE]
            137
            [39 AREA STATE]
            138
            [40 AREA STATE]
            139
            [41 AREA STATE]
            140
            [42 AREA STATE]
            141
            [43 AREA STATE]
            """;

        const string script = """
            [PHASE MAX]
            1
            [FIENDWAR MEMBER MAX]
            8
            [FIENDWAR START MINIMUM MEMBER]
            1
            [WAITING ROOM]
            57 2
            [WAITING ROOM NPC]
            624 625
            [DISCONN MEMBER WAIT TIME]
            300
            [START DELAY TIME]
            3
            [PHASE TIME OVER]
            3600
            [MOVIE END TIME]
            20 20
            [ENTRY COST]
            10306760 1
            [/ENTRY COST]
            [WEEKLY CLEAR COUNT]
            2
            [GUIDE INFO]
            2 3 3 2 5 0 3 6 3 6 9 3 9 14 3 14 15 0 15 17 0 17 27 0 27 28 0 28 29 0 29 31 0 33 34 0 34 35 0 35 36 0 36 37 0 37 38 0 37 39 0 38 40 0 39 41 0 40 42 0 41 42 0 42 43 0
            [/GUIDE INFO]
            [DIE IMPRISON TIME]
            20 30 50 80 120
            [/DIE IMPRISON TIME]
            [ENEMY CREATE RATE]
            1 30000 2 30000 3 30000 4 10000
            [/ENEMY CREATE RATE]
            [MERCHANT CREATE POS]
            5 1183 220 6 894 300 9 2408 269
            [/MERCHANT CREATE POS]
            [RETRY]
            1
            [RETRY ITEM]
            10306760 1
            [RADAR SKILL ATTACK BONUS BUFF RATE]
            20
            [BATTERY DEFENCE DEBUFF RATE]
            20

            [PHASE]
            [PHASE NAME]
            `FiendwarP1`
            [TITLE IMG]
            `fw.img` 0
            [MINIMAL DUNGEON CLEAR COUNT]
            1
            [DUNGEON INFO]
            [INDEX]
            291100364
            [INIT STATE]
            `hide`
            [PARTY MAX]
            1
            [/DUNGEON INFO]
            [DUNGEON INFO]
            [INDEX]
            291100339
            [INIT STATE]
            `hide`
            [PARTY MAX]
            1
            [/DUNGEON INFO]
            [AREA INFO]
            [AREA INDEX]
            2
            [WORLDMAP INDEX]
            -1
            [DUNGEON INDEX]
            -1
            [INIT STATE]
            [2 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            3 5
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            8
            [ALLY AREA]
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            3
            [WORLDMAP INDEX]
            1
            [DUNGEON INDEX]
            -1
            [INIT STATE]
            [3 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            2 6
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            8
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            4
            [WORLDMAP INDEX]
            1
            [DUNGEON INDEX]
            291100341
            [DUNGEON LIMIT TIME]
            210
            [INIT STATE]
            [4 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            2
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            4
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            5
            [WORLDMAP INDEX]
            2
            [DUNGEON INDEX]
            -1
            [INIT STATE]
            [5 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            2 15
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            8
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            6
            [WORLDMAP INDEX]
            3
            [DUNGEON INDEX]
            291100340
            [DUNGEON LIMIT TIME]
            210
            [INIT STATE]
            [6 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            3 9
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            4
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            9
            [WORLDMAP INDEX]
            4
            [DUNGEON INDEX]
            291100343
            [DUNGEON LIMIT TIME]
            8
            [INIT STATE]
            [9 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            6 14
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            4
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            14
            [WORLDMAP INDEX]
            5
            [DUNGEON INDEX]
            291100348
            [DUNGEON LIMIT TIME]
            210
            [INIT STATE]
            [14 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            9 15
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            4
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            15
            [WORLDMAP INDEX]
            6
            [DUNGEON INDEX]
            291100349
            [DUNGEON LIMIT TIME]
            240
            [INIT STATE]
            [15 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            5 14 17
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            4
            [RADAR AREA]
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            17
            [WORLDMAP INDEX]
            7
            [DUNGEON INDEX]
            291100351
            [DUNGEON LIMIT TIME]
            240
            [INIT STATE]
            [17 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            15 27
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            4
            [BATTERY AREA]
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            27
            [WORLDMAP INDEX]
            8
            [DUNGEON INDEX]
            291100361
            [DUNGEON LIMIT TIME]
            300
            [INIT STATE]
            [27 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            17 28 30
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            4
            [TOP COMMAND CENTER AREA]
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            28
            [WORLDMAP INDEX]
            9
            [DUNGEON INDEX]
            291100362
            [DUNGEON LIMIT TIME]
            300
            [INIT STATE]
            [28 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            27 29
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            4
            [MID COMMAND CENTER AREA]
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            29
            [WORLDMAP INDEX]
            10
            [DUNGEON INDEX]
            291100363
            [DUNGEON LIMIT TIME]
            300
            [INIT STATE]
            [29 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            28 31
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            4
            [BOT COMMAND CENTER AREA]
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            30
            [WORLDMAP INDEX]
            11
            [DUNGEON INDEX]
            291100364
            [DUNGEON LIMIT TIME]
            600
            [INIT STATE]
            [30 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            27
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            4
            [TOP BOSS AREA]
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            31
            [WORLDMAP INDEX]
            12
            [DUNGEON INDEX]
            291100339
            [DUNGEON LIMIT TIME]
            600
            [INIT STATE]
            [31 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            29
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            4
            [BOT BOSS AREA]
            [/AREA INFO]

            [TRIGGER]
            [IF]
            [FIENDWAR INIT]
            0
            [/TRIGGER]
            [BEHAVIOR]
            [SET]
            [RADAR STATE]
            0
            [SET]
            [BATTERY STATE]
            0
            [SET]
            [TOP COMMAND CENTER STATE]
            1
            [SET]
            [MID COMMAND CENTER STATE]
            1
            [SET]
            [BOT COMMAND CENTER STATE]
            1
            [SET]
            [FIENDWAR INIT]
            1
            [CREATE ENEMY]
            14
            [CREATE ENEMY]
            9
            [CREATE ENEMY]
            6
            [CREATE MONSTERS]
            [CREATE MERCHANT]
            [/BEHAVIOR]

            [TRIGGER]
            [ON CHANGE AREA STATE]
            14
            [CHECK AREA STATE]
            14 `enemy`
            [/TRIGGER]
            [BEHAVIOR]
            [SET TIMER]
            `warning_enemy` 14 10
            [SET TIMER]
            `move_enemy` 14 15
            [/BEHAVIOR]

            [TRIGGER]
            [CHECK TIMER END]
            `warning_enemy` 14
            [/TRIGGER]
            [BEHAVIOR]
            [WARNING ENEMY]
            14
            [/BEHAVIOR]

            [TRIGGER]
            [CHECK TIMER END]
            `move_enemy` 14
            [/TRIGGER]
            [BEHAVIOR]
            [MOVE ENEMY]
            14 9
            [/BEHAVIOR]

            [TRIGGER]
            [ON CHANGE AREA STATE]
            6
            [CHECK AREA STATE]
            6 `enemy`
            [/TRIGGER]
            [BEHAVIOR]
            [SET TIMER]
            `move_enemy` 6 25
            [/BEHAVIOR]

            [TRIGGER]
            [CHECK TIMER END]
            `move_enemy` 6
            [/TRIGGER]
            [BEHAVIOR]
            [MOVE ENEMY]
            6 3
            [/BEHAVIOR]

            [TRIGGER]
            [ON CHANGE AREA STATE]
            3
            [CHECK AREA STATE]
            3 `enemy`
            [/TRIGGER]
            [BEHAVIOR]
            [FAIL FIENDWAR]
            [/BEHAVIOR]

            [TRIGGER]
            [ON CHANGE SYMBOL]
            [BATTERY STATE]
            [IF]
            [BATTERY STATE]
            1
            [/TRIGGER]
            [BEHAVIOR]
            [SET TIMER]
            `activate_battery` 17 30
            [/BEHAVIOR]

            [TRIGGER]
            [CHECK TIMER END]
            `activate_battery` 17
            [/TRIGGER]
            [BEHAVIOR]
            [SET]
            [BATTERY STATE]
            0
            [/BEHAVIOR]

            [TRIGGER]
            [IF]
            [FIENDWAR INIT]
            1
            [IF]
            [TOP COMMAND CENTER STATE]
            0
            [IF]
            [MID COMMAND CENTER STATE]
            0
            [IF]
            [BOT COMMAND CENTER STATE]
            0
            [IF]
            [MOVIE COMMAND CENTER ON]
            0
            [/TRIGGER]
            [BEHAVIOR]
            [SET]
            [MOVIE COMMAND CENTER ON]
            1
            [SET]
            [TOP BOSS STATE]
            1
            [SET]
            [BOT BOSS STATE]
            1
            [SET DUNGEON STATE]
            291100364 `open`
            [SET DUNGEON STATE]
            291100339 `open`
            [DELETE ALL ENEMY]
            [/BEHAVIOR]

            [TRIGGER]
            [ON ENTER MAP]
            292105963
            [IF]
            [TOP BOSS STATE]
            4
            [IF]
            [BOT BOSS STATE]
            4
            [/TRIGGER]
            [BEHAVIOR]
            [BOSS PATTERN INIT]
            [/BEHAVIOR]

            [TRIGGER]
            [ON CHANGE SYMBOL]
            [BOT BOSS STATE]
            [IF]
            [TOP BOSS STATE]
            4
            [IF]
            [BOT BOSS STATE]
            4
            [/TRIGGER]
            [BEHAVIOR]
            [BOSS PATTERN INIT]
            [/BEHAVIOR]

            [TRIGGER]
            [IF]
            [TOP BOSS STATE]
            10
            [IF]
            [BOT BOSS STATE]
            10
            [/TRIGGER]
            [BEHAVIOR]
            [CLEAR PHASE]
            [/BEHAVIOR]
            [/PHASE]

            [SINGLE RAID TIME OVER]
            3600
            [SINGLE ENTRY COST]
            10306760 1
            [/SINGLE ENTRY COST]
            [SINGLE RETRY ITEM]
            10306760 1
            [SINGLE WAITING ROOM]
            57 33
            [SINGLE RAID PHASE]
            [PHASE NAME]
            `FiendwarGuideP1`
            [TITLE IMG]
            `fw_g.img` 1
            [MINIMAL DUNGEON CLEAR COUNT]
            1
            [DUNGEON INFO]
            [INDEX]
            5356
            [INIT STATE]
            `hide`
            [PARTY MAX]
            1
            [/DUNGEON INFO]
            [AREA INFO]
            [AREA INDEX]
            33
            [WORLDMAP INDEX]
            -1
            [DUNGEON INDEX]
            -1
            [INIT STATE]
            [33 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            34 35
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            1
            [ALLY AREA]
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            34
            [WORLDMAP INDEX]
            51
            [DUNGEON INDEX]
            -1
            [INIT STATE]
            [34 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            33 35
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            1
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            35
            [WORLDMAP INDEX]
            52
            [DUNGEON INDEX]
            5350
            [DUNGEON LIMIT TIME]
            210
            [INIT STATE]
            [35 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            33 34 36
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            1
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            36
            [WORLDMAP INDEX]
            53
            [DUNGEON INDEX]
            5351
            [DUNGEON LIMIT TIME]
            210
            [INIT STATE]
            [36 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            35 37
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            1
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            37
            [WORLDMAP INDEX]
            54
            [DUNGEON INDEX]
            5352
            [DUNGEON LIMIT TIME]
            210
            [INIT STATE]
            [37 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            36 38 39
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            1
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            38
            [WORLDMAP INDEX]
            55
            [DUNGEON INDEX]
            5353
            [DUNGEON LIMIT TIME]
            240
            [INIT STATE]
            [38 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            37 40
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            1
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            39
            [WORLDMAP INDEX]
            56
            [DUNGEON INDEX]
            5354
            [DUNGEON LIMIT TIME]
            240
            [INIT STATE]
            [39 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            37 41
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            1
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            40
            [WORLDMAP INDEX]
            57
            [DUNGEON INDEX]
            5357
            [DUNGEON LIMIT TIME]
            300
            [INIT STATE]
            [40 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            38 42
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            1
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            41
            [WORLDMAP INDEX]
            58
            [DUNGEON INDEX]
            5355
            [DUNGEON LIMIT TIME]
            300
            [INIT STATE]
            [41 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            39 42
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            1
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            42
            [WORLDMAP INDEX]
            59
            [DUNGEON INDEX]
            5358
            [DUNGEON LIMIT TIME]
            300
            [INIT STATE]
            [42 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            40 41 43
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            1
            [/AREA INFO]
            [AREA INFO]
            [AREA INDEX]
            43
            [WORLDMAP INDEX]
            60
            [DUNGEON INDEX]
            5356
            [DUNGEON LIMIT TIME]
            600
            [INIT STATE]
            [43 AREA STATE]
            `empty`
            [MOVE AVAILABLE MAP]
            42
            [/MOVE AVAILABLE MAP]
            [MEMBER MAX]
            1
            [/AREA INFO]

            [TRIGGER]
            [ON CHANGE SYMBOL]
            [SINGLE RAID TYPE]
            [IF]
            [SINGLE RAID TYPE]
            0
            [IF]
            [FIENDWAR INIT]
            0
            [/TRIGGER]
            [BEHAVIOR]
            [SET]
            [FIENDWAR INIT]
            1
            [SET]
            [RADAR STATE]
            1
            [SINGLE CREATE ENEMY]
            35 2
            [SINGLE CREATE ENEMY]
            43 13
            [/BEHAVIOR]

            [TRIGGER]
            [ON CHANGE SYMBOL]
            [SINGLE RAID TYPE]
            [IF]
            [SINGLE RAID TYPE]
            1
            [IF]
            [FIENDWAR INIT]
            0
            [/TRIGGER]
            [BEHAVIOR]
            [SET]
            [FIENDWAR INIT]
            1
            [SET]
            [RADAR STATE]
            1
            [SINGLE CREATE ENEMY]
            36 1
            [SINGLE CREATE ENEMY]
            43 13
            [/BEHAVIOR]

            [TRIGGER]
            [ON CHANGE DUNGEON STATE]
            5356
            [CHECK DUNGEON STATE]
            5356 `clear`
            [/TRIGGER]
            [BEHAVIOR]
            [SET DUNGEON STATE]
            5356 `hide`
            [CLEAR PHASE]
            [/BEHAVIOR]
            [/SINGLE RAID PHASE]
            """;

        return new LocalRaidStageTextCompiler().Compile(2, "etc/raid/raid_fiendwar.etc", script, HashA, symbols, HashB, mode, new StageArchiveIdentity(HashA, 4096));
    }

    private static LocalRaidSharedRunFence Fence(LocalRaidSharedRuntime rt, LocalRaidSharedRun run)
        => new(rt.RaidId, rt.Generation, rt.Stage.Scope.PhaseGeneration, run.PartyId, run.RunId, run.RoomGeneration,
            rt.Stage.Scope.SourceIdentity, run.Prepared.Layout.ResourceHash);

    private static LocalRaidSharedDeathReport DeathReport(ushort actor, ushort owner)
    {
        var bytes = new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0, 4), actor);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4, 2), owner);
        return new(owner, [.. bytes]);
    }

    private sealed class SeqCounter { private ushort _v; public ushort Next() => ++_v; }

    private sealed class TestClock : TimeProvider
    {
        private long _ticks = 10_000_000_000L;
        private DateTimeOffset _utc = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
        public void AdvanceSeconds(long s) { _ticks += s * TimestampFrequency; _utc = _utc.AddSeconds(s); }
        public override long GetTimestamp() => _ticks;
        public override DateTimeOffset GetUtcNow() => _utc;
    }

    private sealed class TestLobbyCatalog : ILocalRaidLobbyCatalog
    {
        public LocalRaidLobbyDefinition Rules = null!;
        public ImmutableArray<LocalRaidLobbyDefinition> Lobbies => [Rules];
        public LocalRaidLobbyDefinition? Get(byte raidType) => raidType == 2 ? Rules : null;
    }

    private sealed class TestParticipants : ILocalRaidParticipants
    {
        public readonly Dictionary<GameSession, LocalPlayerIdentity> Players = [];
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
        public readonly Dictionary<Guid, LocalAccountSnapshot> Accounts = [];
        public Task InitializeLocalEntryAsync(CancellationToken token) => Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid sessionId, long epoch, CancellationToken token)
            => Task.FromResult(Accounts[sessionId]);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner, CancellationToken token) => throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected, string name, LocalCharacterTemplate template, uint created, CancellationToken token) => throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected, LocalAccountSnapshot next, bool releaseOwner, CancellationToken token) => throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner, CancellationToken token) => Task.CompletedTask;
    }

    private sealed record Seed(LocalAccountSnapshot Account, LocalChannelState Channel) : SessionCommand;
    private sealed record Seeded(Seed Seed) : IModuleOutcome { public string Status => "Seeded"; public ImmutableArray<IModuleState> StateChanges => [Seed.Account, Seed.Channel]; }
    private sealed class SeedExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is Seed s ? ValueTask.FromResult(new CommandEffect("Seed", new Seeded(s))) : throw new NotSupportedException();
    }

    private sealed class PreparedSharedWrite(LocalRaidSharedAdmissionReceipt receipt) : IPreparedLocalRaidSharedAdmissionWrite
    {
        public LocalRaidSharedAdmissionReceipt Receipt => receipt;
        public bool Replay => false;
        public ImmutableArray<LocalRaidSharedAdmissionPreparedMember> Members => [];
        public void Commit() { }
        public void Dispose() { }
    }

    private sealed class TestSourceCatalog : ILocalRaidStageCatalog, ILocalRaidDungeonCatalog, ILocalRaidSourceRewardCatalog
    {
        public readonly Dictionary<(byte, LocalRaidMode), StageProgram> Programs = [];
        public readonly Dictionary<(byte, LocalRaidMode, byte, uint), LocalRaidDungeonDefinition> Dungeons = [];
        public readonly Dictionary<(byte, LocalRaidMode), LocalRaidRewardSource> Rewards = [];
        public bool TryGetOrdinary(byte raidType, out StageProgram program) => Programs.TryGetValue((raidType, LocalRaidMode.Normal), out program!);
        public bool TryGet(byte raidType, LocalRaidMode mode, out StageProgram program) => Programs.TryGetValue((raidType, mode), out program!);
        public bool TryGetOrdinary(byte raidType, byte stageIndex, uint dungeon, out LocalRaidDungeonDefinition def) => Dungeons.TryGetValue((raidType, LocalRaidMode.Normal, stageIndex, dungeon), out def!);
        public bool TryGet(byte raidType, LocalRaidMode mode, byte stageIndex, uint dungeon, out LocalRaidDungeonDefinition def) => Dungeons.TryGetValue((raidType, mode, stageIndex, dungeon), out def!);
        public LocalRaidRewardSource Get(byte raidType) => Rewards[(raidType, LocalRaidMode.Normal)];
        public LocalRaidRewardSource Get(byte raidType, LocalRaidMode mode) => Rewards[(raidType, mode)];
        public LocalGiftBoxDefinition GetBooster(uint template) => throw new InvalidDataException("Unused in runtime test");
    }

    private sealed class FiendwarHarness : IAsyncDisposable
    {
        public readonly TestClock Clock = new();
        public readonly TestLobbyCatalog Catalog = new();
        public readonly TestParticipants Participants = new();
        public readonly TestStore Store = new();
        public readonly TestSourceCatalog Sources = new();
        public readonly LocalRaidSharedSourceServices Services;
        public readonly LocalRaidRecruiting Raids;
        private readonly LocalRaidMode _mode;
        private readonly List<GameSession> _sessions = [];

        public FiendwarHarness(StageProgram program, LocalRaidMode mode = LocalRaidMode.Normal)
        {
            _mode = mode;
            var waitPt = new LocalTownPoint(57, 2, 600, 200, 5);
            Catalog.Rules = new LocalRaidLobbyDefinition(2, 45, 90, 8672,
                new(57, 1, 500, 200, 5), waitPt, 624, 625, 1, mode == LocalRaidMode.Guide ? (byte)1 : (byte)8, true, false, new('C', 64))
            {
                MaximumParties = mode == LocalRaidMode.Guide ? (byte)1 : (byte)2,
                NormalEntryCosts = [new(10306760, 1)],
                SingleEntryCosts = [new(10306760, 1)],
                SingleWaitingPoint = new(57, 33, 600, 200, 5)
            };
            Sources.Programs[(2, mode)] = program;

            LocalRaidDungeonDefinition MakeDgn(uint id, uint bossMap = 0)
            {
                var s = new LocalDungeonRoom(0, 0, 58000 + id, []);
                var b = new LocalDungeonRoom(1, 0, bossMap == 0 ? 59000 + id : bossMap, [new(80000 + id, 100, 3)]);
                var layout = new LocalDungeonDefinition(id, 90, 0, 1, 0, s)
                {
                    Rooms = [s, b],
                    ResourceHash = HashOf(id),
                    UsesOrdinaryRewards = false,
                    UsesOrdinaryMonsterDrops = false,
                    DisableExperience = true,
                    EntryFatigueCost = 0,
                    RoomFatigueCost = 0
                };
                return new(2, 0, id, HashOf(id + 10000), layout, null) { Mode = mode };
            }

            if (mode == LocalRaidMode.Normal)
            {
                foreach (uint id in new uint[] { 291100340, 291100341, 291100343, 291100348, 291100349, 291100351, 291100361, 291100362, 291100363 })
                    Sources.Dungeons[(2, LocalRaidMode.Normal, 0, id)] = MakeDgn(id);
                Sources.Dungeons[(2, LocalRaidMode.Normal, 0, 291100364)] = MakeDgn(291100364, bossMap: 292105963);
                Sources.Dungeons[(2, LocalRaidMode.Normal, 0, 291100339)] = MakeDgn(291100339, bossMap: 292105963);
            }
            else
            {
                foreach (uint id in new uint[] { 5350, 5351, 5352, 5353, 5354, 5355, 5356, 5357, 5358 })
                    Sources.Dungeons[(2, LocalRaidMode.Guide, 0, id)] = MakeDgn(id);
            }

            Services = new LocalRaidSharedSourceServices(Sources, Sources, _ => null, _ => null, Clock);
            Raids = new LocalRaidRecruiting(Catalog, Participants, 64, 8, Services);
        }

        private static string HashOf(uint seed) => new((char)('0' + (seed % 10)), 64);

        public LocalRaidSharedRuntime Runtime(Guid raidId) => Raids.Snapshot.Runtimes[raidId];

        public async Task<LocalPlayerIdentity> AddPlayer(int number, int channelId)
        {
            var session = new GameSession(8, new LocalRaidExecutor(Store, Catalog, new SeedExecutor(), null, Raids));
            _sessions.Add(session);
            ushort uid = checked((ushort)(400 + number));
            var character = new LocalCharacter(uid, 0, "F" + number, 2, 100, 0, 1, new(ImmutableDictionary<string, long>.Empty),
                Catalog.Rules.RecruitingPoint.Town, Catalog.Rules.RecruitingPoint.Area, 500, 200, 5, 0, new('A', 64))
            {
                Gameplay = new([], new(0, 0, 0, 1, 156, 156, 0, 100, 100),
                    LocalQuestState.Empty with { Cleared = LocalQuestState.Empty.Cleared.Add(8672, 1) }, true)
            };
            var account = new LocalAccountSnapshot("cloud:" + number, session.Id, 1, LocalEntryPhase.TownReady, [character], character);
            var channel = new LocalChannelState(LocalChannelKind.Fiendwar, true, Catalog.Rules.RecruitingPoint) { SelectionGeneration = 1 };
            Store.Accounts[session.Id] = account;
            await session.SubmitAsync(new Seed(account, channel));
            var identity = new LocalPlayerIdentity(session, account.Account, session.Id, 1, uid, 1, channelId, 45, 1);
            Participants.Players[session] = identity;
            return identity;
        }

        public async Task JoinTwoParties(LocalPlayerIdentity a, LocalPlayerIdentity b)
        {
            var cr = await Raids.CreateAsync(a, new(2, [70], 0, 0, 0, 7));
            Check.True(cr.Status == LocalRaidRecruitStatus.Created, $"Create two-party failed: {cr.Status} - {cr.Reason}");
            Check.Equal(LocalRaidRecruitStatus.Applied, (await Raids.ApplyAsync(b, a.Uid, 0, 0)).Status);
            Check.Equal(LocalRaidRecruitStatus.Approved, (await Raids.ApproveAsync(a, b.Uid)).Status);
            Check.Equal(LocalRaidRecruitStatus.GroupChanged, (await Raids.ManageAsync(a, new(0, a.Uid, 1, true))).Status);
            Check.Equal(LocalRaidRecruitStatus.GroupChanged, (await Raids.ManageAsync(a, new(0, b.Uid, 2, true))).Status);
        }

        public async Task<LocalPlayerIdentity> MoveWaiting(LocalPlayerIdentity player, bool waiting)
        {
            var acc = player.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var waitPt = _mode == LocalRaidMode.Guide ? Catalog.Rules.SingleWaitingPoint! : Catalog.Rules.WaitingPoint;
            var chan = player.Session.Snapshot.Get<LocalChannelState>()! with { Position = waiting ? waitPt : Catalog.Rules.RecruitingPoint };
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
                    new(10306760, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, 1, new('C', 64)),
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
                Check.True(clock.Result == LocalRaidSharedRuntimeStatus.ClockAdvanced, $"Opening clock failed: {clock.Result}");
                return clock;
            }
            return activated;
        }

        public async Task MoveBoard(LocalPlayerIdentity player, int toArea, SeqCounter seq)
        {
            var rt = Raids.Snapshot.Runtimes.Values.Single(r => r.Reservation.Raid.Members.Any(m => m.Identity == player));
            var res = await Raids.SubmitRuntimeAsync(player, new LocalRaidSharedFiendwarMoveAreaInput(rt.RaidId, rt.Generation, toArea, seq.Next()));
            Check.True(res.Result != LocalRaidSharedRuntimeStatus.Rejected, $"Move to area {toArea} failed: {res.Reason}");
        }

        public async Task<LocalRaidSharedRuntimeOutcome> LoadAll(LocalRaidSharedRuntimeOutcome outcome, SeqCounter seq, params LocalPlayerIdentity[] players)
        {
            var cur = outcome;
            foreach (var p in players)
                cur = await Raids.SubmitRuntimeAsync(p, new LocalRaidSharedLoadedInput(Fence(cur.Runtime!, cur.Run!), seq.Next()));
            return cur;
        }

        public async Task<LocalRaidSharedRuntimeOutcome> ReturnAll(LocalRaidSharedRuntimeOutcome outcome, SeqCounter seq, params LocalPlayerIdentity[] players)
        {
            var cur = outcome;
            foreach (var p in players)
                cur = await Raids.SubmitRuntimeAsync(p, new LocalRaidSharedReturnInput(Fence(cur.Runtime!, cur.Run!), seq.Next()));
            return cur;
        }

        public async Task QuickClearArea(Guid raidId, uint dungeonId, SeqCounter seq, LocalPlayerIdentity leader)
        {
            var rt = Raids.Snapshot.Runtimes[raidId];
            var sel = await Raids.SubmitRuntimeAsync(leader, new LocalRaidSharedSelectInput(raidId, rt.Generation, dungeonId, seq.Next()));
            Check.True(sel.Result == LocalRaidSharedRuntimeStatus.Selected, $"Select {dungeonId} failed: {sel.Result} {sel.Reason}");
            var ent = await Raids.SubmitRuntimeAsync(leader, new LocalRaidSharedEnterInput(Fence(sel.Runtime!, sel.Run!), seq.Next()));
            Check.True(ent.Result == LocalRaidSharedRuntimeStatus.Entered, $"Enter {dungeonId} failed: {ent.Result} {ent.Reason}");
            var rdy = await LoadAll(ent, seq, leader);
            var mv = await Raids.SubmitRuntimeAsync(leader, new LocalRaidSharedMoveInput(Fence(rdy.Runtime!, rdy.Run!), 1, 0, seq.Next()));
            var bRdy = await LoadAll(mv, seq, leader);
            ushort target = bRdy.Run!.ActorFirst;
            var kill = await Raids.SubmitRuntimeAsync(leader, new LocalRaidSharedMonsterDeathInput(Fence(bRdy.Runtime!, bRdy.Run!), target, seq.Next())
            { Report = DeathReport(target, leader.Uid) });
            Check.True(kill.Run!.Cleared, $"Expected {dungeonId} cleared after boss kill");
            if (kill.Runtime!.Phase == LocalRaidSharedRuntimePhase.Running && !kill.Runtime.Stage.Cleared)
                await ReturnAll(kill, seq, leader);
        }

        public async ValueTask DisposeAsync()
        {
            await Raids.DisposeAsync();
            foreach (var s in _sessions) await s.DisposeAsync();
        }
    }
}
