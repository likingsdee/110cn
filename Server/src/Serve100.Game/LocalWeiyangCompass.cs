using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

// Native raw80..87 are eight buff IDs. Other scalar fields preserve the
// original16B block. Raw89 is the saved normal-monster count; offsets8/10/12
// retain neutral names until their remaining consumers are closed.
public sealed record LocalWeiyangCompassState(byte First=0,byte Second=0,byte Third=0,byte Fourth=0,
    byte Fifth=0,byte Sixth=0,byte Seventh=0,byte Eighth=0,
    byte Native8=0,byte NormalMonsterCount=0,ushort Native10=0,uint Native12=0)
{
    public ImmutableArray<byte> BuffIds()=>[First,Second,Third,Fourth,Fifth,Sixth,Seventh,Eighth];
}
public sealed partial record LocalItemAttributes
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalWeiyangCompassState? WeiyangCompass {get;init;}
}
public sealed record LocalWeiyangCompassPlan(string Policy,uint TemplateId,LocalWeiyangCompassState State,
    string CatalogHash,LocalWeiyangDungeonSource TemplateSource,LocalWeiyangDungeonSource OptionSource,
    ImmutableArray<LocalWeiyangRandomSample> Samples);

public static class LocalWeiyangCompassPlanner
{
    public static LocalWeiyangCompassPlan Generate(ILocalWeiyangDungeonCatalog catalog,uint template,Func<int,int> random)
    {
        var item=catalog.GetCompassTemplate(template)??throw new InvalidDataException("Compass generation template is unavailable");
        var floor=catalog.GetFloor(item.Floor)??throw new InvalidDataException("Compass generation floor is unavailable");
        var dungeon=catalog.GetDungeonResource(item.DungeonId)??throw new InvalidDataException("Compass generation dungeon is unavailable");
        int normal=dungeon.MonsterCounts.GetValueOrDefault("common");
        if(normal is <0 or >255)
            throw new InvalidDataException("Compass normal-monster count exceeds its native byte");
        if(floor.OptionCount is <0 or >8||floor.CompassOptions.IsDefaultOrEmpty||!LocalWeiyangSampling.IsHash(catalog.Hash))
            throw new InvalidDataException("Compass generation source is incomplete");
        var draw=new LocalWeiyangSampling.Draw(random);var ids=new byte[8];
        for(int i=0;i<floor.OptionCount;i++)
        {
            var group=floor.CompassOptions[LocalWeiyangSampling.Weighted(floor.CompassOptions.Select(g=>g.Weight).ToArray(),draw.Next)];
            var selected=group.Entries[LocalWeiyangSampling.Weighted(group.Entries.Select(e=>e.Weight).ToArray(),draw.Next)];
            if(selected.BuffId is <0 or >255||catalog.GetBuff(selected.BuffId) is null)
                throw new InvalidDataException("Compass generation references an unknown native buff");
            ids[i]=(byte)selected.BuffId;
        }
        return new(LocalWeiyangSampling.Policy,template,new(ids[0],ids[1],ids[2],ids[3],ids[4],ids[5],ids[6],ids[7],NormalMonsterCount:(byte)normal),
            catalog.Hash,item.Source,floor.OptionSource,draw.Samples);
    }
    public static void Validate(LocalWeiyangCompassPlan plan,ILocalWeiyangDungeonCatalog catalog)
    {
        var replay=new LocalWeiyangSampling.Replay(plan.Samples);var expected=Generate(catalog,plan.TemplateId,replay.Next);replay.Complete();
        if(expected.Policy!=plan.Policy||expected.State!=plan.State||expected.CatalogHash!=plan.CatalogHash
            ||expected.TemplateSource!=plan.TemplateSource||expected.OptionSource!=plan.OptionSource)
            throw new InvalidDataException("Compass generation differs from its complete frozen source and samples");
    }
}
