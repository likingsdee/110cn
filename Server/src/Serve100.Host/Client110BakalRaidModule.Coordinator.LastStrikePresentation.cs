using Serve100.Game;

namespace Serve100.Host;

public static partial class Client110BakalRaidModule
{
    public sealed partial class Client110BakalRaidCoordinator
    {
        private static readonly TimeSpan LastStrikeReadyPoll = TimeSpan.FromMilliseconds(250);

        private void ObserveLastStrikeLoaded(RouteContext context)
        {
            if (!_options.EventDrivenEndingEnabled || !UsesLastBlowTransition)
                return;

            BakalRaidInstance raid;
            LastStrikePresentation presentation;
            CancellationToken token;
            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(context.Session.Id, out var current)
                    || !IsLastStrikePresentationPending(current)
                    || GetObservedLastStrikeRunId(current, context) is not { } runId)
                    return;

                raid = current;
                if (raid.LastStrikePresentation is { } existing)
                {
                    existing.Observe(context.Session.Id, runId, _clock.GetUtcNow());
                    return;
                }

                presentation = new LastStrikePresentation();
                presentation.Observe(context.Session.Id, runId, _clock.GetUtcNow());
                raid.LastStrikePresentation = presentation;
                token = presentation.Cancellation.Token;
            }

            _ = Task.Run(() => WaitForLastStrikePresentationAsync(raid, presentation, context, token));
        }

        private async Task WaitForLastStrikePresentationAsync(
            BakalRaidInstance expectedRaid, LastStrikePresentation presentation, RouteContext reference, CancellationToken token)
        {
            uint wireRaidId = expectedRaid.WireRaidId;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    TimeSpan? remaining;
                    RouteContext? anchor;
                    lock (_gate)
                    {
                        if (!_raidsByWireId.TryGetValue(wireRaidId, out var raid) || !ReferenceEquals(raid, expectedRaid)
                            || !ReferenceEquals(raid.LastStrikePresentation, presentation) || !IsLastStrikePresentationPending(raid))
                            return;

                        var peers = ResolveLastStrikeTargets(raid, reference);
                        anchor = peers.FirstOrDefault();
                        if (anchor is null)
                            return;

                        remaining = GetLastStrikeDelay(raid, presentation, peers);
                    }

                    if (remaining == TimeSpan.Zero)
                    {
                        token.ThrowIfCancellationRequested();
                        await StartLastStrikeEndingAsync(anchor, wireRaidId, token);
                        // The roster may change between the timer check and the commit lock.
                        // A successful commit cancels this timer through StopWaveLoop.
                        remaining = null;
                    }

                    // Recheck the online roster and active runs while waiting for a member or the presentation deadline.
                    TimeSpan wait = remaining is { } due && due < LastStrikeReadyPoll ? due : LastStrikeReadyPoll;
                    await Task.Delay(wait, _clock, token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                await RecordAuctionDiagnosticAsync(reference, "Client110BakalLastStrikePresentationFailed", error.Message);
            }
            finally
            {
                lock (_gate)
                    if (ReferenceEquals(expectedRaid.LastStrikePresentation, presentation))
                        expectedRaid.StopLastStrikePresentation();
            }
        }

        private bool IsLastStrikeEndingDueLocked(
            BakalRaidInstance raid, RouteContext reference, CancellationToken token)
            => !token.IsCancellationRequested && IsLastStrikePresentationPending(raid)
                && raid.LastStrikePresentation is { } presentation && presentation.Cancellation.Token == token
                && GetLastStrikeDelay(raid, presentation, ResolveLastStrikeTargets(raid, reference)) == TimeSpan.Zero;

        private static RouteContext[] ResolveLastStrikeTargets(BakalRaidInstance raid, RouteContext reference)
            => ResolveEndingMembers(raid, reference)
                .Where(peer => raid.FindMember(peer.Session.Id) is { PartyIndex: >= 1 and <= 3 }).ToArray();

        private TimeSpan? GetLastStrikeDelay(
            BakalRaidInstance raid, LastStrikePresentation presentation, IEnumerable<RouteContext> peers)
            => presentation.RemainingDelay(_clock, peers.Select(peer =>
                (peer.Session.Id, GetCurrentLastStrikeRunId(raid, peer) ?? Guid.Empty)));

        private static bool IsLastStrikePresentationPending(BakalRaidInstance raid)
            => raid.StateRaw == RaidStateRunning && raid.LastBlowPending
                && raid.ClearedDungeons.Contains(BakalPalaceDungeonId)
                && !raid.ClearedDungeons.Contains(BakalFinalStrikeDungeonId);

        internal static Guid? GetCurrentLastStrikeRunId(BakalRaidInstance raid, RouteContext peer)
            => GetObservedLastStrikeRunId(raid, peer) is { } runId
                && TryGetMemberParty(raid, raid.FindMember(peer.Session.Id), out var party)
                && party.ActiveDungeonId == BakalFinalStrikeDungeonId && party.ActiveRunId == runId
                    ? runId
                    : null;

        private static Guid? GetObservedLastStrikeRunId(BakalRaidInstance raid, RouteContext peer)
        {
            // A client can acknowledge N29 before the direct-move owner binds ActiveRunId.
            // Remember that load, but require ownership when evaluating the full barrier.
            if (TryGetMemberParty(raid, raid.FindMember(peer.Session.Id), out _)
                && peer.Session.Snapshot.Get<LocalDungeonState>() is
                    { Phase: LocalDungeonPhase.Ready, Definition.Id: BakalFinalStrikeDungeonId, Room.MapId: 100007772u, RunId: var runId }
                && runId != Guid.Empty)
                return runId;

            return null;
        }

        internal sealed class LastStrikePresentation
        {
            private static readonly TimeSpan ReadyToBanner = TimeSpan.FromMilliseconds(21260);
            private readonly Dictionary<Guid, (Guid RunId, DateTimeOffset ObservedAt)> _ready = [];

            public CancellationTokenSource Cancellation { get; } = new();

            public void Observe(Guid sessionId, Guid runId, DateTimeOffset observedAt)
            {
                if (!_ready.TryGetValue(sessionId, out var ready) || ready.RunId != runId)
                    _ready[sessionId] = (runId, observedAt);
            }

            public TimeSpan? RemainingDelay(TimeProvider clock, IEnumerable<(Guid SessionId, Guid RunId)> targets)
            {
                DateTimeOffset? last = null;
                foreach (var (sessionId, runId) in targets)
                {
                    if (runId == Guid.Empty || !_ready.TryGetValue(sessionId, out var ready) || ready.RunId != runId)
                        return null;
                    if (last is null || ready.ObservedAt > last.Value)
                        last = ready.ObservedAt;
                }

                if (last is null)
                    return null;

                TimeSpan remaining = last.Value + ReadyToBanner - clock.GetUtcNow();
                return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
            }
        }
    }
}
