using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class WeiyangRunPlannerTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Weiyang run planner freezes explicit allocation counts native positions altar ownership and static Boss",Frozen);
        yield return("Weiyang run planner rejects forged resource counts geometry actors Boss and random results",Rejected);
        yield return("Weiyang production sampler uses raw maze weights uniform pools rooms and frozen replay",Production);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Weiyang eighteen floors qualify production sampling through every selected dungeon static maze",Actual);}
    private const string Policy="Test/explicit-allocation-vector/v1";
    private static readonly Guid RunId=Guid.Parse("BCBD606D-2C01-4E4A-86FD-C70FA08048AC");
    private sealed class Catalog:ILocalWeiyangDungeonCatalog
    {
        private static LocalWeiyangDungeonSource Source(uint id)=>new($"test/{id}",new('A',64));
        public string Hash=>new('C',64);
        public ImmutableArray<LocalWeiyangBuffResource> Buffs=>[];
        public ImmutableArray<LocalWeiyangCompassTemplate> Compasses=>[new(101,201,1,0,1,[101,201,0,0,101,0,1],Source(101))];
        public ImmutableArray<LocalWeiyangFloorResource> Floors=>[new(1,2,1,0,[32,1,.1m,.1m],Compasses,[],Source(1),Source(2))];
        public LocalDungeonDefinition Static {get;set;}=Definition();
        public ImmutableArray<uint?> MazeWeights {get;set;}=[100];
        public ImmutableArray<LocalWeiyangDungeonResource> Dungeons
        {
            get
            {
                var maps=Static.Rooms.Select(r=>new LocalWeiyangMapPlacement(r.X==2?"boss":"map",r.X,r.Y,
                    [new(r.MapId,[new(100,200,0),new(300,400,0)],r.X==2?"9 1 0 100 200 0 1 1 `[fixed]` `[boss]`":"",Source(r.MapId))])).ToImmutableArray();
                return [new(201,"miang devil palace",100,100,1,1,4,1,0,1,true,
                    MazeWeights.Select((weight,index)=>new LocalWeiyangMazeResource((byte)index,weight,3,2,"BBNNEEAACCAA",maps,[new(0,0)],[new(2,0)])).ToImmutableArray(),
                    ImmutableDictionary<string,int>.Empty.Add("common",2).Add("follower",1),
                    ImmutableDictionary<string,ImmutableArray<uint>>.Empty.Add("common",[11,12]).Add("follower",[407000676]),[1,1],Source(201),new('D',64))];
            }
        }
        public LocalWeiyangFloorResource? GetFloor(byte floor)=>Floors.FirstOrDefault(f=>f.Number==floor);
        public LocalWeiyangCompassTemplate? GetCompassTemplate(uint item)=>Compasses.FirstOrDefault(c=>c.ItemId==item);
        public LocalWeiyangDungeonResource? GetDungeonResource(uint id)=>Dungeons.FirstOrDefault(d=>d.Id==id);
        public LocalWeiyangDropResources? GetDropResources(byte floor)=>null;
        public LocalWeiyangBuffResource? GetBuff(int id)=>null;
        public LocalWeiyangStaticProjection Project(uint dungeon,byte maze)=>new(new('D',64),Static with {MazeIndex=maze});
    }
    private static LocalDungeonDefinition Definition()
    {
        var start=new LocalDungeonRoom(0,0,1,[],1);
        return new(201,100,0,2,0,start){BasisLevel=100,Difficulty=1,EntryFatigueCost=4,RoomFatigueCost=0,DisableClearReward=true,
            ResourceHash=new('B',64),Rooms=[start,new(1,0,2,[],13),new(2,0,3,[new(9,100,3)],4),new(1,1,4,[],2)]};
    }
    private static LocalWeiyangRunSelection Selection()=>new(0,
        [new("common",new(1,0),new(11,100,0)),new("common",new(1,0),new(12,100,0)),new("follower",new(1,1),new(407000676,100,1))]);
    private static LocalWeiyangRunPlan Plan(Catalog catalog,LocalWeiyangRunSelection? selection=null,Func<int,int>? random=null)
        =>LocalWeiyangRunPlanner.Plan(catalog,101,RunId,7,Policy,random??(_=>0),
            (input,draw)=>{Check.Equal(201U,input.Dungeon.Id);Check.Equal(0,draw(10));return selection??Selection();},catalog.Project,id=>id is 9 or 11 or 12 or 407000676);
    private static Task Frozen()
    {
        var catalog=new Catalog();int calls=0;var plan=Plan(catalog,random:bound=>{calls++;Check.Equal(10,bound);return 0;});
        Check.Equal(1,calls);Check.Equal(Policy,plan.Policy);Check.Equal(RunId,plan.RunId);Check.Equal(101U,plan.Compass.ItemId);
        Check.Equal(3,plan.DynamicSpawns.Length);Check.Equal(4,plan.Definition.Rooms.Sum(r=>r.Monsters.Length));
        Check.Equal(0,plan.Definition.Start.Monsters.Length);Check.True(!plan.Definition.UsesOrdinaryRewards&&!plan.Definition.UsesOrdinaryMonsterDrops);
        Check.Equal(10000U,plan.DynamicSpawns[0].Monster.NativeSpawnIndex!.Value);Check.Equal(10001U,plan.DynamicSpawns[1].Monster.NativeSpawnIndex!.Value);
        Check.Equal(new LocalWeiyangEventPosition(300,400,0),plan.DynamicSpawns[1].EventPosition);
        Check.True(!plan.DynamicSpawns[0].DeferredByAltar&&plan.DynamicSpawns[2].DeferredByAltar);
        Check.True(plan.Definition.Rooms.Single(r=>r.X==2).Monsters is [{Code:9,Type:3,NativeSpawnIndex:null}]);
        var allocation=new LocalDungeonActorSpace(Guid.NewGuid());var reserved=allocation.Reserve(allocation.Owner,plan.Definition);Check.Equal((ushort)402,reserved.First);Check.Equal(406,reserved.Next.NextActor);
        Check.Equal(plan.Hash,LocalWeiyangRunPlanner.Validate(plan,catalog,catalog.Project,id=>id is 9 or 11 or 12 or 407000676).Hash);
        Check.Equal(0,catalog.Static.Rooms.Sum(r=>r.Monsters.Count(m=>m.NativeSpawnIndex is not null)));
        return Task.CompletedTask;
    }
    private static Task Rejected()
    {
        var catalog=new Catalog();var selection=Selection();
        Check.Throws<InvalidDataException>(()=>Plan(catalog,selection with {Spawns=selection.Spawns.RemoveAt(0)}));
        Check.Throws<InvalidDataException>(()=>Plan(catalog,selection with {Spawns=selection.Spawns.SetItem(0,selection.Spawns[0] with {Room=new(0,0)})}));
        Check.Throws<InvalidDataException>(()=>Plan(catalog,selection with {Spawns=selection.Spawns.SetItem(0,selection.Spawns[0] with {Room=new(0,1)})}));
        Check.Throws<InvalidDataException>(()=>Plan(catalog,selection with {Spawns=selection.Spawns.SetItem(0,selection.Spawns[0] with {Room=new(1,1)})}));
        Check.Throws<InvalidDataException>(()=>Plan(catalog,selection with {Spawns=selection.Spawns.SetItem(0,selection.Spawns[0] with {Monster=new(13,100,0)})}));
        Check.Throws<InvalidDataException>(()=>Plan(catalog,selection with {Spawns=selection.Spawns.SetItem(0,selection.Spawns[0] with {Monster=new(11,100,0){Dummy=true}})}));
        Check.Throws<InvalidDataException>(()=>Plan(catalog,selection with {MazeIndex=1}));
        Check.Throws<InvalidDataException>(()=>Plan(catalog,random:_=>10));
        var wrongGates=new Catalog();wrongGates.Static=wrongGates.Static with {Rooms=wrongGates.Static.Rooms.Select(r=>r.X==1&&r.Y==0?r with {Gates=0}:r).ToImmutableArray()};
        Check.Throws<InvalidDataException>(()=>Plan(wrongGates));
        catalog.Static=catalog.Static with {Rooms=catalog.Static.Rooms.Select(r=>r.X==2?r with {Monsters=[]}:r).ToImmutableArray()};
        Check.Throws<InvalidDataException>(()=>Plan(catalog));
        catalog=new Catalog();var plan=Plan(catalog);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangRunPlanner.Validate(plan with {Seed=8},catalog,catalog.Project,_=>true));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangRunPlanner.Validate(plan with {Hash=new('F',64)},catalog,catalog.Project,_=>true));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangRunPlanner.Plan(catalog,999,RunId,7,Policy,_=>0,(_,_)=>selection,catalog.Project,_=>true));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangRunPlanner.Plan(catalog,101,RunId,7,Policy,_=>0,(_,draw)=>{draw(0);return selection;},catalog.Project,_=>true));
        return Task.CompletedTask;
    }
    private static Task Production()
    {
        var catalog=new Catalog();var seen=new List<int>();
        var plan=LocalWeiyangRunPlanner.Production(catalog,101,RunId,7,bound=>{seen.Add(bound);return bound-1;},catalog.Project,_=>true);
        Check.Equal(LocalWeiyangSampling.Policy,plan.Policy);Check.True(seen.SequenceEqual(new[]{100,2,1,2,1,1,2}));
        Check.True(plan.DynamicSpawns.Where(s=>s.Role=="common").All(s=>s.Room==new LocalWeiyangGridPoint(1,0)&&!s.DeferredByAltar));
        Check.True(plan.DynamicSpawns.Where(s=>s.Role=="follower").All(s=>s.Room==new LocalWeiyangGridPoint(1,1)&&s.DeferredByAltar));
        Check.True(plan.DynamicSpawns.Take(2).All(s=>s.Monster.Code==12));Check.Equal(0,plan.DynamicSpawns[2].EventPositionIndex);
        Check.Equal(plan.Hash,LocalWeiyangRunPlanner.Validate(plan,catalog,catalog.Project,_=>true).Hash);
        var infused=new LocalWeiyangCompassState(Native10:4,NormalMonsterCount:6);
        var fused=LocalWeiyangRunPlanner.Production(catalog,101,RunId,7,_=>0,catalog.Project,_=>true,infused);
        Check.Equal(6,fused.DynamicSpawns.Count(row=>row.Role=="common"));
        Check.Equal(fused.Hash,LocalWeiyangRunPlanner.Validate(fused,catalog,catalog.Project,_=>true,infused).Hash);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangRunPlanner.Validate(fused,catalog,catalog.Project,_=>true,infused with {Native10=3}));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangRunPlanner.Validate(fused,catalog,catalog.Project,_=>true,infused with {Native10=33,NormalMonsterCount=35}));
        Check.Equal(1,LocalWeiyangSampling.Weighted(new ulong[]{0,10},_=>0));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangSampling.Weighted(new ulong[]{0,0},_=>0));
        catalog.MazeWeights=[89,11];var second=LocalWeiyangRunPlanner.Production(catalog,101,RunId,7,bound=>bound==100?89:0,catalog.Project,_=>true);
        Check.Equal((byte)1,second.Selection.MazeIndex);Check.Equal((byte)1,second.Definition.MazeIndex);
        Check.Equal(second.Hash,LocalWeiyangRunPlanner.Validate(second,catalog,catalog.Project,_=>true).Hash);
        catalog.MazeWeights=[null,100];Check.Throws<InvalidDataException>(()=>LocalWeiyangRunPlanner.Production(catalog,101,RunId,7,_=>0,catalog.Project,_=>true));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF directory is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalWeiyangDungeonCatalog(provider);catalog.Prepare();
        var dungeon=catalog.GetDungeonResource(400000187)!;var maps=provider.ReadIndex("map",1048576);var monsters=provider.ReadIndex("monster",1048576);var dungeons=provider.ReadIndex("dungeon",1048576);
        LocalWeiyangStaticProjection Project(uint id,byte maze)=>new(catalog.GetDungeonResource(id)!.Hash,
            LocalDungeonCatalog.ParseDefinition(id,provider.ReadText(dungeons.Entries[id],1048576),map=>provider.ReadDungeonMapText(maps.Entries[map],1048576),
                code=>monsters.Entries.ContainsKey(code),maze,mainline:true)!);
        var plan=LocalWeiyangRunPlanner.Plan(catalog,490015175,RunId,7,Policy,_=>0,(input,_)=>
        {
            var room=input.Dungeon.Mazes[0].Maps.First(m=>m.Kind=="map"&&!input.Dungeon.Mazes[0].Starts.Contains(new(m.X,m.Y))&&m.Resources[0].EventPositions.Length==20);
            // An explicit test vector, not the production allocation policy.
            return new(0,Enumerable.Range(0,input.Dungeon.MonsterCounts["common"])
                .Select(_=>new LocalWeiyangRunSpawnChoice("common",new(room.X,room.Y),new(input.Dungeon.MonsterPools["common"][0],100,0))).ToImmutableArray());
        },Project,code=>monsters.Entries.ContainsKey(code));
        Check.Equal(21,plan.DynamicSpawns.Length);Check.Equal(1,plan.Definition.Rooms.Sum(r=>r.Monsters.Count(m=>m.Type==3)));
        Check.Equal(0,plan.DynamicSpawns[20].EventPositionIndex);Check.Equal(plan.DynamicSpawns[0].EventPosition,plan.DynamicSpawns[20].EventPosition);
        Check.Equal(dungeon.Hash,plan.Resources.Dungeon.Hash);
        var trialState=new LocalWeiyangCompassState(149,144,148,76,27,44);
        LocalWeiyangRunPlan Trial(LocalWeiyangCompassState state)=>LocalWeiyangRunPlanner.Production(catalog,490016491,RunId,7,
            _=>0,Project,code=>monsters.Entries.ContainsKey(code),state);
        var trial=Trial(trialState);
        Check.Equal(400000889U,trial.Definition.Id);
        Check.True(trial.Definition.Rooms.SelectMany(r=>r.Monsters).ToArray() is [{Code:407000742,Type:3,NativeSpawnIndex:null}]);
        Check.True(trial.DynamicSpawns.IsEmpty);
        Check.Equal(0,trial.Resources.AddedVillainCount);
        Check.Equal(trial.Hash,LocalWeiyangRunPlanner.Validate(trial,catalog,Project,code=>monsters.Entries.ContainsKey(code),trialState).Hash);
        var trialWithDrop=Trial(trialState with {First=173});
        Check.True(trialWithDrop.DynamicSpawns.IsEmpty);
        Check.Equal(new LocalWeiyangDropBonus(25,0,0),trialWithDrop.Resources.DropBonus);
        var fusedTrialState=trialState with {Native10=9,NormalMonsterCount=1};
        var fusedTrial=Trial(fusedTrialState);
        Check.True(fusedTrial.DynamicSpawns.IsEmpty);
        Check.Equal(fusedTrial.Hash,LocalWeiyangRunPlanner.Validate(fusedTrial,catalog,Project,code=>monsters.Entries.ContainsKey(code),fusedTrialState).Hash);
        Check.Throws<InvalidDataException>(()=>Trial(fusedTrialState with {NormalMonsterCount=2}));
        // These are the four registered Villain*.mob identities, in compass option order.
        uint[] villains=[407000676,407000677,407000678,407000683];
        // Floor six is the first floor whose compass table can actually roll these four options.
        foreach(uint ticket in new uint[]{490015275,490015278})
        {
            LocalWeiyangRunPlan Roll(LocalWeiyangCompassState state)=>LocalWeiyangRunPlanner.Production(catalog,ticket,RunId,7,
                _=>0,Project,code=>monsters.Entries.ContainsKey(code),state);
            var plain=Roll(new());
            Check.Equal(LocalWeiyangSampling.Policy,plain.Policy);
            // An admission frozen before compass effects were implemented keeps its old actor allocation.
            Check.Equal(plain.Hash,LocalWeiyangRunPlanner.Validate(plain,catalog,Project,code=>monsters.Entries.ContainsKey(code),new(146)).Hash);
            for(byte slot=0;slot<villains.Length;slot++)
            {
                var state=new LocalWeiyangCompassState((byte)(146+slot));
                var extra=Roll(state);
                Check.Equal(plain.DynamicSpawns.Length+1,extra.DynamicSpawns.Length);
                Check.Equal(LocalWeiyangRunPlanner.CompassEffectsPolicy,extra.Policy);
                var spawn=extra.DynamicSpawns.Single(s=>s.Role=="villain");
                Check.Equal(villains[slot],spawn.Monster.Code);
                Check.Equal(extra.Hash,LocalWeiyangRunPlanner.Validate(extra,catalog,Project,code=>monsters.Entries.ContainsKey(code),state).Hash);
                Check.Throws<InvalidDataException>(()=>LocalWeiyangRunPlanner.Validate(extra,catalog,Project,code=>monsters.Entries.ContainsKey(code),new(First:145)));
            }
        }
        var stacked=new LocalWeiyangCompassState(First:146,Second:149,Third:146);
        var high=LocalWeiyangRunPlanner.Production(catalog,catalog.Floors[^1].Compasses[0].ItemId,RunId,7,_=>0,Project,
            code=>monsters.Entries.ContainsKey(code),stacked);
        Check.True(high.DynamicSpawns.Where(s=>s.Role=="villain").Select(s=>s.Monster.Code)
            .SequenceEqual(new uint[]{villains[0],villains[3],villains[0]}));
        foreach(var floor in catalog.Floors)
        {
            var actual=LocalWeiyangRunPlanner.Production(catalog,floor.Compasses[0].ItemId,RunId,7,_=>0,Project,code=>monsters.Entries.ContainsKey(code));
            Check.Equal(floor.Number,actual.Compass.Floor);
            Check.Equal(actual.Resources.Dungeon.MonsterCounts.Sum(p=>p.Value),actual.DynamicSpawns.Length);
            Check.Equal(actual.Hash,LocalWeiyangRunPlanner.Validate(actual,catalog,Project,code=>monsters.Entries.ContainsKey(code)).Hash);
        }
        return Task.CompletedTask;
    }
}
