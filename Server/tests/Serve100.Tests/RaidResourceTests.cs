using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class RaidResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid resource command help is available without loading player data",CommandHelp);
        yield return("Raid resource headers preserve mode costs native repeated references and unknown actions",Headers);
        yield return("Raid native index rejects duplicate missing and escaping definitions",Index);
        yield return("Raid resource validation rejects inconsistent phases costs and dungeon identities",Invalid);
        yield return("Raid resource command rejects mixed or duplicate operations before configuration",Arguments);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual raid resources resolve Prey Sirocco Ozma without storage listeners or client launch",Actual);}
    private static async Task CommandHelp()
    {
        var originalOut=Console.Out;var originalError=Console.Error;
        using var output=new StringWriter();using var error=new StringWriter();
        try
        {
            Console.SetOut(output);Console.SetError(error);
            int code=await Serve100.Host.Program.Main(["--raid-resources","--help"]);
            Check.Equal(0,code);
            Check.True(output.ToString().Contains("--raid-resources",StringComparison.Ordinal));
            Check.True(output.ToString().Contains("--root",StringComparison.Ordinal));
            Check.Equal("",error.ToString());
        }
        finally{Console.SetOut(originalOut);Console.SetError(originalError);}
    }
    private static string Rules=>"""
        [PHASE MAX]
        2
        [RAID MEMBER MAX]
        12
        [RAID START MINIMUM MEMBER]
        1
        [WAITING ROOM]
        98 2
        [WAITING ROOM NPC]
        111 112
        [PHASE TIME OVER]
        1800 1200
        [PHASE BREAK TIME]
        300
        [START DELAY TIME]
        3
        [WEEKLY CLEAR COUNT]
        2
        [ENTRY COST]
        201 1
        [/ENTRY COST]
        [SINGLE ENTRY COST]
        202 1
        [/SINGLE ENTRY COST]
        [HARD ENTRY COST]
        203 2
        [/HARD ENTRY COST]
        [DUNGEON INFO]
        [INDEX]
        501
        [UNRECOVERED NATIVE ACTION]
        `retain this body`
        [/DUNGEON INFO]
        [DUNGEON INFO]
        [INDEX]
        502
        [/DUNGEON INFO]
        [DUNGEON INFO]
        [INDEX]
        501
        [/DUNGEON INFO]
        """.ReplaceLineEndings("\n");
    private static LocalRaidResourceCatalog.Definition Parse(string? text=null,Func<uint,LocalRaidResourceCatalog.Dungeon>? resolve=null)
        =>LocalRaidResourceCatalog.Parse(7,"奥兹玛","contents/2021/ozma_raid/etc/ozma.etc",text??Rules,new('A',64),
            resolve??(id=>new(id,$"dungeon/{id}.dgn",new('B',64))));
    private static Task Headers()
    {
        var definition=Parse();
        Check.Equal((ushort)7,definition.Type);Check.Equal((byte)2,definition.PhaseCount);
        Check.Equal((byte)12,definition.MaximumMembers);Check.Equal((byte)1,definition.MinimumMembers);
        Check.Equal((uint)98,definition.WaitingTown);Check.Equal((uint)2,definition.WaitingArea);
        Check.True(definition.PhaseSeconds.SequenceEqual(new uint[]{1800,1200}));
        Check.Equal((uint)300,definition.BreakSeconds);Check.Equal((uint)3,definition.StartDelaySeconds);Check.Equal((uint)2,definition.WeeklyClearCount);
        Check.True(definition.WaitingNpcs.SequenceEqual(new uint[]{111,112}));
        Check.Equal(new LocalRaidResourceCatalog.Cost(201,1),definition.EntryCost.Single());
        Check.Equal(new LocalRaidResourceCatalog.Cost(202,1),definition.SingleEntryCost.Single());
        Check.Equal(new LocalRaidResourceCatalog.Cost(203,2),definition.HardEntryCost.Single());
        Check.Equal(3,definition.DungeonReferences.Length);Check.Equal(2,definition.Dungeons.Length);
        Check.True(definition.DungeonReferences.Select(row=>row.Id).SequenceEqual(new uint[]{501,502,501}));
        Check.True(definition.DungeonReferences[0].NativeBody.Contains("retain this body",StringComparison.Ordinal));
        Check.Equal(Rules,definition.NativeRules);
        var optional=Parse(Rules.Replace("[HARD ENTRY COST]\n203 2\n[/HARD ENTRY COST]\n","",StringComparison.Ordinal));
        Check.True(optional.HardEntryCost.IsEmpty);
        return Task.CompletedTask;
    }
    private static Task Index()
    {
        const string valid="3 `Etc/Raid/Prey/Prey.etc` 6 `Etc/Raid/Siroco/Siroco.etc` 7 `Contents/2021/Ozma_Raid/Etc/Ozma.etc`";
        var paths=LocalRaidResourceCatalog.ReadIndex(valid);
        Check.Equal("Contents/2021/Ozma_Raid/Etc/Ozma.etc",paths[7]);
        foreach(string invalid in new[]{valid+" 7 `etc/duplicate.etc`",valid.Replace("7 `Contents/2021/Ozma_Raid/Etc/Ozma.etc`","",StringComparison.Ordinal),
            valid.Replace("Etc/Raid/Prey/Prey.etc","../prey.etc",StringComparison.Ordinal),valid.Replace("Etc/Raid/Prey/Prey.etc","C:/prey.etc",StringComparison.Ordinal),
            valid.Replace("Etc/Raid/Prey/Prey.etc","/prey.etc",StringComparison.Ordinal),valid+" unexpected tail",valid.Replace("3 `","65536 `",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalRaidResourceCatalog.ReadIndex(invalid));
        return Task.CompletedTask;
    }
    private static Task Invalid()
    {
        foreach(string invalid in new[]{Rules.Replace("[PHASE MAX]\n2","[PHASE MAX]\n3",StringComparison.Ordinal),
            Rules.Replace("[RAID START MINIMUM MEMBER]\n1","[RAID START MINIMUM MEMBER]\n13",StringComparison.Ordinal),
            Rules.Replace("201 1","201 0",StringComparison.Ordinal),Rules.Replace("201 1","201",StringComparison.Ordinal),
            Rules.Replace("201 1","-1 1",StringComparison.Ordinal),Rules.Replace("[INDEX]\n501","[INDEX]\n0",StringComparison.Ordinal),
            Rules.Replace("1800 1200","0 1200",StringComparison.Ordinal),Rules+"\n[START DELAY TIME]\n3\n",
            Rules.Replace("[/DUNGEON INFO]","",StringComparison.Ordinal),Rules.Replace("[WAITING ROOM]\n98 2","[WAITING ROOM]\n98 256",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>Parse(invalid));
        Check.Throws<InvalidDataException>(()=>Parse(resolve:_=>throw new InvalidDataException("missing resource")));
        Check.Throws<InvalidDataException>(()=>Parse(resolve:id=>new(id+1,"dungeon/other.dgn",new('B',64))));
        Check.Throws<InvalidDataException>(()=>Parse(resolve:id=>new(id,"dungeon/other.dgn","invalid hash")));
        return Task.CompletedTask;
    }
    private static async Task Arguments()
    {
        foreach(string[] args in new string[][]{["--raid-resources","--request-stop"],["--raid-resources","--raid-resources"],
            ["--raid-resources","--root"],["--raid-resources","--root","missing","--root","other"]})
        {
            var captured=await Capture(args);
            Check.Equal(1,captured.Code);Check.True(captured.Error.Contains("Supported arguments",StringComparison.Ordinal));
        }
    }
    private static async Task<(int Code,string Output,string Error)> Capture(string[] args)
    {
        var originalOut=Console.Out;var originalError=Console.Error;
        using var output=new StringWriter();using var error=new StringWriter();
        try
        {
            Console.SetOut(output);Console.SetError(error);
            int code=await Serve100.Host.Program.Main(args);
            return (code,output.ToString(),error.ToString());
        }
        finally{Console.SetOut(originalOut);Console.SetError(originalError);}
    }
    private static async Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        string root=Path.Combine(Program.Work,"raid resource readonly "+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root,"config"));
        string settings=JsonSerializer.Serialize(new
        {
            Resources=new {Pvf=config.PvfPath,ClientProfile=config.ClientProfilePath},
            Storage=new {Database="runtime/data/never-open-player-data.db"},
            Lifecycle=new {StopFile="runtime/requests/never-stop.request"}
        });
        string configPath=Path.Combine(root,"config/server.json");File.WriteAllText(configPath,settings);
        var result=await Capture(["--raid-resources","--root",root]);
        Check.Equal(0,result.Code);Check.Equal("",result.Error);
        using var report=JsonDocument.Parse(result.Output);var json=report.RootElement;
        Check.Equal("RaidResourcesPrepared",json.GetProperty("Outcome").GetString()!);
        Check.True(!json.GetProperty("GameplayAvailable").GetBoolean());Check.Equal("NOT_OBSERVED",json.GetProperty("ClientUI").GetString()!);
        Check.Equal(config.PvfPath,json.GetProperty("Source").GetProperty("Path").GetString()!);
        var gates=json.GetProperty("SirocoGateSources");
        Check.Equal(4,gates.GetProperty("GateCount").GetInt32());Check.Equal(9,gates.GetProperty("ActionCount").GetInt32());
        var actualSiroco=json.GetProperty("StagePrograms").EnumerateArray().Single(row=>row.GetProperty("RaidType").GetByte()==6);
        Check.Equal(actualSiroco.GetProperty("ClockUnits").GetProperty("SourceIdentity").GetString()!,gates.GetProperty("SourceIdentity").GetString()!);
        Check.True(!gates.GetProperty("ActorAuthority").GetBoolean()&&!gates.GetProperty("RuntimeAvailable").GetBoolean());
        Check.Equal(4,gates.GetProperty("Bindings").GetArrayLength());
        foreach(var binding in gates.GetProperty("Bindings").EnumerateArray().Select((value,index)=>(value,index)))
        {
            Check.Equal(100000231+binding.index,binding.value.GetProperty("Dungeon").GetProperty("Value").GetInt32());
            Check.Equal(203+binding.index,binding.value.GetProperty("Kill").GetProperty("Key").GetInt32());
            Check.Equal(232+binding.index,binding.value.GetProperty("ObjectSlot").GetProperty("Key").GetInt32());
            Check.Equal(6,binding.value.GetProperty("Actions").GetArrayLength());
        }
        var ship=json.GetProperty("PreyShipConfiguration");var sanity=json.GetProperty("OzmaSanityConfiguration");
        Check.Equal(10000,ship.GetProperty("MaxHpRaw").GetInt32());
        Check.True(ship.GetProperty("HpDecreaseRaw").EnumerateArray().Select(x=>x.GetInt32()).SequenceEqual(new[]{2,17}));
        Check.True(ship.GetProperty("ArmorLevelHpBoundaryRaw").EnumerateArray().Select(x=>x.GetInt32()).SequenceEqual(new[]{6000,2000}));
        Check.True(!ship.GetProperty("RuntimeAvailable").GetBoolean());
        Check.Equal(100,sanity.GetProperty("Start").GetInt32());Check.Equal(100,sanity.GetProperty("StartMax").GetInt32());
        Check.Equal(130,sanity.GetProperty("LimitMax").GetInt32());Check.Equal(17,sanity.GetProperty("RawFieldCount").GetInt32());
        Check.Equal(7,sanity.GetProperty("SourceActionCount").GetInt32());
        Check.True(sanity.GetProperty("RecoveryRaw").EnumerateArray().Select(x=>x.GetInt32()).SequenceEqual(new[]{5,5,300}));
        Check.True(sanity.GetProperty("AlwaysRecoveryRaw").EnumerateArray().Select(x=>x.GetInt32()).SequenceEqual(new[]{5,5}));
        Check.True(!sanity.GetProperty("RuntimeAvailable").GetBoolean());
        var raids=json.GetProperty("Raids").EnumerateArray().ToDictionary(row=>row.GetProperty("Type").GetUInt16());
        Check.Equal(6,raids.Count);
        var lobbies=json.GetProperty("Lobbies").EnumerateArray().ToDictionary(row=>row.GetProperty("RaidType").GetByte());
        Check.Equal(6,lobbies.Count);
        var programs=json.GetProperty("StagePrograms").EnumerateArray().ToDictionary(row=>row.GetProperty("RaidType").GetByte());
        Check.Equal(6,programs.Count);
        foreach(var (type,stageCount,dungeons,rules,actions) in new (byte,int,int,int,int)[]{(0,2,14,51,150),(1,2,15,40,97),(2,1,2,141,320),(3,2,15,34,127),(6,2,30,107,411),(7,2,21,123,416)})
        {
            var program=programs[type];
            Check.Equal("Ordinary",program.GetProperty("Mode").GetString()!);
            Check.Equal(stageCount,program.GetProperty("StageCount").GetInt32());
            Check.Equal(dungeons,program.GetProperty("DungeonCount").GetInt32());
            Check.Equal(rules,program.GetProperty("RuleCount").GetInt32());
            Check.Equal(actions,program.GetProperty("ActionCount").GetInt32());
            Check.True(!program.GetProperty("RuntimeAvailable").GetBoolean());
            Check.True(!program.GetProperty("ExecutionCoverageReady").GetBoolean());
            Check.True(program.GetProperty("ExecutionMissing").GetArrayLength()>0);
            var clock=program.GetProperty("ClockUnits");
            Check.Equal("raid-clock-units/local-script-seconds-v1",clock.GetProperty("Policy").GetString()!);
            Check.Equal(System.Diagnostics.Stopwatch.Frequency,clock.GetProperty("TimestampFrequency").GetInt64());
            Check.Equal(64,clock.GetProperty("SourceIdentity").GetString()!.Length);
            Check.Equal(64,clock.GetProperty("Identity").GetString()!.Length);
            Check.True(clock.GetProperty("TimerDeclarationCount").GetInt32()>0);
            Check.True(!program.GetProperty("ExecutionMissing").EnumerateArray().Any(missing=>
                missing.GetString()!.Contains("unit adapter",StringComparison.OrdinalIgnoreCase)));

            var source=program.GetProperty("Source");var declaration=raids[type];
            Check.Equal(declaration.GetProperty("Path").GetString()!,source.GetProperty("RulePath").GetString()!);
            Check.Equal(declaration.GetProperty("Hash").GetString()!,source.GetProperty("RuleEntrySha256").GetString()!);
            Check.Equal(source.GetProperty("RulePath").GetString()+".symbol",source.GetProperty("SymbolPath").GetString()!);
            Check.Equal(64,source.GetProperty("SymbolEntrySha256").GetString()!.Length);
            Check.Equal(json.GetProperty("Source").GetProperty("Sha256").GetString()!,source.GetProperty("Archive").GetProperty("Sha256").GetString()!);
            Check.Equal(json.GetProperty("Source").GetProperty("Bytes").GetInt64(),source.GetProperty("Archive").GetProperty("Bytes").GetInt64());
            Check.True(program.GetProperty("RequiredMechanics").GetArrayLength()>0);
        }
        var areaSources=json.GetProperty("PreyAreaSpawnSources");
        Check.True(!areaSources.GetProperty("RuntimeAvailable").GetBoolean());
        Check.Equal(64,areaSources.GetProperty("Identity").GetString()!.Length);
        Check.Equal(11,areaSources.GetProperty("Dungeons").GetProperty("0").GetArrayLength());
        Check.Equal(4,areaSources.GetProperty("Dungeons").GetProperty("1").GetArrayLength());
        foreach(var (key,id) in new[]{("317",5002),("318",4999),("319",5001),("320",5003)})
            Check.Equal(id,areaSources.GetProperty("Phase2Areas").GetProperty(key).GetInt32());
        Check.Equal(0,areaSources.GetProperty("Policy").GetProperty("EmptyAreaTypeRaw").GetInt32());
        Check.Equal(System.Diagnostics.Stopwatch.Frequency,areaSources.GetProperty("Policy").GetProperty("TimestampFrequency").GetInt64());
        Check.Equal(8192,areaSources.GetProperty("Policy").GetProperty("MaximumOperations").GetInt32());
        var preyTypes=json.GetProperty("PreyDungeonTypes");
        Check.True(!preyTypes.GetProperty("RuntimeAvailable").GetBoolean());
        Check.Equal(preyTypes.GetProperty("SourceIdentity").GetString()!,areaSources.GetProperty("SourceIdentity").GetString()!);
        Check.Equal(64,preyTypes.GetProperty("Identity").GetString()!.Length);
        var typeEntries=preyTypes.GetProperty("Entries").EnumerateArray().ToDictionary(
            row=>(row.GetProperty("StageIndex").GetByte(),row.GetProperty("Dungeon").GetProperty("Value").GetInt32()));
        Check.Equal(15,typeEntries.Count);
        foreach(var (phase,id,declared,raw) in new (byte,int,string?,int)[]{
            (0,4988,"slenikon defence",5),(0,4989,"slenikon defence",5),(0,4990,"slenikon defence",5),
            (0,4991,"garden",2),(0,4992,"garden",2),(0,4993,"magic tower",1),(0,4994,"magic tower",1),
            (0,4995,"sanctuary",4),(0,4996,"sanctuary",4),(0,4997,"sanctuary",4),(0,4998,"sanctuary",4),
            (1,4999,null,0),(1,5001,null,0),(1,5002,"big garden",3),(1,5003,"boss",6)})
        {
            var row=typeEntries[(phase,id)];
            Check.Equal(declared,row.GetProperty("DeclaredTypeRaw").GetString());
            Check.Equal(raw,row.GetProperty("NativeTypeRaw").GetInt32());
            Check.Equal(declared is not null,row.GetProperty("HasDeclaration").GetBoolean());
            Check.True(row.GetProperty("Source").GetProperty("StartLine").GetInt32()>0);
        }
        var initialForms=json.GetProperty("SirocoInitialForms");
        Check.True(!initialForms.GetProperty("RuntimeAvailable").GetBoolean());
        Check.Equal(64,initialForms.GetProperty("Identity").GetString()!.Length);
        Check.Equal(64,initialForms.GetProperty("BindingIdentity").GetString()!.Length);
        Check.Equal(3,initialForms.GetProperty("Slots").GetArrayLength());Check.Equal(3,initialForms.GetProperty("Forms").GetArrayLength());
        Check.True(initialForms.GetProperty("UnexecutedSuffixCharacters").GetInt32()>0);
        var boundArchive=initialForms.GetProperty("ProcSource").GetProperty("Archive");
        Check.Equal(json.GetProperty("Source").GetProperty("Sha256").GetString()!,boundArchive.GetProperty("Sha256").GetString()!);
        Check.Equal(json.GetProperty("Source").GetProperty("Bytes").GetInt64(),boundArchive.GetProperty("Bytes").GetInt64());
        var selectedForms=initialForms.GetProperty("Forms").EnumerateArray().OrderBy(form=>form.GetProperty("TypeValue").GetInt32()).ToArray();
        Check.True(selectedForms.Select(form=>form.GetProperty("MonsterIndex").GetInt32()).SequenceEqual(new[]{109011149,109011279,109011144}));
        Check.True(selectedForms.Select(form=>form.GetProperty("PhaseShiftRaw")[0].GetInt32()).SequenceEqual(new[]{2,0,1}));
        Check.True(selectedForms.All(form=>form.GetProperty("PhaseShiftRaw")[1].GetInt32()==1));
        Check.True(selectedForms.All(form=>form.GetProperty("MonsterSource").GetProperty("EntrySha256").GetString()!.Length==64));
        var layouts=json.GetProperty("DungeonLayouts").EnumerateArray().ToArray();Check.Equal(121,layouts.Length);
        int prepared=layouts.Count(layout=>layout.GetProperty("PreparedLayoutAvailable").GetBoolean());
        Check.Equal(121,prepared);
        foreach(var (type,count) in new (byte,int)[]{(0,14),(1,15),(2,26),(3,15),(6,24),(7,21)})
            Check.Equal(count,layouts.Count(layout=>layout.GetProperty("RaidType").GetByte()==type&&layout.GetProperty("StaticLayoutAvailable").GetBoolean()));
        uint[] dynamicIds=[100000236,100000261,100000262,100000263,100000264,100000272];
        Check.True(layouts.Where(layout=>!layout.GetProperty("StaticLayoutAvailable").GetBoolean()).Select(layout=>layout.GetProperty("Dungeon").GetUInt32()).Order().SequenceEqual(dynamicIds));
        foreach(var layout in layouts)
        {
            Check.True(!layout.GetProperty("RuntimeAvailable").GetBoolean());
            Check.True(layout.GetProperty("PreparedLayoutAvailable").GetBoolean());
            Check.Equal(64,layout.GetProperty("PreparedLayoutHash").GetString()!.Length);
            Check.Equal(layout.GetProperty("SourceHash").GetString()!,layout.GetProperty("PreparedSourceHash").GetString()!);
            bool allowNoBossObjectClear=layout.GetProperty("RaidType").GetByte()==1&&layout.GetProperty("Dungeon").GetUInt32() is 5063 or 5066;
            Check.True(allowNoBossObjectClear||layout.GetProperty("PreparedBlockingBossCount").GetInt32()>0);
            var source=raids[layout.GetProperty("RaidType").GetByte()].GetProperty("Dungeons").EnumerateArray().Single(dungeon=>dungeon.GetProperty("Id").GetUInt32()==layout.GetProperty("Dungeon").GetUInt32());
            Check.Equal(source.GetProperty("Hash").GetString()!,layout.GetProperty("EntrySha256").GetString()!);
            Check.Equal(64,layout.GetProperty("SourceHash").GetString()!.Length);
            if(layout.GetProperty("StaticLayoutAvailable").GetBoolean())
            {
                Check.Equal(64,layout.GetProperty("StaticLayoutHash").GetString()!.Length);
                Check.True(allowNoBossObjectClear||layout.GetProperty("BlockingBossCount").GetInt32()>0);
                Check.True(layout.GetProperty("Blocker").ValueKind==JsonValueKind.Null);
            }
            else
            {
                Check.True(layout.GetProperty("Blocker").ValueKind==JsonValueKind.Null);
                Check.Equal(0,layout.GetProperty("BlockingBossCount").GetInt32());
                Check.Equal("LocalFirstDeclaredTuplePairAStartPairBBossAppendV1",layout.GetProperty("LocalPlacementPolicy").GetString()!);
                Check.Equal(0,layout.GetProperty("LocalPlacementRow").GetInt32());
                var coordinate=layout.GetProperty("LocalPlacementRaw");
                Check.Equal(0,coordinate.GetProperty("RawA").GetInt32());Check.Equal(0,coordinate.GetProperty("RawB").GetInt32());
                Check.Equal(3,coordinate.GetProperty("RawC").GetInt32());Check.Equal(0,coordinate.GetProperty("RawD").GetInt32());
                Check.Equal(layout.GetProperty("RandomBossMonster").GetUInt32(),layout.GetProperty("LocalBossMonster").GetUInt32());
                Check.Equal(64,layout.GetProperty("LocalBossEntrySha256").GetString()!.Length);
                Check.Equal(0,layout.GetProperty("ExistingType3Count").GetInt32());
                Check.Equal(0,layout.GetProperty("ExistingBlockingType3Count").GetInt32());
                Check.Equal(1,layout.GetProperty("PreparedBlockingBossCount").GetInt32());
                Check.True(layout.GetProperty("RandomBossMonster").GetUInt32()>0);Check.True(layout.GetProperty("RandomCoordinates").GetInt32()>0);
            }
        }
        foreach(var (type,item) in new (byte,uint)[]{(0,490014758),(1,10159649),(2,10306760),(3,10308560),(6,10316036),(7,490021188)})
        {
            var costs=lobbies[type].GetProperty("NormalEntryCosts");Check.Equal(1,costs.GetArrayLength());
            Check.Equal(item,costs[0].GetProperty("Item").GetUInt32());Check.Equal(1U,costs[0].GetProperty("Count").GetUInt32());
        }
        foreach(var (type,parties) in new (byte,byte)[]{(0,5),(1,2),(2,2),(3,3),(6,8),(7,3)})
            Check.Equal(parties,lobbies[type].GetProperty("MaximumParties").GetByte());
        foreach(var (type,members,cost,seconds,referenceCount,dungeonCount) in new (ushort,byte,uint,uint[],int,int)[]
        {
            (0,20,490014758,[2400,2400],14,14),(1,8,10159649,[2100,2400],15,15),(2,8,10306760,[3600],3,35),
            (3,12,10308560,[3600,3600],30,30),(6,16,10316036,[2400,2400],123,123),(7,12,490021188,[1800,1200],63,31)
        })
        {
            var raid=raids[type];
            Check.Equal(members,raid.GetProperty("MaximumMembers").GetByte());Check.Equal((byte)1,raid.GetProperty("MinimumMembers").GetByte());
            Check.Equal(cost,raid.GetProperty("EntryCost")[0].GetProperty("Item").GetUInt32());
            Check.True(raid.GetProperty("PhaseSeconds").EnumerateArray().Select(value=>value.GetUInt32()).SequenceEqual(seconds));
            Check.Equal(referenceCount,raid.GetProperty("DungeonReferenceCount").GetInt32());Check.Equal(dungeonCount,raid.GetProperty("DungeonCount").GetInt32());
            Check.Equal(dungeonCount,raid.GetProperty("Dungeons").GetArrayLength());
            Check.True(raid.GetProperty("Dungeons").EnumerateArray().All(row=>row.GetProperty("Hash").GetString()!.Length==64));
        }
        Check.True(!Directory.Exists(Path.Combine(root,"runtime")));Check.Equal(settings,File.ReadAllText(configPath));
    }
}
