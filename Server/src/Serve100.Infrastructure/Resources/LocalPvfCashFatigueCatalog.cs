using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// recoveryitem's flag1=1 is the native cs_eventtag_cn.img corner tag, not a currency.
// Payment and character-day limits come from their independent PVF tables.
internal static class LocalPvfCashFatigueCatalog
{
    internal static IEnumerable<LocalCashOffer> Prepare(CommerceResourceTexts resources,LocalPvfGiftBoxCatalog gifts)
    {
        string script=resources.Text("etc/(r)cerashop.etc"),block=CommerceResourceTexts.Block(script,"recoveryitem");
        if(string.IsNullOrWhiteSpace(block))yield break;
        var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(rows.Count>4096 || !string.IsNullOrWhiteSpace(block[consumed..]))
            throw new InvalidDataException("Cash fatigue row grammar is invalid");
        var restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy restrict item"));
        var ceraOnly=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy only cera"));
        var points=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy only cera point"));
        var discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"discount list"));
        var coupons=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_coupon.etc"),"coupon"));
        var bonuses=CommerceResourceTexts.Numbers(resources.Text("etc/chn_cerashop_multibonus.etc"));
        if(restrictions.Length%5!=0 || discounts.Length%2!=0 || coupons.Length%3!=0)
            throw new InvalidDataException("Cash fatigue supplemental policy grammar is invalid");
        var seen=new HashSet<uint>();
        foreach(Match row in rows)
        {
            uint Number(int group)=>uint.Parse(row.Groups[group].Value,NumberStyles.None,CultureInfo.InvariantCulture);
            uint commodity=Number(1),id=Number(2),price=Number(6);
            if(commodity is 0 or uint.MaxValue || !seen.Add(commodity))
                throw new InvalidDataException("Cash fatigue commodity is invalid or duplicated");
            if(id is 0 or uint.MaxValue || Number(3)!=1 || Number(4)!=0 || Number(5)!=0
                || price is 0 or >int.MaxValue || Number(7)!=1 || Number(8)!=0
                || !ceraOnly.Contains(id) || points.Contains(id) || bonuses.Contains(commodity)
                || Enumerable.Range(0,discounts.Length/2).Any(i=>discounts[i*2]==commodity)
                || Enumerable.Range(0,coupons.Length/3).Any(i=>coupons[i*3+2]==commodity))continue;
            var policies=Enumerable.Range(0,restrictions.Length/5).Where(i=>restrictions[i*5+1]==commodity).ToArray();
            if(policies.Length!=1)continue;
            int at=policies[0]*5;double restriction=restrictions[at];
            if(restriction is <=0 or >int.MaxValue || restriction!=Math.Truncate(restriction)
                || restrictions[at+2]!=1 || restrictions[at+3]!=1 || restrictions[at+4]!=0
                || Enumerable.Range(0,restrictions.Length/5).Count(i=>restrictions[i*5]==restriction)!=1)continue;
            try
            {
                string path=resources.Resolve("stackable",id),text=resources.Text(path);
                var source=LocalPvfGiftItemTemplates.Parse(id,false,text,resources.Hash(path));
                _=LocalFatigueItemResources.Parse(source,text);
                if(!source.PvfGiftItem || source.StackLimit!=1 || !source.DailyDeletion
                    || source.ResourceExpiration is not null || source.RelativeLifetimeSeconds!=0 || source.WeeklyDeletionDay is not null)
                    continue;
            }
            catch(InvalidDataException){continue;}
            // Only publish complete sources after all purchase and use contracts pass.
            gifts.Prepare([id]);
            yield return new(commodity,id,1,price){CharacterRestriction=(uint)restriction,CharacterDailyLimit=1};
        }
    }
}
