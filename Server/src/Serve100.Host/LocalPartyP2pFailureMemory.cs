using Microsoft.Extensions.Logging;

namespace Serve100.Host;

// Bounded in-memory P2P direct-failure memory & anti-false-positive account demotion (adapted from S4A21 C5).
// - Pair failure memory (24h): a pair that failed public direct probing falls back straight to UDP relay next time.
// - Account demotion (24h): triggered only when the same account fails against >= 2 distinct peer accounts within 24h,
//   preventing a single bad-network teammate from demoting a healthy player.
public sealed class LocalPartyP2pFailureMemory(TimeProvider? clock = null, ILogger? logger = null)
{
    public static readonly TimeSpan PairFailureLifetime = TimeSpan.FromHours(24);
    public static readonly TimeSpan AccountDemotionLifetime = TimeSpan.FromHours(24);
    private const int MaxPairEntries = 4096;
    private const int MaxAccountEntries = 2048;
    private const int DemotionDistinctPeersThreshold = 2;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ILogger? _logger = logger;
    private readonly object _gate = new();
    private readonly Dictionary<(string Low, string High), DateTimeOffset> _pairFailures = [];
    private readonly Dictionary<string, Dictionary<string, DateTimeOffset>> _accountPeerFailures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _demotedAccounts = new(StringComparer.OrdinalIgnoreCase);

    public void RecordPairDirectFailure(string? accountA, string? accountB)
    {
        if (string.IsNullOrWhiteSpace(accountA) || string.IsNullOrWhiteSpace(accountB)) return;
        string a = accountA.Trim();
        string b = accountB.Trim();
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return;

        var key = CanonicalPair(a, b);
        var now = _clock.GetUtcNow();
        var expires = now + PairFailureLifetime;
        bool newlyDemotedA = false, newlyDemotedB = false;

        lock (_gate)
        {
            if (!_pairFailures.ContainsKey(key) && _pairFailures.Count >= MaxPairEntries)
                EvictExpiredOrOldestPairLocked(now);
            _pairFailures[key] = expires;

            newlyDemotedA = RecordAccountPeerFailureLocked(a, b, now);
            newlyDemotedB = RecordAccountPeerFailureLocked(b, a, now);
        }

        _logger?.LogInformation("PartyP2pFailureRemembered Low={Low} High={High} LifetimeHours={Hours}",
            key.Low, key.High, PairFailureLifetime.TotalHours);
        if (newlyDemotedA)
            _logger?.LogWarning("PartyP2pAccountDemoted Account={Account} DistinctPeers>={Threshold} LifetimeHours={Hours}",
                a, DemotionDistinctPeersThreshold, AccountDemotionLifetime.TotalHours);
        if (newlyDemotedB)
            _logger?.LogWarning("PartyP2pAccountDemoted Account={Account} DistinctPeers>={Threshold} LifetimeHours={Hours}",
                b, DemotionDistinctPeersThreshold, AccountDemotionLifetime.TotalHours);
    }

    public bool IsDirectBlocked(string? accountA, string? accountB, out string? reason)
    {
        reason = null;
        if (string.IsNullOrWhiteSpace(accountA) || string.IsNullOrWhiteSpace(accountB))
            return false;
        string a = accountA.Trim();
        string b = accountB.Trim();
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            return false;

        var now = _clock.GetUtcNow();
        var key = CanonicalPair(a, b);
        lock (_gate)
        {
            if (IsAccountDemotedLocked(a, now) || IsAccountDemotedLocked(b, now))
            {
                reason = "AccountDemoted24h";
                return true;
            }
            if (_pairFailures.TryGetValue(key, out var expires))
            {
                if (now < expires)
                {
                    reason = "PairFail24h";
                    return true;
                }
                _pairFailures.Remove(key);
            }
            return false;
        }
    }

    public bool IsAccountDemoted(string? account)
    {
        if (string.IsNullOrWhiteSpace(account)) return false;
        lock (_gate) return IsAccountDemotedLocked(account.Trim(), _clock.GetUtcNow());
    }

    private bool IsAccountDemotedLocked(string account, DateTimeOffset now)
    {
        if (!_demotedAccounts.TryGetValue(account, out var expires)) return false;
        if (now < expires) return true;
        _demotedAccounts.Remove(account);
        return false;
    }

    private bool RecordAccountPeerFailureLocked(string account, string peerAccount, DateTimeOffset now)
    {
        if (!_accountPeerFailures.TryGetValue(account, out var peers))
        {
            if (_accountPeerFailures.Count >= MaxAccountEntries)
                PruneAccountEntriesLocked(now);
            _accountPeerFailures[account] = peers = new(StringComparer.OrdinalIgnoreCase);
        }

        // Remove expired peer entries for this account.
        List<string>? expired = null;
        foreach (var kvp in peers)
        {
            if (now >= kvp.Value) (expired ??= []).Add(kvp.Key);
        }
        if (expired is not null)
        {
            foreach (var p in expired) peers.Remove(p);
        }

        peers[peerAccount] = now + AccountDemotionLifetime;
        if (peers.Count < DemotionDistinctPeersThreshold)
            return false;

        bool wasDemoted = IsAccountDemotedLocked(account, now);
        _demotedAccounts[account] = now + AccountDemotionLifetime;
        return !wasDemoted;
    }

    private void EvictExpiredOrOldestPairLocked(DateTimeOffset now)
    {
        List<(string, string)>? expired = null;
        (string, string) oldestKey = default;
        var oldestExpiry = DateTimeOffset.MaxValue;
        foreach (var kvp in _pairFailures)
        {
            if (now >= kvp.Value) (expired ??= []).Add(kvp.Key);
            else if (kvp.Value < oldestExpiry) { oldestExpiry = kvp.Value; oldestKey = kvp.Key; }
        }
        if (expired is not null)
        {
            foreach (var k in expired) _pairFailures.Remove(k);
            return;
        }
        if (oldestExpiry != DateTimeOffset.MaxValue)
            _pairFailures.Remove(oldestKey);
    }

    private void PruneAccountEntriesLocked(DateTimeOffset now)
    {
        List<string>? empty = null;
        foreach (var kvp in _accountPeerFailures)
        {
            List<string>? dead = null;
            foreach (var p in kvp.Value)
                if (now >= p.Value) (dead ??= []).Add(p.Key);
            if (dead is not null)
                foreach (var p in dead) kvp.Value.Remove(p);
            if (kvp.Value.Count == 0) (empty ??= []).Add(kvp.Key);
        }
        if (empty is not null)
            foreach (var a in empty) _accountPeerFailures.Remove(a);
        if (_accountPeerFailures.Count >= MaxAccountEntries)
        {
            string? first = _accountPeerFailures.Keys.FirstOrDefault();
            if (first is not null) _accountPeerFailures.Remove(first);
        }
    }

    private static (string Low, string High) CanonicalPair(string a, string b)
        => string.Compare(a, b, StringComparison.OrdinalIgnoreCase) <= 0
            ? (a.ToLowerInvariant(), b.ToLowerInvariant())
            : (b.ToLowerInvariant(), a.ToLowerInvariant());
}
