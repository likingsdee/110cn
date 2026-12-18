using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

// Synthetic source/resources, real bounded owner sessions. No test is executed under the user's deferred-validation instruction.
internal static partial class LocalRaidSharedPartyTests
{
    public static IEnumerable<(string,Func<Task>)> PersonalSceneCases()
    {
        yield return("Personal ego real owner isolates one member scene and victim clear from its parent party",PersonalIsolation);
        yield return("Personal ego actual generated actor ranges reject another member's actor and complete C39 owner",PersonalActorGuard);
        yield return("Personal ego source timeout kills only its exact member and retains the parent room",PersonalTimeout);
        yield return("Personal ego retirement fences a late old scene without replacing surviving party actors",PersonalRetire);
    }
    private static async Task<(Fixture F,LocalPlayerIdentity[] P,PersonalSource Source,LocalRaidSharedRuntimeOutcome Ready)> PersonalSetup(bool all=false)
    {
        var source=new PersonalSource(all);var f=new Fixture(runtimeServices:source);
        f.Catalog.Rules=f.Catalog.Rules with {RaidType=7,ChannelType=76,RecruitingPoint=new(98,1,820,200,5),WaitingPoint=new(98,2,900,260,5),NormalEntryCosts=[new(501,1)]};
        var players=new LocalPlayerIdentity[4];for(int index=0;index<players.Length;index++)
        {
            players[index]=await f.Player(index+1);var snapshot=players[index].Session.Snapshot;
            await players[index].Session.SubmitAsync(new Seed(snapshot.Get<LocalAccountSnapshot>()!,snapshot.Get<LocalChannelState>()! with {Kind=LocalChannelKind.Ozma}));
        }
        await f.Join(players);foreach(var player in players)await Assign(f,players[0],player,1);
        for(int index=0;index<players.Length;index++)players[index]=await f.Change(players[index],waiting:true);
        await RuntimeActivate(f,players[0]);var entered=await RuntimeEnter(f,players[0]);var ready=await RuntimeLoad(f,entered,3,1);
        Check.True(ready.Run!.Members[0].PersonalScene is {Active:true});return(f,players,source,ready);
    }
    private static async Task PersonalIsolation()
    {
        var made=await PersonalSetup();await using var f=made.F;var before=made.Ready.Run!;var scene=before.Members[0].PersonalScene!;
        Check.True(before.Members.Skip(1).All(member=>member.PersonalScene is null));
        var loaded=await f.Raids.SubmitRuntimeAsync(made.P[0],new LocalRaidSharedPersonalSceneInput(scene.Fence,LocalRaidSharedPersonalSceneAction.Loaded,0,4));
        Check.Equal(LocalRaidSharedRuntimeStatus.Loaded,loaded.Result);scene=loaded.Run!.Members[0].PersonalScene!;
        var killed=await f.Raids.SubmitRuntimeAsync(made.P[0],new LocalRaidSharedPersonalSceneInput(scene.Fence,LocalRaidSharedPersonalSceneAction.MonsterDeath,scene.ActorFirst,5));
        Check.Equal(LocalRaidSharedRuntimeStatus.MonsterDied,killed.Result);Check.Equal(before.Room,killed.Run!.Room);Check.Equal(before.RoomGeneration,killed.Run.RoomGeneration);
        Check.Equal(before.ActorFirst,killed.Run.ActorFirst);Check.Equal(before.ActorHighWater,killed.Run.ActorHighWater);Check.True(killed.Run.DeadActors.IsEmpty);Check.True(!killed.Run.Cleared);
        Check.Equal(50,killed.Runtime!.Mechanics.Sanity!.Members[made.P[0].Uid].Current);Check.Equal(100,killed.Runtime.Mechanics.Sanity.Members[made.P[1].Uid].Current);
        Check.True(killed.Run.Members[0].PersonalScene is {Phase:LocalRaidSharedPersonalScenePhase.Returned});Check.True(killed.Run.Occupies);
        var snapshot=f.Raids.Snapshot;var replay=await f.Raids.SubmitRuntimeAsync(made.P[0],new LocalRaidSharedPersonalSceneInput(scene.Fence,LocalRaidSharedPersonalSceneAction.MonsterDeath,scene.ActorFirst,5));
        Check.Equal(LocalRaidSharedRuntimeStatus.DeathReplay,replay.Result);Check.True(ReferenceEquals(snapshot,f.Raids.Snapshot));
    }
    private static async Task PersonalActorGuard()
    {
        var made=await PersonalSetup(all:true);await using var f=made.F;var run=made.Ready.Run!;var scenes=run.Members.Select(member=>member.PersonalScene!).ToArray();
        Check.Equal(4,scenes.Select(scene=>scene.ActorFirst).Distinct().Count());Check.True(scenes.All(scene=>scene.ActorFirst>=run.ActorHighWater));
        await f.Raids.SubmitRuntimeAsync(made.P[0],new LocalRaidSharedPersonalSceneInput(scenes[0].Fence,LocalRaidSharedPersonalSceneAction.Loaded,0,4));
        var snapshot=f.Raids.Snapshot;
        var wrong=await f.Raids.SubmitRuntimeAsync(made.P[0],new LocalRaidSharedPersonalSceneInput(scenes[0].Fence,LocalRaidSharedPersonalSceneAction.MonsterDeath,scenes[1].ActorFirst,5));
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,wrong.Result);Check.True(ReferenceEquals(snapshot,f.Raids.Snapshot));
        var bytes=new byte[74];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes,scenes[0].ActorFirst);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4),made.P[1].Uid);
        wrong=await f.Raids.SubmitRuntimeAsync(made.P[0],new LocalRaidSharedPersonalSceneInput(scenes[0].Fence,LocalRaidSharedPersonalSceneAction.MonsterDeath,scenes[0].ActorFirst,5)
            {Report=new(made.P[0].Uid,bytes.ToImmutableArray())});Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,wrong.Result);Check.True(ReferenceEquals(snapshot,f.Raids.Snapshot));
        var parent=await f.Raids.SubmitRuntimeAsync(made.P[0],new LocalRaidSharedMonsterDeathInput(RuntimeFence(made.Ready.Runtime!,run),run.ActorFirst,5));
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,parent.Result);Check.True(ReferenceEquals(snapshot,f.Raids.Snapshot));
    }
    private static async Task PersonalTimeout()
    {
        var made=await PersonalSetup();await using var f=made.F;var before=made.Ready.Run!;made.Source.Clock.Tick+=32000;
        var clock=await f.Raids.AdvanceRuntimeClockAsync(made.Ready.Runtime!.RaidId);Check.Equal(LocalRaidSharedRuntimeStatus.ClockAdvanced,clock.Result);
        var run=clock.Runtime!.Runs[before.PartyId];Check.Equal(LocalRaidSharedMemberLife.Dead,run.Members[0].Life);
        Check.Equal(made.Source.Clock.Tick,run.Members[0].DeathAtTick!.Value);Check.True(run.Members.Skip(1).All(member=>member.Life==LocalRaidSharedMemberLife.Ready));
        Check.Equal(before.Room,run.Room);Check.True(run.DeadActors.IsEmpty);Check.True(clock.Runtime.History[^1].SourceEffects.OfType<LocalRaidSharedPlayerDeathEffect>().Count()==1);
    }
    private static async Task PersonalRetire()
    {
        var made=await PersonalSetup();await using var f=made.F;var before=made.Ready.Run!;var scene=before.Members[0].PersonalScene!;
        await f.Raids.RetireAsync(made.P[0]);var current=await f.Raids.ReadRuntimeAsync(made.P[1]);Check.Equal(before.RunId,current.Run!.RunId);
        Check.Equal(before.ActorFirst,current.Run.ActorFirst);Check.True(current.Run.Members[0].PersonalScene is {Phase:LocalRaidSharedPersonalScenePhase.Retired});
        var snapshot=f.Raids.Snapshot;var late=await f.Raids.SubmitRuntimeAsync(made.P[0],new LocalRaidSharedPersonalSceneInput(scene.Fence,LocalRaidSharedPersonalSceneAction.Loaded,0,4));
        Check.Equal(LocalRaidSharedRuntimeStatus.Rejected,late.Result);Check.True(ReferenceEquals(snapshot,f.Raids.Snapshot));
    }
    private sealed class PersonalSource:ILocalRaidSharedRuntimeServices,ILocalRaidSharedPersonalSceneServices
    {
        public readonly RuntimeTime Clock=new();public TimeProvider Time=>Clock;private readonly bool all;
        private readonly StageProgram program;private readonly ImmutableDictionary<uint,LocalRaidDungeonDefinition> dungeons;
        private readonly LocalRaidSharedOzmaNativeBindings native;private readonly LocalRaidSharedOzmaPersonalBindings personal;
        public PersonalSource(bool all)
        {
            this.all=all;program=PersonalProgram();
            LocalRaidDungeonDefinition Dungeon(uint id,byte phase)
            {
                var start=new LocalDungeonRoom(0,0,1001,[new(2001,100,3)]);var rows=ImmutableArray.CreateBuilder<LocalDungeonRoom>();rows.Add(start);
                if(phase==1)rows.Add(new(1,0,id==100000610?100002924U:id==100000611?100002926U:100002928U,[new(109010898,100,3)]));
                for(byte slot=0;slot<4;slot++){rows.Add(new((byte)(slot%2),(byte)(1+slot/2),(uint)(100002200+slot),[]));rows.Add(new((byte)(slot%2),(byte)(3+slot/2),(uint)(100003250+slot),[]));}
                return new(7,phase,id,new('9',64),new(id,95,0,phase==0?(byte)0:(byte)1,0,start){Rooms=rows.ToImmutable(),ResourceHash=new('8',64),UsesOrdinaryRewards=false,
                    UsesOrdinaryMonsterDrops=false,EntryFatigueCost=0,RoomFatigueCost=0},null){CoinLimit=2};
            }
            dungeons=new[]{Dungeon(101,0),Dungeon(100000610,1),Dungeon(100000611,1),Dungeon(100000612,1)}.ToImmutableDictionary(dungeon=>dungeon.Dungeon);
            // Deliberately synthetic metadata vectors exercise binding checks; they are not evidence of resource IO or native execution.
            native=LocalRaidSharedOzmaNativeBindings.Freeze(program,dungeons.Values.Where(dungeon=>dungeon.StageIndex==1).Select(dungeon=>
                new LocalRaidSharedOzmaNativeDungeonInput(dungeon,LocalRaidSharedOzmaNativeBindings.RequiredDungeonSources[dungeon.Dungeon],LocalRaidSharedOzmaNativeBindings.RequiredConstants)).ToImmutableArray(),
                LocalRaidSharedOzmaNativeBindings.RequiredScriptSources);
            personal=LocalRaidSharedOzmaPersonalBindings.Freeze(program,dungeons.Values.ToImmutableArray(),[new(new(107002246,100,0){NativeSpawnIndex=10000},new('A',64)),new(new(107002258,100,0){NativeSpawnIndex=10000},new('B',64))]);
        }
        public StageProgram GetProgram(byte type)=>type==7?program:throw new InvalidDataException();
        public LocalRaidDungeonDefinition GetDungeon(byte type,byte stage,uint id)=>dungeons[id];
        public bool Supports(LocalRaidSharedRuntimeEventKind kind,StageProgram p,LocalRaidDungeonDefinition? dungeon)=>p==program;
        public LocalRaidMechanicsPlanner CreatePlanner(LocalRaidSharedPlanningContext c)=>new(c,null,null,native);
        public ImmutableArray<StageOwnerFact> Facts(LocalRaidSharedPlanningContext c)=>c.Kind switch
        {LocalRaidSharedRuntimeEventKind.Enter=>[new StageOwnerDungeonOccurrence(StageDungeonEventKind.Entered,new(101))],LocalRaidSharedRuntimeEventKind.Clock=>[new StageClockFact()],_=>[]};
        public bool Consumes(StageRuntimeRequest request)=>true;
        public LocalRaidSharedSourceMaterialization MaterializeExternal(LocalRaidSharedPlanningContext c,StageExecutionPlan p,LocalRaidMechanicsSnapshot m)
        {
            if(c.Kind==LocalRaidSharedRuntimeEventKind.Enter&&c.ProposedRun is {} run)
            {var sanity=m.Sanity!;foreach(var member in run.Members.Where((_,index)=>all||index==0))sanity=sanity with {Members=sanity.Members.SetItem(member.Identity.Uid,sanity.Members[member.Identity.Uid] with {Current=0})};m=m with {Sanity=sanity};}
            return new(p.After,m,c.Runtime?.Runs??ImmutableDictionary<Guid,LocalRaidSharedRun>.Empty,LocalRaidSharedRuntimePhase.Running,[]);
        }
        public long? NextDue(LocalRaidSharedRuntime runtime)=>null;
        public LocalRaidSharedOzmaPersonalBindings GetPersonalBindings(StageProgram p)=>personal;
    }
    private static StageProgram PersonalProgram()
    {
        var at=new StageSourceSpan("personal-synthetic.etc",1,100,new('E',64));var hp=new StageSymbol(2,"fixture HP");
        var symbols=new[]{hp,new(303,"OZMA PATTERN MAX HP"),new(302,"OZMA PATTERN HP"),new(234,"THRONECHAOS1 DAMAGE"),new(235,"THRONECHAOS2 DAMAGE"),new(236,"THRONECHAOS3 DAMAGE"),
            new(249,"OZMA PATTERN EMBLEM START"),new(246,"OZMA PATTERN BWHALL START"),new(247,"OZMA PATTERN 5CHAIN START"),new(248,"OZMA PATTERN ALONE START")}.ToImmutableDictionary(symbol=>symbol.Name);
        StageRawRow Raw(string tag,params int[] values)=>new(tag,values.Select(value=>(StageRawAtom)new StageRawInteger(value,value.ToString(),1)).ToImmutableArray(),at);
        StageDungeonDefinition Dgn(int id)=>new(new(id),null,new(hp,5),StageDungeonState.Open,1,null,null,null,null,at);
        var sanity=ImmutableArray.CreateBuilder<StageRawRow>();sanity.Add(Raw("SANITY GAUGE"));
        foreach(var (tag,values) in new (string,int[])[]{("START",[100]),("START MAX",[100]),("LIMIT EXPAND MAX",[130]),("THRONE OF THE CHAOS ENTER LIMIT",[80]),("RETURN VILLAGE",[10]),("REVIVAL COIN",[50]),
            ("EGO IN CHAOS MAP CLEAR",[50]),("SANITY HEAL BUFF",[5,5,300]),("SANITY HEAL BUFF ALWAYS",[5,5]),("EGO IN CHAOS MAP TIME",[32]),("SPECIAL EGO IN CHAOS MAP TIME",[30]),
            ("EGO IN CHAOS MAP RETURN MERCY TIME",[5000]),("EGO IN VICTIM MONSTER INDEX",[107002246]),("EGO OUT VICTIM MONSTER INDEX",[107002247]),("SPECIAL EGO IN VICTIM MONSTER INDEX",[107002258]),
            ("SANITY HEAL BUFF GUIDE",[5,10,1800]),("SANITY HEAL BUFF ALWAYS GUIDE",[5,10])})sanity.Add(Raw(tag,values));sanity.Add(Raw("/SANITY GAUGE"));
        var rules=ImmutableArray.CreateBuilder<StageRule>();rules.Add(new(0,new StageMapEnteredEvent(new(999),at),[],
            [new StageSubtractMax(symbols["OZMA PATTERN MAX HP"],symbols["OZMA PATTERN HP"],symbols["THRONECHAOS1 DAMAGE"],symbols["THRONECHAOS3 DAMAGE"],at),new StageOzmaEmblemAdventRandomParty(at),new StageOzmaPatternCounterStartTime(at),new StageOzmaLastPatternStart(at)],at));
        foreach(int key in new[]{246,247,248})
        {var symbol=symbols.Values.Single(value=>value.Key==key);var timer=new StageTimerKey(StageTimerFamily.Ordinary,key-224,100000610);
            rules.Add(new(rules.Count,new StageSymbolChangedEvent(symbol,at),[new StageSymbolComparison(symbol,StageComparison.Equal,1,at)],[new StageSetTimer(timer,40,at)],at));
            rules.Add(new(rules.Count,new StageTimerEndedEvent(timer,at),[],[new StageSetSymbol(symbol,StageSetOperation.AssignConstant,new StageConstantOperand(0),at)],at));}
        var phase0=new StageDefinition(0,"synthetic",new("x",0),null,[Dgn(101)],[],[],[],[],[],[],at);
        var phase1=phase0 with {WireIndex=1,Dungeons=[Dgn(100000610),Dgn(100000611),Dgn(100000612)],Rules=rules.ToImmutable()};
        var move=Enumerable.Range(0,4).SelectMany(index=>new[]{100002200+index,0}).Concat(Enumerable.Range(0,4).SelectMany(index=>new[]{100003250+index,1})).ToArray();
        return new(7,new(at.ResourcePath,new('1',64),new('2',64),at.ResourcePath+".symbol",new('3',64),new('4',64)){Archive=new(new('5',64),123)},symbols,
            new(2,[1800,1800],null,0,0,[0,0,0,0],null,16,8,1,[83,2],300,[Raw("REVIVAL TIME",20,20),Raw("EGO IN CHAOS MAP GRID",0,1,573,149,1,1,573,149,0,2,573,149,1,2,573,149),Raw("SPECIAL EGO IN CHAOS MAP GRID",0,3,330,200,1,3,330,200,0,4,330,200,1,4,330,200)]),
            new(null,[],[],sanity.ToImmutable(),[Raw("CHECK ENTER DUNGEON",101,1001),Raw("/CHECK ENTER DUNGEON")],[Raw("CHECK MOVE MAP",move),Raw("/CHECK MOVE MAP")]),[phase0,phase1],[]);
    }
}
internal static class LocalRaidPersonalSceneTests
{public static IEnumerable<(string,Func<Task>)> Cases()=>LocalRaidSharedPartyTests.PersonalSceneCases();}
