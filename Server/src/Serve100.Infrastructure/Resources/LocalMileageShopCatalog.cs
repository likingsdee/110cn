using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record LocalMileageShopDefinition(uint PurchaseSourceLimit,ImmutableArray<LocalCashOffer> Offers);
public static class LocalMileageShopCatalog
{
    public static LocalMileageShopDefinition Parse(string text,Func<uint,LocalItemTemplate> template,bool isClient110=false)
    {
        if(isClient110)return ParseClient110(text,template);
        var allowed=new HashSet<string>(StringComparer.Ordinal){"avatar","item event","premium","purchasing limit","item","item second","max gift count","not stackable buy","recommended avatar list","category event tag","immediately adaptive product","buy restrict item","btn control","limit mileage by cash"};
        var fields=Regex.Matches(text,@"(?m)^\[([^\]\r\n]+)\][ \t]*\r?$",RegexOptions.CultureInvariant);
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(Match field in fields)
        {
            string name=field.Groups[1].Value;
            if(name.StartsWith('/'))continue;
            if(!allowed.Contains(name)||!seen.Add(name))throw new InvalidDataException("Mileage shop field is unknown or duplicated");
        }
        string Block(string name)=>CommerceResourceTexts.Block(text,name);
        uint[] Integers(string name,int width)
        {
            string value=Block(name);var tokens=Regex.Matches(value,@"\G\s*(\d+)",RegexOptions.CultureInvariant);
            int consumed=tokens.Count==0?0:tokens[^1].Index+tokens[^1].Length;
            if(!string.IsNullOrWhiteSpace(value[consumed..])||tokens.Count%width!=0)throw new InvalidDataException("Mileage shop integer grammar is invalid: "+name);
            return tokens.Select(token=>uint.TryParse(token.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint result)?result:throw new InvalidDataException("Mileage shop integer exceeds range")).ToArray();
        }
        foreach(string empty in new[]{"avatar","item event","premium"})if(!string.IsNullOrWhiteSpace(Block(empty)))throw new InvalidDataException("Mileage special product is unsupported");
        uint[] limit=Integers("limit mileage by cash",1);
        if(limit.Length!=1||limit[0] is 0 or >int.MaxValue)throw new InvalidDataException("Mileage purchase source cap is invalid");
        var annual=new Dictionary<uint,uint>();uint[] quota=Integers("purchasing limit",6);
        for(int i=0;i<quota.Length;i+=6)
        {
            // Explicit server rule for the restored 2021 campaign: these five native total limits are annual account limits.
            uint expected=quota[i] switch{1000258 or 1000259=>1,1000260 or 1000261 or 1000262=>2,_=>0};
            if(expected==0||quota[i+1]!=expected||quota.Skip(i+2).Take(4).Any(n=>n!=0)||!annual.TryAdd(quota[i],expected))throw new InvalidDataException("Mileage annual quota is unsupported");
        }
        var periodic=new Dictionary<uint,(uint Code,uint Limit,LocalCashPurchasePeriod Period)>();var codes=new HashSet<uint>();uint[] restrictions=Integers("buy restrict item",5);
        for(int i=0;i<restrictions.Length;i+=5)
        {
            uint code=restrictions[i],sku=restrictions[i+1],period=restrictions[i+2],count=restrictions[i+3];
            if(code is 0 or >int.MaxValue||!codes.Add(code)||period is not(1 or 101)||count is 0 or >byte.MaxValue||restrictions[i+4]!=1||annual.ContainsKey(sku)
                ||!periodic.TryAdd(sku,(code,count,period==1?LocalCashPurchasePeriod.Daily:LocalCashPurchasePeriod.Weekly)))throw new InvalidDataException("Mileage periodic account quota is unsupported");
        }
        var offers=ImmutableArray.CreateBuilder<LocalCashOffer>();var skus=new HashSet<uint>();
        foreach(string name in new[]{"item","item second"})
        {
            string block=Block(name);var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",RegexOptions.CultureInvariant);
            int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
            if(!string.IsNullOrWhiteSpace(block[consumed..]))throw new InvalidDataException("Mileage product row grammar is invalid");
            foreach(Match row in rows)
            {
                uint N(int at)=>uint.TryParse(row.Groups[at].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)?value:throw new InvalidDataException("Mileage product integer exceeds range");
                uint sku=N(1),id=N(2),count=N(3),price=N(5);
                if(sku is 0 or >0xFFFFFFF||!skus.Add(sku)||id is 0 or >int.MaxValue||count is 0 or >ushort.MaxValue||price>int.MaxValue||N(4)!=0||N(6)!=0||N(7) is not(2 or 101)||N(8)!=0)
                    throw new InvalidDataException("Mileage product payment is unsupported");
                var item=template(id);
                if(!LocalItemRules.ValidTemplate(item)||item.Kind!=LocalItemKind.Stackable||item.CashPackage
                    ||(!item.PvfGiftItem&&!LocalFixedExpirationPolicy.DisableFixedExpirations))
                    throw new InvalidDataException("Mileage product lacks a complete ordinary acquisition template");
                var offer=new LocalCashOffer(sku,id,count,0){MileageOnly=true,MileagePrice=price};
                if(annual.TryGetValue(sku,out uint total))offer=offer with{AccountRestriction=LocalMileagePurchaseRules.Counter(sku),AccountLimit=total,AccountPeriod=LocalCashPurchasePeriod.Lifetime};
                if(periodic.TryGetValue(sku,out var policy))offer=offer with{AccountRestriction=policy.Code,AccountLimit=policy.Limit,AccountPeriod=policy.Period};
                if(price==0&&offer.AccountRestriction==0)throw new InvalidDataException("Free mileage product has no account quota");
                offers.Add(offer);
            }
        }
        if(offers.Count==0||annual.Keys.Concat(periodic.Keys).Any(sku=>!skus.Contains(sku)))throw new InvalidDataException("Mileage restriction has no product");
        uint[] buttons=Integers("btn control",4);var buttonSkus=new HashSet<uint>();
        for(int i=0;i<buttons.Length;i+=4)if(!skus.Contains(buttons[i])||!buttonSkus.Add(buttons[i])||buttons[i+1]!=0||buttons[i+2]!=1||buttons[i+3]!=0)throw new InvalidDataException("Mileage button policy is unsupported");
        foreach(string policy in new[]{"not stackable buy","immediately adaptive product"})
            if(Integers(policy,1).Any(id=>skus.Contains(id)||offers.Any(o=>o.TemplateId==id)))throw new InvalidDataException("Mileage product supplemental policy is unsupported");
        uint[] category=Integers("category event tag",1);if(category.Any(n=>n!=0)||category.Length is not(0 or 4))throw new InvalidDataException("Mileage category event policy is unsupported");
        uint[] gift=Integers("max gift count",1);if(gift.Length>1||gift.Any(n=>n!=10))throw new InvalidDataException("Mileage gift policy is unsupported");
        _=Integers("recommended avatar list",1);
        return new(limit[0],offers.ToImmutable());
    }

