using System.Text;
using DNF100.CloudLauncher;

internal static class PlayerUpdateLogVerification
{
    internal static void Run(Action<bool, string> check)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes("""
            {"2025-12-31":["旧记录"],"2026-02-02":["新记录","新记录","另一条"],"2026-01-10":["一月"]}
            """));
        var days = PlayerUpdateLog.Read(input);
        check(days.Select(day => day.Date).SequenceEqual([
            new DateOnly(2026, 2, 2), new DateOnly(2026, 1, 10), new DateOnly(2025, 12, 31)
        ]), "groups are ordered newest first across months and years");
        check(days[0].Lines.SequenceEqual(["新记录", "另一条"]), "same-day duplicates collapse in editorial order");
        check(days[0].IsLatest && days.Skip(1).All(day => !day.IsLatest), "only the newest day starts expanded");
        var bundled = PlayerUpdateLog.Load();
        check(bundled.Length > 1 && bundled.All(day => day.Lines.Length > 0 && day.Lines.All(line => !string.IsNullOrWhiteSpace(line))),
            "bundled history has dated readable entries");
    }
}
