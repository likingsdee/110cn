using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// Native 110CN training-room damage record module (C1526/C1527/C1528/C1529/C1531).
/// Persists monster stopwatch times and per-mode skill damage breakdowns on LocalGameplayProfile.TrainingRoom.
/// </summary>
public sealed class Client110TrainingRoomModule
{
    private readonly ConditionalWeakTable<GameSession, ChunkAssembler> _assemblers = new();

    public IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes()
    {
        yield return Route(Client110TrainingRoomPackets.BaseInfoOpcode, new BaseInfoHandler());
        yield return Route(Client110TrainingRoomPackets.DetailInfoOpcode, new DetailInfoHandler());
        yield return Route(Client110TrainingRoomPackets.DetailDamageReportOpcode, new DetailDamageReportHandler(_assemblers));
        yield return Route(Client110TrainingRoomPackets.StopwatchOpcode, new StopwatchHandler());
        yield return Route(Client110TrainingRoomPackets.DamageLogOpcode, new DamageLogHandler());
    }

    private static KeyValuePair<RouteKey, IFrameHandler> Route(ushort opcode, IFrameHandler handler)
        => new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), handler);

    private sealed class BaseInfoHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var state = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.TrainingRoom
                ?? LocalTrainingRoomState.Empty;
            var rows = new List<Client110TrainingBaseWireRow>(state.Monsters.Length);
            foreach (var monster in state.Monsters)
            {
                var damages = new ulong[5];
                var flags = new uint[5];
                for (byte m = 0; m < 5; m++)
                {
                    if (monster.Modes is not null && monster.Modes.TryGetValue(m, out var rec))
                    {
                        damages[m] = rec.TotalDamage;
                        flags[m] = 1;
                    }
                    else
                    {
                        damages[m] = 0;
                        flags[m] = 1;
                    }
                }
                rows.Add(new(monster.MonsterId, monster.StopwatchMs, monster.StopwatchFlag, damages, flags));
            }
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                Client110TrainingRoomPackets.BaseInfoOpcode, packet.Sequence,
                Client110TrainingRoomPackets.EncodeBaseInfoAck(rows, state.IsSpecialFlag)), token);
            string detail = $"monsters={rows.Count}; special={state.IsSpecialFlag}";
            await context.RecordResultAsync("Client110TrainingRoomBaseInfoProjected", detail);
            return new("Client110TrainingRoomBaseInfoProjected", detail);
        }
    }

    private sealed class DetailInfoHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110TrainingRoomPackets.ReadDetailInfoRequest(packet.Body);
            var state = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.TrainingRoom
                ?? LocalTrainingRoomState.Empty;
            var monster = state.Monsters.FirstOrDefault(m => m.MonsterId == req.MonsterId);
            Client110TrainingSkillWireRow[] skills = monster?.Modes is not null
                && monster.Modes.TryGetValue(req.ModeType, out var modeRec)
                && !modeRec.Skills.IsDefaultOrEmpty
                ? modeRec.Skills.Select(s => new Client110TrainingSkillWireRow(s.SkillIndex, s.HitCount, s.Damage)).ToArray()
                : [];
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                Client110TrainingRoomPackets.DetailInfoOpcode, packet.Sequence,
                Client110TrainingRoomPackets.EncodeDetailInfoAck(req.MonsterId, req.ModeType, skills, unitFlag: 1)), token);
            string detail = $"monster={req.MonsterId}; mode={req.ModeType}; skills={skills.Length}";
            await context.RecordResultAsync("Client110TrainingRoomDetailProjected", detail);
            return new("Client110TrainingRoomDetailProjected", detail);
        }
    }

    private sealed class DetailDamageReportHandler(ConditionalWeakTable<GameSession, ChunkAssembler> assemblers) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var report = Client110TrainingRoomPackets.ReadDetailDamageReport(packet.Body);
            if (report.MonsterId == 0 || report.ModeType > LocalTrainingRoomRules.MaxModeType)
            {
                await context.RecordResultAsync("Client110TrainingRoomDamageIgnored", $"monster={report.MonsterId}; mode={report.ModeType}");
                return new("Client110TrainingRoomDamageIgnored", $"monster={report.MonsterId}");
            }

            var assembler = assemblers.GetValue(context.Session, static _ => new());
            var completed = assembler.Append(report);
            if (completed is null)
            {
                string partDetail = $"monster={report.MonsterId}; mode={report.ModeType}; part={report.PartIndex}/{report.TotalParts}";
                await context.RecordResultAsync("Client110TrainingRoomDamageBuffered", partDetail);
                return new("Client110TrainingRoomDamageBuffered", partDetail);
            }

            var skills = completed.Select(s => new LocalTrainingSkillEntry(s.SkillIndex, s.HitCount, s.Damage)).ToImmutableArray();
            var effect = await context.Session.SubmitAsync(
                new LocalTrainingRoomDamageSaveCommand(report.MonsterId, report.ModeType, skills, report.IsSpecialFlag),
                token);
            if (effect.Outcome is LocalGameplayOutcome { Result: LocalGameplayStatus.LeaseLost })
                throw new ProtocolException("Training room damage owner lease lost");
            string outcomeName = effect.Outcome is LocalGameplayOutcome o
                ? "Client110TrainingRoomDamage" + o.Result
                : "Client110TrainingRoomDamageSaved";
            string detail = $"monster={report.MonsterId}; mode={report.ModeType}; skills={skills.Length}";
            await context.RecordResultAsync(outcomeName, detail);
            return new(outcomeName, detail);
        }
    }

    private sealed class StopwatchHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var report = Client110TrainingRoomPackets.ReadStopwatchReport(packet.Body);
            if (report.MonsterId == 0 || report.StopwatchMs == 0)
            {
                await context.RecordResultAsync("Client110TrainingRoomStopwatchIgnored", $"monster={report.MonsterId}");
                return new("Client110TrainingRoomStopwatchIgnored", $"monster={report.MonsterId}");
            }
            var effect = await context.Session.SubmitAsync(
                new LocalTrainingRoomStopwatchSaveCommand(report.MonsterId, report.StopwatchMs, report.IsSpecialFlag),
                token);
            if (effect.Outcome is LocalGameplayOutcome { Result: LocalGameplayStatus.LeaseLost })
                throw new ProtocolException("Training room stopwatch owner lease lost");
            string outcomeName = effect.Outcome is LocalGameplayOutcome o
                ? "Client110TrainingRoomStopwatch" + o.Result
                : "Client110TrainingRoomStopwatchSaved";
            string detail = $"monster={report.MonsterId}; ms={report.StopwatchMs}";
            await context.RecordResultAsync(outcomeName, detail);
            return new(outcomeName, detail);
        }
    }

    private sealed class DamageLogHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            await context.RecordResultAsync("Client110TrainingRoomDamageLogObserved", $"len={packet.Body.Length}");
            return new("Client110TrainingRoomDamageLogObserved", $"len={packet.Body.Length}");
        }
    }

    private sealed class ChunkAssembler
    {
        private readonly object _gate = new();
        private readonly Dictionary<(uint MonsterId, byte ModeType), PendingBatch> _batches = new();

        public List<Client110TrainingSkillWireRow>? Append(Client110TrainingDetailReport report)
        {
            int total = Math.Max(1, (int)report.TotalParts);
            int part = Math.Clamp((int)report.PartIndex, 1, total);
            if (total == 1)
                return [.. report.Entries];

            lock (_gate)
            {
                var key = (report.MonsterId, report.ModeType);
                if (part == 1 || !_batches.TryGetValue(key, out var batch) || batch.TotalParts != total)
                {
                    if (_batches.Count >= 8)
                        _batches.Clear();
                    batch = new PendingBatch(total);
                    _batches[key] = batch;
                }
                batch.Parts[part] = report.Entries;
                if (batch.Parts.Count < total)
                    return null;
                _batches.Remove(key);
                var merged = new List<Client110TrainingSkillWireRow>(total * 10);
                for (int i = 1; i <= total; i++)
                {
                    if (batch.Parts.TryGetValue(i, out var chunk))
                        merged.AddRange(chunk);
                }
                return merged;
            }
        }

        private sealed class PendingBatch(int totalParts)
        {
            public int TotalParts { get; } = totalParts;
            public Dictionary<int, Client110TrainingSkillWireRow[]> Parts { get; } = new();
        }
    }
}
