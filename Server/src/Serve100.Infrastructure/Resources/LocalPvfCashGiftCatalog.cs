using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Native5ABCB3F ->5ABD5E0(kind28) ->5ABD792 shares recoveryitem's nine-field row.
// Only ordinary CERA rows with a complete gift acquisition and account-week policy are admitted.
internal static class LocalPvfCashGiftCatalog
{
    internal static IEnumerable<LocalCashOffer> Prepare(CommerceResourceTexts resources,LocalPvfGiftBoxCatalog gifts)
    {
        string script=resources.Text("etc/(r)cerashop.etc"),block=CommerceResourceTexts.Block(script,"item event second category");
        if(string.IsNullOrWhiteSpace(block))yield break;
        var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(rows.Count>4096 || !string.IsNullOrWhiteSpace(block[consumed..]))
            throw new InvalidDataException("Cash gift catalog row grammar is invalid");
        var restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy restrict item"));
        var discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"discount list"));
        var points=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy only cera point"));
        var coupons=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_coupon.etc"),"coupon"));
        var bonuses=CommerceResourceTexts.Numbers(resources.Text("etc/chn_cerashop_multibonus.etc"));
        if(restrictions.Length%5!=0 || discounts.Length%2!=0 || coupons.Length%3!=0)
            throw new InvalidDataException("Cash gift supplemental policy grammar is invalid");
        var qualification=new LocalPvfGiftBoxCatalog(resources);
        var seen=new HashSet<uint>();
        foreach(Match row in rows)
        {
            uint Number(int group)=>uint.Parse(row.Groups[group].Value,NumberStyles.None,CultureInfo.InvariantCulture);
            uint commodity=Number(1),id=Number(2),count=Number(3),price=Number(6);
            if(commodity is 0 or uint.MaxValue || !seen.Add(commodity))
                throw new InvalidDataException("Cash gift commodity identity is invalid or duplicated");
            if(id is 0 or uint.MaxValue || count is 0 or >ushort.MaxValue || price is 0 or >int.MaxValue
                || Number(4)!=0 || Number(5)!=0 || Number(7)>1 || Number(8)!=0
                || points.Contains(id) || bonuses.Contains(commodity)
                || Enumerable.Range(0,discounts.Length/2).Any(i=>discounts[i*2]==commodity)
                || Enumerable.Range(0,coupons.Length/3).Any(i=>coupons[i*3+2]==commodity))continue;
            var policies=Enumerable.Range(0,restrictions.Length/5).Where(i=>restrictions[i*5+1]==commodity).ToArray();
            if(policies.Length!=1)continue;
            int at=policies[0]*5;double restriction=restrictions[at],limit=restrictions[at+3];
            if(restriction is <=0 or >int.MaxValue || restriction!=Math.Truncate(restriction)
                || restrictions[at+2]!=101 || restrictions[at+4]!=1
                || limit is <=0 or >byte.MaxValue || limit!=Math.Truncate(limit)
                || Enumerable.Range(0,restrictions.Length/5).Count(i=>restrictions[i*5]==restriction)!=1)continue;
            qualification.Prepare([id]);
            var gift=qualification.Get(id);
            if(gift is null || !Complete(gift))continue;
            // Rejected candidates must not publish unrelated dependencies into the live template roots.
            gifts.Prepare([id]);
            yield return new(commodity,id,count,price){AccountRestriction=(uint)restriction,AccountLimit=(uint)limit};
        }
    }

    private static bool Complete(LocalGiftBoxDefinition gift)
    {
        // Checkout grants the intact source. Opening remains a separate transaction with
        // all reward/material/use qualifications, including unavailable nested rewards.
        return gift.Template is {Kind:LocalItemKind.Stackable,PvfGiftItem:true,CashPackage:false}
            && LocalItemRules.ValidTemplate(gift.Template);
    }
}
