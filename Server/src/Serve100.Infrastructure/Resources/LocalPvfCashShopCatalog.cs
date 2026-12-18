using System.Globalization;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Native5AB9590 ->5ABC082/5ABD792: recoveryitem19 has nine fields.
// Account services, coupons, timed products and purchase limits need their
// own delivery owners; none may silently become an ordinary bag grant.
internal sealed class LocalPvfCashShopCatalog(CommerceResourceTexts resources)
{
    public sealed record Offer(uint Commodity, long Item, long Count, long Cera);
    private sealed record RecoveryRow(uint Commodity,long Item,long Count,long Reserved1,long Reserved2,long Cera,long Flag1,long Flag2);
    private ImmutableDictionary<uint,RecoveryRow>? _recovery;
    private double[]? _restrictions,_pointItems,_discounts,_bonuses;
    private ImmutableDictionary<uint,RecoveryRow> Recovery=>_recovery??=RecoveryRows(resources.Text("etc/(r)cerashop.etc"));
    public IEnumerable<uint> Commodities=>Recovery.Keys.Order();

    public Offer Resolve(LocalCharacter character, uint commodity)
    {
        string script = resources.Text("etc/(r)cerashop.etc");
        if(!Recovery.TryGetValue(commodity,out var row))throw new InvalidDataException("Cash commodity is not an ordinary recovery product");
        var offer = Ordinary(row);
        RejectSpecialRules(script, commodity, offer.Item);
        string definition = resources.Text(resources.Resolve("stackable", offer.Item));
        if (!Regex.IsMatch(CommerceResourceTexts.Section(definition, "stackable type"), @"^\s*`\[waste\]`\s+0\s*$"))
            throw new InvalidDataException("Cash product requires a special delivery owner");
        foreach (Match tag in Regex.Matches(definition, @"(?im)^\[([^/\]\r\n]+)\]\s*$"))
            if (Regex.IsMatch(tag.Groups[1].Value, @"(?i)action|cash|contract|package|purchase|buy|limit count|one a day|usable period|expiration|expiry"))
                throw new InvalidDataException("Cash product has unsupported service, expiry or purchase rules");
        long minimum = (long)CommerceResourceTexts.Number(definition, "minimum level", 1);
        if (character.Level < minimum || CommerceResourceTexts.Section(definition, "usable job").Trim() != "`[all]`")
            throw new InvalidDataException("Cash product does not permit the selected character");
        // Explicit per-product bonuses cannot disappear at checkout.
        if (HasBonus(commodity))
            throw new InvalidDataException("Cash product bonus delivery is not supported");
        return offer;
    }

