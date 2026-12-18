using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

/// <summary>角色首次入城时将普通背包中历史误发的符文/护石迁入专用 list=46 容器。</summary>
public sealed record LocalLegacyRuneImportCommand : SessionCommand;

public static class LocalLegacyRuneImportRules
{
    public const string Version = "LegacyRuneInventoryImport/v1";

    public static (LocalCharacter Character, LocalAssetsSnapshot Assets) Import(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        Func<uint, LocalGiftSpecialProduct?> resolveSpecial,
        DateTimeOffset now)
    {
        LocalAssetsRules.Validate(before, account);
        var character = account.Selected!;
        var existing = character.Gameplay.SpecialAssets.Items;
        var occupied46 = existing.Where(row => row.Location == 46).Select(row => row.Slot).ToHashSet();
        int freeTotems = Enumerable.Range(LocalRuneAssetsRules.FirstBagSlot,
            LocalRuneAssetsRules.LastBagSlot - LocalRuneAssetsRules.FirstBagSlot + 1)
            .Count(slot => !occupied46.Contains((ushort)slot));
        int freeStones = Enumerable.Range(LocalRuneAssetsRules.FirstRuneBagSlot,
            LocalRuneAssetsRules.LastRuneBagSlot - LocalRuneAssetsRules.FirstRuneBagSlot + 1)
            .Count(slot => !occupied46.Contains((ushort)slot));
        if (freeTotems == 0 && freeStones == 0) return (character, before);

        var debits = ImmutableArray.CreateBuilder<LocalAssetDebit>();
        var specialGrants = ImmutableArray.CreateBuilder<LocalSpecialAssetGrant>();
        var summary = new List<object>();
        var keyMaterial = new StringBuilder();
        int totalMigrated = 0;

        foreach (var row in LocalItemRules.All(before)
            .Where(item => item.Location == 0 && !item.Attributes.Locked && !LocalSharedMaterialRules.IsShared(item))
            .OrderBy(item => item.Slot))
        {
            if (totalMigrated >= 255) break;
            var special = resolveSpecial(row.Template.TemplateId);
            if (special is null
                || special.Template.Kind is not (LocalSpecialItemKind.RuneStone or LocalSpecialItemKind.RuneTotem)
                || special.Template.TemplateId != row.Template.TemplateId
                || !LocalSpecialAssetsRules.ValidTemplate(special.Template)
                || special.ResourcePeriod != 0)
                continue;

            int free = special.Template.Kind == LocalSpecialItemKind.RuneTotem ? freeTotems : freeStones;
            int batchLeft = 255 - totalMigrated;
            uint take = (uint)Math.Min(row.Count, (ulong)Math.Min(free, batchLeft));
            if (take == 0) continue;

            if (special.Template.Kind == LocalSpecialItemKind.RuneTotem) freeTotems -= (int)take;
            else freeStones -= (int)take;
            totalMigrated += (int)take;

            debits.Add(new(row.InstanceId, take, row));
            for (uint n = 0; n < take; n++)
            {
                byte[] seed = SHA256.HashData(Encoding.UTF8.GetBytes($"legacy-rune-import:{row.InstanceId:N}:{row.Count}:{n}"));
                uint quality = 1 + BinaryPrimitives.ReadUInt32LittleEndian(seed) % 999_999_997;
                specialGrants.Add(LocalGiftSpecialRewards.Create(special, 0, now, quality));
            }
            summary.Add(new { row.InstanceId, row.Template.TemplateId, Migrated = take, Kind = special.Template.Kind });
            keyMaterial.Append(row.InstanceId.ToString("N")).Append(':').Append(row.Count).Append(':').Append(take).Append(';');
        }

        if (specialGrants.Count == 0) return (character, before);

        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(keyMaterial.ToString())))[..32].ToLowerInvariant();
        string key = $"legacy-rune-import:{digest}";
        string input = JsonSerializer.Serialize(new { Version, Character = character.Id, Items = summary });
        string result = JsonSerializer.Serialize(new { Migrated = totalMigrated });
        var nextCharacter = character with
        {
            Gameplay = LocalSpecialAssetsRules.PlanGrant(character.Gameplay, specialGrants.ToImmutable())
        };
        var nextAssets = LocalAssetMutations.PlanChange(account, before, debits.ToImmutable(), [], new(),
            new(key, input, result), nextCharacter, debitTime: now);
        return (nextCharacter, nextAssets);
    }
}
