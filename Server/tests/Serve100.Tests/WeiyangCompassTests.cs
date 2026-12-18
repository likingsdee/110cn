using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class WeiyangCompassTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Weiyang compass freezes weighted buffs normal count and native state",Generate);
        yield return ("Weiyang fresh compass acquisition rejects unexplained nondefault fields",Unknown);
    }
    private sealed class Catalog:ILocalWeiyangDungeonCatalog
    {
        public string Hash=>new('A',64);
        private static LocalWeiyangDungeonSource Source=>new("source.etc",new('A',64));
        public ImmutableArray<LocalWeiyangCompassTemplate> Compasses=>[new(101,201,1,0,1,[],Source)];
        public ImmutableArray<LocalWeiyangFloorResource> Floors=>[new(1,2,0,0,[],Compasses,
            [new(1,[new(5,10)]),new(3,[new(7,10)])],Source,Source)];
        public ImmutableArray<LocalWeiyangDungeonResource> Dungeons=>[new(201,"[miang devil palace]",100,100,1,1,4,1,null,1,true,[],
            ImmutableDictionary<string,int>.Empty.Add("common",21),ImmutableDictionary<string,ImmutableArray<uint>>.Empty,[],Source,Hash)];
        public ImmutableArray<LocalWeiyangBuffResource> Buffs=>[new(5,"None",[],Source),new(7,"None",[],Source)];
        public LocalWeiyangFloorResource? GetFloor(byte floor)=>floor==1?Floors[0]:null;
        public LocalWeiyangCompassTemplate? GetCompassTemplate(uint item)=>item==101?Compasses[0]:null;
        public LocalWeiyangDungeonResource? GetDungeonResource(uint dungeon)=>dungeon==201?Dungeons[0]:null;
        public LocalWeiyangDropResources? GetDropResources(byte floor)=>null;
        public LocalWeiyangBuffResource? GetBuff(int id)=>Buffs.FirstOrDefault(b=>b.Id==id);
    }
    private static Task Generate()
    {
        var input=new Queue<int>([0,0,3,9]);var catalog=new Catalog();
        var plan=LocalWeiyangCompassPlanner.Generate(catalog,101,bound=>input.Dequeue());
        Check.True(plan.State.BuffIds().SequenceEqual(new byte[]{5,7,0,0,0,0,0,0}));
        Check.Equal((byte)21,plan.State.NormalMonsterCount);Check.Equal(4,plan.Samples.Length);
        Check.Equal((byte)0,plan.State.Native8);Check.Equal((ushort)0,plan.State.Native10);Check.Equal(0U,plan.State.Native12);
        LocalWeiyangCompassPlanner.Validate(plan,catalog);
        var restored=JsonSerializer.Deserialize<LocalWeiyangCompassPlan>(JsonSerializer.Serialize(plan))!;
        LocalWeiyangCompassPlanner.Validate(restored,catalog);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangCompassPlanner.Validate(plan with {State=plan.State with {First=99}},catalog));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangCompassPlanner.Validate(plan with {State=plan.State with {NormalMonsterCount=22}},catalog));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangCompassPlanner.Generate(catalog,999,_=>0));
        return Task.CompletedTask;
    }
    private static Task Unknown()
    {
        var template=new LocalItemTemplate(101,LocalItemKind.WeiyangCompass,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64))
            {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,2,"",1,201)};
        var row=new LocalItemAsset(Guid.Empty,template,1,48,0,new(0,0){WeiyangCompass=new(NormalMonsterCount:21)},ImmutableArray.Create(new byte[119]),[]);
        Check.True(LocalWeiyangAssetRules.SupportedNew(row));
        foreach(var state in new[]{new LocalWeiyangCompassState(Native8:1,NormalMonsterCount:21),
            new(NormalMonsterCount:21,Native10:1),new(NormalMonsterCount:21,Native12:1)})
            Check.True(!LocalWeiyangAssetRules.SupportedNew(row with {Attributes=row.Attributes with {WeiyangCompass=state}}));
        return Task.CompletedTask;
    }
}
