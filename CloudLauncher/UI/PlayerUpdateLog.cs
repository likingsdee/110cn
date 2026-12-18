using System.IO;
using System.Text.Json;

namespace DNF100.CloudLauncher;

internal sealed record PlayerUpdateDay(DateOnly Date, string[] Lines, bool IsLatest);

internal static class PlayerUpdateLog
{
    internal static PlayerUpdateDay[] Load()
    {
        using var stream = typeof(PlayerUpdateLog).Assembly.GetManifestResourceStream("PlayerUpdateLog.json")
            ?? throw new InvalidDataException("缺少登录器更新日志。");
        return Read(stream);
    }

    internal static PlayerUpdateDay[] Read(Stream stream)
    {
        var notes = JsonSerializer.Deserialize<Dictionary<DateOnly, string[]>>(stream)
            ?? throw new InvalidDataException("登录器更新日志为空。");
        return notes.OrderByDescending(day => day.Key)
            .Select((day, index) => new PlayerUpdateDay(day.Key, day.Value.Distinct().ToArray(), index == 0))
            .ToArray();
    }
}
