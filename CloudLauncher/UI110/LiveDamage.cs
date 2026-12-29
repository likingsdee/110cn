using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using DNF100.Updates;
using Microsoft.Win32.SafeHandles;

namespace DNF110.CloudLauncher;

// This client keeps per-attacker cumulative counters on each monster. Read only the
// current stage of the process launched by this launcher. No counters leave this window.
internal sealed class LiveDamage : IDisposable
{
    // 已验证的旧版可以离线识别。后续正式服界面更新按当前发行清单校验。
    private const string Baseline = "E33229FD15B3E331AC95D8ADD33F40BD8AAEFA9392C4BFB5173E51DE164DE22B";
    private const string Previous = "8369DD5B5A0FB25D6F740A69540BF7E5D0168B097DCE4FBF8670537756249BD6";
    private const string Current = "B243A6FD8B49D3A05CD61E49C9274E00A015B3AF330E8304FB22D15565BCBB5F";
    private const string IspinsCounts = "1DCCD5B9C866BCEFD8A1DB855D02D57EB8EBE34D06BDB4353421806D0534DFEB";
    private const string CloisterCounts = "1027C97E80AA5E7BD46554E9D097BE67A35D8975BEE3DB7B48E7D61E18A6813A";
    private const string LegionSelector = "77BA695CA199D6171BAADBAA723424E6EED947425A9A1AE01F79CCA5EC1D9F9C";
    private static bool Supports(string sha256)
        => sha256 is Baseline or Previous or Current or IspinsCounts or CloisterCounts or LegionSelector;

    private static bool MatchesRelease(UpdateFile? published, string digest, long length, string? version)
        => version == "47.0.16.0" && published is not null && published.Size == length
            && published.Path.Equals("DNF.exe", StringComparison.OrdinalIgnoreCase)
            && published.Sha256.Equals(digest, StringComparison.OrdinalIgnoreCase);

    private readonly SafeProcessHandle handle;
    private readonly long image;
    internal string? WaitingFor { get; private set; }
    private readonly IReadOnlyDictionary<long,long>? fixture;
    private readonly SharedRaidMeter sharedRaid = new();

    // Raid controllers spawn combat actors outside the static spawn list.
    // Store only local high-water marks for the current dungeon, never send
    // counters or object identities to the gateway.
    private sealed class SharedRaidMeter
    {
        private Guid run;
        private readonly Dictionary<(long Stage, long Target, uint Key, ushort Member), long> peaks = new();
        private readonly Dictionary<ushort, decimal> totals = new();

        internal Dictionary<ushort, decimal> Update(Guid id, long stage,
            List<(long Target, uint Key, ushort Member, long Damage)> hits)
        {
            if (run != id)
            {
                run = id;
                totals.Clear();
                peaks.Clear();
            }
            foreach (var hit in hits)
            {
                var key = (stage, hit.Target, hit.Key, hit.Member);
                if (!peaks.TryGetValue(key, out long previous) && peaks.Count >= 16384) continue;
                if (hit.Damage <= previous) continue;
                totals[hit.Member] = totals.GetValueOrDefault(hit.Member) + (hit.Damage - previous);
                peaks[key] = hit.Damage;
            }
            return new(totals);
        }
    }

    private static bool IsTarget(uint type, ushort id, ushort[] alive, bool raid)
        => type == 0x211 && (raid || alive.Contains(id));

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")]
    private static extern bool ReadProcessMemory(SafeProcessHandle process, nint address,
        out long value, nuint size, out nuint bytes);

    private LiveDamage(SafeProcessHandle h, long module) => (handle, image) = (h, module);
    private LiveDamage(IReadOnlyDictionary<long,long> memory) : this(new SafeProcessHandle(IntPtr.Zero, false), 0)
        => fixture = memory;
    public void Dispose() => handle.Dispose();

