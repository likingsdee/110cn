using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 从 PVF 的 equipment 与 stackable 索引全量提取含固定日期/月删/称号过期标签的模板 ID，
/// 以单条快照持久化写入 PvfPreparationCache，并在每次启动时毫秒级恢复至 LocalFixedExpirationPolicy，
/// 彻底避免热启动命中模板缓存后内存标记丢失或零散解析器漏标导致的“开出来即过期”。
/// </summary>
public static class LocalFixedExpirationCatalog
{
    private static readonly HashSet<string> FixedOnlyExpirationSectionTags = new(StringComparer.Ordinal)
    {
        "[expiration date]",
        "[fatiguetime monthly delete]",
        "[monthly delete]",
        "[title expiry date]"
    };

    private static readonly HashSet<string> AllExpirationSectionTags = new(StringComparer.Ordinal)
    {
        "[expiration date]",
        "[fatiguetime monthly delete]",
        "[monthly delete]",
        "[title expiry date]",
        "[usable period]",
        "[daily delete item]",
        "[weekly delete item]",
        "[usable period after unsealing]"
    };

    private sealed record CachedFixedExpirationTemplates(uint[] TemplateIds);

    public static int Prepare(PvfResourceProvider resources)
    {
        ArgumentNullException.ThrowIfNull(resources);
        bool includeAll = LocalFixedExpirationPolicy.DisableAllItemExpirations;
        string cacheCategory = includeAll ? "fixed-expiration-templates-v2" : "fixed-expiration-templates-v1";
        var tags = includeAll ? AllExpirationSectionTags : FixedOnlyExpirationSectionTags;
        var cached = resources.Cached(cacheCategory, "equipment+stackable", () =>
        {
            uint[] equipment = resources.ScanScriptSectionTagTemplateIds("equipment", tags);
            uint[] stackable = resources.ScanScriptSectionTagTemplateIds("stackable", tags);
            var combined = new HashSet<uint>(equipment.Length + stackable.Length);
            foreach (uint id in equipment) combined.Add(id);
            foreach (uint id in stackable) combined.Add(id);
            var sorted = combined.ToArray();
            Array.Sort(sorted);
            return new CachedFixedExpirationTemplates(sorted);
        });
        LocalFixedExpirationPolicy.MarkFixedExpirationTemplates(cached.TemplateIds);
        return cached.TemplateIds.Length;
    }
}
