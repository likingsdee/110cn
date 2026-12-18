using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Raw resource grouping; the entitlement owner chooses the eligible pool.</summary>
public readonly record struct LocalOculusRewardPoolKey(byte Kind,byte Difficulty,int PartyKindRaw=0);
public sealed record LocalOculusRewardRow(int Index,uint Container,LocalOculusRewardPoolKey Pool,uint Weight,
    int NoticeRaw,uint Count,ImmutableArray<int> RawColumns);
public sealed record LocalOculusRewardChoice(uint TemplateId,uint Weight,uint Count);
public sealed record LocalOculusRewardGroup(byte DrawCount,ImmutableArray<LocalOculusRewardChoice> Choices);
public sealed record LocalOculusRewardContainer(uint Id,string Path,string ResourceHash,
    ImmutableArray<LocalOculusRewardGroup> Groups);
public sealed record LocalOculusRewardPrepared(uint DungeonId,uint CounterDungeonId,byte Limit,int CycleRaw,byte RoundCount,
    string ResourceHash,ImmutableArray<LocalDungeonDefinition> Definitions,ImmutableArray<LocalOculusRewardRow> Rows,
    ImmutableDictionary<uint,LocalOculusRewardContainer> Containers,ImmutableDictionary<uint,LocalItemTemplate> Templates);
public sealed record LocalOculusRewardItem(LocalItemTemplate Template,uint Count,LocalItemAttributes Attributes,
    ImmutableArray<byte> Raw119,ImmutableArray<byte> Detail);
public sealed record LocalOculusRewardRound(int SelectedRow,uint Container,ImmutableArray<LocalOculusRewardItem> Items);
/// <summary>Each resource-authorized round draws independently. No period key,
/// ordinal or UID is assigned by resource planning.</summary>
public sealed record LocalOculusRewardPlan(string Policy,string ResourceHash,uint DungeonId,uint CounterDungeonId,
    byte Limit,int CycleRaw,LocalOculusRewardPoolKey Pool,byte RoundCount,ImmutableArray<LocalOculusRewardRound> Rounds)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public ImmutableArray<LocalOculusRewardItem> Items=>Rounds.IsDefault?[]:Rounds.SelectMany(round=>round.Items).ToImmutableArray();
}
public interface ILocalOculusRewardCatalog
{
    ImmutableArray<LocalOculusRewardPrepared> Prepared { get; }
    LocalOculusRewardPrepared? Get(uint actualDungeon);
    LocalOculusRewardPlan Plan(LocalDungeonDefinition dungeon,LocalOculusRewardPoolKey pool,
        Func<uint,uint> random,DateTimeOffset now);
}

public static class LocalOculusRewardRules
{
    public const uint Normal=100000007,Guide=400000389,Single=100002669;
    public const string Policy="LocalOculusResourceReward/v2";
    public static bool Supported(uint actualDungeon)=>actualDungeon is Normal or Guide or Single;
    public static uint CounterDungeon(uint actualDungeon)=>Supported(actualDungeon)?Normal:
        throw new InvalidDataException("Unsupported Oculus reward dungeon");
    public static void Validate(LocalOculusRewardPlan plan)
    {
        if(plan is null||plan.Policy!=Policy||!Supported(plan.DungeonId)||plan.CounterDungeonId!=Normal
            ||plan.ResourceHash is not {Length:64}||plan.ResourceHash.Any(c=>!Uri.IsHexDigit(c))
            ||plan.Limit!=1||plan.CycleRaw!=1||plan.Pool.Kind>5||plan.Pool.Difficulty!=4
            ||plan.Pool.PartyKindRaw is <0 or >255||plan.Pool.Kind!=1&&plan.Pool.PartyKindRaw!=0
            ||plan.RoundCount is not (1 or 2)||plan.Rounds.IsDefaultOrEmpty||plan.Rounds.Length!=plan.RoundCount
            ||plan.Rounds.Any(round=>round is null||round.SelectedRow is <0 or >=128||round.Container==0
                ||round.Items.IsDefaultOrEmpty||round.Items.Length>256))
            throw new InvalidDataException("Oculus reward plan lacks its frozen actual resource identity");
        foreach(var item in plan.Items)
            if(item is null||item.Template is null||item.Attributes is null||!LocalItemRules.ValidTemplate(item.Template)
                ||item.Count is 0 or >1000000||item.Template.FateCollection||item.Template.AccountCommonInventory
                ||item.Raw119.IsDefault||item.Raw119.Length!=119||item.Detail.IsDefault
                ||!LocalItemRules.SupportedNew(new(Guid.Empty,item.Template,item.Count,0,item.Template.FirstBagSlot,
                    item.Attributes,item.Raw119,item.Detail)))
                throw new InvalidDataException("Oculus reward plan contains an unsupported complete item");
    }
    public static ImmutableArray<LocalAssetGrant> Grants(LocalOculusRewardPlan plan)
    {
        Validate(plan);
        return plan.Items.Select(item=>new LocalAssetGrant(item.Template,item.Count,item.Attributes,item.Raw119,item.Detail)).ToImmutableArray();
    }
}
