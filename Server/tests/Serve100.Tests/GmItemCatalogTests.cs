using System.Text;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class GmItemCatalogTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("GM name catalog cold build warm reuse replacement corruption and cancellation", Cache);
    }

    internal static string Write(string label, string name = "Healing potion") => ResourceCacheTests.Write(label,
        ("list/equipment.lst", Encoding.ASCII.GetBytes("120 `equipment/sword.equ`"), 0),
        ("list/stackable.lst", Encoding.ASCII.GetBytes("110 `stackable/potion.stk` 111 `stackable/missing.stk`"), 0),
        ("equipment/sword.equ", Encoding.ASCII.GetBytes("[name]\n`Bronze sword`\n[equipment type]\n`[ssword]` 0\n"), 0),
        ("stackable/potion.stk", Encoding.ASCII.GetBytes($"[name]\n`{name}`\n[stackable type]\n`[material]` 0\n[stack limit]\n1000\n[weight]\n0\n"), 0));

    private static async Task Cache()
    {
        string pvf = Write("gm-names"), cache = Path.Combine(Program.Work, "gm-names.json");
        var cold = await GmItemCatalog.LoadAsync(pvf, null, cache);
        Check.True(!cold.CacheHit);
        Check.Equal("Healing potion", cold.Items.Single(i => i.Id == 110).Name);
        Check.Equal("Bronze sword", cold.Items.Single(i => i.Id == 120).Name);
        Check.Equal(1, cold.UnnamedCount);
        var warm = await GmItemCatalog.LoadAsync(pvf, null, cache);
        Check.True(warm.CacheHit); Check.Equal(cold.Sha256, warm.Sha256);
        Check.True(cold.Items.SequenceEqual(warm.Items));
        DateTime timestamp = File.GetLastWriteTimeUtc(pvf);
        Write("gm-names", "Greater potion"); File.SetLastWriteTimeUtc(pvf, timestamp);
        var replaced = await GmItemCatalog.LoadAsync(pvf, null, cache);
        Check.True(!replaced.CacheHit && replaced.Sha256 != cold.Sha256);
        Check.Equal("Greater potion", replaced.Items.Single(i => i.Id == 110).Name);
        await File.WriteAllTextAsync(cache, "{damaged");
        Check.True(!(await GmItemCatalog.LoadAsync(pvf, null, cache)).CacheHit);
        string profile = Path.Combine(Program.Work, "gm-profile.json");
        await File.WriteAllTextAsync(profile, "{}");
        Check.True(!(await GmItemCatalog.LoadAsync(pvf, profile, cache)).CacheHit);
        Check.True((await GmItemCatalog.LoadAsync(pvf, profile, cache)).CacheHit);
        await File.WriteAllTextAsync(profile, "{ }");
        Check.True(!(await GmItemCatalog.LoadAsync(pvf, profile, cache)).CacheHit);
        string previous = await File.ReadAllTextAsync(cache);
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(() => GmItemCatalog.LoadAsync(pvf, null, cache, canceled.Token));
        Check.Equal(previous, await File.ReadAllTextAsync(cache));
        await File.WriteAllTextAsync(pvf, "bad source");
        bool failed = false;
        try { await GmItemCatalog.LoadAsync(pvf, null, cache); }
        catch (Exception error) when (error is InvalidDataException or IOException or InvalidOperationException) { failed = true; }
        Check.True(failed); Check.Equal(previous, await File.ReadAllTextAsync(cache));
    }
}
