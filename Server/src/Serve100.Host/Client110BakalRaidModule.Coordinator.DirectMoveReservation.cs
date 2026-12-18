using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110BakalRaidModule
{
    public sealed partial class Client110BakalRaidCoordinator
    {
        private readonly Dictionary<(BakalRaidInstance Raid, byte PartyIndex), BakalDirectMoveReservation> _directMoves = [];
        private readonly Dictionary<(BakalRaidInstance Raid, uint RunEpoch, uint Slot), int> _pendingRoomMoves = [];

        private bool HasPendingInvaderRoomLocked(BakalRaidInstance raid, uint slot)
        {
            if (_pendingRoomMoves.ContainsKey((raid, raid.RunEpoch, slot)))
                return true;

            // The actual entry MapId is resolved by the session's dungeon catalog after reservation.
            // Hold the candidate slots of that lane while its admission still uses the captured monster list.
            var lane = raid.InvaderLanes.FirstOrDefault(lane => lane.Spec.PathSlots.Contains(slot));
            return lane is not null && _directMoves.Any(move => ReferenceEquals(move.Key.Raid, raid)
                && move.Value.IsAwaitingEntryLocked()
                && _dungeonsById.TryGetValue(move.Value.DungeonId, out var target)
                && lane.Spec.PathSlots.Contains(target.MapLocationId));
        }

        private bool DirectMovePendingLocked(BakalRaidInstance raid, BakalPartyState party, uint dungeonId, bool exclusive)
            => _directMoves.Any(pair =>
                ReferenceEquals(pair.Key.Raid, raid)
                && (pair.Key.PartyIndex == party.PartyIndex
                    || exclusive && pair.Value.Exclusive && pair.Value.DungeonId == dungeonId)
                && pair.Value.IsCurrentLocked());

        private static async ValueTask<RouteResult> RejectChangedDirectMoveAsync(
            RouteContext context, WirePacket packet, CancellationToken token)
        {
            await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2061DirectMoveRejected(3), token);
            return new("Client110BakalDirectMoveRejected", "Raid or subparty changed before dungeon admission");
        }

        private static async ValueTask RollBackUnpublishedDirectMoveAsync(RouteContext context, LocalDungeonState? run)
        {
            var current = context.Session.Snapshot.Get<LocalDungeonState>();
            if (run is null)
            {
                if (current is { Phase: LocalDungeonPhase.Selecting })
                    await context.Session.SubmitAsync(new LocalDungeonSelectionReturnCommand(), CancellationToken.None);
                return;
            }

            if (current is null || current.RunId != run.RunId)
                return;

            // 回营命令只接收 Ready。未投影入场先在会话内完成加载，不向客户端发送入场帧。
            if (current.Phase == LocalDungeonPhase.Loading)
                await context.Session.SubmitAsync(new LocalDungeonLoadedCommand(), CancellationToken.None);
            if (context.Session.Snapshot.Get<LocalDungeonState>()?.RunId == run.RunId)
                await context.Session.SubmitAsync(new LocalDungeonReturnCommand(), CancellationToken.None);
        }

        private static uint ResolveBakalDungeonLocation(LocalDungeonState? run, uint fallbackLocation)
            => run?.Room is { MapId: var mapId } && MapIdToLocationSlot.TryGetValue(mapId, out uint slot)
                ? slot
                : fallbackLocation;

        private bool SetBakalPartyDungeonLocked(
            BakalRaidInstance raid, BakalPartyState party, uint dungeonId, uint location, long nowSec)
        {
            uint prevDungeonId = party.ActiveDungeonId;
            bool palaceRetryRecorded = false;
            if (prevDungeonId == BakalPalaceDungeonId && dungeonId != BakalPalaceDungeonId
                && !raid.ClearedDungeons.Contains(BakalPalaceDungeonId))
            {
                palaceRetryRecorded = RecordPalaceRetryCooldownLocked(raid, party.PartyIndex, nowSec);
                party.PalaceEnteredUnixSec = 0;
            }
            else if (IsDragonLordDungeon(prevDungeonId) && prevDungeonId != dungeonId)
            {
                ResetDragonAngerTimerOnRetreatLocked(raid, prevDungeonId, nowSec);
            }

            if (location is >= Client110BakalRaidPackets.MapLocationMin and <= Client110BakalRaidPackets.MapLocationMax)
                party.CurrentLocation = location;
            else if (dungeonId == BakalFinalStrikeDungeonId)
                party.CurrentLocation = 24u;

            party.ActiveDungeonId = dungeonId;
            if (dungeonId == BakalPalaceDungeonId)
            {
                raid.PalaceEnteredOnce = true;
                party.PalaceEnteredUnixSec = nowSec;
                raid.LastEmptyPalaceAngerCheckUnixSec = nowSec;
            }
            return palaceRetryRecorded;
        }

        private sealed class BakalDirectMoveReservation(Client110BakalRaidCoordinator owner, Guid leaderSessionId, uint dungeonId)
            : IDisposable
        {
            private BakalRaidInstance? _raid;
            private BakalPartyState? _party;
            private BakalPartyProjectionSnapshot? _roster;
            private uint _runEpoch;
            private long _startedAtUnixSec;
            private long _campTeleportUtcMs;
            private uint _expectedDungeonId;
            private Guid _expectedRunId;
            private bool _safeHub;
            private bool _committed;

            public uint DungeonId { get; } = dungeonId;
            public bool Exclusive { get; private set; }
            public bool LeftPalace { get; private set; }
            public bool PalaceRetryRecorded { get; private set; }

            public void ReserveLocked(BakalRaidInstance raid, BakalPartyState party, BakalPartyProjectionSnapshot roster,
                bool exclusive, bool safeHub)
            {
                _raid = raid;
                _party = party;
                _roster = roster;
                _runEpoch = raid.RunEpoch;
                _startedAtUnixSec = raid.StartedAtUnixSec;
                _campTeleportUtcMs = party.LastCampTeleportUtcMs;
                _expectedDungeonId = party.ActiveDungeonId;
                _expectedRunId = party.ActiveRunId;
                _safeHub = safeHub;
                Exclusive = exclusive;
                owner._directMoves[(raid, party.PartyIndex)] = this;
            }

            public bool IsCurrentLocked()
                => _raid is not null && _party is not null && _roster is not null
                    && owner._directMoves.TryGetValue((_raid, _party.PartyIndex), out var current)
                    && ReferenceEquals(current, this)
                    && owner.TryFindSessionRaidLocked(leaderSessionId, out var raid)
                    && ReferenceEquals(raid, _raid)
                    && raid.StateRaw == RaidStateRunning
                    && raid.RunEpoch == _runEpoch && raid.StartedAtUnixSec == _startedAtUnixSec
                    && raid.FindMember(leaderSessionId) is { } leader
                    && leader.PartyIndex == _roster.PartyIndex
                    && leader.PartySlot == _roster.LeaderSlot
                    && _party.PartyUid == _roster.PartyUid
                    && _party.RosterVersion == _roster.RosterVersion
                    && _party.LeaderSlot == _roster.LeaderSlot
                    && _party.LastCampTeleportUtcMs == _campTeleportUtcMs
                    && _party.ActiveDungeonId == _expectedDungeonId
                    && _party.ActiveRunId == _expectedRunId;

            public bool IsAwaitingEntryLocked() => !_committed && IsCurrentLocked();

            private bool CanEnterLocked()
                => IsCurrentLocked() && !_committed
                    && _safeHub == (HasSafeHubRoomAtOrigin(DungeonId) && IsCoreBakalBossDefeatedLocked(_raid!, DungeonId));

            public bool CanEnter()
            {
                lock (owner._gate)
                    return CanEnterLocked();
            }

            public bool TryCommit(RouteContext context, LocalDungeonState? run, IEnumerable<Guid> onlineMemberSessions)
            {
                lock (owner._gate)
                {
                    var current = context.Session.Snapshot;
                    if (!current.Active || !CanEnterLocked()
                        || run is not null && (current.Get<LocalDungeonState>()?.RunId != run.RunId || run.Definition?.Id != DungeonId))
                    {
                        return false;
                    }

                    var raid = _raid!;
                    var party = _party!;
                    var spec = owner._dungeonsById[DungeonId];
                    long nowSec = owner._clock.GetUtcNow().ToUnixTimeSeconds();
                    if (DungeonId == BakalPalaceDungeonId && raid.BakalPhase == 0)
                        raid.BakalPhase = 1;
                    LeftPalace = party.ActiveDungeonId == BakalPalaceDungeonId && DungeonId != BakalPalaceDungeonId;
                    PalaceRetryRecorded = owner.SetBakalPartyDungeonLocked(raid, party, DungeonId, ResolveBakalDungeonLocation(run, spec.MapLocationId), nowSec);
                    if (run is not null)
                    {
                        (byte X, byte Y)? initialRoom = run.Room is { } room
                            ? (room.X, room.Y)
                            : run.Definition is { Start: var start } ? (start.X, start.Y) : null;
                        party.ResetCreatedRoomsForRun(run.RunId, initialRoom, onlineMemberSessions);
                    }

                    _expectedDungeonId = party.ActiveDungeonId;
                    _expectedRunId = party.ActiveRunId;
                    _committed = true;
                    return true;
                }
            }

            public bool IsCommittedPartyCurrent()
            {
                lock (owner._gate)
                    return IsCommittedPartyCurrentLocked();
            }

            public bool IsCommittedPartyCurrentLocked() => _committed && IsCurrentLocked();

            public void Dispose()
            {
                if (_raid is null || _party is null)
                    return;

                lock (owner._gate)
                {
                    var key = (_raid, _party.PartyIndex);
                    if (owner._directMoves.TryGetValue(key, out var current) && ReferenceEquals(current, this))
                        owner._directMoves.Remove(key);
                }
            }
        }
    }
}
