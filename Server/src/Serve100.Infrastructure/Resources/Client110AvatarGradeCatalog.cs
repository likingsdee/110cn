using System.Collections.Concurrent;
using System.Globalization;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 从 110CN PVF 装备脚本懒加载并缓存装扮的 <c>[grade]</c> 稀有度值
/// （1=普通，2=高级，3=稀有/天空，4=神器/龙袍，含透明与克隆装扮）。
/// </summary>
public sealed class Client110AvatarGradeCatalog(PvfResourceProvider provider)
{
    private readonly CommerceResourceTexts _resources = new(provider);
    private readonly ConcurrentDictionary<uint, byte> _cache = new();

    public byte GetGrade(uint templateId)
    {
        if (templateId == 0)
            return 0;
        return _cache.GetOrAdd(templateId, LoadGrade);
    }

    private byte LoadGrade(uint templateId)
    {
        try
        {
            string? path = _resources.TryResolve("equipment", templateId);
            if (string.IsNullOrWhiteSpace(path))
                return 0;

            string text = _resources.Text(path);
            string raw = new GiftResourceScript(text).Section("grade").Trim();
            if (byte.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte grade))
                return grade;

            // 兼容带空格或附加注释行的极少数脚本格式，提取首个整数
            int space = raw.IndexOfAny([' ', '\t', '\r', '\n']);
            if (space > 0 && byte.TryParse(raw[..space], NumberStyles.Integer, CultureInfo.InvariantCulture, out grade))
                return grade;

            return 0;
        }
        catch
        {
            return 0;
        }
    }
}
