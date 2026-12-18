using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalSkillStyleCatalog
{
    internal static ImmutableArray<LocalCashOffer> Prepare(CommerceResourceTexts resources)
    {
        string shop=resources.Text("etc/(r)cerashop.etc");
        var rows=Regex.Matches(CommerceResourceTexts.Block(shop,"item etc"),
            @"(?<!\d)100494\s+821\s+1\s+0\s+0\s+5800\s+`[^`]*`\s+0\s+0(?=\s|$)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(rows.Count==0)return [];
        if(rows.Count!=1)throw new InvalidDataException("Duplicate skill style product");
        string path=resources.Resolve("stackable",LocalSkillStyles.TemplateId);
        string sourceHash=resources.BudgetPolicy.IsClient110?LocalSkillStyles.Client110SourceHash:LocalSkillStyles.SourceHash;
        if(path!="stackable/cash/skilltree_plusitem.stk"||resources.Hash(path)!=sourceHash)
            throw new InvalidDataException("Skill style source differs from the matched client service");
        if(!CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"not stackable buy")).Contains(LocalSkillStyles.Commodity))
            throw new InvalidDataException("Skill style nonstackable acquisition qualification is absent");
        foreach(string tag in new[]{"buy restrict item","discount list","specific product mileage","return user buy restrict code"})
            if(CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,tag)).Contains(LocalSkillStyles.Commodity))
                throw new InvalidDataException("Skill style product has unsupported supplemental policy");
        if(new[]{"buy only cera point","buy only cera"}.Any(tag=>CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,tag)).Contains(LocalSkillStyles.TemplateId))
            ||CommerceResourceTexts.Numbers(resources.Text("etc/chn_cerashop_multibonus.etc")).Contains(LocalSkillStyles.Commodity)
            ||CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_coupon.etc"),"coupon")).Contains(LocalSkillStyles.Commodity))
            throw new InvalidDataException("Skill style coupon, bonus or alternate payment is unsupported");
        return [new(LocalSkillStyles.Commodity,LocalSkillStyles.TemplateId,1,LocalSkillStyles.Cera){SkillStyle=new(sourceHash)}];
    }
}
