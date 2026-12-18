using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Prepared farming identities; challenge entries are separate resources,
/// not aliases of the ordinary daily special-card entitlement.</summary>
public static class LocalFarmingDungeonRules
{
    // The PVF challenge branches all carry [enter limit anti evil] = 9885.
    // Ordinary farming entries intentionally have no server-side fame gate.
    public const long ChallengeFameRequirement=9885;
    public static ImmutableArray<uint> OrdinaryIds {get;}=[100000002,100000176,100000177,100000178,100000179,100000180,100000181];
    public static ImmutableArray<uint> ChallengeIds {get;}=[100000214,100000212,100000215,100000199,100000209,100000210,100000211];
    public static bool Supported(uint id)=>OrdinaryIds.Contains(id)||ChallengeIds.Contains(id);
    public static bool Challenge(uint id)=>ChallengeIds.Contains(id);
    public static int Gate(uint id)=>Supported(id)?id is 100000002 or 100000214?183:184
        :throw new InvalidDataException("Unknown farming dungeon identity");

    public static long Fame(LocalCharacter character)
    {
        if(character.Stats.Values.TryGetValue("fame",out long stored))
            return Math.Max(0,stored);
        if(character.Level<100)return 0;

        // Existing saves use this compatibility estimate, not a reconstructed
        // native fame formula. Reinforcement already stores either ordinary
        // reinforcement or amplification level. AmplificationValue is the
        // identified base stat amount, not another upgrade level or fame award.
        var worn=character.Worn.Where(LocalItemRules.WearSlot).ToArray();
        return worn.Sum(item=>item.Template.MinimumLevel>=100?650L:0)
            +worn.Sum(item=>(long)item.Attributes.Reinforcement*40
                +(long)item.Attributes.Forge*40);
    }

    public static bool ChallengeFameEligible(LocalCharacter character,int collectionFame=0)
        =>Fame(character)>=ChallengeFameRequirement-collectionFame;
}
