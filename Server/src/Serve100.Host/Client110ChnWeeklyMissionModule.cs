using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed record Client110ChnWeeklyMissionSupport(Client110ChnWeeklyMissionCatalogData Catalog)
{
    public static Client110ChnWeeklyMissionSupport Load(PvfResourceProvider pvf, LocalPvfItemTemplates templates)
    {
        try
        {
            return new(Client110ChnWeeklyMissionCatalog.Load(pvf, templates));
        }
        catch (FileNotFoundException)
        {
            return new(Client110ChnWeeklyMissionCatalogData.Empty);
        }
        catch (InvalidDataException)
        {
            return new(Client110ChnWeeklyMissionCatalogData.Empty);
        }
    }
}

/// <summary>
/// 110CN 国服每周任务系统（EventId=2548 / 0x9F4, 托盘图标 id=1215 / 0x4BF, Dialog 0x588）Host 协调模块：
/// - 进城/切频道同步 N1956 (135B)
/// - C1824 (34B) 选定阶段(1..5)与 4 个周任务 -> ACK1824 (6B成功/3B败) + N1956 (135B)
/// - 副本/红玉/未央/团本通关自动推进已选任务进度并实时推送 N1956 (135B)
/// - C680 (EventId=2548) 全部完成后邮件发放 4 份奖励礼盒 -> N1956 (135B) + ACK680 (45B成功/7B败) + 邮件提醒 N99
/// </summary>
public static class Client110ChnWeeklyMissionModule
{
    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        Client110ChnWeeklyMissionCatalogData catalog,
        Func<DateTimeOffset> clock)
    {
        yield return new(
            RouteTableBuilder.GameKey(Client110ChnWeeklyMissionPackets.CommandOpcode),
            LocalSessionProjectionGate.Serialize(new Select1824Handler(catalog, clock)));
    }

    public static IFrameHandler WrapEntrySync(
        IFrameHandler inner,
        Client110ChnWeeklyMissionCatalogData catalog,
        Func<DateTimeOffset> clock)
        => new EntrySyncHandler(inner, catalog, clock);

    public static IFrameHandler WrapDungeonClear(
        IFrameHandler inner,
        Client110ChnWeeklyMissionCatalogData catalog,
        Func<DateTimeOffset> clock)
        => new DungeonClearProgressHandler(inner, catalog, clock);

    internal static async ValueTask<RouteResult> HandleEventReward680Async(
        Client110EventRewardRequest request,
        ushort sequence,
        RouteContext context,
        Client110ChnWeeklyMissionCatalogData catalog,
        Func<DateTimeOffset> clock,
        CancellationToken token)
    {
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account?.Selected is not { } selected || !catalog.IsEnabled)
        {
            await Client110FestivalItemsModule.SendAckAsync(
                context,
                Client110FestivalItemsPackets.EventRewardOpcode,
                sequence,
                Client110FestivalItemsPackets.EventRewardRejected7(request.EventId, 0),
                token);
            return new("Client110ChnWeeklyMissionRewardRejected", "Chn weekly mission system unavailable");
        }

        var outcome = await SubmitAsync(
            context,
            new Client110ChnWeeklyMissionCommand(
                sequence,
                Client110ChnWeeklyMissionOperation.ClaimReward),
            clock,
            token);

        var frames = new List<(byte Class, ushort Opcode, byte[] Body)>(2)
        {
            (0, Client110ChnWeeklyMissionPackets.NoticeOpcode, BuildNotice1956(outcome.State, selected.Id)),
            (1, Client110FestivalItemsPackets.EventRewardOpcode,
                outcome.Accepted
                    ? Client110FestivalItemsPackets.EventRewardAccepted45(request.EventId)
                    : Client110FestivalItemsPackets.EventRewardRejected7(request.EventId, 0))
        };

        await Client110FestivalItemsModule.SendAllAsync(context, sequence, frames, token);
        if (outcome.Accepted && outcome.MailDelivered)
            await TrySendMailAlarmAsync(context, sequence, token);

        string tag = outcome.Accepted ? "Client110ChnWeeklyMissionRewardClaimed" : "Client110ChnWeeklyMissionRewardRejected";
        await context.RecordResultAsync(tag, JsonSerializer.Serialize(new
        {
            request.EventId,
            CharacterId = selected.Id,
            outcome.Accepted,
            outcome.Reason,
            outcome.MailDelivered,
            outcome.State.WeeklyCycleId
        }));
        return new(tag, outcome.Reason);
    }

    internal static async ValueTask RecordDungeonClearAsync(
        RouteContext context,
        ushort sequence,
        uint dungeonId,
        bool isWeiyangDungeon,
        bool isChallengeMode,
        byte rubyFloor,
        string? explicitDungeonType,
        int raidModeKind,
        Client110ChnWeeklyMissionCatalogData catalog,
        Func<DateTimeOffset> clock,
        CancellationToken token)
    {
        if (!context.Client110Bridge || !catalog.IsEnabled)
            return;
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account?.Selected is not { Gameplay.Initialized: true } selected || !LocalEntryRules.Owns(account, context.Session.Id))
            return;

        var outcome = await SubmitAsync(
            context,
            new Client110ChnWeeklyMissionCommand(
                sequence,
                Client110ChnWeeklyMissionOperation.RecordDungeonClear,
                DungeonId: dungeonId,
                IsWeiyangDungeon: isWeiyangDungeon,
                IsChallengeMode: isChallengeMode,
                RubyFloor: rubyFloor,
                ExplicitDungeonType: explicitDungeonType,
                RaidModeKind: raidModeKind),
            clock,
            token);

        if (outcome.Accepted && outcome.ProgressChanged)
        {
            await Client110FestivalItemsModule.SendNoticeAsync(
                context,
                Client110ChnWeeklyMissionPackets.NoticeOpcode,
                sequence,
                BuildNotice1956(outcome.State, selected.Id),
                token);
        }
    }

    internal static byte[] BuildNotice1956(Client110ChnWeeklyMissionState state, ushort characterId)
    {
        var normalized = state.Normalize();
        var currentChar = normalized.FindCharacter(characterId);

        var slots = new Client110ChnWeeklyMissionSlotWire[Client110ChnWeeklyMissionPackets.SlotCount];
        if (currentChar is not null)
        {
            int count = Math.Min(slots.Length, currentChar.Slots.Length);
            for (int i = 0; i < count; i++)
            {
                var s = currentChar.Slots[i];
                slots[i] = new Client110ChnWeeklyMissionSlotWire(s.MissionId, s.Progress, s.IsCleared);
            }
        }

        var participants = new Client110ChnWeeklyMissionParticipantWire[Client110ChnWeeklyMissionPackets.ParticipantSlotCount];
        int pCount = Math.Min(participants.Length, normalized.Characters.Length);
        for (int i = 0; i < pCount; i++)
        {
            var p = normalized.Characters[i];
            participants[i] = new Client110ChnWeeklyMissionParticipantWire(p.ServerGroup, p.CharacterName);
        }

        return Client110ChnWeeklyMissionPackets.Notice1956(new Client110ChnWeeklyMissionNoticeWire(
            IsSelected: currentChar is not null,
            IsRewarded: currentChar?.IsRewarded == true,
            Category: currentChar?.Category ?? 0,
            Slots: slots,
            Participants: participants));
    }

    private sealed class Select1824Handler(
        Client110ChnWeeklyMissionCatalogData catalog,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110ChnWeeklyMissionRequest req;
            try
            {
                req = Client110ChnWeeklyMissionPackets.ReadCommand1824(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(
                    context,
                    Client110ChnWeeklyMissionPackets.CommandOpcode,
                    packet.Sequence,
                    Client110ChnWeeklyMissionPackets.Rejected1824(1),
                    token);
                return new("Client110ChnWeeklyMissionRejected", ex.Message);
            }

            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account?.Selected is not { } selected || !catalog.IsEnabled || req.RequestType != 1)
            {
                await Client110FestivalItemsModule.SendAckAsync(
                    context,
                    Client110ChnWeeklyMissionPackets.CommandOpcode,
                    packet.Sequence,
                    Client110ChnWeeklyMissionPackets.Rejected1824(1),
                    token);
                return new("Client110ChnWeeklyMissionRejected", $"Unsupported requestType={req.RequestType}");
            }

            var outcome = await SubmitAsync(
                context,
                new Client110ChnWeeklyMissionCommand(
                    packet.Sequence,
                    Client110ChnWeeklyMissionOperation.SelectMissions,
                    Category: req.Category,
                    MissionIds: req.MissionIds),
                clock,
                token);

            if (outcome.Accepted)
            {
                await Client110FestivalItemsModule.SendAllAsync(
                    context,
                    packet.Sequence,
                    [
                        (1, Client110ChnWeeklyMissionPackets.CommandOpcode, Client110ChnWeeklyMissionPackets.Accepted1824(0)),
                        (0, Client110ChnWeeklyMissionPackets.NoticeOpcode, BuildNotice1956(outcome.State, selected.Id))
                    ],
                    token);
            }
            else if (outcome.ErrorCode is Client110ChnWeeklyMissionPackets.ErrorLevelTooLow or Client110ChnWeeklyMissionPackets.ErrorOpenQuestIncomplete)
            {
                await Client110FestivalItemsModule.SendAckAsync(
                    context,
                    Client110ChnWeeklyMissionPackets.CommandOpcode,
                    packet.Sequence,
                    Client110ChnWeeklyMissionPackets.Accepted1824(outcome.ErrorCode),
                    token);
            }
            else
            {
                await Client110FestivalItemsModule.SendAllAsync(
                    context,
                    packet.Sequence,
                    [
                        (1, Client110ChnWeeklyMissionPackets.CommandOpcode, Client110ChnWeeklyMissionPackets.Rejected1824((ushort)Math.Clamp(outcome.ErrorCode, 1, ushort.MaxValue))),
                        (0, Client110ChnWeeklyMissionPackets.NoticeOpcode, BuildNotice1956(outcome.State, selected.Id))
                    ],
                    token);
            }

            string tag = outcome.Accepted ? "Client110ChnWeeklyMissionSelected" : "Client110ChnWeeklyMissionRejected";
            await context.RecordResultAsync(tag, JsonSerializer.Serialize(new
            {
                req.RequestType,
                req.Category,
                Missions = req.MissionIds,
                CharacterId = selected.Id,
                outcome.Accepted,
                outcome.ErrorCode,
                outcome.Reason
            }));
            return new(tag, outcome.Reason);
        }
    }

    private sealed class EntrySyncHandler(
        IFrameHandler inner,
        Client110ChnWeeklyMissionCatalogData catalog,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var result = await inner.HandleAsync(packet, context, token);
            if (!context.Client110Bridge || !catalog.IsEnabled)
                return result;

            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account?.Selected is not { Gameplay.Initialized: true } selected || !LocalEntryRules.Owns(account, context.Session.Id))
                return result;

            await LocalSessionProjectionGate.RunAsync(context, token, async () =>
            {
                var outcome = await SubmitAsync(
                    context,
                    new Client110ChnWeeklyMissionCommand(packet.Sequence, Client110ChnWeeklyMissionOperation.Sync),
                    clock,
                    token);
                await Client110FestivalItemsModule.SendNoticeAsync(
                    context,
                    Client110ChnWeeklyMissionPackets.NoticeOpcode,
                    packet.Sequence,
                    BuildNotice1956(outcome.State, selected.Id),
                    token);
                return result;
            });
            return result;
        }
    }

    private sealed class DungeonClearProgressHandler(
        IFrameHandler inner,
        Client110ChnWeeklyMissionCatalogData catalog,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            bool wasCleared = context.Session.Snapshot.Get<LocalDungeonState>()?.DungeonCleared == true;
            var result = await inner.HandleAsync(packet, context, token);
            if (!context.Client110Bridge || !catalog.IsEnabled)
                return result;

            var run = context.Session.Snapshot.Get<LocalDungeonState>();
            uint dungeonId = run?.Definition?.Id ?? 0u;
            if (!wasCleared && run?.DungeonCleared == true && dungeonId != 0u)
            {
                bool isWeiyang = run.WeiyangEntry is not null;
                byte rubyFloor = run.RubyEntry?.Floor
                    ?? (LocalRubyCurse.Supported(dungeonId) ? LocalRubyCurse.Floor(dungeonId) : (byte)0);
                bool isChallenge = run.EvildomChallengeProof is not null;
                await RecordDungeonClearAsync(
                    context,
                    packet.Sequence,
                    dungeonId,
                    isWeiyang,
                    isChallenge,
                    rubyFloor,
                    explicitDungeonType: null,
                    raidModeKind: 0,
                    catalog,
                    clock,
                    token);
            }
            return result;
        }
    }

    private static async ValueTask<Client110ChnWeeklyMissionOutcome> SubmitAsync(
        RouteContext context,
        Client110ChnWeeklyMissionCommand command,
        Func<DateTimeOffset> clock,
        CancellationToken token)
    {
        try
        {
            var effect = await context.Session.SubmitAsync(command, token);
            if (effect.Outcome is Client110ChnWeeklyMissionOutcome outcome)
                return outcome;
        }
        catch (NotSupportedException) { }
        return new(
            Accepted: false,
            State: Client110ChnWeeklyMissionRules.ApplyWeeklyReset(null, clock()),
            Reason: "ChnWeeklyMissionExecutorNotMounted");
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
