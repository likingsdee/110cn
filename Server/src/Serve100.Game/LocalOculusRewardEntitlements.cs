using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalOculusClearRewardPlan(string Policy,long Week,byte Limit,byte Ordinal,uint DungeonId,
    LocalOculusRewardPlan? Reward)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool UnlimitedChallenges {get;init;}
}
public sealed record LocalOculusRewardClaimReceiptInput(string Version,Guid Owner,long Epoch,ushort CharacterId,
    Guid RunId,string ResultKey,byte Member,LocalOculusClearRewardPlan Reward);
public sealed record LocalOculusRewardClaimReceiptResult(string Version,string Status);

/// <summary>A frozen ordinary-member special card and its actual grant share
/// one permanent weekly fact. Resource rounds retain their original quantities.</summary>
public static class LocalOculusRewardEntitlements
{
    public const string Policy="OfficialSharedOculusSpecialCnSchedule/v1";
    public const string ClaimVersion="local100-oculus-free-special/v1";
    private const string CounterPrefix="oculus-reward:week:";
    private const string FreePrefix="dungeon-free-card:v1:";
    private const string SettlementPrefix="dungeon-settlement:v1:";
    private const string Granted="granted";
    public static string Key(long week,byte ordinal)=>CounterPrefix+LocalOculusRewardRules.Normal.ToString(CultureInfo.InvariantCulture)
        +":"+week.ToString(CultureInfo.InvariantCulture)+":"+ordinal.ToString(CultureInfo.InvariantCulture);

    private static string Key(LocalOculusClearRewardPlan plan,Guid run)=>plan.UnlimitedChallenges
        ?CounterPrefix+"challenge:"+run.ToString("N"):Key(plan.Week,plan.Ordinal);

