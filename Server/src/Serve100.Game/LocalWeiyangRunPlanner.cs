using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Serve100.Game;

// The resolver supplies strictly parsed, pre-prepared static actors. It must not
// read PVF inside a gameplay writer. SourceHash is the corresponding DGN fact hash.
public sealed record LocalWeiyangStaticProjection(string SourceHash,LocalDungeonDefinition Definition)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<LocalWeiyangStaticChestQualification> StaticChests {get;init;}
}
public sealed record LocalWeiyangRunResources(string CatalogHash,LocalWeiyangCompassTemplate Compass,
    LocalWeiyangFloorResource Floor,LocalWeiyangDungeonResource Dungeon,ImmutableArray<LocalWeiyangStaticProjection> StaticProjections)
{
    // The final entries of the villain pool are guaranteed spawns in compass slot order.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int AddedVillainCount {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalWeiyangDropBonus? DropBonus {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<LocalWeiyangBuffResource> RevivalBuffs {get;init;}
}
public sealed record LocalWeiyangRunSpawnChoice(string Role,LocalWeiyangGridPoint Room,LocalDungeonMonster Monster);
public sealed record LocalWeiyangRunSelection(byte MazeIndex,ImmutableArray<LocalWeiyangRunSpawnChoice> Spawns);
public sealed record LocalWeiyangRunSpawn(string Role,LocalWeiyangGridPoint Room,int RoomIndex,int EventPositionIndex,
    LocalWeiyangEventPosition EventPosition,LocalDungeonMonster Monster,bool DeferredByAltar);
public sealed record LocalWeiyangRunPlan(string Policy,Guid RunId,uint Seed,LocalWeiyangRunResources Resources,
    LocalWeiyangCompassTemplate Compass,LocalWeiyangRunSelection Selection,LocalDungeonDefinition Definition,
    ImmutableArray<LocalWeiyangRunSpawn> DynamicSpawns,ImmutableArray<LocalWeiyangRandomSample> Samples,string Hash);

public static class LocalWeiyangRunPlanner
{
    public const string CompassEffectsPolicy="LocalWeiyangCompassEffects/v2";
    public static string ProductionPolicy(LocalWeiyangCompassState? state)=>
        state is not null&&state.BuffIds().Any(id=>id is >=146 and <=149 or >=173 and <=178)?CompassEffectsPolicy:LocalWeiyangSampling.Policy;
    // Cache by immutable plan identity. Copies made with "with" and deserialized
    // plans must establish their own signature even if they carry the original hash.
    private static readonly ConditionalWeakTable<LocalWeiyangRunPlan,string> VerifiedSignatures=new();
    public static void RequireFrozenSignature(LocalWeiyangRunPlan plan)=>VerifiedSignatures.GetValue(plan,static candidate=>
    {
        if(candidate.Policy!=CompassEffectsPolicy&&(candidate.Resources.AddedVillainCount!=0||candidate.Resources.DropBonus is not null)
            ||Signature(candidate)!=candidate.Hash)throw new InvalidDataException("Weiyang frozen run payload differs from its complete entry hash");
        return candidate.Hash;
    });
    public static LocalWeiyangRunPlan Production(ILocalWeiyangDungeonCatalog catalog,uint compass,Guid run,uint seed,
        Func<int,int> random,Func<uint,byte,LocalWeiyangStaticProjection> projection,Func<uint,bool> knownMonster,LocalWeiyangCompassState? state=null)
        =>Plan(catalog,compass,run,seed,ProductionPolicy(state),random,ProductionSampler,projection,knownMonster,state);