    internal static async Task<(LiveDamage? Reader, string Status)> OpenAsync(
        Process game, Cloud110Client client, CancellationToken token)
    {
        try
        {
            if (!Environment.Is64BitProcess || game.HasExited || game.MainModule is not { } module
                || !string.Equals(module.ModuleName, "DNF.exe", StringComparison.OrdinalIgnoreCase)) return (null, "等待游戏");
            using var file = File.OpenRead(module.FileName);
            string digest = Convert.ToHexString(SHA256.HashData(file));
            if (!Supports(digest))
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var released = await client.ReadDpsImageAsync(timeout.Token).ConfigureAwait(false);
                if (!MatchesRelease(released, digest, file.Length, module.FileVersionInfo.FileVersion))
                    return (null, "版本不匹配");
            }
            if (game.HasExited) return (null, "游戏已退出");
            var h = OpenProcess(0x10, false, game.Id); // PROCESS_VM_READ
            if (h.IsInvalid) { h.Dispose(); return (null, "无法读取"); }
            return (new LiveDamage(h, module.BaseAddress.ToInt64()), "");
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidDataException or OperationCanceledException)
        { return (null, "等待校验"); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        { return (null, "无法读取"); }
    }

    private long Read(long address, nuint size = 8)
    {
        if (fixture is not null)
            return fixture.TryGetValue(address, out long sample) ? sample : throw new InvalidDataException();
        if (address is < 0x10000 or > 0x7fffffffffff ||
            !ReadProcessMemory(handle, (nint)address, out long value, size, out var count) || count != size)
            throw new InvalidDataException();
        return size == 4 ? (uint)value : value;
    }

    private long Weak(long control)
    {
        long owner = Read(control);
        return owner > 0 && Read(owner + 8, 4) != 0 ? Read(control + 8) : 0;
    }

    private long Stage()
    {
        long me = Weak(image + 0xbd76828);
        if (me == 0) me = Weak(image + 0xbd76810);
        return me > 0x10000 ? Weak(me - 0x30 + 0x168) : 0;
    }

    private IEnumerable<long> Nodes(long list, int limit)
    {
        long head = Read(list), count = Read(list + 8);
        if (count < 0 || count > limit) throw new InvalidDataException();
        long node = head;
        for (int i = 0; i < count; i++)
        {
            node = Read(node);
            if (node == head) throw new InvalidDataException();
            yield return node;
        }
        if (Read(node) != head || Read(list + 8) != count) throw new InvalidDataException();
    }

    // The native death report walks this stage vector (0x4956610). A controller
    // may have already replaced a form in the keyed index. Deduplicate by actor.
    private void RaidActors(long stage, Action<long, uint?> collect)
    {
        long start = Read(stage + 0x1b8), end = Read(stage + 0x1c0);
        if (start < 0x10000 || end < start || end - start > 768 * 24 || (end - start) % 24 != 0) return;
        for (long entry = start; entry < end; entry += 24) collect(entry + 8, null);
        if (Read(stage + 0x1b8) != start || Read(stage + 0x1c0) != end) throw new InvalidDataException();
    }

    internal Dictionary<ushort, decimal>? Sample(DpsView basis)
    {
        WaitingFor = null;
        if (basis.Cleared || basis.Members is not { Length: > 0 and <= 16 } members
            || basis.Alive is not { Length: <= 256 } alive
            || (basis.RaidCombat ? basis.RunId == Guid.Empty || basis.Rows.Length != 0 : alive.Length == 0)) return null;
        try
        {
            if (basis.RaidCombat) WaitingFor = "等待场景";
            long stage = Stage();
            if (stage == 0) return null;
            var attackers = new Dictionary<long, ushort>();
            var targets = new Dictionary<long, uint>();
            void Collect(long control, uint? expected)
            {
                try
                {
                    long actor = Weak(control) - 0x30;
                    if (actor < 0x10000 || attackers.ContainsKey(actor) || targets.ContainsKey(actor)) return;
                    uint type = (uint)Read(actor + 0x134, 4);
                    if (type is not (0x111 or 0x211)) return;
                    uint rawId = (uint)Read(actor + 0x13c, 4);
                    if (expected is uint key && (key >> 16 != type || (ushort)key != rawId)) return;
                    if (type == 0x111 && members.Any(m => m.Id == rawId)) attackers[actor] = (ushort)rawId;
                    else if (IsTarget(type, (ushort)rawId, alive, basis.RaidCombat)) targets[actor] = rawId;
                }
                catch (InvalidDataException) when (basis.RaidCombat) { } // Despawn in progress.
            }
            if (basis.RaidCombat) RaidActors(stage, Collect);
            foreach (long node in Nodes(stage + 0x1e0, 768))
            {
                uint key = (uint)Read(node + 16, 4);
                uint type = key >> 16;
                ushort id = (ushort)key;
                if (type == 0x111 && members.Any(m => m.Id == id) || IsTarget(type, id, alive, basis.RaidCombat))
                    Collect(node + 0x20, key);
            }
            if (attackers.Count == 0 || targets.Count == 0)
            {
                if (basis.RaidCombat) WaitingFor = attackers.Count == 0 ? "等待队员" : "等待目标";
                return null;
            }
            var totals = new Dictionary<ushort, decimal>();
            List<(long Target, uint Key, ushort Member, long Damage)>? hits = basis.RaidCombat ? [] : null;
            foreach (var (monster, key) in targets)
            {
                int start = hits?.Count ?? 0;
                try
                {
                    foreach (long node in Nodes(monster + 0x4690, 128))
                    {
                        if (!attackers.TryGetValue(Read(node + 16), out ushort id)) continue;
                        long damage = Read(node + 24);
                        if (damage <= 0) continue;
                        if (hits is not null) hits.Add((monster, key, id, damage));
                        else totals[id] = totals.GetValueOrDefault(id) + damage;
                    }
                }
                catch (InvalidDataException) when (hits is not null)
                {
                    hits.RemoveRange(start, hits.Count - start); // Only discard the unstable list.
                }
            }
            if (stage != Stage()) return null;
            WaitingFor = hits is { Count: 0 } ? "等待命中" : null;
            return hits is null ? totals : sharedRaid.Update(basis.RunId, stage, hits);
        }
        catch (InvalidDataException) { return null; } // Object removed or stage changing.
    }

