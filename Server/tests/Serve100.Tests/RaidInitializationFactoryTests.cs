using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class RaidInitializationFactoryTests
{
    internal static readonly DateTimeOffset AtUtc=new(2026,11,12,0,0,0,TimeSpan.Zero);
    internal static readonly Guid Evidence=Guid.Parse("33333333-3333-3333-3333-333333333333");
    internal static StageSourceSpan Span(string path="initialization-fixture.etc",int first=1,int last=10000)
        =>new(path,first,last,new('A',64));
    internal static StageProgram Fixture(byte type=6,int count=2,int nameLength=0)
    {
        var at=Span();var symbols=ImmutableDictionary.CreateBuilder<string,StageSymbol>();
        StageSymbol Symbol(int key,string name){var value=new StageSymbol(key,name);symbols.Add(name,value);return value;}
        var dungeons=Enumerable.Range(0,count).Select(n=>new StageDungeonDefinition(new(1000+n),null,
            new(Symbol(100+n,"HP_"+n+new string('x',nameLength)),n+5),n%2==0?StageDungeonState.Open:StageDungeonState.Closed,
            1,null,null,null,null,at)).ToImmutableArray();
        var secondHp=Symbol(900,"PHASE2_HP");
        var first=new StageDefinition(0,"phase0",new("fixture.img",0),null,dungeons,[],[],[],[],[],[],at);
        var second=new StageDefinition(1,"phase1",new("fixture.img",0),null,[new(new(9000),null,new(secondHp,7),StageDungeonState.Hidden,1,null,null,null,null,Span(first:10001,last:20000))],[],[],[],[],[],[],Span(first:10001,last:20000));
        return new(type,new(at.ResourcePath,new('B',64),new('C',64),at.ResourcePath+".symbol",new('D',64),new('E',64)){Archive=new(new('F',64),1000)},symbols.ToImmutable(),
            new(2,[3600,3600],3600,0,15,[0,0,0,0],null,12,3,1,[59,2],300,[]),new(null,[],[],[],[],[]),[first,second],[]);
    }
    internal static StageProgram PreyProgram()
    {
        var at=Span();var symbols=ImmutableDictionary.CreateBuilder<string,StageSymbol>();
        StageSymbol Sym(int key,string name){var value=new StageSymbol(key,name);symbols.Add(name,value);return value;}
        foreach(var (key,name) in new (int,string)[]{(201,"SLENIKON HP"),(202,"SLENIKON SPEED"),(203,"SLENIKON FROM AREA"),(204,"SLENIKON TO AREA"),(205,"SLENIKON ARRIVAL TIME"),(206,"SLENIKON INVINCIBILITY"),(207,"SLENIKON ARMOR LEVEL"),(220,"4993 MAGIC TOWER SPAWN POSITION"),(221,"4993 MAGIC TOWER SPAWN TIME"),(222,"4994 MAGIC TOWER SPAWN POSITION"),(223,"4994 MAGIC TOWER SPAWN TIME")})Sym(key,name);
        for(int n=1;n<=20;n++){Sym(300+n,$"AREA_{n}");Sym(400+n,$"AREA_{n}_DGN_TYPE");}
        var first=ImmutableArray.CreateBuilder<StageDungeonDefinition>();int hp=50;
        foreach(var (id,type,rate) in new (int,string,int?)[]{(4988,"slenikon defence",200),(4989,"slenikon defence",200),(4990,"slenikon defence",100),(4991,"garden",null),(4992,"garden",null),(4993,"magic tower",null),(4994,"magic tower",null),(4995,"sanctuary",null),(4996,"sanctuary",null),(4997,"sanctuary",null),(4998,"sanctuary",null)})first.Add(new(new(id),type,new(Sym(hp++,$"HP_{id}"),type=="slenikon defence"?9999:1),StageDungeonState.Open,1,rate,null,null,null,at));
        var second=ImmutableArray.CreateBuilder<StageDungeonDefinition>();
        foreach(var (id,type,state) in new (int,string?,StageDungeonState)[]{(4999,null,StageDungeonState.Closed),(5001,null,StageDungeonState.Closed),(5002,"big garden",StageDungeonState.Open),(5003,"boss",StageDungeonState.Open)})second.Add(new(new(id),type,new(Sym(hp++,$"HP_{id}"),9999),state,1,null,null,null,null,at));
        StageRule Rule(params StageAction[] actions)=>new(0,null,[],actions.ToImmutableArray(),at);
        var p=Fixture(3);
        var p0=new StageDefinition(0,"phase0",new("fixture.img",0),null,first.ToImmutable(),[],[],[Rule(new StagePreyReserveSpawn(4993,180,at),new StagePreyReserveSpawn(4994,180,at),new StagePreySpawn(4993,at),new StagePreySpawn(4994,at))],[0],[],[StageMechanic.PreySpawn,StageMechanic.PreySlenikon],at);
        var actions=new[]{(317,5002),(318,4999),(319,5001),(320,5003)}.Select(pair=>(StageAction)new StageSetSymbol(symbols[$"AREA_{pair.Item1-300}"],StageSetOperation.AssignConstant,new StageConstantOperand(pair.Item2),at)).ToArray();
        var p1=new StageDefinition(1,"phase1",new("fixture.img",0),null,second.ToImmutable(),[],[],[Rule(actions)],[0],[],[],at);
        return p with {Symbols=symbols.ToImmutable(),Special=p.Special with {PreyShip=new(10000,[2,17],1300,2000,0,[6000,2000],[],at)},Stages=[p0,p1],RequiredMechanics=[StageMechanic.PreySpawn,StageMechanic.PreySlenikon]};
    }
    internal static StageProgram SanityProgram()
    {
        var p=Fixture(7);var at=Span();var rows=ImmutableArray.CreateBuilder<StageRawRow>();rows.Add(new("SANITY GAUGE",[],at));
        foreach(var (tag,values) in new (string,int[])[]{("START",[100]),("START MAX",[100]),("LIMIT EXPAND MAX",[130]),("THRONE OF THE CHAOS ENTER LIMIT",[80]),("RETURN VILLAGE",[10]),("REVIVAL COIN",[50]),("EGO IN CHAOS MAP CLEAR",[50]),("SANITY HEAL BUFF",[5,5,300]),("SANITY HEAL BUFF ALWAYS",[5,10]),("EGO IN CHAOS MAP TIME",[32]),("SPECIAL EGO IN CHAOS MAP TIME",[30]),("EGO IN CHAOS MAP RETURN MERCY TIME",[5000]),("EGO IN VICTIM MONSTER INDEX",[107002246]),("EGO OUT VICTIM MONSTER INDEX",[107002247]),("SPECIAL EGO IN VICTIM MONSTER INDEX",[107002258]),("SANITY HEAL BUFF GUIDE",[5,10,1800]),("SANITY HEAL BUFF ALWAYS GUIDE",[5,10])})rows.Add(new(tag,values.Select(v=>(StageRawAtom)new StageRawInteger(v,v.ToString(System.Globalization.CultureInfo.InvariantCulture),1)).ToImmutableArray(),at));
        rows.Add(new("/SANITY GAUGE",[],at));return p with {Special=p.Special with {OzmaSanityRaw=rows.ToImmutable()}};
    }
    internal static StageExecutionScope Scope(StageProgram p)=>new(Guid.Parse("11111111-1111-1111-1111-111111111111"),1,
        Guid.Parse("22222222-2222-2222-2222-222222222222"),p.RaidType,0,1,StageRuntimeKernel.SourceIdentity(p));
    internal static LocalRaidInitialization Prepare(StageProgram p,ImmutableArray<ushort>? members=null)
        =>LocalRaidInitialization.Prepare(p,Scope(p),members??[23],Evidence,100,AtUtc,10,123);
    private static StageProgram Dungeon(StageProgram p,int index,StageDungeonDefinition d)
        =>p with {Stages=p.Stages.SetItem(0,p.Stages[0] with {Dungeons=p.Stages[0].Dungeons.SetItem(index,d)})};
    private static void Eq<T>(T expected,T actual)=>Check.Equal(expected,actual);
    private static void Reject(Action action)=>Check.Throws<InvalidDataException>(action);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var (name,body) in SyntheticCases())yield return("Raid initialization factory: "+name,()=>{body();return Task.CompletedTask;});
    }
    private static IEnumerable<(string,Action)> SyntheticCases()
    {
        yield return("real empty baseline and source script HP only",()=>{var p=Fixture();var made=Prepare(p);Eq(0L,made.Before.Version);Eq(0L,made.Before.ClockTick);Eq(0,made.Before.Symbols.Count);Eq(false,made.Before.Cleared);Eq(0,made.Before.Timers.Count);Eq(0,made.Before.DeferredStates.Length);Eq(0L,made.Before.NextScheduleSequence);Eq(2,made.Image.HpSources.Length);Eq(2,made.Image.Symbols.Length);Eq(2,made.Image.Dungeons.Length);Eq(5,made.Image.Symbols.Single(x=>x.Symbol.Key==100).Value);Eq(StageDungeonState.Closed,made.Before.Dungeons[new(1001)]);Eq(true,made.Image.Dungeons.All(d=>d.Before==d.After));Eq(null,made.Mechanics.Ship);Eq(null,made.Mechanics.Sanity);Eq(null,made.Mechanics.PreyAreas);Eq(null,made.Mechanics.SirocoForms);LocalRaidInitialization.ValidateImage(made.Image);});
        yield return("same HP key and value merges while all dungeon witnesses remain",()=>{var p=Fixture();p=Dungeon(p,1,p.Stages[0].Dungeons[1] with {HpBinding=p.Stages[0].Dungeons[0].HpBinding});var made=Prepare(p);Eq(2,made.Image.HpSources.Length);Eq(1,made.Image.Symbols.Length);Eq(2,made.Image.Dungeons.Length);Eq(5,made.Image.Symbols[0].Value);});
        yield return("different values for one source HP key refuse",()=>{var p=Fixture();p=Dungeon(p,1,p.Stages[0].Dungeons[1] with {HpBinding=new(p.Stages[0].Dungeons[0].HpBinding!.Symbol,77)});Reject(()=>Prepare(p));});
        yield return("canonical HP symbol required",()=>{var p=Fixture();Reject(()=>Prepare(Dungeon(p,0,p.Stages[0].Dungeons[0] with {HpBinding=new(new(100,"forged"),5)})));});
        yield return("Prey HP cannot use reserved ship area or tower controls",()=>{foreach(int key in Enumerable.Range(201,8).Concat(Enumerable.Range(220,4)).Concat(Enumerable.Range(301,20)).Concat(Enumerable.Range(401,20))){var p=Fixture(3);var symbol=new StageSymbol(key,"reserved"+key);p=p with {Symbols=p.Symbols.Add(symbol.Name,symbol)};p=Dungeon(p,0,p.Stages[0].Dungeons[0] with {HpBinding=new(symbol,5)});Reject(()=>Prepare(p));}});
        yield return("fresh phase zero scope and matching source are mandatory",()=>{var p=Fixture();var scope=Scope(p);foreach(var bad in new[]{scope with {StageIndex=1},scope with {SourceIdentity=new('0',64)},scope with {Owner=Guid.Empty},scope with {RaidId=Guid.Empty},scope with {Epoch=0},scope with {PhaseGeneration=0},scope with {RaidType=7}})Reject(()=>LocalRaidInitialization.Prepare(p,bad,[23],Evidence,100,AtUtc,10,123));});
        yield return("only exact bounded nonempty roster accepted",()=>{var p=Fixture();foreach(var roster in new ImmutableArray<ushort>[]{[],[0],[ushort.MaxValue],[23,23],Enumerable.Range(1,13).Select(i=>(ushort)i).ToImmutableArray()})Reject(()=>Prepare(p,roster));});
        yield return("explicit evidence paired clocks UTC and frequency are bounded",()=>{var p=Fixture();var s=Scope(p);Reject(()=>LocalRaidInitialization.Prepare(p,s,[23],Guid.Empty,100,AtUtc,10,123));Reject(()=>LocalRaidInitialization.Prepare(p,s,[23],Evidence,-1,AtUtc,10,123));foreach(long f in new[]{0L,1_000_000_001L})Reject(()=>LocalRaidInitialization.Prepare(p,s,[23],Evidence,100,AtUtc,f,123));foreach(var time in new[]{AtUtc.ToOffset(TimeSpan.FromHours(8)),DateTimeOffset.UnixEpoch.AddSeconds(-1),DateTimeOffset.UnixEpoch.AddSeconds((long)int.MaxValue+1)})Reject(()=>LocalRaidInitialization.Prepare(p,s,[23],Evidence,100,time,10,123));});
        yield return("complete archive source and real HP source spans required",()=>{var p=Fixture();Reject(()=>Prepare(p with {Source=p.Source with {Archive=null}}));Reject(()=>Prepare(p with {Source=p.Source with {RuleEntrySha256="bad"}}));Reject(()=>Prepare(Dungeon(p,0,p.Stages[0].Dungeons[0] with {Source=Span("foreign.etc")})));Reject(()=>Prepare(Dungeon(p,0,p.Stages[0].Dungeons[0] with {Source=Span(first:0)})));});
        yield return("image Identity detects changed values witnesses and metadata",()=>{var m=Prepare(Fixture()).Image;foreach(var altered in new[]{m with {Identity=new('0',64)},m with {EvidenceId=Guid.NewGuid()},m with {ClockTick=101},m with {ActivatedAtUtc=AtUtc.AddTicks(1)},m with {TimestampFrequency=11},m with {OwnerSeed=124},m with {Members=[24]},m with {Symbols=m.Symbols.SetItem(0,m.Symbols[0] with {Value=8})},m with {HpSources=m.HpSources.SetItem(0,m.HpSources[0] with {Source=Span(last:9999)})},m with {Dungeons=m.Dungeons.SetItem(0,m.Dungeons[0] with {After=StageDungeonState.Hidden})},m with {Source=m.Source with {RuleTextUtf8Sha256=new('0',64)}},m with {Mechanics=m.Mechanics with {Members=[24]}}})Reject(()=>LocalRaidInitialization.ValidateImage(altered));});
        yield return("deterministic identical image includes otherwise unused seed",()=>{var p=Fixture();var a=Prepare(p);var b=Prepare(p);Eq(a.Image.Identity,b.Image.Identity);var c=LocalRaidInitialization.Prepare(p,Scope(p),[23],Evidence,100,AtUtc,10,124);Eq(false,a.Image.Identity==c.Image.Identity);});
        yield return("malformed UTF16 never becomes replacement UTF8",()=>{var p=Fixture();var invalid=new StageSymbol(100,"bad\uD800");p=p with {Symbols=p.Symbols.Remove("HP_0").Add(invalid.Name,invalid)};p=Dungeon(p,0,p.Stages[0].Dungeons[0] with {HpBinding=new(invalid,5)});Reject(()=>Prepare(p));});
        yield return("complete canonical image is limited to 65536 UTF8 bytes",()=>Reject(()=>Prepare(Fixture(count:64,nameLength:2000))));
        yield return("cancelled preparation returns no partial object",()=>{using var stop=new CancellationTokenSource();stop.Cancel();var p=Fixture();Check.Throws<OperationCanceledException>(()=>LocalRaidInitialization.Prepare(p,Scope(p),[23],Evidence,100,AtUtc,10,123,stop.Token));});
        yield return("required ship configuration cannot be silently omitted",()=>{var p=Fixture(3);p=p with {RequiredMechanics=[StageMechanic.PreySlenikon]};Reject(()=>Prepare(p));});
        yield return("required sanity configuration cannot be silently omitted",()=>{var p=Fixture(7);p=p with {RequiredMechanics=[StageMechanic.OzmaSanity]};Reject(()=>Prepare(p));});
        yield return("missing required area source cannot masquerade as empty initialization",()=>{var p=Fixture(3);p=p with {RequiredMechanics=[StageMechanic.PreySpawn]};Reject(()=>Prepare(p));});
        yield return("declared Prey domains seed complete values without mutating baseline",()=>{var made=Prepare(PreyProgram());Eq(0,made.Before.Symbols.Count);Eq(11,made.Image.HpSources.Length);Eq(61,made.Image.Symbols.Length);Eq(11,made.Image.Dungeons.Length);var ship=made.Mechanics.Ship!;Eq(10000,ship.Hp);Eq(100L,ship.LastMonotonicTick);Eq(AtUtc.ToUnixTimeSeconds(),ship.ArrivalUnixSeconds);Eq(false,ship.Invincible);Eq(0,ship.FromArea);Eq(301,ship.ToArea);Eq(9,made.Mechanics.PreyAreas!.Areas.Values.Count(a=>a.Dungeon!=0));Eq(0,made.Mechanics.PreyAreas.Reservations.Count);Eq(0,made.Image.Symbols.Single(x=>x.Symbol.Key==220).Value);Eq(0,made.Image.Symbols.Single(x=>x.Symbol.Key==206).Value);Eq(11,made.Image.Symbols.Count(x=>x.SourceKind=="SourceHpInfo"));LocalRaidInitialization.ValidateImage(made.Image);});
        yield return("declared ordinary sanity initializes each actual member once",()=>{var made=Prepare(SanityProgram(),[23,24]);Eq(2,made.Image.Symbols.Length);var sanity=made.Mechanics.Sanity!;Eq(0L,sanity.Version);Eq(100L,sanity.ClockTick);Eq(2,sanity.Members.Count);Eq(100,sanity.Members[23].Current);Eq(100,sanity.Members[24].Max);Eq(false,sanity.RecoveryAlways);Eq(0,sanity.Receipts.Count);Eq(null,made.Mechanics.Ship);LocalRaidInitialization.ValidateImage(made.Image);});
        yield return("future declared dedicated action still requires real configuration",()=>{var p=Fixture(7);var later=p.Stages[1];p=p with {Stages=p.Stages.SetItem(1,later with {Rules=[new(0,null,[],[new StageOzmaInitSanity(100,later.Source)],later.Source)]})};Reject(()=>Prepare(p));});
        yield return("foreign dedicated configuration cannot be ignored",()=>{var prey=PreyProgram();Reject(()=>Prepare(Fixture() with {Special=prey.Special}));var sanity=SanityProgram();Reject(()=>Prepare(Fixture() with {Special=sanity.Special}));});
        yield return("malformed cold nested source and default arrays consistently refuse",()=>{var basic=Prepare(Fixture()).Image;foreach(var bad in new[]{basic with {Mechanics=basic.Mechanics with {Members=default}},basic with {Mechanics=basic.Mechanics with {Members=[]}},basic with {Source=null!},basic with {Scope=null!},basic with {Mechanics=null!},basic with {Source=basic.Source with {Archive=null}},basic with {Members=default},basic with {HpSources=default},basic with {Symbols=default},basic with {Dungeons=default},basic with {HpSources=basic.HpSources.SetItem(0,null!)},basic with {HpSources=basic.HpSources.SetItem(0,basic.HpSources[0] with {HpBinding=null!})},basic with {HpSources=basic.HpSources.SetItem(0,basic.HpSources[0] with {Source=null!})}})Reject(()=>LocalRaidInitialization.ValidateImage(bad));var sane=Prepare(SanityProgram()).Image;foreach(var bad in new[]{sane with {Mechanics=sane.Mechanics with {Sanity=sane.Mechanics.Sanity! with {Roster=default}}},sane with {Mechanics=sane.Mechanics with {Sanity=sane.Mechanics.Sanity! with {Members=null!}}},sane with {Mechanics=sane.Mechanics with {Sanity=sane.Mechanics.Sanity! with {Receipts=null!}}}})Reject(()=>LocalRaidInitialization.ValidateImage(bad));var prey=Prepare(PreyProgram()).Image;foreach(var bad in new[]{prey with {Mechanics=prey.Mechanics with {PreyAreas=prey.Mechanics.PreyAreas! with {Members=default}}},prey with {Mechanics=prey.Mechanics with {PreyAreas=prey.Mechanics.PreyAreas! with {Areas=null!}}},prey with {Mechanics=prey.Mechanics with {PreyAreas=prey.Mechanics.PreyAreas! with {Reservations=null!}}},prey with {Mechanics=prey.Mechanics with {PreyAreas=prey.Mechanics.PreyAreas! with {Receipts=null!}}}})Reject(()=>LocalRaidInitialization.ValidateImage(bad));});
        yield return("generic one-phase source supports only its fresh phase0 initialization",()=>{var p=Fixture();p=p with {Common=p.Common with {PhaseMax=1},Stages=[p.Stages[0]]};var made=Prepare(p);Eq(0,made.Before.Symbols.Count);Eq(2,made.Image.Symbols.Length);Eq((byte)0,made.Before.Scope.StageIndex);LocalRaidInitialization.ValidateImage(made.Image);});
        yield return("phase0 Siroco source never creates a phase1 form snapshot",()=>{var p=Fixture(6);p=p with {RequiredMechanics=[StageMechanic.SirocoBossType]};Eq(null,Prepare(p).Mechanics.SirocoForms);});
    }
}
