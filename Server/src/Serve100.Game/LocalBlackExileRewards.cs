using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalBlackExileRewardRow(int Index,uint Container,int KindRaw,int DifficultyRaw,
    int? ConditionKindRaw,int? StageRaw,uint Weight,int NoticeRaw,uint Count,int PartyKindRaw,ImmutableArray<int> RawColumns);
public sealed record LocalBlackExileRewardChoice(uint TemplateId,uint Weight,uint Count);
public sealed record LocalBlackExileRewardGroup(byte DrawCount,ImmutableArray<LocalBlackExileRewardChoice> Choices);
public sealed record LocalBlackExileRewardContainer(uint Id,string Path,string SourceHash,
    ImmutableArray<LocalBlackExileRewardGroup> Groups);
public sealed record LocalBlackExileRewardPrepared(uint DungeonId,uint CounterDungeonId,int Limit,int CycleRaw,
    byte Difficulty,byte RoundCount,string ResourceHash,ImmutableArray<LocalDungeonDefinition> Definitions,
    ImmutableArray<LocalBlackExileRewardRow> Rows,ImmutableDictionary<uint,LocalBlackExileRewardContainer> Containers,
    ImmutableDictionary<uint,LocalItemTemplate> Templates,ImmutableDictionary<uint,LocalGiftSpecialProduct> SpecialProducts);
public sealed record LocalBlackExileRewardRound(int SelectedRow,uint Container,
    ImmutableArray<LocalAssetGrant> OrdinaryGrants,ImmutableArray<LocalSpecialAssetGrant> SpecialGrants)
{public ImmutableArray<int> SourceColumns {get;init;}=[];}
public sealed record LocalBlackExileRewardPlan(string Policy,string ResourceHash,uint DungeonId,uint CounterDungeonId,
    int Limit,int CycleRaw,int Stage,byte RoundCount,ImmutableArray<LocalBlackExileRewardRound> Rounds)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool UnlimitedChallenges {get;init;}
    public byte Difficulty {get;init;}
    [JsonIgnore] public ImmutableArray<LocalAssetGrant> OrdinaryGrants=>Rounds.IsDefault?[]:Rounds.SelectMany(row=>row.OrdinaryGrants).ToImmutableArray();
    [JsonIgnore] public ImmutableArray<LocalSpecialAssetGrant> SpecialGrants=>Rounds.IsDefault?[]:Rounds.SelectMany(row=>row.SpecialGrants).ToImmutableArray();
}
public interface ILocalBlackExileRewardCatalog
{
    ImmutableArray<LocalBlackExileRewardPrepared> Prepared {get;}
    LocalBlackExileRewardPrepared? Get(uint actualDungeon);
    LocalBlackExileRewardPlan Plan(uint actualDungeon,int stage,Func<uint,uint> random,DateTimeOffset now);
    LocalBlackExileRewardPlan Plan(LocalDungeonDefinition dungeon,int stage,Func<uint,uint> random,DateTimeOffset now);
}
public sealed record LocalBlackExileRewardClaimPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,
    LocalRewardReceipt Receipt,int Ordinal);
public sealed record LocalBlackExileRewardClaimInput(string Version,Guid Owner,long Epoch,ushort CharacterId,
    Guid Challenge,Guid RunId,string SceneHash,byte Maze,long Period,int Ordinal,string ClearProof,LocalBlackExileRewardPlan Reward);

