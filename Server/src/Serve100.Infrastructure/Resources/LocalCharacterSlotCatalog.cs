using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalCharacterSlotCatalog
{
    internal static ImmutableArray<LocalCashOffer> Prepare(CommerceResourceTexts resources)
    {
        string shop=resources.Text("etc/(r)cerashop.etc");
        var rows=Regex.Matches(CommerceResourceTexts.Block(shop,"item etc"),
            @"(?<!\d)103660\s+2660239\s+1\s+0\s+0\s+2900\s+`[^`]*`\s+0\s+0(?=\s|$)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(rows.Count==0)return [];
        if(rows.Count!=1)throw new InvalidDataException("Duplicate character slot product");
        string path=resources.Resolve("stackable",LocalCharacterSlots.TemplateId);
        string sourceHash=resources.BudgetPolicy.IsClient110?LocalCharacterSlots.Client110SourceHash:LocalCharacterSlots.SourceHash;
        if(path!="stackable/cash/character_slotkit.stk"||resources.Hash(path)!=sourceHash)
            throw new InvalidDataException("Character slot source differs from the matched native service");
        foreach(string tag in new[]{"buy restrict item","discount list","specific product mileage","return user buy restrict code"})
            if(CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,tag)).Contains(LocalCharacterSlots.Commodity))
                throw new InvalidDataException("Character slot product has unsupported supplemental policy");
        if(new[]{"buy only cera point","buy only cera"}.Any(tag=>CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,tag)).Contains(LocalCharacterSlots.TemplateId))
            ||CommerceResourceTexts.Numbers(resources.Text("etc/chn_cerashop_multibonus.etc")).Contains(LocalCharacterSlots.Commodity)
            ||CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_coupon.etc"),"coupon")).Contains(LocalCharacterSlots.Commodity))
            throw new InvalidDataException("Character slot coupon bonus or alternate payment is unsupported");
        return [new(LocalCharacterSlots.Commodity,LocalCharacterSlots.TemplateId,1,LocalCharacterSlots.Cera)
            {CharacterSlot=new(sourceHash)}];
    }
}