    internal static Offer ParseRecovery(string script, uint commodity)
    {
        var rows=RecoveryRows(script);
        return rows.TryGetValue(commodity,out var row)?Ordinary(row):throw new InvalidDataException("Cash commodity is not an ordinary recovery product");
    }
    private static ImmutableDictionary<uint,RecoveryRow> RecoveryRows(string script,string section="recoveryitem")
    {
        string block = CommerceResourceTexts.Block(script.Replace("\r", ""), section);
        var rows = Regex.Matches(block, @"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed = rows.Count == 0 ? 0 : rows[^1].Index + rows[^1].Length;
        if (rows.Count is <1 or >4096 || !string.IsNullOrWhiteSpace(block[consumed..]))
            throw new InvalidDataException("Cash recovery catalog has an unsupported row grammar");
        var result=ImmutableDictionary.CreateBuilder<uint,RecoveryRow>();
        foreach(Match row in rows)
        {
            long raw= Integer(row,1);
            if(raw is <=0 or >uint.MaxValue || !result.TryAdd((uint)raw,new((uint)raw,Integer(row,2),Integer(row,3),Integer(row,4),Integer(row,5),Integer(row,6),Integer(row,7),Integer(row,8))))
                throw new InvalidDataException("Cash recovery catalog commodity identity is invalid or duplicated");
        }
        return result.ToImmutable();
    }
    public IEnumerable<LocalCashOffer> Coins()
    {
        string script=resources.Text("etc/(r)cerashop.etc");
        if(string.IsNullOrWhiteSpace(CommerceResourceTexts.Block(script,"coin")))yield break;
        string definition=resources.Text(resources.Resolve("stackable",1));
        if(CommerceResourceTexts.Section(definition,"stackable type").Trim()!="`[etc]` 0"
            || CommerceResourceTexts.Section(definition,"usable job").Trim()!="`[all]`"
            || CommerceResourceTexts.Section(definition,"attach type").Trim()!="`[trade delete]`")
            throw new InvalidDataException("Revival coin resource is not the native currency");
        foreach(var row in RecoveryRows(script,"coin").Values)
        {
            LocalCashOffer offer;
            try
            {
                var parsed=Ordinary(row);RejectSpecialRules(script,row.Commodity,parsed.Item,parsed.Cera);
                if(parsed.Item!=1 || HasBonus(row.Commodity))continue;
                offer=new(row.Commodity,1,(uint)parsed.Count,(uint)parsed.Cera){RevivalCoins=true};
            }
            catch(InvalidDataException){continue;}
            yield return offer;
        }
    }
    // 仅战争系列从道具页交付礼盒，其余成体仍在宠物页直购。
    public IEnumerable<LocalCashOffer> PetBoxes(LocalPvfGiftBoxCatalog gifts)
    {
        if(!resources.BudgetPolicy.IsClient110)yield break;
        string script=resources.Text("etc/(r)cerashop.etc");
        if(string.IsNullOrWhiteSpace(CommerceResourceTexts.Block(script,"item")))yield break;
        var rows=RecoveryRows(script,"item").Values.Where(r=>r.Commodity is 960163 or >=960572 and <=960613
            && r.Item==499950000L+r.Commodity-960000 && r.Count==1 && r.Cera==980
            && resources.TryResolve("stackable",r.Item)!=null && resources.TryResolve("equipment",r.Item)==null).ToArray();
        if(rows.Length==0)yield break;
        gifts.Prepare(rows.Select(r=>(uint)r.Item));
        foreach(var row in rows)
        {
            try{ _=Ordinary(row); RejectSpecialRules(script,row.Commodity,row.Item); }
            catch(InvalidDataException){continue;}
            if(HasBonus(row.Commodity) || gifts.Get((uint)row.Item) is not
                { Client110Verified:true, SelectionCount:0, Categories:[{ UnavailableReason:null, RequiredItems:[],
                    Rewards:[{ Count:1, UnavailableReason:null, TemplateId:var rewardId, SpecialProduct.Template.Kind:LocalSpecialItemKind.Pet }] }] }
                || rewardId != (row.Commodity==960163 ? 400990856u : 100330665u-(row.Commodity-960572u)))
                continue;
            yield return new(row.Commodity,(uint)row.Item,1,(uint)row.Cera);
        }
    }

    public IEnumerable<LocalCashOffer> Pets()
    {
        string script=resources.Text("etc/(r)cerashop.etc");
        if(string.IsNullOrWhiteSpace(CommerceResourceTexts.Block(script,"creature")))yield break;
        foreach(var row in RecoveryRows(script,"creature").Values)
        {
            LocalCashOffer offer;
            try
            {
                var parsed=Ordinary(row);RejectSpecialRules(script,row.Commodity,parsed.Item);
                if(parsed.Count!=1 || HasBonus(row.Commodity))continue;
                string? path=resources.TryResolve("equipment",parsed.Item);if(path is null)continue;
                string definition=resources.Text(path);
                if(CommerceResourceTexts.Section(definition,"equipment type").Trim()!="`[creature]` 0")continue;
                string sub=CommerceResourceTexts.Section(definition,"sub type").Trim();
                string attach=CommerceResourceTexts.Section(definition,"attach type").Trim();
                bool adult=resources.BudgetPolicy.IsClient110 && row.Commodity is >=960000 and <962000;
                if(adult)
                {
                    if(sub!="0" || attach!="`[trade]`" || parsed.Cera is not (980 or 2980)
                        || !uint.TryParse(CommerceResourceTexts.Section(definition,"creature species").Trim(),out var species)
                        || species==0 || resources.TryResolve("creature",species) is null)continue;
                }
                else if(sub!="1" || attach!="`[sealing trade]`")continue;
                var template=LocalPvfSpecialTemplates.Parse((uint)parsed.Item,definition,resources.Hash(path));
                offer=new(row.Commodity,template.TemplateId,1,(uint)parsed.Cera){PetTemplate=template};
            }
            catch(InvalidDataException){continue;}
            yield return offer;
        }
    }
    private static Offer Ordinary(RecoveryRow row)
    {
        long item = row.Item, count = row.Count, cera = row.Cera;
        if (item is <= 0 or > uint.MaxValue || count is <= 0 or > ushort.MaxValue || cera is <= 0 or > int.MaxValue
            || row.Reserved1!=0 || row.Reserved2!=0 || row.Flag1!=0 || row.Flag2!=0)
            throw new InvalidDataException("Cash commodity has unsupported currency, limits or delivery flags");
        return new(row.Commodity, item, count, cera);
    }

    private static long Integer(Match row, int group)
        => long.TryParse(row.Groups[group].Value,NumberStyles.None,CultureInfo.InvariantCulture,out long value)?value:throw new InvalidDataException("Cash recovery integer exceeds its supported range");

    private void RejectSpecialRules(string script, uint commodity, long item,long? coinPrice=null)
    {
        var restricted = _restrictions??=ReadRuleRows(script,"buy restrict item",5,"Cash purchase restriction grammar is unsupported");
        if (Enumerable.Range(0, restricted.Length / 5).Any(i => restricted[i * 5 + 1] == commodity)
            || (_pointItems??=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy only cera point"))).Contains(item))
            throw new InvalidDataException("Cash commodity requires unsupported limits or point payment");
        const string invalidDiscount="Cash commodity discount rules are unsupported";
        var discounts = _discounts??=ReadRuleRows(script,"discount list",2,invalidDiscount);
        var matched=Enumerable.Range(0,discounts.Length/2).Where(i=>discounts[i*2]==commodity).ToArray();
        if (matched.Length>1
            || matched.Any(i=>coinPrice is null || discounts[i*2+1]<coinPrice || discounts[i*2+1]>int.MaxValue))
            throw new InvalidDataException(invalidDiscount);
    }

    private static double[] ReadRuleRows(string script,string section,int columns,string error)
    {
        var rows=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,section));
        if(rows.Length%columns!=0)throw new InvalidDataException(error);
        return rows;
    }

    private bool HasBonus(uint commodity)
    {
        string text=resources.Text("etc/chn_cerashop_multibonus.etc");
        return (_bonuses??=CommerceResourceTexts.Numbers(text)).Contains(commodity);
    }
}