    // Each poll starts from the server's immutable kill totals. Never add successive samples.
    internal static DpsView Combine(DpsView basis, IReadOnlyDictionary<ushort, decimal>? sample, long elapsed)
    {
        if (basis.Cleared) return basis with { Live = false };
        if (sample is null || basis.Members is not { Length: > 0 } || (!basis.RaidCombat && basis.Alive is not { Length: > 0 }))
            return DuringPause(basis, elapsed);
        long ms = Math.Max(1, Math.Max(basis.ElapsedMs, elapsed));
        var rows = basis.Rows.ToList();
        foreach (var m in basis.Members)
        {
            var extra = sample.GetValueOrDefault(m.Id);
            if (extra <= 0) continue;
            int index = rows.FindIndex(row => row.Name == m.Name);
            if (index < 0) rows.Add(new(m.Name, extra, 0, 0, m.Job));
            else rows[index] = rows[index] with { Damage = rows[index].Damage + extra };
        }
        decimal total = rows.Sum(row => row.Damage);
        if (total <= 0) return DuringPause(basis, ms);
        return basis with { Live = true, ElapsedMs = ms, Rows = rows.OrderByDescending(row => row.Damage)
            .Select(row => row with { Percent = Math.Round(row.Damage * 100 / total, 1),
                Dps = Math.Round(row.Damage * 1000 / ms) }).ToArray() };
    }

    internal static DpsView DuringPause(DpsView view, long elapsed)
    {
        if (view.Cleared) return view;
        long ms = Math.Max(1, Math.Max(view.ElapsedMs, elapsed));
        return view with { Live = false, ElapsedMs = ms,
            Rows = view.Rows.Select(row => row with { Dps = Math.Round(row.Damage * 1000 / ms) }).ToArray() };
    }

    private static void VerifyRaidScene(DpsView basis)
    {
        const long player = 0x120000, stage = 0x140000, entries = 0x160000, boss = 0x180000;
        var data = new Dictionary<long,long>();
        void Link(long ptr, long value)
        {
            data[ptr] = 0x100000;
            data[0x100008] = 1;
            data[ptr + 8] = value;
        }
        Link(0xbd76828, player + 0x30);
        Link(player + 0x168, stage);
        data[stage + 0x1b8] = entries;
        data[stage + 0x1c0] = entries + 5 * 24;
        Link(entries + 8, player + 0x30);
        data[player + 0x134] = 0x111;
        data[player + 0x13c] = 1;
        // Entry 1 is expired, 2 has an incomplete damage list, 3/4 refer to the same boss.
        Link(entries + 56, boss + 0x1030);
        data[boss + 0x1134] = 0x211;
        data[boss + 0x113c] = 1118;
        Link(entries + 80, boss + 0x30);
        Link(entries + 104, boss + 0x30);
        data[boss + 0x134] = 0x211;
        data[boss + 0x13c] = 1441;
        data[stage + 0x1e0] = data[0x200000] = 0x200000;
        data[stage + 0x1e8] = 0;
        data[boss + 0x4690] = data[0x220000] = 0x210000;
        data[boss + 0x4698] = 1;
        data[0x210000] = 0x220000;
        data[0x220010] = player;
        data[0x220018] = 32000000000;
        using var reader = new LiveDamage(data);
        if (reader.Sample(basis)?[1] != 32000000000 || reader.Sample(basis)?[1] != 32000000000)
            throw new InvalidOperationException("Raid stage counters were lost or duplicated.");
        data[player + 0x13c] = 0x10001;
        if (reader.Sample(basis) is not null || reader.WaitingFor != "等待队员")
            throw new InvalidOperationException("Unrelated raid member was admitted.");
    }

