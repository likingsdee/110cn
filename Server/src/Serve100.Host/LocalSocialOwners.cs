using Serve100.Game;

namespace Serve100.Host;

/// <summary>One operation's ordered projection locks and barriers over the existing session owners.</summary>
public sealed class LocalSocialOwners : IAsyncDisposable
{
    private readonly List<SemaphoreSlim> _gates = [];
    private readonly List<SessionReservation> _reservations = [];
    private int _released;
    private int _disposed;
    private LocalSocialOwners() { Reservations = _reservations.AsReadOnly(); }
    public IReadOnlyList<SessionReservation> Reservations { get; }

    public static async Task<LocalSocialOwners> AcquireAsync(IEnumerable<RouteContext> contexts, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        var ordered = contexts.DistinctBy(c => c.Session).OrderBy(c => c.Session.Id).ToArray();
        if (ordered.Length == 0) throw new ArgumentException("At least one owner is required", nameof(contexts));
        var held = new LocalSocialOwners();
        try
        {
            foreach (var context in ordered)
            {
                var gate = LocalSessionProjectionGate.For(context.Session);
                await gate.WaitAsync(token); held._gates.Add(gate);
            }
            foreach (var context in ordered) held._reservations.Add(await context.Session.ReserveAsync(token));
            return held;
        }
        catch { await held.DisposeAsync(); throw; }
    }

    // The other player can disconnect while we wait for its projection gate.
    // At this point no reservations escape and no transaction has started.
    internal static async Task<LocalSocialOwners?> TryAcquirePeerAsync(RouteContext requester,RouteContext? peer,CancellationToken token)
    {
        try { return await AcquireAsync(peer is null?[requester]:[requester,peer],token); }
        catch(OperationCanceledException) when(!token.IsCancellationRequested&&requester.Session.Snapshot.Active
            &&peer is not null&&!peer.Session.Snapshot.Active) { return null; }
    }

    public SessionSnapshot Snapshot(RouteContext context)
        => _reservations.Single(r => ReferenceEquals(r.Session, context.Session)).Snapshot;

    public IReadOnlyList<SessionResult> Commit(IReadOnlyDictionary<GameSession, CommandEffect> effects,
        Action commit, CancellationToken token)
        => SessionCoordination.Commit(Reservations, OrderedEffects(effects), commit, token);

    public IReadOnlyList<SessionResult>? TryCommit(IReadOnlyDictionary<GameSession, CommandEffect> effects,
        Func<bool> commit, CancellationToken token)
        => SessionCoordination.TryCommit(Reservations, OrderedEffects(effects), commit, token);

    private CommandEffect[] OrderedEffects(IReadOnlyDictionary<GameSession, CommandEffect> effects)
    {
        ArgumentNullException.ThrowIfNull(effects);
        if (effects.Count != _reservations.Count) throw new ArgumentException("Each reserved owner requires one publication", nameof(effects));
        return _reservations.Select(r => effects[r.Session]).ToArray();
    }

    /// <summary>Release state barriers before network I/O, retaining projection order until disposal.</summary>
    public async ValueTask ReleaseReservationsAsync()
    {
        if (Interlocked.Exchange(ref _released, 1) != 0) return;
        for (int i = _reservations.Count - 1; i >= 0; i--) await _reservations[i].DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await ReleaseReservationsAsync();
        for (int i = _gates.Count - 1; i >= 0; i--) _gates[i].Release();
    }
}
