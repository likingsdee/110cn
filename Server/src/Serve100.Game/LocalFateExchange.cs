using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalFateExchangeOffer(LocalItemTemplate Product,LocalItemTemplate Material,uint Cost,byte Period,
    string SourceExpiration);
public sealed record LocalFateExchangeShop(uint Npc,uint Shop,ushort Town,ushort Area);
public sealed record LocalFateExchangeDefinition(ImmutableArray<LocalFateExchangeShop> Shops,
    ImmutableDictionary<uint,LocalFateExchangeOffer> Offers,string ResourceHash,bool ArchivedEventReactivated);
public interface ILocalFateExchangeCatalog { LocalFateExchangeDefinition? Definition { get; } }
public sealed record LocalFateExchangePurchase(uint Product,byte Period,string PeriodKey,ushort Buyer,long AccountRevision,
    LocalRewardReceipt Receipt);
// Historical purchases stay in the account table. The owner keeps only the
// latest row per product and the complete history count, never a second wallet.
public sealed record LocalFateExchangeState(long Total,ImmutableArray<LocalFateExchangePurchase> Latest)
{
    public static LocalFateExchangeState Empty { get; }=new(0,[]);
}
public sealed record LocalFateExchangeInput(LocalFateExchangeOffer Offer,LocalFateExchangeShop Shop,
    LocalNpcBuyCommand Request,string PeriodKey,long PlannedAt,string ResourceHash);