    public static LocalOculusClearRewardPlan Freeze(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState run,LocalDungeonDefinition originalDefinition,ILocalOculusRewardCatalog catalog,
        DateTimeOffset now,Func<uint,uint> random)
    {
        ArgumentNullException.ThrowIfNull(catalog);ArgumentNullException.ThrowIfNull(random);
        LocalAssetsRules.Validate(assets,account);
        if(!run.Current(account)||run.RunId==Guid.Empty||run.Phase!=LocalDungeonPhase.Ready||!run.DungeonCleared
            ||run.Death is not null||run.Definition is not {} current||current.UsesOrdinaryRewards
            ||!LocalOculusRewardRules.Supported(current.Id)||originalDefinition is null||originalDefinition.Id!=current.Id
            ||originalDefinition.Difficulty!=4||assets.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(run))
            ||assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(run)))
            throw new InvalidDataException("Oculus reward freeze requires its fresh current committed clear");
        var prepared=catalog.Get(current.Id)??throw new InvalidDataException("Oculus special reward is not prepared");
        if(prepared.DungeonId!=current.Id||prepared.CounterDungeonId!=LocalOculusRewardRules.Normal
            ||prepared.Limit!=1||prepared.CycleRaw!=1||prepared.Definitions.IsDefaultOrEmpty
            ||!prepared.Definitions.Any(definition=>definition.MatchesPreparedVariant(originalDefinition)))
            throw new InvalidDataException("Oculus special reward differs from the prepared original dungeon");
        var ledger=ReadLedger(assets);long week=Math.Max(ledger.LatestWeek,LocalOculusEntryRules.Periods(now).Week);
        if(!assets.Receipts.TryGetValue(LocalOculusEntryRules.RunKey(run.RunId),out var admission))
            throw new InvalidDataException("Oculus reward lacks its committed admission policy");
        bool unlimited=Parse<LocalOculusEntryReceipt>(admission.Input).Policy==LocalOculusEntryRules.UnlimitedPolicy;
        bool available=unlimited||ledger.Weeks.GetValueOrDefault(week)<prepared.Limit;
        var reward=available?catalog.Plan(originalDefinition,new(0,4),random,now):null;
        var plan=new LocalOculusClearRewardPlan(Policy,week,prepared.Limit,available?(byte)1:(byte)0,current.Id,reward){UnlimitedChallenges=unlimited};
        Validate(plan);
        if(reward is not null&&(reward.ResourceHash!=prepared.ResourceHash||reward.RoundCount!=prepared.RoundCount))
            throw new InvalidDataException("Oculus special reward changed its prepared resource identity or rounds");
        return plan;
    }

    public static void Validate(LocalOculusClearRewardPlan plan)
    {
        if(plan is null||plan.Policy!=Policy||!ValidWeek(plan.Week)||plan.Limit!=1||plan.Ordinal>plan.Limit
            ||!LocalOculusRewardRules.Supported(plan.DungeonId)||(plan.Ordinal==0)!=(plan.Reward is null)
            ||plan.UnlimitedChallenges&&plan.Ordinal!=1)
            throw new InvalidDataException("Oculus special card lacks its frozen shared weekly qualification");
        if(plan.Reward is not {} reward)return;
        if(!reward.Rounds.IsDefault&&reward.Rounds.Any(round=>round is not null&&!round.Items.IsDefault
            &&round.Items.Any(item=>item is not null&&item.Attributes is null)))
            throw new InvalidDataException("Oculus special card item attributes are absent");
        LocalOculusRewardRules.Validate(reward);
        if(reward.DungeonId!=plan.DungeonId||reward.CounterDungeonId!=LocalOculusRewardRules.Normal
            ||reward.Limit!=plan.Limit||reward.CycleRaw!=1||reward.Pool!=new LocalOculusRewardPoolKey(0,4))
            throw new InvalidDataException("Oculus special card uses a different actual dungeon or member pool");
    }

    public static byte Used(LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        var ledger=ReadLedger(assets);long week=Math.Max(ledger.LatestWeek,LocalOculusEntryRules.Periods(now).Week);
        return ledger.Weeks.GetValueOrDefault(week);
    }

    public static bool HasClaim(LocalAssetsSnapshot assets,LocalDungeonState run,LocalOculusClearRewardPlan plan)
    {
        var ledger=ReadLedger(assets);RequireFrozen(assets,run,plan,ledger);
        if(plan.Ordinal==0)return false;
        string key=LocalDungeonSettlementRules.FreeCardKey(run);
        if(ledger.Claims.Contains(key))return true;
        if(assets.Receipts.ContainsKey(key))throw new InvalidDataException("Oculus card key belongs to a different frozen claim");
        return false;
    }

    public static LocalAssetsSnapshot Claim(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState run,LocalOculusClearRewardPlan plan)
    {
        LocalAssetsRules.Validate(assets,account);
        if(!run.Current(account))throw new LocalEntryLeaseException();
        var ledger=ReadLedger(assets);RequireFrozen(assets,run,plan,ledger);
        // A frozen exhausted card never acquires a new week's reward and needs no write.
        if(plan.Ordinal==0)return assets;
        string freeKey=LocalDungeonSettlementRules.FreeCardKey(run);
        if(ledger.Claims.Contains(freeKey))return assets;
        if(assets.Receipts.ContainsKey(freeKey)||!plan.UnlimitedChallenges&&ledger.Weeks.GetValueOrDefault(plan.Week)!=plan.Ordinal-1
            ||assets.Receipts.ContainsKey(Key(plan,run.RunId)))
            throw new InvalidDataException("Oculus special card's frozen weekly ordinal is already consumed");
        var input=new LocalOculusRewardClaimReceiptInput(ClaimVersion,run.Owner,run.Epoch,run.CharacterId,
            run.RunId,LocalDungeonSettlementRules.ResultKey(run),0,plan);
        var receipt=new LocalRewardReceipt(freeKey,JsonSerializer.Serialize(input),
            JsonSerializer.Serialize(new LocalOculusRewardClaimReceiptResult(ClaimVersion,Granted)));
        var next=LocalAssetMutations.PlanChange(account,assets,[],LocalOculusRewardRules.Grants(plan.Reward!),new(),receipt);
        string counter=Key(plan,run.RunId);
        return LocalReceiptChanges.Add(next,receipt with {Key=counter});
    }

    private sealed record Frozen(LocalDungeonSettlementReceiptInput Input,LocalRewardReceipt Receipt,
        LocalOculusClearRewardPlan Plan);
    private sealed class Ledger
    {
        public Dictionary<string,Frozen> Results {get;}=new(StringComparer.Ordinal);
        public HashSet<string> Claims {get;}=new(StringComparer.Ordinal);
        public Dictionary<long,byte> Weeks {get;}=[];
        public Dictionary<long,long> ClaimRevisions {get;}=[];
        public long LatestWeek {get;set;}
    }

    private static Ledger ReadLedger(LocalAssetsSnapshot assets)
    {
        if(assets is null||assets.Receipts is null||assets.Receipts.Any(pair=>pair.Value is null
            ||pair.Value.Input is null||pair.Value.Result is null||pair.Value.Grants.IsDefault))
            throw new InvalidDataException("Oculus reward history contains an absent receipt, payload or grant collection");
        // Validate the existing entry triplets and inherit their observed high-water period.
        var baseline=new DateTimeOffset(2000,1,1,6,0,0,TimeSpan.FromHours(8));
        var ledger=new Ledger {LatestWeek=LocalOculusEntryRules.Read(assets,baseline).Week};
        long previousWeek=0;
        foreach(var pair in assets.Receipts.Where(pair=>pair.Key.StartsWith(SettlementPrefix,StringComparison.Ordinal)
            &&pair.Key.EndsWith(":result",StringComparison.Ordinal)).OrderBy(pair=>pair.Value.Revision))
        {
            var result=Parse<LocalDungeonSettlementReceiptResult>(pair.Value.Result);
            var input=Parse<LocalDungeonSettlementReceiptInput>(pair.Value.Input);
            if(result.OculusReward is not {} plan)
            {
                if(input.Oculus is not null||input.Version==LocalOculusClearRules.Policy)
                    throw new InvalidDataException("Oculus settlement omitted its frozen special card");
                continue;
            }
            var receipt=pair.Value;Validate(plan);var admitted=ValidateClear(assets,input,receipt.Revision);
            var source=Source(input.Owner,input.Epoch,input.CharacterId,input.RunId);
            if(receipt.Key!=pair.Key||pair.Key!=LocalDungeonSettlementRules.ResultKey(source)
                ||receipt.Revision<=0||receipt.Revision>assets.Revision||receipt.Grants.IsDefault||!receipt.Grants.IsEmpty
                ||plan.DungeonId!=input.Dungeon||plan.Week<admitted.Week||plan.Week<previousWeek
                ||plan.UnlimitedChallenges!=(admitted.Policy==LocalOculusEntryRules.UnlimitedPolicy)
                ||JsonSerializer.Serialize(input)!=receipt.Input
                ||!LocalOculusRewardJson.Matches(result,receipt.Result)||result.FreeCardReward is not null
                ||result.PaidCardReward is not null||result.SpecialReward is not null||result.ClearExperienceAward!=0
                ||result.ElapsedMilliseconds!=input.ElapsedMilliseconds||result.MonsterExperienceTotals.IsDefault
                ||!result.MonsterExperienceTotals.SequenceEqual(input.MonsterExperienceTotals))
                throw new InvalidDataException("Oculus special card differs from its complete permanent settlement");
            byte[] body;
            try{body=Convert.FromBase64String(input.Body);}
            catch(FormatException error){throw new InvalidDataException("Oculus result report is malformed",error);}
            if(body.Length>46+7*byte.MaxValue||!(body.Length>=42&&(body.Length-42)%7==0
                    ||body.Length>=46&&(body.Length-46)%7==0)||input.Body!=Convert.ToBase64String(body)
                ||result.RankPoint!=body[10])
                throw new InvalidDataException("Oculus result differs from its complete native report");
            string entryKey=LocalDungeonSettlementRules.EntryKey(source);
            if(!assets.Receipts.TryGetValue(entryKey,out var entry)||entry.Key!=entryKey
                ||entry.Revision<=assets.Receipts[LocalOculusEntryRules.RunKey(input.RunId)].Revision
                ||entry.Revision>=receipt.Revision||entry.Grants.IsDefault||!entry.Grants.IsEmpty)
                throw new InvalidDataException("Oculus result lacks its earlier committed settlement entry");
            var entered=Parse<LocalDungeonSettlementReceiptInput>(entry.Input);
            if(JsonSerializer.Serialize(entered)!=entry.Input||JsonSerializer.Serialize(entered with {Body=input.Body})!=receipt.Input
                ||entry.Result!=JsonSerializer.Serialize(new LocalDungeonSettlementReceiptResult(entered.ElapsedMilliseconds,0,entered.MonsterExperienceTotals)))
                throw new InvalidDataException("Oculus result changed its committed entry qualification");
            ledger.Results.Add(pair.Key,new(input,receipt,plan));ledger.LatestWeek=Math.Max(ledger.LatestWeek,plan.Week);
            previousWeek=plan.Week;
        }
        var markers=new HashSet<string>(StringComparer.Ordinal);
        foreach(var pair in assets.Receipts.Where(pair=>pair.Key.StartsWith(CounterPrefix,StringComparison.Ordinal)))
        {
            var receipt=pair.Value;var input=Parse<LocalOculusRewardClaimReceiptInput>(receipt.Input);
            if(input.Reward is not {} plan)throw new InvalidDataException("Oculus weekly marker omitted its complete reward plan");
            Validate(plan);string counter=Key(plan,input.RunId);
            var source=Source(input.Owner,input.Epoch,input.CharacterId,input.RunId);
            string freeKey=LocalDungeonSettlementRules.FreeCardKey(source);
            if(input.Version!=ClaimVersion||input.Owner==Guid.Empty||input.Epoch<=0||input.CharacterId!=assets.CharacterId
                ||input.RunId==Guid.Empty||input.Member!=0||plan.Ordinal==0||pair.Key!=counter||receipt.Key!=counter
                ||input.ResultKey!=LocalDungeonSettlementRules.ResultKey(source)||!LocalOculusRewardJson.Matches(input,receipt.Input)
                ||receipt.Result!=JsonSerializer.Serialize(new LocalOculusRewardClaimReceiptResult(ClaimVersion,Granted))
                ||receipt.Revision<=0||receipt.Revision>assets.Revision
                ||!ledger.Results.TryGetValue(input.ResultKey,out var frozen)||!SamePlan(frozen.Plan,plan)
                ||frozen.Input.Owner!=input.Owner||frozen.Input.Epoch!=input.Epoch||frozen.Input.CharacterId!=input.CharacterId
                ||frozen.Input.RunId!=input.RunId||frozen.Receipt.Revision>=receipt.Revision
                ||!plan.UnlimitedChallenges&&ledger.Weeks.GetValueOrDefault(plan.Week)+1!=plan.Ordinal
                ||!assets.Receipts.TryGetValue(freeKey,out var free)||!LocalItemRules.SameReceipt(receipt with {Key=freeKey},free)
                ||!ledger.Claims.Add(freeKey)||!markers.Add(counter))
                throw new InvalidDataException("Oculus weekly marker lacks its unique jointly committed source claim");
            ValidateGrants(plan.Reward!,receipt.Grants);
            if(!plan.UnlimitedChallenges){ledger.Weeks[plan.Week]=plan.Ordinal;ledger.ClaimRevisions.Add(plan.Week,receipt.Revision);}
            ledger.LatestWeek=Math.Max(ledger.LatestWeek,plan.Week);
        }
        foreach(var frozen in ledger.Results.Values)
        {
            bool used=ledger.ClaimRevisions.TryGetValue(frozen.Plan.Week,out long revision)&&revision<frozen.Receipt.Revision;
            if(frozen.Plan.Ordinal!=(used&&!frozen.Plan.UnlimitedChallenges?(byte)0:(byte)1))
                throw new InvalidDataException("Oculus frozen weekly eligibility differs from the claims committed before its result");
        }
        foreach(var pair in assets.Receipts.Where(pair=>pair.Key.StartsWith(FreePrefix,StringComparison.Ordinal)))
        {
            using var document=Document(pair.Value.Input);
            if(document.RootElement.ValueKind!=JsonValueKind.Object)
                throw new InvalidDataException("Free-card receipt input is not a complete object");
            if(document.RootElement.TryGetProperty("Version",out var version)&&version.ValueKind==JsonValueKind.String
                &&version.GetString()==ClaimVersion&&!ledger.Claims.Contains(pair.Key))
                throw new InvalidDataException("Oculus free-card claim has no complete canonical weekly mirror");
        }
        return ledger;
    }

    private static void RequireFrozen(LocalAssetsSnapshot assets,LocalDungeonState run,LocalOculusClearRewardPlan plan,Ledger ledger)
    {
        Validate(plan);string resultKey=LocalDungeonSettlementRules.ResultKey(run);
        if(run.Owner==Guid.Empty||run.Epoch<=0||run.CharacterId!=assets.CharacterId||run.RunId==Guid.Empty
            ||run.Owner!=assets.Owner||run.Epoch!=assets.Epoch
            ||run.Definition is not {} definition||definition.Id!=plan.DungeonId||!ledger.Results.TryGetValue(resultKey,out var frozen)
            ||!SamePlan(frozen.Plan,plan)||frozen.Input.Owner!=run.Owner||frozen.Input.Epoch!=run.Epoch
            ||frozen.Input.CharacterId!=run.CharacterId||frozen.Input.RunId!=run.RunId
            ||frozen.Input.ResourceHash!=definition.ResourceHash||frozen.Input.Maze!=definition.MazeIndex)
            throw new InvalidDataException("Oculus card is not this run's complete frozen settlement reward");
        LocalOculusClearRules.Validate(frozen.Input.Oculus!,run);
    }

    private static LocalOculusEntryReceipt ValidateClear(LocalAssetsSnapshot assets,LocalDungeonSettlementReceiptInput input,long revision)
    {
        if(input.Version!=LocalOculusClearRules.Policy||input.Owner==Guid.Empty||input.Epoch<=0
            ||input.CharacterId!=assets.CharacterId||input.RunId==Guid.Empty||!Hash(input.ResourceHash)
            ||input.MonsterExperienceTotals.IsDefault||input.MonsterExperienceTotals.Length!=4||input.BossMap==0||string.IsNullOrEmpty(input.Body)
            ||input.BossActor<402||input.Oculus is not {} clear||clear.Policy!=LocalOculusClearRules.Policy
            ||clear.RunId!=input.RunId||clear.Dungeon!=input.Dungeon||clear.SceneHash!=input.ResourceHash
            ||clear.SceneGeneration is <1 or >129||clear.ActorFirst<402||!Hash(clear.ModeHash)
            ||clear.Ritual is null||clear.Coins is null||clear.Coins.Total==0||clear.Coins.Used>clear.Coins.Total)
            throw new InvalidDataException("Oculus settlement lacks its bound committed-clear qualification");
        LocalOculusRitualRules.ValidateProof(clear.Ritual);
        if(clear.Ritual.Expired||clear.Ritual.RunId!=input.RunId||clear.Ritual.Mode!=clear.Mode
            ||clear.Ritual.Dungeon!=input.Dungeon||clear.Ritual.ResourceHash!=clear.ModeHash
            ||!assets.Receipts.TryGetValue(LocalOculusEntryRules.RunKey(input.RunId),out var admission)
            ||admission.Revision<=0||admission.Revision>=revision||admission.Input!=clear.AdmissionInput)
            throw new InvalidDataException("Oculus clear lacks its earlier actual admission and completed ritual");
        var entered=Parse<LocalOculusEntryReceipt>(clear.AdmissionInput);
        if(entered.Owner!=input.Owner||entered.Epoch!=input.Epoch||entered.CharacterId!=input.CharacterId
            ||entered.RunId!=input.RunId||entered.Mode!=clear.Mode||entered.Dungeon!=input.Dungeon
            ||entered.ModeHash!=clear.ModeHash||clear.SceneGeneration==1
                &&(clear.ActorFirst!=entered.ActorFirst||clear.SceneHash!=entered.DungeonHash))
            throw new InvalidDataException("Oculus clear was rebound to a different admitted owner, mode or initial scene");
        return entered;
    }

    private static void ValidateGrants(LocalOculusRewardPlan plan,ImmutableArray<LocalAssetGrantResult> grants)
    {
        LocalOculusRewardRules.Validate(plan);
        if(grants.IsDefault)throw new InvalidDataException("Oculus actual special-card grants are absent");
        var expected=plan.Items.GroupBy(item=>item.Template.TemplateId).ToDictionary(group=>group.Key,
            group=>new {Template=group.First().Template,Count=group.Sum(item=>(long)item.Count)});
        if(grants.Any(grant=>grant is null||grant.InstanceId==Guid.Empty||grant.Location!=0||grant.Granted==0
                ||!expected.TryGetValue(grant.TemplateId,out var reward)||!LocalSharedMaterialRules.GrantSlot(reward.Template,grant.Slot))
            ||grants.Select(grant=>grant.InstanceId).Distinct().Count()!=grants.Length
            ||grants.Select(grant=>(grant.Location,grant.Slot)).Distinct().Count()!=grants.Length
            ||grants.GroupBy(grant=>grant.TemplateId).Count()!=expected.Count
            ||grants.GroupBy(grant=>grant.TemplateId).Any(group=>group.Sum(grant=>(long)grant.Granted)!=expected[group.Key].Count))
            throw new InvalidDataException("Oculus special card differs from its actual UID, slot or complete per-template quantities");
    }

    private static LocalDungeonState Source(Guid owner,long epoch,ushort character,Guid run)
        =>LocalDungeonState.Empty with {Owner=owner,Epoch=epoch,CharacterId=character,RunId=run};
    private static bool SamePlan(LocalOculusClearRewardPlan a,LocalOculusClearRewardPlan b)
        =>JsonSerializer.Serialize(a)==JsonSerializer.Serialize(b);
    private static bool Hash(string value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    private static bool ValidWeek(long week)=>DateOnly.TryParseExact(week.ToString(CultureInfo.InvariantCulture),"yyyyMMdd",
        CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)&&date.Year is >=1999 and <=9998
        &&week>=19991230&&date.DayOfWeek==DayOfWeek.Thursday;
    private static T Parse<T>(string json) where T:class
    {
        if(string.IsNullOrEmpty(json))throw new InvalidDataException("Oculus reward receipt payload is absent");
        try{return JsonSerializer.Deserialize<T>(json)??throw new InvalidDataException("Oculus reward receipt is absent");}
        catch(JsonException error){throw new InvalidDataException("Oculus reward receipt is malformed",error);}
    }
    private static JsonDocument Document(string json)
    {
        if(string.IsNullOrEmpty(json))throw new InvalidDataException("Oculus free-card receipt payload is absent");
        try{return JsonDocument.Parse(json);}
        catch(JsonException error){throw new InvalidDataException("Oculus free-card receipt is malformed",error);}
    }
}
