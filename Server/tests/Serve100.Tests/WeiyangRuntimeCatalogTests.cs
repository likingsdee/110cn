using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class WeiyangRuntimeCatalogTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Weiyang runtime catalog freezes every static maze and monster lookup without subsequent IO",Frozen);
        yield return("Weiyang runtime catalog publishes atomically and rejects conflicting source projections",Atomic);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Weiyang runtime prepares all 656 compasses 2660 mazes including damaged and special modes",Actual);}

    private sealed class Catalog:ILocalWeiyangDungeonCatalog
    {
        private static LocalWeiyangDungeonSource Source=>new("fixture",new('A',64));
        public string Hash=>new('C',64);
        public ImmutableArray<LocalWeiyangDungeonResource> Dungeons=>[new(201,"miang devil palace",100,100,1,1,4,1,0,1,true,
            [new(0,50,2,1,"BE",[],[new(0,0)],[new(1,0)]),new(1,50,2,1,"BE",[],[new(0,0)],[new(1,0)])],
            ImmutableDictionary<string,int>.Empty,ImmutableDictionary<string,ImmutableArray<uint>>.Empty,[],Source,new('D',64))];
        public ImmutableArray<LocalWeiyangCompassTemplate> Compasses=>[new(101,201,1,0,1,[],Source)];
        public ImmutableArray<LocalWeiyangFloorResource> Floors=>[];
        public ImmutableArray<LocalWeiyangBuffResource> Buffs=>[];
        public LocalWeiyangDungeonResource? GetDungeonResource(uint id)=>Dungeons.FirstOrDefault(d=>d.Id==id);
        public LocalWeiyangFloorResource? GetFloor(byte floor)=>null;
        public LocalWeiyangCompassTemplate? GetCompassTemplate(uint item)=>Compasses.FirstOrDefault(c=>c.ItemId==item);
        public LocalWeiyangDropResources? GetDropResources(byte floor)=>null;
        public LocalWeiyangBuffResource? GetBuff(int id)=>null;
        public static LocalWeiyangStaticProjection Project(uint dungeon,byte maze)
        {
            var start=new LocalDungeonRoom(0,0,11,[],1);
            return new(new('D',64),new LocalDungeonDefinition(dungeon,100,0,1,0,start)
            {MazeIndex=maze,ResourceHash=new('B',64),Rooms=[start,new(1,0,12,[new(9,100,3)],4)]});
        }
    }
    private static Task Frozen()
    {
        int reads=0;bool forbidReads=false;
        var catalog=new LocalWeiyangRuntimeCatalog(new Catalog(),new uint[]{9,11},(id,maze)=>
        {if(forbidReads)throw new InvalidOperationException("Unexpected projection read");reads++;return Catalog.Project(id,maze);});
        Check.Throws<InvalidOperationException>(()=>catalog.GetStaticProjection(201,0));
        Check.Throws<InvalidOperationException>(()=>catalog.IsKnownMonster(9));
        catalog.Prepare();Check.Equal(2,reads);forbidReads=true;
        ILocalWeiyangRuntimeCatalog ready=catalog;
        var first=ready.GetStaticProjection(201,0);
        for(int i=0;i<100;i++)
        {
            Check.True(ReferenceEquals(first,ready.GetStaticProjection(201,0)));
            Check.Equal((byte)1,ready.GetStaticProjection(201,1).Definition.MazeIndex);
            Check.True(ready.IsKnownMonster(9)&&ready.IsKnownMonster(11)&&!ready.IsKnownMonster(999));
        }
        catalog.Prepare();Check.Equal(2,reads);
        Check.Throws<InvalidDataException>(()=>ready.GetStaticProjection(201,2));
        Check.Throws<InvalidDataException>(()=>ready.GetStaticProjection(999,0));
        return Task.CompletedTask;
    }
    private static Task Atomic()
    {
        bool fail=true;
        var catalog=new LocalWeiyangRuntimeCatalog(new Catalog(),new uint[]{9},(id,maze)=>
        {if(fail&&maze==1)throw new InvalidDataException("Broken second maze");return Catalog.Project(id,maze);});
        Check.Throws<InvalidDataException>(catalog.Prepare);
        Check.Throws<InvalidOperationException>(()=>catalog.GetStaticProjection(201,0));
        Check.Throws<InvalidOperationException>(()=>catalog.IsKnownMonster(9));
        fail=false;catalog.Prepare();Check.True(catalog.IsKnownMonster(9));
        Check.Equal((byte)1,catalog.GetStaticProjection(201,1).Definition.MazeIndex);
        var mismatched=new LocalWeiyangRuntimeCatalog(new Catalog(),new uint[]{9},(id,maze)=>Catalog.Project(id,maze) with {SourceHash=new('E',64)});
        Check.Throws<InvalidDataException>(mismatched.Prepare);
        var unknownActor=new LocalWeiyangRuntimeCatalog(new Catalog(),Array.Empty<uint>(),Catalog.Project);
        Check.Throws<InvalidDataException>(unknownActor.Prepare);
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF directory is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalWeiyangDungeonCatalog(provider);var runtime=new LocalWeiyangRuntimeCatalog(provider,catalog);runtime.Prepare();
        Check.Equal(656,catalog.Compasses.Length);Check.Equal(2660,catalog.Dungeons.Sum(d=>d.Mazes.Length));
        Check.Equal(496,catalog.Dungeons.Count(d=>d.Type=="miang devil palace"));
        Check.Equal(124,catalog.Dungeons.Count(d=>d.Type=="miang devil palace damaged"));
        Check.Equal(36,catalog.Dungeons.Count(d=>d.Type=="miang devil palace special"));
        Check.True(catalog.Compasses.All(c=>c.CompassType==0));
        // Prove every Get remains available after disposing the source provider.
        provider.Dispose();
        foreach(var facts in catalog.Dungeons)foreach(var maze in facts.Mazes)
        {
            var projection=runtime.GetStaticProjection(facts.Id,maze.Index);
            Check.Equal(facts.Hash,projection.SourceHash);Check.Equal(facts.Id,projection.Definition.Id);
            Check.True(projection.Definition.Rooms.SelectMany(r=>r.Monsters).All(m=>runtime.IsKnownMonster(m.Code)));
        }
        foreach(var compass in catalog.Compasses)
        {
            var plan=LocalWeiyangRunPlanner.Production(catalog,compass.ItemId,Guid.NewGuid(),7,_=>0,runtime.GetStaticProjection,runtime.IsKnownMonster);
            Check.Equal(compass.ItemId,plan.Compass.ItemId);
            Check.Equal(plan.Hash,LocalWeiyangRunPlanner.Validate(plan,catalog,runtime.GetStaticProjection,runtime.IsKnownMonster).Hash);
        }
        return Task.CompletedTask;
    }
}