public sealed record LocalFateExchangeGrant(LocalItemTemplate Template,uint Count,uint Cost,LocalItemTemplate Material);
public sealed record LocalFateExchangeCount(uint Product,int Purchased)
{public byte Group {get;init;}=2;}
public sealed record LocalFateExchangeQueryCommand(uint Npc) : SessionCommand;
public enum LocalFateExchangeQueryStatus { Projected,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalFateExchangeQueryOutcome(LocalFateExchangeQueryStatus Result,LocalAccountSnapshot Account,
    ImmutableArray<LocalFateExchangeCount> Counts,string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    [System.Text.Json.Serialization.JsonIgnore]
    public LocalAssetsSnapshot? Assets {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalFateExchangeQueryStatus.Projected&&Assets is not null?[Assets]:[];
}

public static class LocalFateExchangeRules
{
    public const uint Event=4171,MaterialId=490023498;
    public static readonly ImmutableDictionary<uint,(uint Cost,byte Period)> Products=
        new Dictionary<uint,(uint,byte)>{[490023504]=(300,0),[490023506]=(15,1),[490023507]=(60,2),
            [490023509]=(200,0),[490023510]=(20,2),[490023514]=(200,0),[490023515]=(30,0)}.ToImmutableDictionary();
    public static string Key(byte period,DateTimeOffset now)=>period switch
    {0=>"",1=>LocalFateRules.DayKey(now),2=>LocalFateRules.WeekKey(now),_=>throw new InvalidDataException("Unsupported exchange period")};
    public static string ReceiptKey(uint product,byte period,string key)=>$"fate-exchange:{Event}:{product}:{period}:{key}";
    public static void ValidateDefinition(LocalFateExchangeDefinition definition)
    {
        if(!Hash(definition.ResourceHash) || !definition.ArchivedEventReactivated || definition.Shops.IsDefault || definition.Shops.Length!=2
            || !definition.Shops.Contains(new(400001285,400000197,38,1)) || !definition.Shops.Contains(new(400001286,400000199,135,0))
            || definition.Offers.Count!=Products.Count)throw new InvalidDataException("Frozen activity exchange definition is incomplete");
        foreach(var pair in definition.Offers)
            if(pair.Key!=pair.Value.Product.TemplateId)throw new InvalidDataException("Exchange offer identity changed");
            else ValidateOffer(pair.Value);
    }
    private static bool Hash(string value)=>value is {Length:64} && value.All(Uri.IsHexDigit);
    private static void ValidateOffer(LocalFateExchangeOffer offer)
    {
        if(!Products.TryGetValue(offer.Product.TemplateId,out var expected) || expected!=(offer.Cost,offer.Period)
            || !LocalItemRules.ValidTemplate(offer.Product) || offer.Product.Kind!=LocalItemKind.Stackable
            || offer.Product.AccountCommonInventory || offer.Product.FateCollection || offer.Product.FirstBagSlot!=65 || offer.Product.LastBagSlot!=120
            || offer.Product.MinimumLevel!=1 || offer.Product.UsableJobs!=ushort.MaxValue
            || !LocalItemRules.ValidTemplate(offer.Material) || offer.Material.TemplateId!=MaterialId || !offer.Material.AccountCommonInventory
            || offer.Material.Kind!=LocalItemKind.Stackable || offer.Material.FateCollection || offer.Material.MinimumLevel!=1
            || offer.SourceExpiration!="2030-11-11 06:00:00")throw new InvalidDataException("Unsupported frozen activity exchange offer");
    }
    public static void ValidateState(LocalFateExchangeState state,long accountRevision,bool pending=false)
    {
        if(state.Total<0 || state.Latest.IsDefault || state.Latest.Length>Products.Count || state.Total<state.Latest.Length
            || (state.Total==0)!=(state.Latest.Length==0) || state.Total>checked(accountRevision+(pending?1:0))
            || state.Latest.Any(row=>row is null) || state.Latest.Select(row=>row.Product).Distinct().Count()!=state.Latest.Length
            || !state.Latest.Select(row=>row.Product).SequenceEqual(state.Latest.Select(row=>row.Product).Order()))
            throw new InvalidDataException("Account exchange history projection is invalid");
        int pendingRows=0;
        foreach(var row in state.Latest)
        {
            if(!Products.TryGetValue(row.Product,out var expected) || row.Period!=expected.Period || row.Buyer==0
                || row.PeriodKey is null || row.PeriodKey!=(row.Period==0?"":ValidDate(row.PeriodKey))
                || row.Receipt is null || row.Receipt.Key!=ReceiptKey(row.Product,row.Period,row.PeriodKey)
                || row.Receipt.Input is not {Length:>0 and <=65536} || row.Receipt.Result is not {Length:>0 and <=65536}
                || row.Receipt.Grants.IsDefault)throw new InvalidDataException("Account exchange receipt is malformed");
            ValidateReceipt(row);
            if(row.AccountRevision==0 && row.Receipt.Revision==0 && row.Receipt.Grants.IsEmpty && pending){pendingRows++;continue;}
            if(row.AccountRevision<=0 || row.AccountRevision>accountRevision || row.Receipt.Revision<=0 || row.Receipt.Grants.Length!=1
                || row.Receipt.Grants[0] is not {InstanceId:var uid,TemplateId:var product,Location:0,Granted:1,Slot:>=3 and <=8 or >=65 and <=120}
                || uid==Guid.Empty || product!=row.Product)throw new InvalidDataException("Account exchange receipt lacks committed complete grant identity");
        }
        if(pendingRows>1)throw new InvalidDataException("A plan cannot append multiple account purchases");
        static string ValidDate(string key)=>DateTime.TryParseExact(key,"yyyyMMdd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)
            ? date.ToString("yyyyMMdd",CultureInfo.InvariantCulture):throw new InvalidDataException("Exchange period key is invalid");
    }
    private static void ValidateReceipt(LocalFateExchangePurchase purchase)
    {
        try
        {
            var input=JsonSerializer.Deserialize<LocalFateExchangeInput>(purchase.Receipt.Input)
                ??throw new InvalidDataException("Exchange receipt input is absent");
            var result=JsonSerializer.Deserialize<LocalFateExchangeGrant>(purchase.Receipt.Result)
                ??throw new InvalidDataException("Exchange receipt result is absent");
            if(input.Offer is null || input.Shop is null || input.Request is null || result.Template is null || result.Material is null)
                throw new InvalidDataException("Exchange receipt lacks complete frozen fields");
            ValidateOffer(input.Offer);
            if(!Hash(input.ResourceHash) || input.Offer.Product.TemplateId!=purchase.Product || input.Offer.Period!=purchase.Period
                || input.Request.Template!=purchase.Product || input.Request.Count!=1 || input.Request.Npc!=input.Shop.Npc || input.Request.Shop!=input.Shop.Shop
                || input.Shop is not ({Npc:400001285,Shop:400000197,Town:38,Area:1} or {Npc:400001286,Shop:400000199,Town:135,Area:0})
                || input.PeriodKey!=purchase.PeriodKey || input.PeriodKey!=Key(input.Offer.Period,DateTimeOffset.FromUnixTimeSeconds(input.PlannedAt))
                || result.Template!=input.Offer.Product || result.Material!=input.Offer.Material || result.Cost!=input.Offer.Cost || result.Count!=1)
                throw new InvalidDataException("Exchange receipt changes its full frozen purchase facts");
        }
        catch(Exception error) when(error is JsonException or ArgumentException or NullReferenceException)
        {throw new InvalidDataException("Exchange receipt cannot be read as a complete purchase",error);}
    }
    public static bool Same(LocalFateExchangeState a,LocalFateExchangeState b)=>a.Total==b.Total && !a.Latest.IsDefault && !b.Latest.IsDefault
        && a.Latest.Length==b.Latest.Length && a.Latest.Zip(b.Latest).All(pair=>SamePurchase(pair.First,pair.Second));
    public static bool SamePurchase(LocalFateExchangePurchase a,LocalFateExchangePurchase b)=>a.Product==b.Product && a.Period==b.Period
        && a.PeriodKey==b.PeriodKey && a.Buyer==b.Buyer && a.AccountRevision==b.AccountRevision && LocalItemRules.SameReceipt(a.Receipt,b.Receipt);
    public static int Purchased(LocalFateExchangeState state,uint product,DateTimeOffset now)
    {
        if(!Products.TryGetValue(product,out var rule))throw new InvalidDataException("Unknown exchange product");
        var row=state.Latest.SingleOrDefault(row=>row.Product==product);
        // A future period remains consumed if the system clock moves backwards.
        return row is null || string.CompareOrdinal(row.PeriodKey,Key(rule.Period,now))<0?0:1;
    }
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalFateExchangeDefinition definition,
        LocalNpcBuyCommand request,DateTimeOffset now)
    {
        LocalAssetsRules.Validate(before,account);ValidateDefinition(definition);
        var shop=definition.Shops.SingleOrDefault(row=>row.Npc==request.Npc && row.Shop==request.Shop)
            ??throw new InvalidDataException("Activity exchange merchant and shop do not match");
        if(!definition.Offers.TryGetValue(request.Template,out var offer))throw new InvalidDataException("Activity exchange product is absent");
        var input=new LocalFateExchangeInput(offer,shop,request,Key(offer.Period,now),now.ToUnixTimeSeconds(),definition.ResourceHash);
        return Build(account,before,input);
    }
    private static LocalAssetsSnapshot Build(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalFateExchangeInput input)
    {
        ValidateOffer(input.Offer);var request=input.Request;var selected=account.Selected!;
        if(!Hash(input.ResourceHash) || input.Shop is not ({Npc:400001285,Shop:400000197,Town:38,Area:1} or {Npc:400001286,Shop:400000199,Town:135,Area:0})
            || request.Template!=input.Offer.Product.TemplateId || request.Count!=1 || request.Npc!=input.Shop.Npc || request.Shop!=input.Shop.Shop
            || selected.Town!=input.Shop.Town || selected.Area!=input.Shop.Area || selected.Level<100 || account.Phase!=LocalEntryPhase.TownReady
            || input.PeriodKey!=Key(input.Offer.Period,DateTimeOffset.FromUnixTimeSeconds(input.PlannedAt))
            || Purchased(before.Exchange,request.Template,DateTimeOffset.FromUnixTimeSeconds(input.PlannedAt))!=0)
            throw new InvalidDataException("Activity exchange context, quantity or account quota is unavailable");
        uint remaining=input.Offer.Cost;var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        foreach(var row in LocalItemRules.All(before).Where(row=>row.Location==45 && row.Template==input.Offer.Material).OrderBy(row=>row.Slot))
        {
            if(row.Attributes.Locked || row.Attributes.ExpiresAt is {} end && end<=input.PlannedAt || !LocalItemRules.OrdinaryNew(row))continue;
            uint used=Math.Min(remaining,row.Count);debits.Add(new(row.InstanceId,used,row));remaining-=used;if(remaining==0)break;
        }
        if(remaining!=0)throw new InvalidDataException("Account common material is insufficient");
        var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[new(input.Offer.Product,1,new(0,0))],new());
        var purchase=new LocalFateExchangePurchase(request.Template,input.Offer.Period,input.PeriodKey,selected.Id,0,
            new(ReceiptKey(request.Template,input.Offer.Period,input.PeriodKey),JsonSerializer.Serialize(input),
                JsonSerializer.Serialize(new LocalFateExchangeGrant(input.Offer.Product,1,input.Offer.Cost,input.Offer.Material))));
        return next with {Exchange=new(checked(before.Exchange.Total+1),before.Exchange.Latest.Where(row=>row.Product!=request.Template)
            .Append(purchase).OrderBy(row=>row.Product).ToImmutableArray()),PendingExchange=input};
    }
    public static void ValidateTransition(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next)
    {
        if(Same(before.Exchange,next.Exchange))
        {if(next.PendingExchange is not null)throw new InvalidDataException("Unchanged quota has an unexpected pending purchase");return;}
        if(next.PendingExchange is not {} input || !LocalAssetsRules.SameAccountFacts(
            account with {Selected=character with {Revision=account.Selected!.Revision}},account))
            throw new InvalidDataException("Quota changes require a complete purchase plan and unchanged character gameplay");
        ValidateState(next.Exchange,before.AccountRevision,pending:true);
        var rebuilt=Build(account,before,input);
        if(!LocalItemRules.SameAssets(rebuilt with {PendingExchange=null},next with {PendingExchange=null}))
            throw new InvalidDataException("Account quota, material debit and complete grant differ from the same frozen purchase");
    }
    public static LocalFateExchangeState Materialize(LocalAssetsSnapshot before,LocalAssetsSnapshot planned,LocalAssetsSnapshot actual)
    {
        if(Same(before.Exchange,planned.Exchange))return planned.Exchange;
        var rows=planned.Exchange.Latest.Select(row=>row.AccountRevision!=0?row:row with
            {AccountRevision=actual.AccountRevision,Receipt=row.Receipt with {Revision=actual.Revision,Grants=LocalAssetMutations.Granted(before,actual)}}).ToImmutableArray();
        var state=planned.Exchange with {Latest=rows};ValidateState(state,actual.AccountRevision);return state;
    }
    public static bool MatchesMaterialization(LocalAssetsSnapshot before,LocalAssetsSnapshot planned,LocalAssetsSnapshot actual)
    {
        if(actual.PendingExchange is not null)return false;
        try{return Same(Materialize(before,planned,actual),actual.Exchange);}catch(InvalidDataException){return false;}
    }
}
