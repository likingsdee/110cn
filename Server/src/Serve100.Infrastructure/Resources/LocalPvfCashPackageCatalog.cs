using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalPvfCashPackageCatalog
{
    internal static IEnumerable<LocalCashOffer> Prepare(CommerceResourceTexts resources)
    {
        string script=resources.Text("etc/(r)cerashop.etc"),block=CommerceResourceTexts.Block(script,"package");
        if(string.IsNullOrWhiteSpace(block))yield break;
        var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)\s+(-?\d+)\s+(-?\d+)\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(rows.Count>4096 || !string.IsNullOrWhiteSpace(block[consumed..]))throw new InvalidDataException("Cash package catalog grammar is invalid");
        var coupons=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_coupon.etc"),"coupon"));
        var restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy restrict item"));
        var discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"discount list"));
        var bonus=CommerceResourceTexts.Numbers(resources.Text("etc/chn_cerashop_multibonus.etc"));
        if(coupons.Length%3!=0 || restrictions.Length%5!=0 || discounts.Length%2!=0)
            throw new InvalidDataException("Cash package supplemental policy grammar is invalid");
        var seen=new HashSet<uint>();
        foreach(Match row in rows)
        {
            uint Number(int i)=>uint.Parse(row.Groups[i].Value,NumberStyles.None,CultureInfo.InvariantCulture);
            uint commodity=Number(1),id=Number(2),price=Number(5);
            if(!seen.Add(commodity))throw new InvalidDataException("Cash package commodity is duplicated");
            if(Number(3)!=0 || Number(4)!=0 || price is 0 or >int.MaxValue || Number(6)!=2
                || Number(7)!=0 && !(commodity==106035 && id==490709681 && Number(7)==70424)
                || row.Groups[8].Value!="-1" || row.Groups[9].Value!="-1" || Number(10)!=255
                || Enumerable.Range(0,coupons.Length/3).Any(i=>coupons[i*3+2]==commodity)
                || Enumerable.Range(0,discounts.Length/2).Any(i=>discounts[i*2]==commodity)
                || CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy only cera point")).Contains(id)
                || bonus.Contains(commodity))continue;
            uint restriction=0,limit=0;var period=LocalCashPurchasePeriod.Weekly;bool supported=true;
            foreach(int i in Enumerable.Range(0,restrictions.Length/5).Where(i=>restrictions[i*5+1]==commodity))
            {
                // Native type101 is weekly and type0 is account-once; the last field selects the account owner.
                // Other periodic/event policies remain unavailable until their reset owner exists.
                if(commodity==106036 && id==490709749 && restrictions[i*5]==310 && restrictions[i*5+2]==101
                    && restrictions[i*5+3]==1 && restrictions[i*5+4]==1 && restriction==0)
                {
                    restriction=310;limit=1;period=LocalCashPurchasePeriod.Weekly;
                }
                else if(commodity==106035 && id==490709681 && restrictions[i*5]==309 && restrictions[i*5+2]==0
                    && restrictions[i*5+3]==1 && restrictions[i*5+4]==1 && restriction==0
                    && Enumerable.Range(0,restrictions.Length/5).Count(j=>restrictions[j*5]==309)==1)
                {
                    restriction=309;limit=1;period=LocalCashPurchasePeriod.Lifetime;
                }
                else{supported=false;break;}
            }
            if(!supported || commodity==106035 && restriction!=309)continue;
            LocalCashOffer offer;
            try
            {
                string path=resources.Resolve("stackable",id);
                _=LocalPvfCashPackageTemplates.Parse(id,resources.Text(path),resources.Hash(path));
                offer=new(commodity,id,1,price){AccountRestriction=restriction,AccountLimit=limit,AccountPeriod=period};
            }
            catch(InvalidDataException){continue;}
            yield return offer;
        }
    }
}
