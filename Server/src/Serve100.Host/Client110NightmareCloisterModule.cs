using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed record Client110NightmareCloisterSupport(Client110NightmareCloisterCatalogData Catalog)
{
    public static Client110NightmareCloisterSupport Load(PvfResourceProvider pvf, LocalPvfItemTemplates templates)
    {
        try
        {
            return new(Client110NightmareCloisterCatalog.Load(pvf, templates));
        }
        catch (FileNotFoundException)
        {
            return new(Client110NightmareCloisterCatalogData.Empty);
        }
        catch (InvalidDataException)
        {
            return new(Client110NightmareCloisterCatalogData.Empty);
        }
    }
}

/// <summary>
/// 110CN 噩梦回廊（倒塌的记忆图书馆，Town 181）与收录噩梦之书（EventId=2692）Host 路由与联动模块：
/// - C2093/ACK2093 + N2410: 第 4/9/14 层肉鸽选 Buff 卡
/// - C2094/ACK2094 + N2412: 挑战失败收尾
/// - C2095/ACK2095 + N2411 + N2409 + N2413: 通关评分/成长点/卡片解锁/任务推进
/// - C2096(无 ACK) + N2409: 成长点数树加点与重置
/// - C680(2692)/ACK680(45B成/7B败) + N2413: 收录噩梦之书任务领奖与 10 阶段经验里程碑自动发奖
/// </summary>
public static class Client110NightmareCloisterModule
{
    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        Client110NightmareCloisterCatalogData catalog,
        Client110NightmareCloisterRunRegistry runRegistry,
        Func<DateTimeOffset> clock)
    {
        yield return new(
            RouteTableBuilder.GameKey(Client110NightmareCloisterPackets.SelectBuffOpcode),
            LocalSessionProjectionGate.Serialize(new SelectBuff2093Handler(catalog, runRegistry)));
        yield return new(
            RouteTableBuilder.GameKey(Client110NightmareCloisterPackets.FailOpcode),
            LocalSessionProjectionGate.Serialize(new Fail2094Handler(catalog, runRegistry, clock)));
        yield return new(
            RouteTableBuilder.GameKey(Client110NightmareCloisterPackets.ResultOpcode),
            LocalSessionProjectionGate.Serialize(new Result2095Handler(catalog, runRegistry, clock)));
        yield return new(
            RouteTableBuilder.GameKey(Client110NightmareCloisterPackets.GrowthPointOpcode),
            LocalSessionProjectionGate.Serialize(new GrowthPoint2096Handler(catalog)));
    }

    public static IFrameHandler WrapEntrySync(
        IFrameHandler inner,
        Client110NightmareCloisterCatalogData catalog)
        => new EntrySyncHandler(inner, catalog);

    public static IFrameHandler WrapTownMove(
        IFrameHandler inner,
        Client110NightmareCloisterCatalogData catalog)
        => new TownMoveHandler(inner, catalog);

    public static IFrameHandler WrapStartDungeon(
        IFrameHandler inner,
        Client110NightmareCloisterCatalogData catalog,
        Client110NightmareCloisterRunRegistry runRegistry,
        Func<DateTimeOffset> clock)
        => new StartDungeonHandler(inner, catalog, runRegistry, clock);

    internal static async ValueTask<RouteResult> HandleEventReward680Async(
        Client110EventRewardRequest request,
        ushort sequence,
        RouteContext context,
        Client110NightmareCloisterCatalogData catalog,
        CancellationToken token)
    {
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account?.Selected is null || !catalog.IsEnabled)
        {
            await Client110FestivalItemsModule.SendAckAsync(
                context,
                Client110FestivalItemsPackets.EventRewardOpcode,
                sequence,
                Client110FestivalItemsPackets.EventRewardRejected7(request.EventId, 0),
                token);
            return new("Client110NightmareBookRejected", "Nightmare cloister book event unavailable");
        }

        var outcome = await SubmitAsync(
            context,
            new Client110NightmareCloisterCommand(
                sequence,
                Client110NightmareOperation.ClaimBookMission,
                MissionId: request.Parameter0),
            token);

        var frames = new List<(byte Class, ushort Opcode, byte[] Body)>(6);
        if (outcome.Accepted && outcome.AssetsChanged && outcome.Before is { } before && outcome.Assets is { } assets)
            AddInventoryDeltas(frames, before, assets);

        frames.Add((0, Client110NightmareCloisterPackets.BookInfoNoticeOpcode, BuildBookInfoNotice(outcome.State, catalog)));
        frames.Add((1, Client110FestivalItemsPackets.EventRewardOpcode,
            outcome.Accepted
                ? Client110FestivalItemsPackets.EventRewardAccepted45(request.EventId, [outcome.AckValue0])
                : Client110FestivalItemsPackets.EventRewardRejected7(request.EventId, 0)));

        await Client110FestivalItemsModule.SendAllAsync(context, sequence, frames, token);
        if (outcome.Accepted && outcome.MailDelivered)
            await TrySendMailAlarmAsync(context, sequence, token);

        string tag = outcome.Accepted ? "Client110NightmareBookClaimed" : "Client110NightmareBookRejected";
        await context.RecordResultAsync(tag, JsonSerializer.Serialize(new
        {
            request.EventId,
            MissionId = request.Parameter0,
            outcome.Accepted,
            outcome.Reason,
            outcome.AssetsChanged,
            outcome.MailDelivered,
            outcome.State.BookStep,
            outcome.State.BookExp
        }));
        return new(tag, outcome.Reason);
    }

    internal static byte[] BuildInfoNotice(Client110NightmareCloisterState state, Client110NightmareCloisterCatalogData catalog)
    {
        var s = state.Normalize();
        int weeklyDungeonId = checked((int)catalog.GetWeeklyDungeonId(s.WeekRotationIndex));
        return Client110NightmareCloisterPackets.InfoNotice(new Client110NightmareInfoWire(
            BestRank: s.BestRank,
            WeeklyDungeonId: weeklyDungeonId,
            WeeklyGrowthEarned: s.WeeklyGrowthEarned,
            GrowthSlotPoints: s.GrowthSlotPoints.IsDefault ? new int[7] : s.GrowthSlotPoints.ToArray(),
            RemainGrowthPoint: s.RemainingGrowthPoints,
            BestFloor: s.BestFloor,
            BestElapsedSeconds: s.BestElapsedSeconds,
            BestCounterRatePermille: s.BestCounterRatePermille,
            BestScore: s.BestScore));
    }

    internal static byte[] BuildBookInfoNotice(Client110NightmareCloisterState state, Client110NightmareCloisterCatalogData catalog)
    {
        var s = state.Normalize();
        var list = new Client110NightmareBookMissionWire[Client110NightmareCloisterPackets.BookMissionCount];
        for (int i = 0; i < list.Length; i++)
        {
            var rec = s.GetMission((ushort)i);
            list[i] = new Client110NightmareBookMissionWire(
                MissionId: (ushort)i,
                IsCompleted: rec.IsCompleted ? (byte)1 : (byte)0,
                IsRewarded: rec.IsRewarded ? (byte)1 : (byte)0,
                Progress: rec.Progress);
        }
        return Client110NightmareCloisterPackets.BookInfoNotice(new Client110NightmareBookInfoWire(
            CardBitmask: s.BookCardBitmask,
            Step: s.BookStep,
            Exp: s.BookExp,
            Missions: list));
    }

    private sealed class EntrySyncHandler(
        IFrameHandler inner,
        Client110NightmareCloisterCatalogData catalog) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var result = await inner.HandleAsync(packet, context, token);
            if (!context.Client110Bridge || !catalog.IsEnabled
                || result.Outcome is "LocalEntryAlreadyTownReady" or "LocalEntryTownSyncIgnored")
                return result;

            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account?.Selected is null || !LocalEntryRules.Owns(account, context.Session.Id))
                return result;

            var outcome = await SubmitAsync(
                context,
                new Client110NightmareCloisterCommand(packet.Sequence, Client110NightmareOperation.Sync),
                token);
            if (outcome.Accepted)
            {
                await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence,
                [
                    (0, Client110NightmareCloisterPackets.InfoNoticeOpcode, BuildInfoNotice(outcome.State, catalog)),
                    (0, Client110NightmareCloisterPackets.BookInfoNoticeOpcode, BuildBookInfoNotice(outcome.State, catalog))
                ], token);
            }
            return result;
        }
    }

    private sealed class TownMoveHandler(
        IFrameHandler inner,
        Client110NightmareCloisterCatalogData catalog) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var beforeTown = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Town ?? 0;
            var result = await inner.HandleAsync(packet, context, token);
            if (!context.Client110Bridge || !catalog.IsEnabled)
                return result;

            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account?.Selected is not { } ch || ch.Town != Client110NightmareCloisterCatalogData.TownId)
                return result;

            var op = beforeTown != Client110NightmareCloisterCatalogData.TownId
                ? Client110NightmareOperation.EnterTown181
                : Client110NightmareOperation.Sync;
            var outcome = await SubmitAsync(
                context,
                new Client110NightmareCloisterCommand(packet.Sequence, op),
                token);
            if (outcome.Accepted)
            {
                await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence,
                [
                    (0, Client110NightmareCloisterPackets.InfoNoticeOpcode, BuildInfoNotice(outcome.State, catalog)),
                    (0, Client110NightmareCloisterPackets.BookInfoNoticeOpcode, BuildBookInfoNotice(outcome.State, catalog))
                ], token);
            }
            return result;
        }
    }

    private sealed class StartDungeonHandler(
        IFrameHandler inner,
        Client110NightmareCloisterCatalogData catalog,
        Client110NightmareCloisterRunRegistry runRegistry,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Guid beforeRunId = context.Session.Snapshot.Get<LocalDungeonState>()?.RunId ?? Guid.Empty;
            var result = await inner.HandleAsync(packet, context, token);
            if (!context.Client110Bridge || !catalog.IsEnabled)
                return result;

            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var dungeon = context.Session.Snapshot.Get<LocalDungeonState>();
            uint dungeonId = dungeon?.Definition?.Id ?? 0u;
            bool startedNewRun = dungeon is not null && dungeon.RunId != Guid.Empty && dungeon.RunId != beforeRunId;
            if (account?.Selected is not null && dungeonId != 0u && catalog.IsNightmareDungeon(dungeonId)
                && (startedNewRun || runRegistry.GetRun(account.Account) is null))
            {
                var offerCards = catalog.DrawOfferBuffCards();
                var run = runRegistry.StartRun(account.Account, dungeonId, clock(), offerCards);
                await Client110FestivalItemsModule.SendNoticeAsync(
                    context,
                    Client110NightmareCloisterPackets.DungeonInfoNoticeOpcode,
                    packet.Sequence,
                    Client110NightmareCloisterPackets.DungeonInfoNotice(run.OfferCards, []),
                    token);
            }
            return result;
        }
    }

    private sealed class SelectBuff2093Handler(
        Client110NightmareCloisterCatalogData catalog,
        Client110NightmareCloisterRunRegistry runRegistry) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110NightmareSelectBuffRequest req;
            try
            {
                req = Client110NightmareCloisterPackets.ReadSelectBuff(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(
                    context, Client110NightmareCloisterPackets.SelectBuffOpcode, packet.Sequence,
                    Client110NightmareCloisterPackets.Reject(), token);
                return new("Client110NightmareSelectBuffRejected", ex.Message);
            }

            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account?.Selected is null)
            {
                await Client110FestivalItemsModule.SendAckAsync(
                    context, Client110NightmareCloisterPackets.SelectBuffOpcode, packet.Sequence,
                    Client110NightmareCloisterPackets.Reject(), token);
                return new("Client110NightmareSelectBuffRejected", "Account unavailable");
            }

            var run = runRegistry.GetRun(account.Account);
            if (run is null)
            {
                var dgn = context.Session.Snapshot.Get<LocalDungeonState>();
                if (dgn?.Definition is { } def && catalog.IsNightmareDungeon(def.Id))
                    run = runRegistry.StartRun(account.Account, def.Id, DateTimeOffset.UtcNow, catalog.DrawOfferBuffCards());
            }

            if (run is null || req.BuffCardIndex <= 0 || run.SelectedBuffCards.Count >= 3 || run.SelectedBuffCards.Contains(req.BuffCardIndex))
            {
                await Client110FestivalItemsModule.SendAckAsync(
                    context, Client110NightmareCloisterPackets.SelectBuffOpcode, packet.Sequence,
                    Client110NightmareCloisterPackets.Reject(), token);
                return new("Client110NightmareSelectBuffRejected", $"Invalid buff selection {req.BuffCardIndex}");
            }

            // 若当前轮次已下发候选卡，优先校验所选卡属于本局候选池（容忍重启恢复场景下的合法卡）
            int roundStart = run.SelectedBuffCards.Count * 3;
            bool hasOffers = roundStart + 2 < run.OfferCards.Length
                && (run.OfferCards[roundStart] > 0 || run.OfferCards[roundStart + 1] > 0 || run.OfferCards[roundStart + 2] > 0);
            if (hasOffers
                && run.OfferCards[roundStart] != req.BuffCardIndex
                && run.OfferCards[roundStart + 1] != req.BuffCardIndex
                && run.OfferCards[roundStart + 2] != req.BuffCardIndex
                && Array.IndexOf(run.OfferCards, req.BuffCardIndex) < 0)
            {
                await Client110FestivalItemsModule.SendAckAsync(
                    context, Client110NightmareCloisterPackets.SelectBuffOpcode, packet.Sequence,
                    Client110NightmareCloisterPackets.Reject(), token);
                return new("Client110NightmareSelectBuffRejected", $"Buff card {req.BuffCardIndex} not in active offers");
            }

            var outcome = await SubmitAsync(
                context,
                new Client110NightmareCloisterCommand(
                    packet.Sequence,
                    Client110NightmareOperation.SelectBuff,
                    BuffCardIndex: req.BuffCardIndex),
                token);
            if (!outcome.Accepted)
            {
                await Client110FestivalItemsModule.SendAckAsync(
                    context, Client110NightmareCloisterPackets.SelectBuffOpcode, packet.Sequence,
                    Client110NightmareCloisterPackets.Reject(), token);
                return new("Client110NightmareSelectBuffRejected", outcome.Reason);
            }

            run.SelectedBuffCards.Add(req.BuffCardIndex);
            var selectedArr = run.SelectedBuffCards.ToArray();
            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence,
            [
                (1, Client110NightmareCloisterPackets.SelectBuffOpcode, Client110NightmareCloisterPackets.SelectBuffAck(req.BuffCardIndex)),
                (0, Client110NightmareCloisterPackets.DungeonInfoNoticeOpcode, Client110NightmareCloisterPackets.DungeonInfoNotice(run.OfferCards, selectedArr)),
                (0, Client110NightmareCloisterPackets.BookInfoNoticeOpcode, BuildBookInfoNotice(outcome.State, catalog))
            ], token);
            return new("Client110NightmareSelectBuffAccepted", $"card={req.BuffCardIndex}");
        }
    }

    private sealed class Fail2094Handler(
        Client110NightmareCloisterCatalogData catalog,
        Client110NightmareCloisterRunRegistry runRegistry,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            try
            {
                Client110NightmareCloisterPackets.ReadFail(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(
                    context, Client110NightmareCloisterPackets.FailOpcode, packet.Sequence,
                    Client110NightmareCloisterPackets.Reject(), token);
                return new("Client110NightmareFailRejected", ex.Message);
            }

            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var dungeon = context.Session.Snapshot.Get<LocalDungeonState>();
            uint activeDungeonId = dungeon?.Definition is { } def && catalog.IsNightmareDungeon(def.Id) ? def.Id : 0u;
            Client110NightmareRunSession? activeRun = null;
            bool shouldSettle = account?.Selected is not null
                && runRegistry.TryBeginSettlement(account.Account, activeDungeonId, clock(), out activeRun)
                && activeRun is not null;

            // 110CN HUD 右上角“撤退/放弃挑战”按钮 (0x1404315d0) 仅发 C2094，而 N2412 (0x14043e4e0)
            // 本身既不弹结算面板也不回城。首次收到 C2094 时按当前已通层数结算并推 N2409 -> N2411 -> N2413 -> N2412，
            // 立刻弹出 0xe5 结算窗（倒计时/跳过后自动展开 0x9b 返回城镇菜单）；重复点击保持幂等不重复发奖。
            if (shouldSettle && account?.Selected is not null)
            {
                int currentRoomY = dungeon?.Room?.Y ?? 0;
                ushort clearedFloor = (ushort)Math.Clamp(currentRoomY - 1, 0, catalog.EffectiveMaxClearFloor);
                int elapsed = Math.Max(1, (int)Math.Floor((clock() - activeRun!.StartedAt).TotalSeconds));

                var outcome = await SubmitAsync(
                    context,
                    new Client110NightmareCloisterCommand(
                        packet.Sequence,
                        Client110NightmareOperation.FinishResult,
                        CounterRatePermille: 0,
                        CounterSuccessCount: 0,
                        CounterTotalCount: 0,
                        ClearFloor: clearedFloor,
                        ElapsedSeconds: elapsed),
                    token);

                if (outcome.Accepted && outcome.ResultSummary is { } summary)
                {
                    var resultWire = new Client110NightmareResultWire(
                        Rank: summary.Rank,
                        ClearFloor: summary.ClearFloor,
                        ElapsedSeconds: summary.ElapsedSeconds,
                        CounterRatePermille: summary.CounterRatePermille,
                        BreakCount: summary.BreakCount,
                        GainedGrowthPoint: summary.GainedGrowthPoint,
                        IsNewRecord: summary.IsNewRecord ? (byte)1 : (byte)0);

                    await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence,
                    [
                        (1, Client110NightmareCloisterPackets.FailOpcode, Client110NightmareCloisterPackets.SimpleAck()),
                        (0, Client110NightmareCloisterPackets.InfoNoticeOpcode, BuildInfoNotice(outcome.State, catalog)),
                        (0, Client110NightmareCloisterPackets.DungeonResultNoticeOpcode, Client110NightmareCloisterPackets.DungeonResultNotice(resultWire)),
                        (0, Client110NightmareCloisterPackets.BookInfoNoticeOpcode, BuildBookInfoNotice(outcome.State, catalog)),
                        (0, Client110NightmareCloisterPackets.DungeonFailNoticeOpcode, Client110NightmareCloisterPackets.DungeonFailNotice())
                    ], token);
                    return new("Client110NightmareFailSettled", $"floor={summary.ClearFloor},rank={summary.Rank},growth={summary.GainedGrowthPoint}");
                }
            }

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence,
            [
                (1, Client110NightmareCloisterPackets.FailOpcode, Client110NightmareCloisterPackets.SimpleAck()),
                (0, Client110NightmareCloisterPackets.DungeonFailNoticeOpcode, Client110NightmareCloisterPackets.DungeonFailNotice())
            ], token);
            return new("Client110NightmareFailAccepted", "Failed");
        }
    }

    private sealed class Result2095Handler(
        Client110NightmareCloisterCatalogData catalog,
        Client110NightmareCloisterRunRegistry runRegistry,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110NightmareResultRequest req;
            try
            {
                req = Client110NightmareCloisterPackets.ReadResult(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(
                    context, Client110NightmareCloisterPackets.ResultOpcode, packet.Sequence,
                    Client110NightmareCloisterPackets.Reject(), token);
                return new("Client110NightmareResultRejected", ex.Message);
            }

            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account?.Selected is null)
            {
                await Client110FestivalItemsModule.SendAckAsync(
                    context, Client110NightmareCloisterPackets.ResultOpcode, packet.Sequence,
                    Client110NightmareCloisterPackets.Reject(), token);
                return new("Client110NightmareResultRejected", "Account unavailable");
            }

            var run = runRegistry.GetRun(account.Account);
            int elapsed = run is not null
                ? Math.Max(1, (int)Math.Floor((clock() - run.StartedAt).TotalSeconds))
                : 60;
            runRegistry.EndRun(account.Account);

            var outcome = await SubmitAsync(
                context,
                new Client110NightmareCloisterCommand(
                    packet.Sequence,
                    Client110NightmareOperation.FinishResult,
                    CounterRatePermille: req.CounterRatePermille,
                    CounterSuccessCount: req.CounterSuccessCount,
                    CounterTotalCount: req.CounterTotalCount,
                    ClearFloor: req.ClearFloor,
                    ElapsedSeconds: elapsed),
                token);
            if (!outcome.Accepted || outcome.ResultSummary is not { } summary)
            {
                await Client110FestivalItemsModule.SendAckAsync(
                    context, Client110NightmareCloisterPackets.ResultOpcode, packet.Sequence,
                    Client110NightmareCloisterPackets.Reject(), token);
                return new("Client110NightmareResultRejected", outcome.Reason);
            }

            var resultWire = new Client110NightmareResultWire(
                Rank: summary.Rank,
                ClearFloor: summary.ClearFloor,
                ElapsedSeconds: summary.ElapsedSeconds,
                CounterRatePermille: summary.CounterRatePermille,
                BreakCount: summary.BreakCount,
                GainedGrowthPoint: summary.GainedGrowthPoint,
                IsNewRecord: summary.IsNewRecord ? (byte)1 : (byte)0);

            // 先推 N2409 再推 N2411：110CN 结算窗口 0xe5 (0x14044994f) 打开瞬间立刻读 mgr+0x256 绘制每周精髓进度条。
            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence,
            [
                (1, Client110NightmareCloisterPackets.ResultOpcode, Client110NightmareCloisterPackets.SimpleAck()),
                (0, Client110NightmareCloisterPackets.InfoNoticeOpcode, BuildInfoNotice(outcome.State, catalog)),
                (0, Client110NightmareCloisterPackets.DungeonResultNoticeOpcode, Client110NightmareCloisterPackets.DungeonResultNotice(resultWire)),
                (0, Client110NightmareCloisterPackets.BookInfoNoticeOpcode, BuildBookInfoNotice(outcome.State, catalog))
            ], token);
            return new("Client110NightmareResultAccepted", $"floor={summary.ClearFloor},rank={summary.Rank},break={summary.BreakCount},score={summary.Score}");
        }
    }

    private sealed class GrowthPoint2096Handler(Client110NightmareCloisterCatalogData catalog) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110NightmareGrowthPointRequest req;
            try
            {
                req = Client110NightmareCloisterPackets.ReadGrowthPoint(packet.Body);
            }
            catch (ProtocolException ex)
            {
                // C2096 明确无 ACK，仅记录拒绝
                return new("Client110NightmareGrowthRejected", ex.Message);
            }

            var outcome = await SubmitAsync(
                context,
                new Client110NightmareCloisterCommand(
                    packet.Sequence,
                    Client110NightmareOperation.UpdateGrowthPoints,
                    GrowthAction: req.ActionType,
                    GrowthSlots: req.ToSlotArray()),
                token);

            // 无论成功或被拒均不发送 ACK2096，直接推 N2409 同步服务端权威状态
            await Client110FestivalItemsModule.SendNoticeAsync(
                context,
                Client110NightmareCloisterPackets.InfoNoticeOpcode,
                packet.Sequence,
                BuildInfoNotice(outcome.State, catalog),
                token);
            return new(outcome.Accepted ? "Client110NightmareGrowthAccepted" : "Client110NightmareGrowthRejected", outcome.Reason);
        }
    }

    private static async ValueTask<Client110NightmareCloisterOutcome> SubmitAsync(
        RouteContext context,
        Client110NightmareCloisterCommand command,
        CancellationToken token)
    {
        try
        {
            var effect = await context.Session.SubmitAsync(command, token);
            if (effect.Outcome is Client110NightmareCloisterOutcome outcome)
                return outcome;
        }
        catch (NotSupportedException) { }
        return new(false, Client110NightmareCloisterState.Empty, "NightmareCloisterExecutorNotMounted");
    }

    private static void AddInventoryDeltas(
        List<(byte Class, ushort Opcode, byte[] Body)> bodies,
        LocalAssetsSnapshot before,
        LocalAssetsSnapshot assets)
    {
        foreach (var frame in Client110AssetsSkillsModule.BuildOrdinaryBagChangePackets110(before, assets))
            bodies.Add((0, frame.Opcode, frame.Body));
        if (Client110AssetsSkillsModule.BuildAccountCargoChangePacket110(before, assets) is { } cargoChange)
            bodies.Add((0, Client110EntryPackets.CargoNoticeOpcode, cargoChange));
    }

    private static async ValueTask TrySendMailAlarmAsync(RouteContext context, ushort sequence, CancellationToken token)
    {
        try
        {
            var alarmEffect = await context.Session.SubmitAsync(new LocalMailAlarmCommand(), token);
            if (alarmEffect.Outcome is LocalMailAlarmOutcome { Plan: { } plan })
            {
                if (plan.Count is { } count)
                {
                    await Client110FestivalItemsModule.SendNoticeAsync(
                        context, 99, sequence, LocalMailPackets.AlarmCount(count), token);
                }
                await context.Session.SubmitAsync(new LocalMailAlarmSentCommand(plan), token);
            }
        }
        catch (NotSupportedException) { }
    }
}