/// <summary>Local draw policy: actual native difficulty, ordinary member pool, exact dynamic stage,
/// resource relative weights and independent rounds. No UID or SQL allocation occurs here.</summary>
public static class LocalBlackExileRewardRules
{
    public const string Policy="LocalBlackExileResourceReward/v1;kind0;native-difficulty;relative-weights;independent-rounds";
    public const string ClaimVersion="local100-black-exile-reward/v1";
    private const string Prefix="black-exile-reward:";
    private const string CounterPrefix="black-exile-reward-count:";
    private const string ChallengeCounterPrefix=CounterPrefix+"challenge:";
    public const int MaximumReceiptInputBytes=4*1024*1024;
    internal static bool IsReceiptKey(string? key)
    {
        if(key is null)return false;
        if(key.StartsWith(Prefix,StringComparison.Ordinal))
            return IsChallengeSuffix(key.AsSpan(Prefix.Length));
        if(key.StartsWith(ChallengeCounterPrefix,StringComparison.Ordinal))
            return IsChallengeSuffix(key.AsSpan(ChallengeCounterPrefix.Length));
        if(!key.StartsWith(CounterPrefix,StringComparison.Ordinal))return false;
        var parts=key[CounterPrefix.Length..].Split(':');
        return parts.Length==4
            &&uint.TryParse(parts[0],NumberStyles.None,CultureInfo.InvariantCulture,out var dungeon)&&Supported(dungeon)
            &&int.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out var cycle)&&cycle is 0 or 1
            &&long.TryParse(parts[2],NumberStyles.None,CultureInfo.InvariantCulture,out var period)&&period>=19991230
            &&int.TryParse(parts[3],NumberStyles.None,CultureInfo.InvariantCulture,out var ordinal)&&ordinal>0
            &&key==CounterKey(dungeon,cycle,period,ordinal);
    }
    private static bool IsChallengeSuffix(ReadOnlySpan<char> suffix)=>
        Guid.TryParseExact(suffix,"N",out var challenge)&&challenge!=Guid.Empty
        &&suffix.SequenceEqual(challenge.ToString("N"));

    internal static bool BoundedReceiptInput(string input)
    {
        if(input is null||input.Length>MaximumReceiptInputBytes)return false;
        try{return new UTF8Encoding(false,true).GetByteCount(input)<=MaximumReceiptInputBytes;}
        catch(EncoderFallbackException){return false;}
    }
    public static bool Supported(uint id)=>id is 100000381 or 100000386 or 100002668 or 100000521 or 100000526
        or 100000527 or 100002663 or 100000522 or 100000523 or 100000524 or 100000525;
    public static uint CounterDungeon(uint id)=>id switch
    {
        100000386 or 100002668=>100000381,
        100000526 or 100000527 or 100002663=>100000521,
        _ when Supported(id)=>id,
        _=>throw new InvalidDataException("Black/Exile reward dungeon has no declared source")
    };
    public static string ClaimKey(Guid challenge)=>challenge==Guid.Empty?throw new InvalidDataException("Reward challenge is absent"):
        Prefix+challenge.ToString("N");
    private static string CounterKey(uint dungeon,int cycle,long period,int ordinal)
        =>CounterPrefix+$"{dungeon}:{cycle}:{period}:{ordinal}";

    private static string CounterKey(LocalBlackExileRewardClaimInput input)=>input.Reward.UnlimitedChallenges
        ?ChallengeCounterPrefix+input.Challenge.ToString("N")
        :CounterKey(input.Reward.CounterDungeonId,input.Reward.CycleRaw,input.Period,input.Ordinal);

    public static void Validate(LocalBlackExileRewardPlan plan)
    {
        if(plan is null||plan.Policy!=Policy||!Supported(plan.DungeonId)||plan.CounterDungeonId!=CounterDungeon(plan.DungeonId)
            ||!Hash(plan.ResourceHash)||plan.Limit is <1 or >1000000||plan.CycleRaw is not (0 or 1)
            ||plan.Stage is <0 or >4||plan.Difficulty>4||plan.RoundCount is not (1 or 2)||plan.Rounds.IsDefaultOrEmpty
            ||plan.Rounds.Length!=plan.RoundCount||plan.Rounds.Any(round=>round is null||round.SelectedRow<0||round.Container==0
                ||round.SourceColumns.IsDefaultOrEmpty
                ||round.OrdinaryGrants.IsDefault||round.SpecialGrants.IsDefault
                ||round.OrdinaryGrants.Length+round.SpecialGrants.Length is 0 or >1024))
            throw new InvalidDataException("Black/Exile reward lacks its complete frozen resource source");
        foreach(var round in plan.Rounds)
        {
            var row=round.SourceColumns;
            if(row.Length is not (6 or 8))throw new InvalidDataException("Black/Exile selected row has a malformed source width");
            bool dynamic=row.Length==8&&row[2]==-1&&row[3]==2&&row[4]==plan.Stage;
            bool fixedDifficulty=row.Length==6&&row[2]==plan.Difficulty;
            int tail=dynamic?5:3;
            if(row[0]!=round.Container||row[1]!=0||!dynamic&&!fixedDifficulty||row[tail]<=0
                ||row[tail+1] is <0 or >255||row[tail+2] is <1 or >1000000)
                throw new InvalidDataException("Black/Exile selected row lost its complete ordinary member selector proof");
        }
        foreach(var grant in plan.OrdinaryGrants)
        {
            if(grant is null||grant.Template is null||grant.Attributes is null||!LocalItemRules.ValidTemplate(grant.Template)
                ||grant.Count is 0 or >1000000||grant.Raw119.IsDefault||grant.Raw119.Length!=119||grant.Detail.IsDefault
                ||grant.PreserveIdentity!=Guid.Empty||grant.Template.FateCollection)
                throw new InvalidDataException("Black/Exile ordinary reward lacks its complete pending instance");
            byte location=grant.Template.AccountCommonInventory?LocalItemRules.CommonInventoryLocation:LocalItemRules.BagLocation(grant.Template);
            ushort slot=grant.Template.AccountCommonInventory?(ushort)0:grant.Template.FirstBagSlot;
            if(!LocalItemRules.SupportedNew(new(Guid.Empty,grant.Template,grant.Count,location,slot,grant.Attributes,grant.Raw119,grant.Detail)))
                throw new InvalidDataException("Black/Exile ordinary reward requires a different asset owner");
        }
        foreach(var grant in plan.SpecialGrants)
        {
            if(grant is null||grant.Template is null||grant.Attributes is null||grant.Core153.IsDefault||grant.Core153.Length!=153)
                throw new InvalidDataException("Black/Exile special reward lacks its complete pending core/detail");
            LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,[grant]);
        }
    }
    public static ImmutableArray<LocalAssetGrant> Grants(LocalBlackExileRewardPlan plan)
    {Validate(plan);return plan.OrdinaryGrants;}
    public static ImmutableArray<LocalSpecialAssetGrant> SpecialGrants(LocalBlackExileRewardPlan plan)
    {Validate(plan);return plan.SpecialGrants;}

    // The coordinator must authenticate its committed terminal death and full marker before
    // calling. This internal helper records the complete opaque proof; it never creates clear.
    internal static LocalBlackExileRewardClaimPlan PlanClaim(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        Guid challenge,LocalDungeonState run,LocalBlackExileRewardPlan plan,DateTimeOffset now,string clearProof)
    {
        Validate(plan);LocalAssetsRules.Validate(before,account);
        var character=account.Selected??throw new InvalidDataException("Reward character is absent");
        if(challenge==Guid.Empty||run.Owner!=account.OwnerGuid||run.Epoch!=account.Epoch||run.CharacterId!=character.Id
            ||run.RunId==Guid.Empty||run.Phase!=LocalDungeonPhase.Ready||!run.DungeonCleared
            ||run.Definition is not {} definition||definition.Id!=plan.DungeonId||definition.Difficulty!=plan.Difficulty||!Hash(definition.ResourceHash))
            throw new InvalidDataException("Black/Exile reward claim lacks its current committed terminal run");
        Proof(clearProof);
        var periods=LocalOculusEntryRules.Periods(now);long period=plan.CycleRaw==0?periods.Day:periods.Week;
        var history=ReadLedger(before,plan.CounterDungeonId,plan.CycleRaw);
        period=Math.Max(period,history.Latest);
        string key=ClaimKey(challenge);
        if(before.Receipts.TryGetValue(key,out var prior))
        {
            var saved=Parse(prior.Input);
            if(saved.Challenge!=challenge||saved.Owner!=run.Owner||saved.Epoch!=run.Epoch||saved.RunId!=run.RunId||saved.CharacterId!=character.Id||saved.ClearProof!=clearProof
                ||saved.SceneHash!=definition.ResourceHash||saved.Maze!=definition.MazeIndex
                ||JsonSerializer.Serialize(saved.Reward)!=JsonSerializer.Serialize(plan))
                throw new InvalidDataException("Black/Exile reward replay changed its complete frozen source");
            return new(character,before,prior,saved.Ordinal);
        }
        int used=history.Used.GetValueOrDefault(period);
        int ordinal=plan.UnlimitedChallenges?1:used>=plan.Limit?0:checked(used+1);
        var input=new LocalBlackExileRewardClaimInput(ClaimVersion,run.Owner,run.Epoch,run.CharacterId,challenge,
            run.RunId,definition.ResourceHash,definition.MazeIndex,period,ordinal,clearProof,plan);
        var receipt=new LocalRewardReceipt(key,JsonSerializer.Serialize(input),ordinal==0?"exhausted":"granted");
        if(ordinal==0)return new(character,before,receipt,0);
        var next=character with {Gameplay=plan.SpecialGrants.IsEmpty?character.Gameplay:
            LocalSpecialAssetsRules.PlanGrant(character.Gameplay,plan.SpecialGrants)};
        var pending=next.Gameplay.SpecialAssets.Items.Where(row=>row.InstanceId==Guid.Empty).ToImmutableArray();
        if(pending.Length!=plan.SpecialGrants.Length)
            throw new InvalidDataException("Black/Exile claim acquired unrelated pending special identities");
        if(!pending.IsEmpty)receipt=receipt with {SpecialGrants=pending};
        var assets=LocalAssetMutations.PlanChange(account,before,[],plan.OrdinaryGrants,new(),receipt,next);
        receipt=assets.Receipts[key];string counter=CounterKey(input);
        if(assets.Receipts.ContainsKey(counter))throw new InvalidDataException("Black/Exile reward period ordinal already exists");
        assets=LocalReceiptChanges.Add(assets,receipt with {Key=counter});
        return new(next,assets,receipt,ordinal);
    }

    public static byte WeeklyRemaining(LocalAssetsSnapshot assets,LocalBlackExileRewardPrepared reward,DateTimeOffset now)
    {
        if(reward.CycleRaw!=1)throw new InvalidDataException("Expected a weekly reward quota");
        var history=ReadLedger(assets,reward.CounterDungeonId,reward.CycleRaw);
        long period=Math.Max(LocalOculusEntryRules.Periods(now).Week,history.Latest);
        return checked((byte)Math.Max(0,reward.Limit-history.Used.GetValueOrDefault(period)));
    }

    private sealed record Ledger(long Latest,Dictionary<long,int> Used);
    private static Ledger ReadLedger(LocalAssetsSnapshot assets,uint counter,int cycle)
    {
        long latest=0;var used=new Dictionary<long,int>();var mirrors=new HashSet<string>(StringComparer.Ordinal);
        foreach(var pair in assets.Receipts.Where(row=>row.Key.StartsWith(Prefix,StringComparison.Ordinal))
            .OrderBy(row=>row.Value.Revision).ThenBy(row=>row.Key,StringComparer.Ordinal))
        {
            var receipt=pair.Value;var input=Parse(receipt.Input);Validate(input.Reward);Proof(input.ClearProof);
            if(input.Version!=ClaimVersion||input.Owner==Guid.Empty||input.Epoch<=0||input.CharacterId!=assets.CharacterId
                ||input.Challenge==Guid.Empty||input.RunId==Guid.Empty||!Hash(input.SceneHash)||input.Period<19991230
                ||input.Ordinal<1||input.Ordinal>input.Reward.Limit||input.Reward.UnlimitedChallenges&&input.Ordinal!=1||pair.Key!=ClaimKey(input.Challenge)||receipt.Key!=pair.Key
                ||receipt.Result!="granted"||receipt.Revision<=0||receipt.Revision>assets.Revision
                ||JsonSerializer.Serialize(input)!=receipt.Input)
                throw new InvalidDataException("Black/Exile reward history changed its complete source identity");
            string mirror=CounterKey(input);
            if(!mirrors.Add(mirror)||!assets.Receipts.TryGetValue(mirror,out var copy)
                ||!LocalItemRules.SameReceipt(receipt with {Key=mirror},copy))
                throw new InvalidDataException("Black/Exile reward lacks its unique jointly committed period mirror");
            ValidateActual(input.Reward,receipt);
            if(input.Reward.CounterDungeonId!=counter||input.Reward.CycleRaw!=cycle)continue;
            if(input.Period<latest||!input.Reward.UnlimitedChallenges&&input.Ordinal!=used.GetValueOrDefault(input.Period)+1)
                throw new InvalidDataException("Black/Exile reward periods went backwards or ordinals have a gap");
            latest=Math.Max(latest,input.Period);if(!input.Reward.UnlimitedChallenges)used[input.Period]=input.Ordinal;
        }
        if(assets.Receipts.Keys.Any(key=>key.StartsWith(CounterPrefix,StringComparison.Ordinal)&&!mirrors.Contains(key)))
            throw new InvalidDataException("Black/Exile reward period mirror has no original claim");
        return new(latest,used);
    }
    private static void ValidateActual(LocalBlackExileRewardPlan plan,LocalRewardReceipt receipt)
    {
        var expected=plan.OrdinaryGrants.GroupBy(row=>row.Template.TemplateId).ToDictionary(group=>group.Key,group=>group.Sum(row=>(long)row.Count));
        if(receipt.Grants.IsDefault||receipt.Grants.Any(row=>row.InstanceId==Guid.Empty||row.Granted==0||!expected.ContainsKey(row.TemplateId))
            ||receipt.Grants.Select(row=>row.InstanceId).Distinct().Count()!=receipt.Grants.Length
            ||receipt.Grants.GroupBy(row=>row.TemplateId).Count()!=expected.Count
            ||receipt.Grants.GroupBy(row=>row.TemplateId).Any(group=>group.Sum(row=>(long)row.Granted)!=expected[group.Key]))
            throw new InvalidDataException("Black/Exile reward actual ordinary grants differ from its frozen quantities");
        var actual=receipt.SpecialGrants.IsDefault?ImmutableArray<LocalSpecialAsset>.Empty:receipt.SpecialGrants;
        if(actual.Length!=plan.SpecialGrants.Length)throw new InvalidDataException("Black/Exile reward special grant count differs");
        if(actual.IsEmpty)return;
        var pending=plan.SpecialGrants.Select((row,index)=>new LocalSpecialAsset(Guid.Empty,row.Template,actual[index].Location,
            actual[index].Slot,row.Attributes,row.Core153,row.Avatar,row.Pet,row.Artifact){Rune=row.Rune,RuneStone=row.RuneStone}).ToImmutableArray();
        LocalSpecialAssetsRules.Validate(new(actual));
        if(!LocalSpecialReceiptRules.Matches(pending,actual))
            throw new InvalidDataException("Black/Exile reward actual special core/detail differs from its frozen source");
    }
    private static LocalBlackExileRewardClaimInput Parse(string value)
    {
        try{return JsonSerializer.Deserialize<LocalBlackExileRewardClaimInput>(value)??throw new InvalidDataException("Empty Black/Exile reward claim");}
        catch(JsonException error){throw new InvalidDataException("Malformed Black/Exile reward claim",error);}
    }
    private static void Proof(string value)
    {
        if(string.IsNullOrWhiteSpace(value)||value.Length>1024*1024)throw new InvalidDataException("Black/Exile committed clear proof is absent");
        try {using var json=JsonDocument.Parse(value);if(json.RootElement.ValueKind!=JsonValueKind.Object||!json.RootElement.EnumerateObject().Any())
            throw new InvalidDataException("Black/Exile clear proof must retain the full coordinator source object");}
        catch(JsonException error){throw new InvalidDataException("Black/Exile clear proof is malformed",error);}
    }
    private static bool Hash(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
}
