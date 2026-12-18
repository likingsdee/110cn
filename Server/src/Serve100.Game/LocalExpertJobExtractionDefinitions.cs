using System.Collections.Immutable;
namespace Serve100.Game;

public sealed record LocalExpertJobExtractor(uint TemplateId,byte Job,byte RequiredLevel,uint MinimumExperience,uint MaximumExperience);
public sealed record LocalExpertJobExtractionRow(uint Tool,byte Rarity,byte State,uint ItemId,decimal Multiplier,uint AdditionalGroup,uint BigWinGroup,byte BigWinPercent);
public sealed record LocalExpertJobExtractionRules(byte Job,uint BaseConstant,ImmutableArray<LocalExpertJobExtractionRow> Rows,
    ImmutableArray<LocalExpertJobDisassemblyPool> Additional,ImmutableArray<LocalExpertJobDisassemblyPool> BigWin);
public sealed record LocalExpertJobExtractionQuote(ImmutableArray<LocalExpertJobMaterial> Materials,uint Experience);
public interface ILocalExpertJobExtractionCatalog
{
    LocalExpertJobExtractor? FindExtractor(uint template);
    LocalExpertJobExtractionQuote? QuoteExtraction(byte job,uint tool,uint equipment,uint saleGold,byte equipmentState,Random random);
}
