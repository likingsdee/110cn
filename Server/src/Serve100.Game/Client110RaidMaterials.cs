using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>110CN 希洛克、奥兹玛的每人每阶段奖励。数量是最终值，沿用原通关资格和冻结随机源。</summary>
public sealed class Client110RaidMaterials
{
    public const string GoldChannel = "party_gold", BaseChannel = "party_base";
    public const uint Selector = 499911253, Stone = 3341, Breath = 10334653, Memory = 10338508, Seal = 10336285;
    public bool FusionRewards {get;}
    public const string GuideVersion = "110CN-raid-guide-v1";
    public string Version => FusionRewards ? "110CN-raid-fusion-v3" : "110CN-raid-stones-v2";
    public const uint Petal = 10316031, BoundPetal = 10316032, CrystalPetal = 490018223,
        Mind = 490021192, BoundMind = 490021193, OneLock = 10342929, ThreeLock = 10342931, MistPart = 10344903;
    private readonly ImmutableDictionary<uint, LocalItemTemplate> _templates;

    public Client110RaidMaterials(Func<uint, LocalItemTemplate?> resolve, bool fusionRewards = true)
    {
        FusionRewards = fusionRewards;
        uint[] ids = fusionRewards ? [Petal, Mind, MistPart, Selector, Breath, Memory, Seal, Stone] : [OneLock, ThreeLock, MistPart];
        _templates = ids.ToImmutableDictionary(id => id, id =>
        {
            var item = resolve(id);
            if (item is not { Kind: LocalItemKind.Stackable } || item.TemplateId != id || !LocalItemRules.ValidTemplate(item)
                || LocalDungeonDropRules.HasLifetime(item))
                throw new InvalidDataException($"Invalid 110CN raid material {id}");
            return item;
        });
    }

    // Preserve both ordinary and account-bound material rolls with their original native weights.
    // Old equipment/cards in the same booster do not enter the new grant.
    public ImmutableArray<LocalGiftBoxReward> DrawMaterials(byte raid, LocalRaidMode mode, byte stage, int chaos,
        LocalRaidRewardMember member, LocalGiftBoxDefinition definition, DateTimeOffset now, Func<ulong, ulong> next)
    {
        var drops = LocalGiftBoxRules.DrawRaidRewards(member, definition, now, next);
        if (FusionRewards && mode == LocalRaidMode.Guide && raid is 6 or 7)
        {
            // One ordinary material per phase. The final card also gives 1–3 bound
            // materials. Preserve unrelated native rolls, including old gear.
            uint ordinary = raid == 6 ? Petal : Mind, bound = raid == 6 ? BoundPetal : BoundMind;
            if (stage > 1 || drops.Count(r => r.TemplateId == ordinary) != 1 ||
                drops.Count(r => r.TemplateId == bound) != 1)
                throw new InvalidDataException("Unexpected guide material pool");
            var guide = ImmutableArray.CreateBuilder<LocalGiftBoxReward>();
            foreach (var item in drops)
            {
                if (item.TemplateId == ordinary) guide.Add(item with { Count = 1 });
                else if (item.TemplateId != bound) guide.Add(item);
                else if (stage == 1) guide.Add(item with { Count = checked(1u + (uint)next(3)) });
            }
            return guide.ToImmutable();
        }
        var materials = drops.Where(r => (raid, mode) switch
        {
            (6, LocalRaidMode.Normal or LocalRaidMode.Hard) => r.TemplateId is Petal or BoundPetal
                || !FusionRewards && mode == LocalRaidMode.Hard && r.TemplateId == CrystalPetal,
            (7, LocalRaidMode.Normal) => r.TemplateId is Mind or BoundMind,
            _ => false
        }).ToImmutableArray();
        if (materials.IsEmpty)
            throw new InvalidDataException("Missing 110CN raid material roll");
        if (!FusionRewards || stage != 1) return materials;
        uint extra = Tier(raid,mode,chaos).Extra;
        if (extra == 0) return materials;
        uint currency = raid == 6 ? Petal : Mind;
        // Keep bound rolls separate. Only increase the ordinary material on the final personal card.
        for (int i = 0; i < materials.Length; i++)
            if (materials[i].TemplateId == currency)
                return materials.SetItem(i, materials[i] with { Count = checked(materials[i].Count + extra) });
        return materials.Add(Reward(currency, extra));
    }