    public static LocalWeiyangRunPlan Plan(ILocalWeiyangDungeonCatalog catalog,uint compass,Guid run,uint seed,string policy,
        Func<int,int> random,Func<LocalWeiyangRunResources,Func<int,int>,LocalWeiyangRunSelection> sampler,
        Func<uint,byte,LocalWeiyangStaticProjection> projection,Func<uint,bool> knownMonster,LocalWeiyangCompassState? state=null)
    {
        if(run==Guid.Empty||string.IsNullOrWhiteSpace(policy)||policy.Length>128)throw new InvalidDataException("Weiyang run identity or sampling policy is absent");
        var resources=Prepare(catalog,compass,projection,knownMonster,state,policy);var draw=new LocalWeiyangSampling.Draw(random);
        var selection=sampler(resources,draw.Next)??throw new InvalidDataException("Weiyang sampler returned no allocation");
        return Freeze(resources,run,seed,policy,selection,draw.Samples,knownMonster);
    }
    public static LocalWeiyangRunSelection ProductionSampler(LocalWeiyangRunResources input,Func<int,int> random)
    {
        var mazes=input.Dungeon.Mazes;
        if(mazes.Length>1&&mazes.Any(m=>m.ChanceWeight is null))throw new InvalidDataException("Weiyang multiple maze source lacks a declared chance weight");
        int index=LocalWeiyangSampling.Weighted(mazes.Select(m=>(ulong)(m.ChanceWeight??1U)).ToArray(),random);
        var maze=mazes[index];var definition=input.StaticProjections.Single(p=>p.Definition.MazeIndex==maze.Index).Definition;
        var rooms=EligibleRooms(maze,definition).ToArray();var altars=NativeAltars(input.Dungeon);var spawns=ImmutableArray.CreateBuilder<LocalWeiyangRunSpawnChoice>();
        foreach(var role in input.Dungeon.MonsterCounts.OrderBy(p=>p.Key,StringComparer.Ordinal))
        {
            if(role.Value==0)continue;
            if(rooms.Length==0||!input.Dungeon.MonsterPools.TryGetValue(role.Key,out var pool)||pool.IsDefaultOrEmpty)
                throw new InvalidDataException("Weiyang dynamic count lacks legal rooms or a source pool");
            int guaranteed=role.Key=="villain"?input.AddedVillainCount:0;
            int baseCount=role.Value-guaranteed,basePool=pool.Length-guaranteed;
            for(int i=0;i<role.Value;i++)
            {
                uint code=i<baseCount?pool[random(basePool)]:pool[basePool+i-baseCount];
                var legal=rooms.Where(room=>!altars.Contains(new(room.X,room.Y))||LocalWeiyangAltarRules.NativeSupportsTemplate(code)).ToArray();
                if(legal.Length==0)throw new InvalidDataException("Weiyang monster template has no native-creatable room");
                var room=legal[random(legal.Length)];
                // PVF basis level and the native ordinary category are explicit
                // local generation choices; role labels do not imply champion ranks.
                spawns.Add(new(role.Key,new(room.X,room.Y),new(code,input.Dungeon.BasisLevel,0)));
            }
        }
        return new(maze.Index,spawns.ToImmutable());
    }
    public static LocalWeiyangRunPlan Validate(LocalWeiyangRunPlan plan,ILocalWeiyangDungeonCatalog catalog,
        Func<uint,byte,LocalWeiyangStaticProjection> projection,Func<uint,bool> knownMonster,LocalWeiyangCompassState? state=null)
    {
        var resources=Prepare(catalog,plan.Compass.ItemId,projection,knownMonster,state,plan.Policy);
        var expected=Freeze(resources,plan.RunId,plan.Seed,plan.Policy,plan.Selection,plan.Samples,knownMonster);
        RequireFrozenSignature(plan);
        if(plan.Hash!=expected.Hash)throw new InvalidDataException("Weiyang frozen run differs from its complete resource and allocation input");
        if(plan.Policy is LocalWeiyangSampling.Policy or CompassEffectsPolicy)
        {
            var replay=new LocalWeiyangSampling.Replay(plan.Samples);var selected=ProductionSampler(resources,replay.Next);replay.Complete();
            if(JsonSerializer.Serialize(selected)!=JsonSerializer.Serialize(plan.Selection))throw new InvalidDataException("Weiyang allocation differs from its frozen production samples");
        }
        return expected;
    }
    private static LocalWeiyangRunResources Prepare(ILocalWeiyangDungeonCatalog catalog,uint item,
        Func<uint,byte,LocalWeiyangStaticProjection> projection,Func<uint,bool> knownMonster,LocalWeiyangCompassState? state,string policy)
    {
        var compass=catalog.GetCompassTemplate(item)??throw new InvalidDataException("Weiyang compass template is unavailable");
        var floor=catalog.GetFloor(compass.Floor)??throw new InvalidDataException("Weiyang compass floor is unavailable");
        var dungeon=catalog.GetDungeonResource(compass.DungeonId)??throw new InvalidDataException("Weiyang compass dungeon is unavailable");
        if(!LocalWeiyangSampling.IsHash(catalog.Hash)||!LocalWeiyangSampling.IsHash(dungeon.Hash)||compass.CompassType!=0||compass.StackLimit!=1||floor.Number!=compass.Floor
            ||!floor.Compasses.Any(c=>c.ItemId==compass.ItemId&&JsonSerializer.Serialize(c)==JsonSerializer.Serialize(compass))
            ||dungeon.Mazes.IsDefaultOrEmpty||dungeon.Mazes.Select(m=>m.Index).Distinct().Count()!=dungeon.Mazes.Length
            ||dungeon.MonsterCounts.Any(p=>p.Value<0||p.Value>ushort.MaxValue)||dungeon.MonsterCounts.Sum(p=>(long)p.Value)>ushort.MaxValue-402)
            throw new InvalidDataException("Weiyang run source identity or count is incomplete");
        bool fixedTrial=HasFixedTrialLayout(compass,dungeon);
        if(state is {Native10:>0})
        {
            int normal=FusedNormalMonsterCount(floor,dungeon.MonsterCounts.GetValueOrDefault("common"),state.Native10);
            if(normal!=state.NormalMonsterCount)
                throw new InvalidDataException("Fused compass monster count differs from its floor and magic power");
            dungeon=dungeon with {MonsterCounts=dungeon.MonsterCounts.SetItem("common",fixedTrial?0:normal)};
        }
        int addedVillains=0;
        LocalWeiyangDropBonus? dropBonus=null;
        if(policy==CompassEffectsPolicy)
        {
            if(state is null||ProductionPolicy(state)!=policy)throw new InvalidDataException("Compass effect policy requires an effective ticket");
            dropBonus=LocalWeiyangDropBonus.FromCompass(catalog,state);
            var extra=CompassVillains(catalog,state);
            addedVillains=fixedTrial?0:extra.Length;
            if(addedVillains>0)
            {
                var original=dungeon.MonsterPools.GetValueOrDefault("villain",ImmutableArray<uint>.Empty);
                dungeon=dungeon with
                {
                    MonsterCounts=dungeon.MonsterCounts.SetItem("villain",checked(dungeon.MonsterCounts.GetValueOrDefault("villain")+addedVillains)),
                    MonsterPools=dungeon.MonsterPools.SetItem("villain",original.AddRange(extra))
                };
            }
        }
        var projections=ImmutableArray.CreateBuilder<LocalWeiyangStaticProjection>();
        foreach(var maze in dungeon.Mazes)
        {
            var parsed=projection(dungeon.Id,maze.Index)??throw new InvalidDataException("Weiyang static projection is absent");var definition=parsed.Definition;
            if(parsed.SourceHash!=dungeon.Hash||definition.Id!=dungeon.Id||definition.MazeIndex!=maze.Index
                ||definition.MinimumLevel!=dungeon.MinimumLevel||definition.BasisLevel!=dungeon.BasisLevel||definition.Difficulty!=dungeon.Difficulty
                ||definition.EntryFatigueCost!=dungeon.EntryFatigue||definition.RoomFatigueCost!=0||definition.DisableClearReward!=dungeon.DisableClearReward||!LocalWeiyangSampling.IsHash(definition.ResourceHash)
                ||maze.Starts.IsDefaultOrEmpty||maze.Bosses.IsDefaultOrEmpty||definition.Start.X!=maze.Starts[0].X||definition.Start.Y!=maze.Starts[0].Y
                ||definition.BossX!=maze.Bosses[0].X||definition.BossY!=maze.Bosses[0].Y||maze.Maps.Any(m=>m.Kind=="layered")
                ||definition.Rooms.Length!=maze.Maps.Length||definition.Rooms.Any(room=>!maze.Maps.Any(m=>m.X==room.X&&m.Y==room.Y&&m.Resources.Any(r=>r.Id==room.MapId))))
                throw new InvalidDataException("Weiyang static projection differs from its selected resource maze");
            var rooms=LocalDungeonNavigation.OrderedRooms(definition);
            if(rooms.Any(r=>r.CinematicLayer is not null||!r.Companions.IsEmpty||r.Monsters.Any(m=>m.Code==0||m.Level==0||!knownMonster(m.Code)
                    ||m.Type>3||m.AiScriptIndex is not null||m.NativeSpawnIndex is not null||m.HellPhase!=0))
                ||!rooms.Single(r=>r.X==definition.BossX&&r.Y==definition.BossY).Monsters.Any(m=>m.Type==3&&m.BlocksRoom&&!m.Dummy))
                throw new InvalidDataException("Weiyang static actors or final Boss are not qualified");
            RequireGeometry(maze,definition,rooms);
            var eligible=EligibleRooms(maze,definition).ToArray();var altarPoints=NativeAltars(dungeon);
            foreach(var count in dungeon.MonsterCounts.Where(p=>p.Value>0))
            {
                if(!dungeon.MonsterPools.TryGetValue(count.Key,out var pool)||pool.IsDefaultOrEmpty
                    ||pool.Any(code=>!knownMonster(code)||!eligible.Any(room=>!altarPoints.Contains(new(room.X,room.Y))||LocalWeiyangAltarRules.NativeSupportsTemplate(code))))
                    throw new InvalidDataException("Weiyang dynamic source pool has a template without any native-creatable room");
            }
            projections.Add(parsed);
        }
        var revivalBuffs=state?.BuffIds().Select(id=>catalog.GetBuff(id)).OfType<LocalWeiyangBuffResource>()
            .Where(buff=>buff.Kind=="LimitMemberCoinLimit").DistinctBy(buff=>buff.Id).ToImmutableArray()??[];
        foreach(var buff in revivalBuffs)LocalWeiyangRevivalRules.MemberLimit(buff);
        return new(catalog.Hash,compass,floor,dungeon,projections.ToImmutable())
            {AddedVillainCount=addedVillains,DropBonus=dropBonus,RevivalBuffs=revivalBuffs.IsEmpty?default:revivalBuffs};
    }
    internal static bool HasFixedTrialLayout(LocalWeiyangCompassTemplate compass,LocalWeiyangDungeonResource dungeon)
        =>compass.UpgradeValues is [_,_,_,_,_,1,_]&&dungeon.Type=="miang devil palace special"
            &&dungeon.MonsterCounts.Values.All(count=>count==0)&&dungeon.NativeAlterMapValues.IsEmpty
            &&dungeon.Mazes is [var maze]&&maze.Maps.Length==2&&maze.Starts is [var start]&&maze.Bosses is [var boss]&&start!=boss;