    internal static void Verify()
    {
        var raid = new SharedRaidMeter();
        Guid instance = Guid.NewGuid();
        var coffin = new DpsView(0, false, [], [new(1, "A", 2), new(2, "B", 4)], [], instance) { RaidCombat = true };
        VerifyRaidScene(coffin);
        if (!IsTarget(0x211, 999, [402], true) || IsTarget(0x111, 999, [402], true) || IsTarget(0x211, 999, [402], false)
            || raid.Update(instance, 1, [(4, 402, 1, 100), (5, 403, 1, 50)])[1] != 150
            || raid.Update(instance, 1, [(4, 402, 1, 120)])[1] != 170
            || raid.Update(instance, 1, [(4, 402, 1, 120)])[1] != 170
            || raid.Update(instance, 2, [(4, 402, 1, 30)])[1] != 200
            || Combine(coffin, raid.Update(instance, 2, [(6, 999, 2, 300)]), 2000)
                is not { Live: true, Rows: [{ Damage: 300, Percent: 60 }, { Damage: 200, Percent: 40 }] }
            || raid.Update(Guid.NewGuid(), 2, [(4, 402, 1, 5)])[1] != 5)
            throw new InvalidOperationException("Shared raid dynamic actor, room carry or dungeon reset failed.");
        if (!Supports(Baseline) || !Supports(Previous) || !Supports(Current) || !Supports(IspinsCounts)
            || !Supports(CloisterCounts) || !Supports(LegionSelector)
            || Supports(LegionSelector[..^1] + "0") || Supports(new string('0', 64)))
            throw new InvalidOperationException("Live DPS version check failed.");
        string future = new('A', 64);
        var published = new UpdateFile("DNF.exe", 232853504, future);
        if (Supports(future) || !MatchesRelease(published, future, published.Size, "47.0.16.0")
            || MatchesRelease(null, future, published.Size, "47.0.16.0")
            || MatchesRelease(published, Baseline, published.Size, "47.0.16.0")
            || MatchesRelease(published, future, published.Size + 1, "47.0.16.0")
            || MatchesRelease(published, future, published.Size, "48.0.0.0")
            || MatchesRelease(published with { Path = "Script.pvf" }, future, published.Size, "47.0.16.0"))
            throw new InvalidOperationException("Live DPS release manifest check failed.");
        var basis = new DpsView(1000, false, [new("A", 10, 100, 10)], [new(1, "A", 2), new(2, "B", 4)], [408]);
        var sample = new Dictionary<ushort, decimal> { [1] = 5, [2] = 35, [99] = 500 };
        var combat = Combine(basis with { Rows = [] }, sample, 1000);
        if (!combat.Live || combat.Rows.Length != 2 || combat.Rows[0].Damage != 35 || combat.Rows[1].Percent != 12.5m
            || Combine(basis with { Members = null }, sample, 1000).Live)
            throw new InvalidOperationException("Live DPS first hit or missing member data failed.");
        var first = Combine(basis, sample, 2000);
        sample[2] = 45;
        var second = Combine(basis, sample, 3000);
        if (!first.Live || first.Rows[0].Percent != 70 || second.Rows[0].Percent != 75
            || second.Rows[1].Damage != 15 || second.Rows[0].Dps != 15
            || Combine(basis with { Alive = [] }, sample, 3500) is not { Live: false, Rows: [{ Damage: 10 }] }
            || Combine(basis with { Cleared = true }, sample, 4000).Live
            || Combine(basis, null, 4500) is not { Live: false, Rows: [{ Damage: 10, Dps: 2 }] })
            throw new InvalidOperationException("Live DPS reconciliation failed.");
    }
}