    private LocalGiftBoxReward Reward(uint id, uint count) => new(id, count, _templates[id]);

    private readonly record struct Bracket(uint Extra, uint Parts, int Draws, bool Choice, bool HighGold);
    private static Bracket Tier(byte raid, LocalRaidMode mode, int chaos) => (raid,mode,Math.Clamp(chaos,0,3)) switch
    {
        (6,LocalRaidMode.Normal,_) => new(5,3,3,false,false),
        (6,LocalRaidMode.Hard,_)   => new(15,5,4,true,true),
        (7,LocalRaidMode.Normal,0) => new(0,2,2,false,false),
        (7,LocalRaidMode.Normal,1) => new(4,3,3,false,false),
        (7,LocalRaidMode.Normal,2) => new(8,4,4,false,true),
        (7,LocalRaidMode.Normal,3) => new(12,5,4,true,true),
        _ => throw new InvalidDataException("Unsupported raid material source")
    };

    // Called once per qualified final-phase member. The existing frozen random stream is replayable.
    // Put the bonus first and keep it separate even if the same item is also guaranteed.
    public ImmutableArray<LocalGiftBoxReward> DrawCards(byte raid, LocalRaidMode mode, int chaos,
        Func<ulong, ulong> next, out bool gold)
    {
        var tier = Tier(raid,mode,chaos);
        gold = false;
        if (!FusionRewards) return [LegacyCard(raid,mode,chaos,next)];
        var cards = ImmutableArray.CreateBuilder<LocalGiftBoxReward>();
        ulong roll = next(100);
        if (roll < (tier.HighGold ? 10UL : 5UL)) cards.Add(Reward(MistPart,5));
        else if (roll < (tier.HighGold ? 15UL : 8UL)) cards.Add(Reward(Selector,6));
        else if (roll < (tier.HighGold ? 18UL : 10UL)) cards.Add(Reward(Stone,100));
        gold = cards.Count != 0;
        cards.Add(Reward(MistPart,tier.Parts));
        if (tier.Choice) cards.Add(Reward(Selector,1));
        // Independent equal-weight draws, coalesced only after rolling so repeated materials retain their quantity.
        Span<uint> counts = stackalloc uint[3];
        counts.Clear();
        for (int i=0; i<tier.Draws; i++) counts[checked((int)next(3))]++;
        if (counts[0]>0) cards.Add(Reward(Breath,40*counts[0]));
        if (counts[1]>0) cards.Add(Reward(Memory,30*counts[1]));
        if (counts[2]>0) cards.Add(Reward(Seal,38*counts[2]));
        return cards.ToImmutable();
    }

    // The unmodified 110 resource pack lacks the selector and keeps its own published reward identity.
    private LocalGiftBoxReward LegacyCard(byte raid, LocalRaidMode mode, int chaos, Func<ulong, ulong> next)
    {
        bool hard = mode == LocalRaidMode.Hard;
        int tier = Math.Clamp(chaos, 0, 3);
        LocalGiftBoxReward Give(uint id, int count) => Reward(id, checked((uint)count));
        return raid switch
        {
            6 => next(100) < (hard ? 35UL : 20UL)
                ? Give(ThreeLock, 1) : Give(OneLock, hard ? 3 : 2),
            7 => Give(MistPart, (tier == 3 ? 2 : 1) + (next(100) < (ulong)(20 + 10 * tier) ? 1 : 0)),
            _ => throw new InvalidDataException("Unknown 110CN raid material channel")
        };
    }
}