    internal static int FusedNormalMonsterCount(LocalWeiyangFloorResource floor,int baseCount,ushort power)
    {
        int limit=LocalWeiyangCompassCraftRules.PowerLimit(floor,out int perMonster);
        if(power>limit)throw new InvalidDataException("Fused compass monster count differs from its floor and magic power");
        return baseCount+power/perMonster;
    }
    private static ImmutableArray<uint> CompassVillains(ILocalWeiyangDungeonCatalog catalog,LocalWeiyangCompassState state)
    {
        var codes=ImmutableArray.CreateBuilder<uint>();
        foreach(byte id in state.BuffIds())
        {
            if(id is <146 or >149)continue;
            // Verified against the four Villain*.mob registrations in monster.lst.
            var buff=catalog.GetBuff(id);
            uint code=buff?.Kind switch
            {
                "AddVillainFirst"=>407000676,"AddVillainSecond"=>407000677,
                "AddVillainThrid"=>407000678,"AddVillainFourth"=>407000683,
                _=>throw new InvalidDataException("Unknown Weiyang compass villain")
            };
            if(buff.NativeTokens is not [_, "1", "0", _])throw new InvalidDataException("Unsupported Weiyang compass villain count");
            codes.Add(code);
        }
        return codes.ToImmutable();
    }
    private static void RequireGeometry(LocalWeiyangMazeResource maze,LocalDungeonDefinition definition,ImmutableArray<LocalDungeonRoom> rooms)
    {
        int stride=maze.Greed.Length==maze.Width*maze.Height*2?2:1;
        if(maze.Width<=0||maze.Height<=0||maze.Greed.Length!=maze.Width*maze.Height*stride)throw new InvalidDataException("Weiyang maze gate grid is invalid");
        foreach(var room in rooms)
        {
            if(room.X>=maze.Width||room.Y>=maze.Height)throw new InvalidDataException("Weiyang room leaves its maze bounds");
            int at=(room.Y*maze.Width+room.X)*stride;char gate=maze.Greed[at];
            if(gate is <'A' or >'P'||stride==2&&maze.Greed[at+1]!=gate||room.Gates!=gate-'A')
                throw new InvalidDataException("Weiyang static room gates differ from their PVF maze");
        }
        var reached=new HashSet<(byte,byte)>{(definition.Start.X,definition.Start.Y)};var pending=new Queue<LocalDungeonRoom>();pending.Enqueue(definition.Start);
        while(pending.TryDequeue(out var room))foreach(var (dx,dy,exit,entry) in new[]{(1,0,1,4),(0,-1,2,8),(-1,0,4,1),(0,1,8,2)})
        {
            var next=rooms.FirstOrDefault(r=>r.X==room.X+dx&&r.Y==room.Y+dy);
            if(next is not null&&(room.Gates&exit)!=0&&(next.Gates&entry)!=0&&reached.Add((next.X,next.Y)))pending.Enqueue(next);
        }
        if(reached.Count!=rooms.Length)throw new InvalidDataException("Weiyang maze contains unreachable rooms");
    }
    private static IEnumerable<LocalDungeonRoom> EligibleRooms(LocalWeiyangMazeResource maze,LocalDungeonDefinition definition)
        =>LocalDungeonNavigation.OrderedRooms(definition).Where(room=>(room.X!=definition.Start.X||room.Y!=definition.Start.Y)
            &&!room.Monsters.Any(m=>m.Type==3&&m.BlocksRoom&&!m.Dummy)
            &&maze.Maps.Single(m=>m.X==room.X&&m.Y==room.Y).Resources.Single(m=>m.Id==room.MapId).EventPositions.Length>0);
    private static ImmutableHashSet<LocalWeiyangGridPoint> NativeAltars(LocalWeiyangDungeonResource dungeon)
    {
        if(dungeon.NativeAlterMapValues.Length%2!=0)throw new InvalidDataException("Weiyang altar coordinates are incomplete");
        return dungeon.NativeAlterMapValues.Chunk(2).Select(row=>
        {
            if(row[0] is <0 or >255||row[1] is <0 or >255)throw new InvalidDataException("Weiyang altar coordinate exceeds native bounds");
            return new LocalWeiyangGridPoint((byte)row[0],(byte)row[1]);
        }).ToImmutableHashSet();
    }
    private static LocalWeiyangRunPlan Freeze(LocalWeiyangRunResources resources,Guid run,uint seed,string policy,
        LocalWeiyangRunSelection selection,ImmutableArray<LocalWeiyangRandomSample> samples,Func<uint,bool> knownMonster)
    {
        if(run==Guid.Empty||string.IsNullOrWhiteSpace(policy)||selection.Spawns.IsDefault||samples.IsDefault||selection.Spawns.Length>ushort.MaxValue-402)
            throw new InvalidDataException("Weiyang frozen allocation input is incomplete");
        var maze=resources.Dungeon.Mazes.SingleOrDefault(m=>m.Index==selection.MazeIndex)??throw new InvalidDataException("Weiyang selected maze is absent");
        var original=resources.StaticProjections.Single(p=>p.Definition.MazeIndex==maze.Index).Definition;
        var eligible=EligibleRooms(maze,original).ToDictionary(r=>new LocalWeiyangGridPoint(r.X,r.Y));
        foreach(var count in resources.Dungeon.MonsterCounts)
            if(selection.Spawns.Count(s=>s.Role==count.Key)!=count.Value)throw new InvalidDataException("Weiyang allocation changes its fixed PVF monster count");
        var altars=NativeAltars(resources.Dungeon);
        if(altars.Any(point=>!eligible.ContainsKey(point)))throw new InvalidDataException("Weiyang altar coordinate has no eligible room");
        var rooms=LocalDungeonNavigation.OrderedRooms(original).ToDictionary(r=>new LocalWeiyangGridPoint(r.X,r.Y));
        var frozen=ImmutableArray.CreateBuilder<LocalWeiyangRunSpawn>();
        foreach(var choice in selection.Spawns)
        {
            if(!resources.Dungeon.MonsterCounts.ContainsKey(choice.Role)||!resources.Dungeon.MonsterPools.TryGetValue(choice.Role,out var pool)
                ||!pool.Contains(choice.Monster.Code)||!knownMonster(choice.Monster.Code)||!eligible.ContainsKey(choice.Room)
                ||altars.Contains(choice.Room)&&!LocalWeiyangAltarRules.NativeSupportsTemplate(choice.Monster.Code)
                ||choice.Monster is not {Level:>0,Type:<=3,BlocksRoom:true,Dummy:false,AiScriptIndex:null,NativeSpawnIndex:null,HellPhase:0})
                throw new InvalidDataException("Weiyang spawn differs from its role pool or legal room");
            var room=rooms[choice.Room];var map=maze.Maps.Single(m=>m.X==room.X&&m.Y==room.Y).Resources.Single(m=>m.Id==room.MapId);
            int nativeOrdinal=room.Monsters.Count(m=>resources.Dungeon.MonsterPools.Values.Any(p=>p.Contains(m.Code)));
            int eventIndex=nativeOrdinal%map.EventPositions.Length;var monster=choice.Monster with {NativeSpawnIndex=10000U+(uint)nativeOrdinal};
            frozen.Add(new(choice.Role,choice.Room,room.Monsters.Length,eventIndex,map.EventPositions[eventIndex],monster,altars.Contains(choice.Room)));
            rooms[choice.Room]=room with {Monsters=room.Monsters.Add(monster)};
        }
        var ordered=rooms.Values.OrderBy(r=>r.Y).ThenBy(r=>r.X).ToImmutableArray();
        string hash=LocalWeiyangSampling.Hash(policy+"\n"+resources.CatalogHash+"\n"+original.ResourceHash+"\n"+seed+"\n"+JsonSerializer.Serialize(selection));
        var definition=original with {Rooms=ordered,Start=rooms[new(original.Start.X,original.Start.Y)],ResourceHash=hash,
            UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false};
        LocalDungeonNavigation.OrderedRooms(definition);
        var plan=new LocalWeiyangRunPlan(policy,run,seed,resources,resources.Compass,selection,definition,frozen.ToImmutable(),samples,"");
        var signed=plan with {Hash=Signature(plan)};
        VerifiedSignatures.Add(signed,signed.Hash);
        return signed;
    }
    private static string Signature(LocalWeiyangRunPlan plan)=>LocalWeiyangSampling.Hash(JsonSerializer.Serialize(new
    {
        plan.Policy,plan.RunId,plan.Seed,plan.Resources.CatalogHash,plan.Compass,plan.Resources.Floor,
        Dungeon=new {plan.Resources.Dungeon.Id,plan.Resources.Dungeon.Type,plan.Resources.Dungeon.MinimumLevel,plan.Resources.Dungeon.BasisLevel,
            plan.Resources.Dungeon.Difficulty,plan.Resources.Dungeon.PartyLimit,plan.Resources.Dungeon.EntryFatigue,plan.Resources.Dungeon.MinimumFatigue,
            plan.Resources.Dungeon.RewardCard,plan.Resources.Dungeon.ResultBoard,plan.Resources.Dungeon.DisableClearReward,plan.Resources.Dungeon.Mazes,
            Counts=plan.Resources.Dungeon.MonsterCounts.OrderBy(p=>p.Key,StringComparer.Ordinal).ToArray(),Pools=plan.Resources.Dungeon.MonsterPools.OrderBy(p=>p.Key,StringComparer.Ordinal).ToArray(),
            plan.Resources.Dungeon.NativeAlterMapValues,plan.Resources.Dungeon.Source,plan.Resources.Dungeon.Hash},
        plan.Resources.StaticProjections,plan.Selection,plan.Definition,plan.DynamicSpawns,plan.Samples
    })+(plan.Policy==CompassEffectsPolicy?"\n"+JsonSerializer.Serialize(new {plan.Resources.AddedVillainCount,plan.Resources.DropBonus}):"")
        +(plan.Resources.Dungeon.SourceCoinLimit is not null||!plan.Resources.RevivalBuffs.IsDefaultOrEmpty
            ?"\n"+JsonSerializer.Serialize(new {plan.Resources.Dungeon.SourceCoinLimit,
                RevivalBuffs=plan.Resources.RevivalBuffs.IsDefault?ImmutableArray<LocalWeiyangBuffResource>.Empty:plan.Resources.RevivalBuffs}):""));
}
