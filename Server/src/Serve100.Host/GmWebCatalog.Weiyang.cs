using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed record GmWebWeiyangOption(byte TypeId, string Key, string Label, int Minimum, int Maximum);
public sealed record GmWebWeiyangSlot(byte MountingId, string Label, GmWebWeiyangOption[] Options);
public sealed record GmWebWeiyangTemplate(uint TemplateId, string Name, byte SubType, byte Rarity,
    GmWebWeiyangSlot[] Slots, string ResourceHash);

public sealed partial class GmWebCatalog
{
    private GmWebWeiyangTemplate[]? _weiyang;
    public bool WeiyangReady => _ready && _weiyang is not null;
    public IReadOnlyList<GmWebWeiyangTemplate> WeiyangTemplates => _weiyang ?? [];

    private static GmWebWeiyangTemplate[] BuildWeiyang(PvfResourceProvider resources,
        IReadOnlyList<GmWebItem> items, CancellationToken token)
    {
        var candidates = items.Where(row => row.Kind == "equipment"
            && row.Path.StartsWith(LocalWeiyangOddCatalog.TemplateRoot, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (candidates.Length == 0) return [];
        var odd = new LocalWeiyangOddCatalog(resources); odd.Prepare();
        var result = new List<GmWebWeiyangTemplate>();
        foreach (var item in candidates)
        {
            token.ThrowIfCancellationRequested();
            if (odd.GetTemplate(item.ItemId) is null) continue;
            LocalGmWeiyangTemplate description;
            try { description = LocalGmWeiyangMailRules.Describe(odd, item.ItemId); }
            catch (InvalidDataException) { continue; } // An unexecutable prototype remains searchable, never grantable.
            var slots = description.Slots.Select(slot => new GmWebWeiyangSlot(slot.MountingId,
                slot.MountingId switch { 0 => "辟邪玉词条", 1 => "红色词条", 2 => "蓝色词条", 3 => "绿色词条", _ => slot.Label },
                slot.Options.Select(option => new GmWebWeiyangOption(option.TypeId, option.Key,
                    OptionLabel(option.Key), option.Minimum, option.Maximum)).ToArray())).ToArray();
            result.Add(new(item.ItemId, item.Name, description.SubType, description.Rarity, slots, description.ResourceHash));
        }
        if (result.Count == 0) throw new InvalidDataException("未央定制索引没有可执行的已注册模板");
        return result.OrderBy(row => row.TemplateId).ToArray();
    }

    private static string OptionLabel(string key) => key switch
    {
        "skill attack bonus amplify" => "技能攻击力增幅",
        "increase critical damage amplify" => "暴击伤害增加增幅",
        "increase damage amplify" => "伤害增加增幅",
        "all attack bonus amplify" => "所有攻击力增加增幅",
        "all add absolute damage amplify" => "附加伤害增幅",
        "dark add absolute damage amplify" => "暗属性附加伤害增幅",
        "light add absolute damage amplify" => "光属性附加伤害增幅",
        "fire add absolute damage amplify" => "火属性附加伤害增幅",
        "water add absolute damage amplify" => "冰属性附加伤害增幅",
        "physical_magical attack amplify" => "物理与魔法攻击力增幅",
        "all elemental attack amplify" => "所有属性强化增幅",
        "hp max" => "HP 最大值", "mp max" => "MP 最大值",
        "physical defence" => "物理防御力", "magical defence" => "魔法防御力",
        "physical critical" => "物理暴击率", "magical critical" => "魔法暴击率",
        "dark element" => "暗属性强化", "light element" => "光属性强化",
        "fire element" => "火属性强化", "water element" => "冰属性强化",
        "inventory max weight" => "物品栏负重上限",
        _ => key
    };

    private static void ValidateWeiyang(GmWebWeiyangTemplate[]? templates, IReadOnlyList<GmWebItem> items)
    {
        if (templates is null) return; // Old catalogs keep ordinary search, with customization explicitly unavailable.
        if (templates.Length > 4096 || templates.Any(row => row is null)
            || templates.Select(row => row.TemplateId).Distinct().Count() != templates.Length)
            throw new InvalidDataException("未央定制索引模板数量或身份无效");
        var ids = templates.Select(row => row.TemplateId).ToHashSet();
        var indexed = items.Where(row => ids.Contains(row.ItemId)).ToDictionary(row => row.ItemId);
        foreach (var row in templates)
        {
            if (!indexed.TryGetValue(row.TemplateId, out var item) || item.Kind != "equipment" || item.Tag != "odd"
                || row.SubType > 1 || row.Rarity is not (2 or 3 or 4 or 6)
                || row.Name is null || row.Name.Length > 4096 || row.ResourceHash is not { Length: 64 }
                || !row.ResourceHash.All(Uri.IsHexDigit) || row.Slots is null || row.Slots.Length is < 1 or > 4)
                throw new InvalidDataException("未央定制索引模板字段无效");
            foreach (var slot in row.Slots)
            {
                if (slot is null || (row.SubType == 0 ? slot.MountingId != 0 : slot.MountingId is < 1 or > 3)
                    || slot.Label is null || slot.Label.Length > 256 || slot.Options is null
                    || slot.Options.Length is < 1 or > 255 || slot.Options.Any(option => option is null)
                    || slot.Options.Select(option => option.TypeId).Distinct().Count() != slot.Options.Length)
                    throw new InvalidDataException("未央定制索引词条位无效");
                foreach (var option in slot.Options)
                    if (!LocalWeiyangOddNativeTypes.TryGetKey(option.TypeId, out string key) || option.Key != key
                        || option.Label is null || option.Label.Length > 4096
                        || option.Minimum > option.Maximum || option.Minimum == 0 && option.Maximum == 0
                        || (slot.MountingId == 0 ? option.Minimum < -128 || option.Maximum > 127
                            : option.Minimum < 1 || option.Maximum > 255))
                        throw new InvalidDataException("未央定制索引词条类型或数值范围无效");
            }
        }
    }
}
