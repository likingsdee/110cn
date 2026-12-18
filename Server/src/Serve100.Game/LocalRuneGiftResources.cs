using System.Collections.Immutable;

namespace Serve100.Game;

// Frozen resource facts. Group1 is Pandemonium War; group2 is the exile family.
public sealed record LocalRuneTemplate(byte Job,byte GrowType,byte Rarity,byte Group,uint SkillIndex);
public sealed record LocalRuneRarityWeight(byte Rarity,uint Weight);
public sealed record LocalRuneGiftCandidate(uint TemplateId,byte Job,byte GrowType,byte Rarity,byte Group,
    uint SkillIndex,LocalGiftSpecialProduct Product);
public sealed record LocalRuneRandomBoxDefinition(LocalItemTemplate Source,byte Group,uint RuleIndex,uint OwnClassChance,
    ImmutableArray<LocalRuneRarityWeight> Rarities,ImmutableArray<LocalRuneGiftCandidate> Candidates);