    private static LocalMileageShopDefinition ParseClient110(string text,Func<uint,LocalItemTemplate> template)
    {
        string Block(string name)=>CommerceResourceTexts.Block(text,name);
        uint[] Integers(string name,int width)
        {
            string value=Block(name);var tokens=Regex.Matches(value,@"\G\s*(\d+)",RegexOptions.CultureInvariant);
            int consumed=tokens.Count==0?0:tokens[^1].Index+tokens[^1].Length;
            if(!string.IsNullOrWhiteSpace(value[consumed..])||tokens.Count%width!=0)throw new InvalidDataException("Mileage shop integer grammar is invalid: "+name);
            return tokens.Select(token=>uint.TryParse(token.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint result)?result:throw new InvalidDataException("Mileage shop integer exceeds range")).ToArray();
        }
        uint[] limit=Integers("limit mileage by cash",1);
        if(limit.Length!=1||limit[0] is 0 or >int.MaxValue)throw new InvalidDataException("Mileage purchase source cap is invalid");
        var annual=new Dictionary<uint,uint>();uint[] quota=Integers("purchasing limit",6);
        for(int i=0;i<quota.Length;i+=6)
        {
            uint sku=quota[i],total=quota[i+1];
            if(sku is >0 and <=0xFFFFFFF&&total is >0 and <=byte.MaxValue)annual.TryAdd(sku,total);
        }
        var periodic=new Dictionary<uint,(uint Code,uint Limit,LocalCashPurchasePeriod Period)>();var codes=new HashSet<uint>();uint[] restrictions=Integers("buy restrict item",5);
        for(int i=0;i<restrictions.Length;i+=5)
        {
            uint code=restrictions[i],sku=restrictions[i+1],period=restrictions[i+2],count=restrictions[i+3];
            if(code is 0 or >int.MaxValue||!codes.Add(code)||period is not (1 or 101)||count is 0 or >byte.MaxValue||restrictions[i+4]!=1||annual.ContainsKey(sku))continue;
            periodic.TryAdd(sku,(code,count,period==1?LocalCashPurchasePeriod.Daily:LocalCashPurchasePeriod.Weekly));
        }
        var offers=ImmutableArray.CreateBuilder<LocalCashOffer>();var skus=new HashSet<uint>();
        foreach(string name in new[]{"item","item second"})
        {
            string block=Block(name);
            if(string.IsNullOrWhiteSpace(block))continue;
            var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",RegexOptions.CultureInvariant);
            foreach(Match row in rows)
            {
                if(!uint.TryParse(row.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint sku)
                    ||!uint.TryParse(row.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)
                    ||!uint.TryParse(row.Groups[3].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint count)
                    ||!uint.TryParse(row.Groups[5].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint price)
                    ||sku is 0 or >0xFFFFFFF||!skus.Add(sku)||id is 0 or >int.MaxValue||count is 0 or >ushort.MaxValue||price>int.MaxValue)continue;
                LocalItemTemplate item;
                try{item=template(id);}catch(InvalidDataException){continue;}
                if(!LocalItemRules.ValidTemplate(item)||item.Kind!=LocalItemKind.Stackable||item.CashPackage)continue;
                var offer=new LocalCashOffer(sku,id,count,0){MileageOnly=true,MileagePrice=price};
                if(annual.TryGetValue(sku,out uint total))offer=offer with{AccountRestriction=LocalMileagePurchaseRules.Counter(sku),AccountLimit=total,AccountPeriod=LocalCashPurchasePeriod.Lifetime};
                else if(periodic.TryGetValue(sku,out var policy))offer=offer with{AccountRestriction=policy.Code,AccountLimit=policy.Limit,AccountPeriod=policy.Period};
                if(price==0&&offer.AccountRestriction==0)continue;
                offers.Add(offer);
            }
        }
        return new(limit[0],offers.ToImmutable());
    }
}
