using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;

using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalCardUpgradeCatalog : ILocalCardUpgradeCatalog
{
    private sealed record Entry(LocalCardUpgradeDefinition? Card);
    private readonly CommerceResourceTexts _resources;
    private readonly Lazy<ImmutableDictionary<byte,ImmutableArray<byte>>> _rates;

    public LocalCardUpgradeCatalog(PvfResourceProvider provider)
    {
        _resources = new(provider);
        _rates = new(() => ParseUpgradeRates(_resources.Text("etc/monstercardcontents.etc")));
    }

    public byte Chance(byte rarity,int materials) =>
        _rates.Value.TryGetValue(rarity,out var chances) && materials > 0 && materials <= chances.Length
            ? chances[materials-1] : (byte)0;

    internal static bool IsCard(GiftResourceScript script) =>
        HasCategory(script,"monster card")
        && script.Section("stackable type") == "`[material expert job]` 1"
        && script.Section("sub type") == "1"
        && !script.Fields.Any(field => field.Name == "monstercard bind");

    private static bool HasCategory(GiftResourceScript script, string name) =>
        script.Fields.Any(field => field.Name == "item category" && field.Value.Contains($"`{name}`",StringComparison.Ordinal));

    public LocalCardUpgradeDefinition? Find(uint templateId)
    {
        string? path = _resources.TryResolve("stackable",templateId);
        if (path is null) return null;
        return _resources.Cached("card-upgrade-definition",path,() =>
        {
            var script = new GiftResourceScript(_resources.Text(path));
            if (!IsCard(script) || !byte.TryParse(script.Section("rarity"), NumberStyles.None, CultureInfo.InvariantCulture, out byte rarity))
                return new Entry(null);
            return new Entry(new(rarity,TargetLevels(script),_resources.Hash(path)));
        }).Card;
    }

    internal static ImmutableArray<byte> TargetLevels(GiftResourceScript script)
    {
        if (HasCategory(script,"monster card only upgrade material")) return [0];
        try { return LocalEquipmentCraftCatalog.EnchantLevels(script,upgradeTarget:true); }
        // The target needs a complete effect table. Materials only require their card type and rarity.
        catch (InvalidDataException) { return []; }
    }
    internal static ImmutableDictionary<byte,ImmutableArray<byte>> ParseUpgradeRates(string text)
    {
        string section = CommerceResourceTexts.Block(text, "upgrade infos");
        var rates = ImmutableDictionary.CreateBuilder<byte,ImmutableArray<byte>>();
        foreach (string row in Regex.Split(section.Trim(), @"(?m)^\[upgrade info\][ \t]*\n").Skip(1))
        {
            var words = row.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length != 6 ||
                !byte.TryParse(words[0], NumberStyles.None, CultureInfo.InvariantCulture, out byte rarity))
                throw new InvalidDataException("Invalid monster card upgrade rarity row");

            var chances = ImmutableArray.CreateBuilder<byte>(5);
            foreach (string word in words.Skip(1))
            {
                if (!byte.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out byte chance) || chance > 100)
                    throw new InvalidDataException("Invalid monster card upgrade chance");
                chances.Add(chance);
            }
            if (!rates.TryAdd(rarity,chances.MoveToImmutable()))
                throw new InvalidDataException("Duplicate monster card upgrade rarity");
        }
        if (rates.Count == 0)
            throw new InvalidDataException("Missing monster card upgrade rates");
        return rates.ToImmutable();
    }
}
