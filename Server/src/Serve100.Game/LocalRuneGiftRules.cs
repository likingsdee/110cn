using System.Collections.Immutable;
using System.Numerics;

namespace Serve100.Game;

public static class LocalRuneGiftRules
{
    // Server lottery policy: preserve the prepared own-class probability and
    // rarity weights exactly; choose uniformly within each resulting cohort.
    public static ImmutableArray<LocalGiftBoxRandomPool> Pools(LocalCharacter character,LocalRuneRandomBoxDefinition definition)
    {
        if(definition.OwnClassChance>10000 || definition.Rarities.IsDefaultOrEmpty || definition.Candidates.IsDefaultOrEmpty
            || definition.Rarities.Select(r=>r.Rarity).Distinct().Count()!=definition.Rarities.Length
            || definition.Rarities.All(r=>r.Weight==0))
            throw new InvalidDataException("Rune gift lottery configuration is incomplete");
        var groups=new List<(uint Weight,uint Chance,LocalRuneGiftCandidate[] Items)>();
        bool unadvanced=character.Job is not (9 or 10) && (character.Gameplay.Progression.GrowType&15)==0;
        foreach(var rarity in definition.Rarities.Where(r=>r.Weight>0))
        {
            var candidates=definition.Candidates.Where(c=>c.Group==definition.Group && c.Rarity==rarity.Rarity).ToArray();
            if(unadvanced)
            {
                if(candidates.Length==0)throw new InvalidDataException("Rune gift rarity has no complete candidates");
                groups.Add((rarity.Weight,10000,candidates));continue;
            }
            bool Own(LocalRuneGiftCandidate c)=>c.Job==character.Job && c.GrowType==(character.Gameplay.Progression.GrowType&15);
            foreach(bool own in new[]{true,false})
            {
                uint chance=own?definition.OwnClassChance:10000-definition.OwnClassChance;
                if(chance==0)continue;
                var items=candidates.Where(c=>Own(c)==own).ToArray();
                if(items.Length==0)throw new InvalidDataException("Rune gift has no complete candidates for the character class and rarity");
                groups.Add((rarity.Weight,chance,items));
            }
        }
        BigInteger scale=BigInteger.One;
        foreach(var group in groups)
            scale=scale/BigInteger.GreatestCommonDivisor(scale,group.Items.Length)*group.Items.Length;
        BigInteger total=groups.Aggregate(BigInteger.Zero,(sum,g)=>sum+(BigInteger)g.Weight*g.Chance*scale);
        if(total<=0 || total>long.MaxValue)throw new InvalidDataException("Rune gift lottery exceeds its exact weight budget");
        ulong denominator=(ulong)scale;
        var entries=ImmutableArray.CreateBuilder<LocalGiftBoxRandomEntry>();
        foreach(var group in groups)
        {
            ulong weight=checked((ulong)group.Weight*group.Chance*(denominator/(ulong)group.Items.Length));
            foreach(var candidate in group.Items)
                entries.Add(new(weight,new(candidate.TemplateId,1,null)
                    {SpecialProduct=candidate.Product,AttachType=candidate.Product.AttachType}));
        }
        return [new(1,entries.ToImmutable())];
    }
}
