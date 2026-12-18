using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.Infrastructure.Storage;
using Microsoft.Extensions.Configuration;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>Full-only external resource and independent Generic Host process verification. No client UI is launched.</summary>
internal static partial class LocalEntryHostTests
{
    // Independent synthetic reference fields. Full still reads actual PVF and
    // starts a real Host; original capture correspondence stays in external tests.
    // Reference sequence/CRC differ from each live request. Headers, reserved
    // bytes and bodies are checked independently of the production writer.
    private static readonly byte[] SyntheticSceneIndexFrame=ProtocolTests.Sample("synthetic_S2C_scene_index.bin");
    private static readonly byte[] SyntheticSceneCompleteFrame=ProtocolTests.Sample("synthetic_S2C_scene_complete.bin");
    private static readonly byte[] SyntheticActorDisplayFrame=ProtocolTests.Sample("synthetic_S2C_actor_remove.bin");
    // Reserved outside the migrated quest ID range, independent of which real
    // PVF tasks are now supported. This remains a genuine refusal, not a stub.
    private static readonly byte[] UnknownQuestBody=[255,255];
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Local entry actual Host TCP sends saved skills and locks before light sword assets",ActualLoginSkillOrder);
        yield return("Local entry actual PVF templates and spaced START STOP BAT TCP restart recovery",ActualResourcesAndHost);
        yield return("Actual readonly gift490018414 upgrade ranks",()=>{using var c=EffectiveConfiguration.Load(Program.Root);using var r=new PvfResourceProvider(c.PvfPath,c.ClientProfilePath);CommerceIntegrationTests.ActualUpgradeGift(r);return Task.CompletedTask;});
        yield return("Actual readonly gift490023478 epic selection all rewards without repaying purchase materials",()=>{using var c=EffectiveConfiguration.Load(Program.Root);using var r=new PvfResourceProvider(c.PvfPath,c.ClientProfilePath);CommerceIntegrationTests.ActualEpicExchangeGift(r);return Task.CompletedTask;});
        yield return("Actual readonly swordmaster automatic SP TP learning and reset",ActualTpSkills);
        yield return("Actual readonly class replacement policy and all ordinary PVF branch round trips",ClassReplacementResources);
    }
    private static async Task ActualResourcesAndHost()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(380));
        var token=deadline.Token;
        IndependentConsumerBoundaries();
        Check.True(OperatingSystem.IsWindows(),"Full BAT integration is a Windows entry; portable excludes this case");
        using var effective=EffectiveConfiguration.Load(Program.Root);
        string pvf=effective.PvfPath,profile=effective.ClientProfilePath
            ?? throw new InvalidOperationException("Full local entry requires explicit external Resources:ClientProfile");
        string configuredScript=effective.Settings["Gameplay:ChannelScript"]
            ?? throw new InvalidOperationException("Full local entry requires external Gameplay:ChannelScript");
        if(string.IsNullOrWhiteSpace(configuredScript))throw new InvalidOperationException("Full local entry external Gameplay:ChannelScript is empty");
        string channelScript=Path.GetFullPath(configuredScript,Program.Root);
        Check.True(File.Exists(pvf) && File.Exists(profile) && File.Exists(channelScript),"Full inputs must exist; synthetic data cannot replace missing external PVF/profile/channel script");
        var inputs=new[]{pvf,profile,channelScript}.Select(path=>new InputIdentity(path,new FileInfo(path).Length,Hash(path))).ToArray();
        byte[] boundedScript=LocalEntryModule.ReadChannelScript(channelScript);Check.True(boundedScript.Length>0);
        using var resources=new PvfResourceProvider(pvf,profile);
        var resourceProbe=resources.Probe(effective.PvfProbe);
        Level100ResourceTests.ActualResources(resources);
        await FateResourceTests.ActualResources(resources);
        var templates=new LocalCharacterTemplates(resources);int prepared=templates.Prepare();
        var template=templates.Get(0) ?? throw new InvalidDataException("Actual matching PVF has no job0 template");
        var actualStarterQuests=LocalGameplayRulesTests.ActualStarterQuests(resources,template);
        var initial=ReadInitialSkills(resources,0);
        var skillCatalog=new LocalSkillCatalog(resources);skillCatalog.Prepare([0]);
        Check.Equal(initial.Skills.Length,skillCatalog.Initial(0).Length);
        foreach(var expected in initial.Skills)
        {
            Check.Equal(expected,skillCatalog.Initial(0).Single(s=>s.Id==expected.Id));
            var definition=skillCatalog.Get(0,expected.Id)??throw new InvalidDataException("Actual initial skill definition was rejected");
            Check.Equal(expected.Level,definition.FreeLevel);
            Check.Equal(initial.Sources.Single(s=>s.Id==expected.Id).Active,definition.Active);
        }
        CheckOrdinarySkillPurchases(resources,skillCatalog,initial);
        LocalGameplayRulesTests.ActualAdvancementSkills(resources,skillCatalog);
        var questIndex=resources.ReadIndex("quest",1024*1024);
        Check.Equal("list/quest.lst",questIndex.SourcePath);
        var independentQuestIndex=new Dictionary<long,string>();
        foreach(Match row in Regex.Matches(resources.ReadText("list/quest.lst",1024*1024),@"(-?\d+)\s+`([^`\r\n]+)`"))
            independentQuestIndex.TryAdd(long.Parse(row.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture),row.Groups[2].Value.Replace('\\','/'));
        Check.True(independentQuestIndex.Count>0);Check.Equal(independentQuestIndex.Count,questIndex.Entries.Count);
        foreach(var row in independentQuestIndex)Check.Equal(row.Value,questIndex.Entries[row.Key]);
        var characterIndex=resources.ReadIndex("character",1024*1024);
        byte[] indexRaw=resources.Read(characterIndex.SourcePath,1024*1024);
        string list=resources.ReadText(characterIndex.SourcePath,1024*1024);
        var independentIndex=new Dictionary<long,string>();
        bool fullPaths=characterIndex.SourcePath.Equals("list/character.lst",StringComparison.OrdinalIgnoreCase);
        foreach(Match row in Regex.Matches(list,@"(-?\d+)\s+`([^`\r\n]+)`"))
        {
            long id=long.Parse(row.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);
            string path=row.Groups[2].Value.Replace('\\','/');
            if(!fullPaths && !path.StartsWith("character/",StringComparison.OrdinalIgnoreCase))path="character/"+path;
            independentIndex.TryAdd(id,path);
        }
        Check.Equal(independentIndex.Count,characterIndex.Entries.Count);
        foreach(var row in independentIndex)Check.Equal(row.Value,characterIndex.Entries[row.Key]);
        var tree=new List<object>();
        foreach(var row in characterIndex.Entries.OrderBy(row=>row.Key))
        {
            if(row.Key is <0 or >15)continue;byte job=checked((byte)row.Key);
            string path=row.Value;
            string text=resources.ReadText(path,1024*1024);byte[] raw=resources.Read(path,1024*1024);
            string sourceHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
            Check.Equal(sourceHash,templates.Get(job)!.SourceHash);
            tree.Add(new{Job=job,Path=path,RawBytes=raw.Length,RawSha256=Convert.ToHexString(SHA256.HashData(raw)),SourceHash=sourceHash});
        }
        Check.Equal(prepared,tree.Count);Check.Equal(64,template.SourceHash.Length);
        var local=new LocalCharacter(1,0,"HOSTENTRY",0,1,1,0,template.Stats,38,1,450,234,5,3,template.SourceHash);
        var monsterExperience=new LocalDungeonExperienceCatalog(resources);
        Check.Equal(300,monsterExperience.Prepare());
        GranForestTests.ActualQuestMaze(resources,local,actualStarterQuests,monsterExperience);
        CheckExperienceEventCatalogs(resources,actualStarterQuests,monsterExperience);
        var view=LocalEntryModule.View(local);Check.Equal(92,view.Stats.Length);
        Check.Equal(checked((uint)template.Stats.Get("hp_max")),BinaryPrimitives.ReadUInt32LittleEndian(view.Stats));
        Check.Equal(checked((uint)template.Stats.Get("mp_max")),BinaryPrimitives.ReadUInt32LittleEndian(view.Stats.AsSpan(4)));

        token.ThrowIfCancellationRequested();
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        var storage=await PrepareHostStorage(fixture,inputs[0].Sha256,token);
        var database=storage.Factory;
        string root=Path.Combine(Program.Work,"formal local host with spaces"),cwd=Path.Combine(Program.Work,"formal unrelated cwd");
        Directory.CreateDirectory(cwd);
        var (trace,stop)=PrepareEntryHostRoot(root,storage,channelScript,pvf,effective.PvfProbe,profile);
        Check.True(!File.Exists(Path.GetFullPath("missing default/Script.pvf",root)),"The default PVF must actually be absent");
        Check.Equal(0L,Scalar(database,"SELECT count(*) FROM local_entry_characters",token));
        var passes=new List<object>();bool normal=false;
        string receipt=Path.Combine(root,"actual-local-entry.json");
        try
        {
            for(int pass=1;pass<=2;pass++)passes.Add(await RunPass(root,cwd,storage,trace,stop,pass,template,resourceProbe,initial,resources,questIndex));
            Check.Equal(1L,Scalar(database,"SELECT count(*) FROM local_entry_characters",token));
            Check.Equal(519L,Scalar(database,"SELECT x FROM local_entry_characters",token));Check.Equal(247L,Scalar(database,"SELECT y FROM local_entry_characters",token));
            Check.Equal(template.SourceHash,Text(database,"SELECT resource_hash FROM local_entry_characters",token));
            var saved=JsonSerializer.Deserialize<LocalCharacterStats>(Text(database,"SELECT stats_json FROM local_entry_characters",token))!;
            foreach(var pair in template.Stats.Values)Check.Equal(pair.Value,saved.Get(pair.Key));
            var gameplay=JsonSerializer.Deserialize<LocalGameplayProfile>(Text(database,"SELECT gameplay_json FROM local_entry_characters",token))!;
            Check.True(gameplay.Initialized);Check.Equal(initial.Sp,gameplay.Progression.Sp);Check.Equal((ushort)0,gameplay.Progression.Tp);
            Check.Equal(0UL,gameplay.Progression.Experience);Check.Equal((byte)0,gameplay.Progression.GrowType);
            Check.Equal(initial.Skills.Length,gameplay.Skills.Length);foreach(var skill in initial.Skills)Check.Equal(skill,gameplay.Skills.Single(s=>s.Id==skill.Id));
            Check.Equal(0L,Scalar(database,"SELECT gold FROM local_entry_characters",token));Check.Equal(10L,Scalar(database,"SELECT coin FROM local_entry_characters",token));
            Check.Equal(152L,Scalar(database,"SELECT personal_capacity FROM local_entry_characters",token));
            Check.Equal(0L,Scalar(database,"SELECT cargo_capacity FROM local_entry_accounts",token));
            var records=File.ReadLines(trace).Select(line=>JsonDocument.Parse(line)).ToArray();
            try
            {
                Check.Equal(1,records.Where(d=>d.RootElement.GetProperty("Outcome").GetString()=="LocalEntryCreated")
                    .Select(d=>d.RootElement.GetProperty("Connection").GetString()+":"+d.RootElement.GetProperty("RawHex").GetString()).Distinct().Count());
                Check.Equal(0,records.Count(d=>d.RootElement.GetProperty("Outcome").GetString()=="TownSynchronizationConfirmed"));
                // Module state diagnostics carry JSON; route completion also
                // records the same outcome with null Detail and is not a second transition.
                JsonDocument[] StateRecords(string outcome)=>records.Where(d=>d.RootElement.GetProperty("Outcome").GetString()==outcome
                    &&d.RootElement.GetProperty("Detail").ValueKind==JsonValueKind.String
                    &&d.RootElement.GetProperty("Detail").GetString()!.StartsWith('{')).ToArray();
                var entered=StateRecords("LocalEntryTownEntered");var alreadyReady=StateRecords("LocalEntryAlreadyTownReady");
                Check.Equal(6,entered.Length);Check.Equal(10,alreadyReady.Length);
                ushort Sequence(JsonDocument d)=>BinaryPrimitives.ReadUInt16LittleEndian(
                    Convert.FromHexString(d.RootElement.GetProperty("RawHex").GetString()!).AsSpan(11));
                Check.True(entered.Select(Sequence).SequenceEqual(new ushort[]{5,11,22,5,11,22}));
                Check.True(alreadyReady.Select(Sequence).SequenceEqual(new ushort[]{6,52,12,13,23,6,52,12,13,23}));
                foreach(var diagnostic in entered.Concat(alreadyReady))
                {
                    using var state=JsonDocument.Parse(diagnostic.RootElement.GetProperty("Detail").GetString()!);
                    Check.Equal((int)LocalEntryPhase.TownReady,state.RootElement.GetProperty("Phase").GetInt32());
                }
                Check.Equal(6,records.Count(d=>d.RootElement.GetProperty("Outcome").GetString()=="TownProjectionSent"));
                var indexNotifications=records.Where(d=>d.RootElement.GetProperty("Outcome").GetString()=="Sent"
                    && d.RootElement.GetProperty("Opcode").GetInt32()==376 && d.RootElement.GetProperty("Length").GetInt32()==19).ToArray();
                Check.Equal(6,indexNotifications.Length);
                foreach(var notification in indexNotifications)
                {
                    var raw=Convert.FromHexString(notification.RootElement.GetProperty("RawHex").GetString()!);
                    Check.Equal(19,raw.Length);Check.Equal((byte)0,raw[0]);Check.Bytes([0,0,0],raw[16..]);
                }
                var sceneNotifications=records.Where(d=>d.RootElement.GetProperty("Outcome").GetString()=="Sent"
                    && d.RootElement.GetProperty("Transport").GetString()=="Game" && d.RootElement.GetProperty("Class").GetInt32()==0
                    && d.RootElement.GetProperty("Opcode").GetInt32()==124).ToArray();
                var displayNotifications=records.Where(d=>d.RootElement.GetProperty("Outcome").GetString()=="Sent"
                    && d.RootElement.GetProperty("Transport").GetString()=="Game" && d.RootElement.GetProperty("Class").GetInt32()==0
                    && d.RootElement.GetProperty("Opcode").GetInt32()==9).ToArray();
                var bagNotifications=records.Where(d=>d.RootElement.GetProperty("Outcome").GetString()=="Sent"
                    && d.RootElement.GetProperty("Transport").GetString()=="Game" && d.RootElement.GetProperty("Class").GetInt32()==0
                    && d.RootElement.GetProperty("Opcode").GetInt32()==13).ToArray();
                Check.Equal(6,sceneNotifications.Length);Check.Equal(0,displayNotifications.Length);
                Check.Equal(48,bagNotifications.Length);
                foreach(byte bagList in new byte[]{0,1,2,7,44,45,47,48})
                    Check.Equal(6,bagNotifications.Count(n=>Convert.FromHexString(n.RootElement.GetProperty("RawHex").GetString()!)[16]==bagList));
                foreach(var notification in bagNotifications)
                {
                    byte[] body=Convert.FromHexString(notification.RootElement.GetProperty("RawHex").GetString()!)[16..];
                    if(body[0] is 44 or 45 or 47 or 48)Check.Bytes([body[0],0,0],body);else AssertInitialContainer(body,coin:10,personalCapacity:152);
                }
                foreach(int activityOpcode in new[]{108,2055,1929})
                    Check.Equal(6,records.Count(d=>d.RootElement.GetProperty("Outcome").GetString()=="Sent"
                        && d.RootElement.GetProperty("Transport").GetString()=="Game" && d.RootElement.GetProperty("Class").GetInt32()==0
                        && d.RootElement.GetProperty("Opcode").GetInt32()==activityOpcode));
                foreach(var notification in sceneNotifications)
                    AssertSceneCompleteFrame(Convert.FromHexString(notification.RootElement.GetProperty("RawHex").GetString()!));
                foreach(var notification in sceneNotifications.Concat(displayNotifications).Concat(bagNotifications))
                    Check.True(BinaryPrimitives.ReadUInt16LittleEndian(Convert.FromHexString(notification.RootElement.GetProperty("RawHex").GetString()!).AsSpan(11)) is 5 or 11 or 22,
                        "Scene completion/display must belong to initial town entry, never a repeated synchronization");
                var unselectedConnections=records.Where(d=>d.RootElement.GetProperty("Outcome").GetString()=="Received"
                    && d.RootElement.GetProperty("Opcode").GetInt32()==120)
                    .Where(d=>BinaryPrimitives.ReadUInt16LittleEndian(Convert.FromHexString(d.RootElement.GetProperty("RawHex").GetString()!).AsSpan(11)) is 81 or 82)
                    .Select(d=>d.RootElement.GetProperty("Connection").GetString()).Distinct().ToArray();
                Check.Equal(2,unselectedConnections.Length);
                Check.True(!indexNotifications.Any(d=>unselectedConnections.Contains(d.RootElement.GetProperty("Connection").GetString())),
                    "An unselected owner must not receive scene index initialization");
                Check.True(!sceneNotifications.Concat(displayNotifications).Concat(bagNotifications).Any(d=>unselectedConnections.Contains(d.RootElement.GetProperty("Connection").GetString())),
                    "An unselected owner must not receive scene completion or display lifecycle messages");
                var questReplies=records.Where(d=>d.RootElement.GetProperty("Outcome").GetString()=="Sent"
                    && d.RootElement.GetProperty("Opcode").GetInt32()==31).ToArray();
                Check.Equal(12,questReplies.Length);
                Check.Equal(12,records.Count(d=>d.RootElement.GetProperty("Outcome").GetString()=="LocalQuestsRejected"
                    && d.RootElement.GetProperty("Detail").ValueKind==JsonValueKind.String && d.RootElement.GetProperty("Detail").GetString()!.StartsWith('{')));
                foreach(var reply in questReplies)
                {
                    var raw=Convert.FromHexString(reply.RootElement.GetProperty("RawHex").GetString()!);
                    Check.Equal(19,raw.Length);Check.Equal((byte)1,raw[0]);Check.Bytes([0,7,0],raw[16..]);
                }
                Check.True(records.Any(d=>d.RootElement.GetProperty("Outcome").GetString()=="LocalEntryPositionSaved"));
                Check.True(records.Any(d=>d.RootElement.GetProperty("Outcome").GetString()=="Sent" && d.RootElement.GetProperty("Opcode").GetInt32()==5));
            }
            finally{foreach(var record in records)record.Dispose();}
            foreach(var input in inputs)Check.Equal(input.Sha256,Hash(input.Path));
            normal=true;
        }
        finally
        {
            File.WriteAllText(receipt,JsonSerializer.Serialize(new
            {
                Schema=1,NormalShutdown=normal,Mode="FullExternalReadonly",ClientUI="NOT_OBSERVED",VisualLoadingBarrier="PENDING",
                Build=Program.Build,Root=root,Database=new{Schema=fixture.Schema,DatabaseId=storage.DatabaseId,database.ServerUuid,database.Port},
                FixtureActivation=new{Policy="TestOnlyFreshReleaseBootstrap",storage.ReleaseSeedMarkerSha256,storage.BootstrapGeneration,
                    HostGenerations=new[]{storage.BootstrapGeneration+1,storage.BootstrapGeneration+2}},
                Trace=trace,TraceSha256=File.Exists(trace)?Hash(trace):null,
                Inputs=inputs,ResourceProbe=resourceProbe,
                ActualCharacterIndex=new{characterIndex.SourcePath,Entries=characterIndex.Entries,RawBytes=indexRaw.Length,
                    RawSha256=Convert.ToHexString(SHA256.HashData(indexRaw)),TextSha256=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(list)))},
                TemplateCount=prepared,ActualTemplateTree=tree,Job0SourceHash=template.SourceHash,StatsBytes=view.Stats.Length,
                ActualDefaultSkills=initial,
                SceneIndexEvidence=new{ReferenceOrigin="Synthetic",ReferenceFrameHex=Convert.ToHexString(SyntheticSceneIndexFrame),
                    SourceRule="InitialTown sends376 zero flags before actor modes; ordinary native party mode sends no N9",
                    InitialOrder="108event ->ACK120 ->376 ->Mode0/Mode1 ->124 ->town ->ordinary assets ->empty jade47/compass48 ->special assets ->mail ->quests ->skills19 ->classReplacement1141 ->938expansion ->1929energy ->1734counts ->1850/1852(first-owner) ->collection44 ->common45 ->2055fate",NativeLauncherOpcode=362},
                SceneCompletionEvidence=new{ReferenceOrigin="Synthetic",ReferenceCompleteHex=Convert.ToHexString(SyntheticSceneCompleteFrame),
                    ReferenceDisplayBodyHex="01000F27370000000003",LegacyReferenceActorId=55,LegacyReferenceGroup=0,LegacyReferenceChannel=0,
                    SceneCompleteRawBytes=16,LegacyActorDisplayRawBytes=26,OrdinaryN9Frames=0,TownEnteredStates=6,AlreadyTownReadyStates=10,TownSynchronizationConfirmed=0,
                    InventoryFrames=48,EmptyJadeFrames=6,EmptyCompassFrames=6,IndependentCrcVerifiedOnTcpRead=true,ClientUI="NOT_OBSERVED"},
                QuestRejectionEvidence=new{RequestOrigin="ReservedUnknownIdentity",RequestBodyHex=Convert.ToHexString(UnknownQuestBody),
                    WireReplyBody="000700",NativeReplyBody="000700",Status="Rejected_UnknownQuest"},Passes=passes
            },new JsonSerializerOptions{WriteIndented=true}));
        }
    }

    private static void CheckExperienceEventCatalogs(PvfResourceProvider resources,LocalQuestCatalog ordinaryQuests,LocalDungeonExperienceCatalog ordinaryMonsters)
    {
        // This Full owner is already loaded; only selected quest scripts and the
        // small monster table are prepared again, never another PVF archive.
        var eventQuests=new LocalQuestCatalog(resources,10);ushort[] ids=[3145,4873,3146,3147,3148,3157,3054];
        Check.Equal(7,eventQuests.Prepare(ids));
        foreach(ushort id in ids.Take(5))
        {
            var ordinary=ordinaryQuests.Get(id)!;var boosted=eventQuests.Get(id)!;Check.Equal(ordinary.Hash,boosted.Hash);
            foreach(byte level in new byte[]{1,10,90})
            {
                uint reward=ordinaryQuests.ExperienceReward(ordinary,level);
                Check.Equal((uint)Math.Min(uint.MaxValue,(ulong)reward*10),eventQuests.ExperienceReward(boosted,level));
            }
        }
        foreach(ushort id in new ushort[]{3157,3054})Check.Equal(0U,eventQuests.ExperienceReward(eventQuests.Get(id)!,1));
        uint starterReward=eventQuests.ExperienceReward(eventQuests.Get(3145)!,1);
        Check.True(starterReward>0,"The real starter reward must exercise a nonzero event award");
        Check.Equal(7,eventQuests.Prepare(ids));Check.Equal(starterReward,eventQuests.ExperienceReward(eventQuests.Get(3145)!,1));
        var eventMonsters=new LocalDungeonExperienceCatalog(resources,10);Check.Equal(300,eventMonsters.Prepare());
        string eventHash=eventMonsters.Hash;Check.True(eventHash!=ordinaryMonsters.Hash);
        foreach(var row in new (uint Monster,uint Player,uint Type,decimal Rate)[]{(1,1,0,1),(1,1,3,1.999m),(1,8,0,0.001m),(10,1,0,decimal.MaxValue/100000)})
        {
            uint reward=ordinaryMonsters.Reward(row.Monster,row.Player,row.Type,row.Rate);
            Check.Equal((uint)Math.Min(uint.MaxValue,(ulong)reward*10),eventMonsters.Reward(row.Monster,row.Player,row.Type,row.Rate));
        }
        Check.Equal(300,eventMonsters.Prepare());Check.Equal(eventHash,eventMonsters.Hash);
        var explicitOrdinary=new LocalDungeonExperienceCatalog(resources,1);Check.Equal(300,explicitOrdinary.Prepare());
        Check.Equal(ordinaryMonsters.Hash,explicitOrdinary.Hash);Check.Equal(ordinaryMonsters.Reward(1,1,0,1),explicitOrdinary.Reward(1,1,0,1));
        foreach(int invalid in new[]{0,101})
        {
            Check.Throws<ArgumentOutOfRangeException>(()=>new LocalQuestCatalog(resources,invalid));
            Check.Throws<ArgumentOutOfRangeException>(()=>new LocalDungeonExperienceCatalog(resources,invalid));
        }
    }
    private static async Task<object> RunPass(string root,string cwd,HostStorage storage,string trace,string stop,int pass,LocalCharacterTemplate template,ResourceProbe resourceProbe,
        InitialSkills initial,PvfResourceProvider resources,ResourceIndex questIndex)
    {
        var database=storage.Factory;var token=storage.Token;
        long previousGeneration=storage.BootstrapGeneration+pass-1;
        await CheckHostStorage(storage,previousGeneration,held:false);
        string prefix=Path.Combine(root,"pass-"+pass);var lines=new ConcurrentQueue<string>();DateTimeOffset passStarted=DateTimeOffset.UtcNow;
        string arguments="--expected-storage "+storage.DatabaseId.ToString("D")+" "+previousGeneration.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var process=BatTests.Start(Path.Combine(root,"START_SERVER.bat"),arguments,cwd,storage.Environment);
        Task capture=Capture(process.StandardOutput,lines);Task<string> errors=process.StandardError.ReadToEndAsync();
        bool normal=false;JsonElement? readySnapshot=null;int[] ports=[];string stderr="";var townEntries=new List<object>();var questRejections=new List<object>();
        OpeningFacts? createdOpening=null;object? openingPreparation=null;
        ushort unselectedSequence=checked((ushort)(80+pass));
        try
        {
            var timer=Stopwatch.StartNew();
            while(!lines.Any(line=>line.Contains("FoundationReady",StringComparison.Ordinal)))
            {
                if(process.HasExited)throw new InvalidOperationException("Formal Host exited before readiness: "+storage.Safe(await errors)+storage.Safe(string.Join('\n',lines)));
                // Full PVF startup now prepares additional gift/avatar/contract catalogs before opening ports.
                // Keep a bounded wait and the existing process-tree cleanup when preparation cannot finish.
                if(timer.Elapsed>TimeSpan.FromSeconds(180))throw new TimeoutException("Formal Host readiness timeout");await Task.Delay(50,token);
            }
            Check.True(lines.Any(line=>line.Contains("LocalEntryReady",StringComparison.Ordinal)));
            await Check.Eventually(()=>lines.Any(line=>line.Contains("LocalExperienceEventConfigured",StringComparison.Ordinal)),"Host must log the configured event after startup");
            using(var experience=JsonDocument.Parse(lines.First(line=>line.Contains("LocalExperienceEventConfigured",StringComparison.Ordinal))))
            {
                var state=experience.RootElement.GetProperty("State");Check.Equal(10,state.GetProperty("Multiplier").GetInt32());
                Check.True(state.GetProperty("MonsterDeath").GetBoolean());
            }
            using(var actualResource=JsonDocument.Parse(lines.First(line=>line.Contains("ResourceReady",StringComparison.Ordinal))))
            {
                var state=actualResource.RootElement.GetProperty("State");
                Check.Equal(resourceProbe.Sha256,state.GetProperty("Sha256").GetString());
                Check.Equal(resourceProbe.Path,state.GetProperty("Path").GetString());
                Check.Equal(resourceProbe.FileCount,state.GetProperty("Count").GetInt32());
            }
            byte[] readyBytes=await File.ReadAllBytesAsync(ClientLaunchPreparation.ReadyPath(root));
            await File.WriteAllBytesAsync(prefix+".ready.json",readyBytes);
            using(var ready=JsonDocument.Parse(readyBytes))readySnapshot=ready.RootElement.Clone();
            var metadata=readySnapshot.Value;ports=[metadata.GetProperty("ChannelPort").GetInt32(),metadata.GetProperty("GamePort").GetInt32()];
            Check.True(ports.All(port=>port>0 && port!=7001 && port!=10019),"Formal test must use actual independent loopback ports");
            Check.Equal(storage.DatabaseId,metadata.GetProperty("DatabaseId").GetGuid());
            Check.Equal(storage.PvfSha256,metadata.GetProperty("PvfSha256").GetString());
            var activeStorage=await CheckHostStorage(storage,previousGeneration+1,held:true);
            string host=Path.Combine(root,"artifacts/bin/Serve100.Host/release/Serve100.Host.dll");
            // Use the existing native-module assertion policy: an extended
            // drive/UNC prefix names the same deployed file; retain its SHA checks.
            Check.Equal(NormalizeHostPath(host),NormalizeHostPath(metadata.GetProperty("HostPath").GetString()!));
            Check.Equal(Program.Build.HostOutputAssemblies.Single(a=>a.Project=="Serve100.Host").Sha256,metadata.GetProperty("HostSha256").GetString());
            Check.Equal(Hash(host),metadata.GetProperty("HostSha256").GetString());
            foreach(var assembly in Program.Build.HostOutputAssemblies)
                Check.Equal(assembly.Sha256,Hash(Path.Combine(root,"artifacts/bin/Serve100.Host/release",assembly.File)));
            using(var unselected=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true})
            {
                await ReadNativeLogin(unselected,ports[1]);
                LocalEntryTests.AssertRoster(await AnnualRoster(unselected),pass==1?(byte)0:(byte)1,pass==1?null:"HOSTENTRY");
                await LocalEntryTests.Send(unselected,120,[],unselectedSequence);
                // This phase has no proven success/failure ACK. Rejection closes
                // the connection without writing any scene notification bytes.
                await Eof(unselected);
                Check.Equal(pass==1?0L:1L,Scalar(database,"SELECT count(*) FROM local_entry_characters",token));
            }
            using(var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true})
            {
                await ReadNativeLogin(client,ports[1]);
                var roster=await AnnualRoster(client);LocalEntryTests.AssertRoster(roster,pass==1?(byte)0:(byte)1,pass==1?null:"HOSTENTRY");
                if(pass==1)
                {
                    await LocalEntryTests.Send(client,692,LocalEntryTests.NameBody("HOSTENTRY"),2);Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,692,2)).Body);
                    await LocalEntryTests.Create(client,"HOSTENTRY",3);
                    createdOpening=await ReadOpeningFacts(storage);
                }
                ushort characterId=checked((ushort)Scalar(database,"SELECT id FROM local_entry_characters",token));
                await LocalEntryTests.Send(client,4,[0,0],4);var selected=await LocalEntryTests.ReadExpected(client,1,4,4);
                Check.Equal((byte)1,selected.Body[0]);await LocalEntryTests.ReadExpected(client,0,1378,4);await ReadFarmingCounts(client,4);
                if(pass==1)openingPreparation=await CompleteOpeningForOrdinaryEntry(client,storage,createdOpening!,template,initial);
                await LocalEntryTests.Send(client,120,[],5);
                townEntries.Add(await ReadInitialTown(client,5,characterId,pass==1?(ushort)450:(ushort)519,pass==1?(ushort)234:(ushort)247,template,"FirstSelection",initial,resources,questIndex));
                questRejections.Add(await RejectQuest(client,70,database,trace,LocalEntryStatus.TownEntered,"FirstSelectionEntered",5,passStarted,token));
                for(ushort sequence=50;sequence<=51;sequence++)
                {
                    await LocalEntryTests.Send(client,143,[0,0,0,0,0,0],sequence);
                    Check.Bytes([1,0],(await LocalEntryTests.ReadExpected(client,1,143,sequence)).Body);
                }
                await LocalEntryTests.Send(client,120,[],6);await ReadTownReplay(client,6);
                questRejections.Add(await RejectQuest(client,71,database,trace,LocalEntryStatus.AlreadyTownReady,"FirstSelectionReplay",6,passStarted,token));
                await LocalEntryTests.Send(client,120,[],52);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,52)).Body);
                await LocalEntryTests.Send(client,143,[0,0,0,0,0,0],53);Check.Bytes([1,0],(await LocalEntryTests.ReadExpected(client,1,143,53)).Body);
                // The following reply is also a send-queue barrier: a repeated
                // 120/143 must not leave another 376/Mode0/Mode1/124/9/13 ahead of it.
                await HeartbeatBarrier(client,54);
                if(pass==1)await LocalEntryTests.Send(client,35,LocalEntryTests.Position(519,247),7);
                // A committed position advances character revision; the prior asset snapshot is stale until the next projection.
                await HeartbeatBarrier(client,8,gaugeExpected:pass!=1);
                Check.Equal(519L,Scalar(database,"SELECT x FROM local_entry_characters",token));
                await LocalEntryTests.Send(client,7,[],9);Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,7,9)).Body);
                LocalEntryTests.AssertRoster(await LocalEntryTests.ReadExpected(client,0,2,9),1,"HOSTENTRY");
                await LocalEntryTests.Send(client,4,[0,0],10);Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(client,1,4,10)).Body[0]);
                await LocalEntryTests.ReadExpected(client,0,1378,10);await ReadFarmingCounts(client,10);
                await LocalEntryTests.Send(client,120,[],11);townEntries.Add(await ReadInitialTown(client,11,characterId,519,247,template,"ReturnAndReselect",initial,resources,questIndex));
                questRejections.Add(await RejectQuest(client,72,database,trace,LocalEntryStatus.TownEntered,"ReturnAndReselectEntered",11,passStarted,token));
                await LocalEntryTests.Send(client,120,[],12);await ReadTownReplay(client,12);
                questRejections.Add(await RejectQuest(client,73,database,trace,LocalEntryStatus.AlreadyTownReady,"ReturnAndReselectReplay",12,passStarted,token));
                await LocalEntryTests.Send(client,120,[],13);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,13)).Body);
                await HeartbeatBarrier(client,14);
                // Ordinary exit proves the preceding owner command committed before its ACK.
                await LocalEntryTests.Send(client,3,[0],15);Check.Bytes([1,0,0,0,0],(await LocalEntryTests.ReadExpected(client,1,3,15)).Body);
                Check.Equal(519L,Scalar(database,"SELECT x FROM local_entry_characters",token));
            }
            using(var reconnect=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true})
            {
                await ReadNativeLogin(reconnect,ports[1]);
                LocalEntryTests.AssertRoster(await AnnualRoster(reconnect,20),1,"HOSTENTRY");
                ushort characterId=checked((ushort)Scalar(database,"SELECT id FROM local_entry_characters",token));
                await LocalEntryTests.Send(reconnect,4,[0,0],21);Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(reconnect,1,4,21)).Body[0]);
                await LocalEntryTests.ReadExpected(reconnect,0,1378,21);await ReadFarmingCounts(reconnect,21);
                await LocalEntryTests.Send(reconnect,120,[],22);townEntries.Add(await ReadInitialTown(reconnect,22,characterId,519,247,template,"NewSessionRestore",initial,resources,questIndex));
                questRejections.Add(await RejectQuest(reconnect,74,database,trace,LocalEntryStatus.TownEntered,"NewSessionRestoreEntered",22,passStarted,token));
                await LocalEntryTests.Send(reconnect,120,[],23);await ReadTownReplay(reconnect,23);
                questRejections.Add(await RejectQuest(reconnect,75,database,trace,LocalEntryStatus.AlreadyTownReady,"NewSessionRestoreReplay",23,passStarted,token));
                await HeartbeatBarrier(reconnect,24);
                await LocalEntryTests.Send(reconnect,3,[0],25);Check.Bytes([1,0,0,0,0],(await LocalEntryTests.ReadExpected(reconnect,1,3,25)).Body);
                var stopped=await BatTests.ExitWithOutput(Path.Combine(root,"STOP_SERVER.bat"),"",cwd,redact:storage.Safe);
                Check.True(stopped.Exit==0,"STOP failed: "+stopped.Output+stopped.Error);
                await Eof(reconnect);
            }
            await process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(20));await capture;stderr=storage.Safe(await errors);
            Check.True(process.ExitCode==0,"START exit: "+process.ExitCode+" "+stderr);Check.Equal("",stderr);
            Check.True(File.Exists(stop));Check.True(!File.Exists(ClientLaunchPreparation.ReadyPath(root)));
            foreach(int port in ports){using var bind=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);bind.Bind(new IPEndPoint(IPAddress.Loopback,port));}
            using(var file=File.Open(trace,FileMode.Open,FileAccess.ReadWrite,FileShare.None))Check.True(file.Length>0);
            Check.True(!Directory.Exists(Path.Combine(root,"runtime/data")));
            var stoppedStorage=await CheckHostStorage(storage,previousGeneration+1,held:false);
            Check.Equal(3L*pass,Scalar(database,"SELECT epoch FROM local_entry_accounts",token));
            Check.Equal(1L,Scalar(database,"SELECT high_water FROM local_character_id_sequence",token));
            string databaseSnapshot=await DatabaseSnapshot(database,token);
            await File.WriteAllTextAsync(prefix+".database.json",databaseSnapshot,token);
            await File.WriteAllLinesAsync(prefix+".stdout.jsonl",lines.Select(storage.Safe));await File.WriteAllTextAsync(prefix+".stderr.log",stderr);
            normal=true;
            return new{Pass=pass,NormalShutdown=normal,StartExitCode=process.ExitCode,StartPid=process.Id,Ready=readySnapshot,Ports=ports,
                ReadyPath=prefix+".ready.json",ReadySha256=Hash(prefix+".ready.json"),
                Stdout=prefix+".stdout.jsonl",StdoutSha256=Hash(prefix+".stdout.jsonl"),Stderr=prefix+".stderr.log",StderrSha256=Hash(prefix+".stderr.log"),
                ActiveStorage=activeStorage,StoppedStorage=stoppedStorage,LogicalSnapshotSha256=SnapshotHash(databaseSnapshot),
                DatabaseSnapshot=prefix+".database.json",TraceSha256=Hash(trace),OpeningPreparation=openingPreparation,
                UnselectedSequence=unselectedSequence,TownEntries=townEntries,QuestRejections=questRejections};
        }
        finally
        {
            if(!process.HasExited)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(stop)!);await File.WriteAllTextAsync(stop,"stop\n");
                try{await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));}
                catch(TimeoutException){process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}
            }
            await capture;stderr=storage.Safe(await errors);await File.WriteAllLinesAsync(prefix+".stdout.jsonl",lines.Select(storage.Safe));await File.WriteAllTextAsync(prefix+".stderr.log",stderr);
            await File.WriteAllTextAsync(prefix+".result.json",JsonSerializer.Serialize(new{Pass=pass,NormalShutdown=normal,StartExitCode=process.ExitCode,StartPid=process.Id,
                Ready=readySnapshot,Ports=ports,ClientUI="NOT_OBSERVED",UnselectedSequence=unselectedSequence,TownEntries=townEntries,QuestRejections=questRejections,
                OpeningPreparation=openingPreparation,
                Stdout=prefix+".stdout.jsonl",Stderr=prefix+".stderr.log"}));
        }
    }
    private sealed record InitialSkillSource(ushort Id,byte Rank,bool Active,string Path,string Sha256);
    private sealed record InitialSkills(LocalLearnedSkill[] Skills,ushort Sp,string CharacterPath,string JobListPath,InitialSkillSource[] Sources);
    private static void CheckOrdinarySkillPurchases(PvfResourceProvider resources,ILocalSkillCatalog catalog,InitialSkills initial)
    {
        // Reuse this full round's resource owner and prepared job0 catalog. The
        // independently read source fields distinguish eligible282 from283.
        var jobs=SourceSkillList(resources.ReadText("skill/skilllist.lst",1024*1024));
        var skills=SourceSkillList(resources.ReadText(jobs[0],1024*1024));
        foreach(var expected in new (ushort Id,string Path,int BranchCap)[]{(282,"skill/Swordman/SpeedSlash.skl",50),(283,"skill/Swordman/SpiritMove.skl",0)})
        {
            Check.Equal(expected.Path,skills[expected.Id]);string text=resources.ReadText(expected.Path,1024*1024);
            var definition=catalog.Get(0,expected.Id)??throw new InvalidDataException("Actual ordinary skill is absent: "+expected.Id);
            Check.Equal(expected.Id,definition.Id);Check.True(definition.Active&&definition.OrdinarySp);
            Check.Equal(HashBytes(resources.Read(expected.Path,1024*1024)),definition.SourceHash);
            if(expected.Id==282)Check.Equal("7329C3EABF72E095FBE7FF296B239D96BC384AB5F204E429ECF3B30AD354F682",definition.SourceHash);
            Check.Equal(expected.BranchCap,SourceNumbers(SourceSection(text,"growtype maximum level"))[0]);
            Check.Equal(expected.BranchCap,definition.GrowMaximum[0]);Check.True(definition.Fitness.SequenceEqual(new[]{5}));
            Check.Equal(15,definition.RequiredLevel);Check.Equal(2,definition.Interval);Check.Equal(20,definition.Cost(1));
            Check.Equal(expected.Id==282?38:0,definition.Cap(90,0));
            foreach(var boundary in new (byte Level,int Cap)[]{(14,0),(15,1),(16,1),(17,2)})
                Check.Equal(expected.Id==282?boundary.Cap:0,definition.Cap(boundary.Level,0));
        }
        Check.True(initial.Skills.All(s=>s.Id is not (282 or 283)));
        var profile=new LocalGameplayProfile(initial.Skills.ToImmutableArray(),new(0,100,0,0,156,156,0,100,100),LocalQuestState.Empty,true);
        string before=JsonSerializer.Serialize(profile);
        var learned=LocalSkillsRules.Train(0,15,profile,new(0,0,[new(282,1,false)]),catalog);
        Check.Equal((ushort)80,learned.Sp);Check.Equal((ushort)0,learned.Tp);Check.Equal(initial.Skills.Length+1,learned.Skills.Length);
        Check.Equal((byte)1,learned.Skills.Single(s=>s.Id==282).Level);Check.Equal((ushort)282,learned.Changed.Single().Id);
        foreach(var original in initial.Skills)Check.Equal(original,learned.Skills.Single(s=>s.Id==original.Id));
        LocalGameplayRulesTests.SkillError(217,()=>LocalSkillsRules.Train(0,90,profile,new(0,0,[new(283,1,false)]),catalog));
        Check.Equal(before,JsonSerializer.Serialize(profile));
    }
    private static void IndependentConsumerBoundaries()
    {
        // Hand-authored consumer vectors, independent of production encoders.
        AssertLegacyActorDisplayFrame(SyntheticActorDisplayFrame,55,0,0);
        Check.Throws<InvalidOperationException>(()=>AssertLegacyActorDisplayFrame(SyntheticActorDisplayFrame[..^1],55,0,0));
        Check.Throws<InvalidOperationException>(()=>AssertLegacyActorDisplayFrame([..SyntheticActorDisplayFrame,0],55,0,0));
        byte[] accountWallet=Convert.FromHexString("0140420F000000000000000000");AssertInitialAccountWallet(accountWallet);
        Check.Throws<InvalidDataException>(()=>AssertInitialAccountWallet(accountWallet[..^1]));
        Check.Throws<InvalidDataException>(()=>AssertInitialAccountWallet([..accountWallet,0]));
        byte[] wallet=new byte[311];wallet[3]=2;wallet[158]=1;wallet[160]=1;AssertInitialContainer(wallet);
        foreach(byte[] body in new byte[][]{wallet,[1,0,0,0,0],[2,8,0,0,0,0],[7,0,0]})
        {
            AssertInitialContainer(body);Check.Throws<InvalidDataException>(()=>AssertInitialContainer(body[..^1]));
            Check.Throws<InvalidDataException>(()=>AssertInitialContainer([..body,0]));
        }
        byte[] quota=Convert.FromHexString("01000000360100000000006001000000");AssertInitialCashLimits(quota);
        Check.Throws<InvalidDataException>(()=>AssertInitialCashLimits(quota[..^1]));Check.Throws<InvalidDataException>(()=>AssertInitialCashLimits([..quota,0]));
        byte[] oneWorn=Convert.FromHexString("0301000C00FFFFFFFF"+new string('0',294));AssertEmptyWorn(oneWorn,[12]);
        Check.Throws<InvalidDataException>(()=>AssertEmptyWorn(oneWorn[..^1],[12]));Check.Throws<InvalidDataException>(()=>AssertEmptyWorn([..oneWorn,0],[12]));
        // Full ordinary replacement has its own 15-row inventory153 shape;
        // Mode0's 14 appearance slots and compact medal moves are independent.
        ushort[] ordinarySlots=[12,13,14,15,16,17,18,19,20,21,22,23,24,25,32];
        byte[] ordinaryWorn=new byte[3+15*153];ordinaryWorn[0]=3;ordinaryWorn[1]=15;
        for(int index=0;index<ordinarySlots.Length;index++)
        {
            int offset=3+index*153;BinaryPrimitives.WriteUInt16LittleEndian(ordinaryWorn.AsSpan(offset),ordinarySlots[index]);
            BinaryPrimitives.WriteUInt32LittleEndian(ordinaryWorn.AsSpan(offset+2),uint.MaxValue);
        }
        AssertEmptyWorn(ordinaryWorn,ordinarySlots);
        Check.Throws<InvalidDataException>(()=>AssertEmptyWorn(ordinaryWorn[..^1],ordinarySlots));
        Check.Throws<InvalidDataException>(()=>AssertEmptyWorn([..ordinaryWorn,0],ordinarySlots));
        byte[] missingMedal=(byte[])ordinaryWorn.Clone();BinaryPrimitives.WriteUInt16LittleEndian(missingMedal.AsSpan(3+12*153),25);
        Check.Throws<InvalidOperationException>(()=>AssertEmptyWorn(missingMedal,ordinarySlots));
        byte[] skill=Convert.FromHexString("1E0000000813120C086410001A060800100A1801120C086410001A060800100A1801");
        var expected=new InitialSkills([new(10,1,0)],100,"Synthetic","Synthetic",[]);AssertInitialSkills(skill,expected);
        Check.Throws<InvalidDataException>(()=>AssertInitialSkills(skill[..^1],expected));Check.Throws<InvalidDataException>(()=>AssertInitialSkills([..skill,0],expected));
        byte[] rank=(byte[])skill.Clone();rank[^1]=2;Check.Throws<InvalidOperationException>(()=>AssertInitialSkills(rank,expected));
        Check.Throws<InvalidDataException>(()=>Proto([8,128]));Check.Throws<InvalidDataException>(()=>Proto([15,0]));
    }
    private static InitialSkills ReadInitialSkills(PvfResourceProvider resources,byte job)
    {
        // Independent source reader: authorization comes from character initial
        // triples, not a purchase cap or the server's Initial/ParseGrants helpers.
        string characterPath=resources.ReadIndex("character",1024*1024).Entries[job];
        string character=resources.ReadText(characterPath,1024*1024);
        var start=Regex.Match(character,@"(?im)^[ \t]*\[initial value\][ \t]*\r?$");
        if(!start.Success)throw new InvalidDataException("Actual character has no initial value block");
        string suffix=character[(start.Index+start.Length)..];var end=Regex.Match(suffix,@"(?im)^[ \t]*\[growtype\s+\d+\]");
        if(!end.Success)throw new InvalidDataException("Actual initial value block has no growtype boundary");
        int[] triples=SourceNumbers(SourceSection(suffix[..end.Index],"skill"));
        if(triples.Length==0 || triples.Length%3!=0)throw new InvalidDataException("Actual initial grants are not complete triples");
        var grants=new SortedDictionary<ushort,byte>();
        for(int at=0;at<triples.Length;at+=3)
        {
            if(triples[at] is <=0 or >ushort.MaxValue || triples[at+1] is <=0 or >byte.MaxValue || triples[at+2]!=1)
                throw new InvalidDataException("Actual initial skill triple is outside native bounds");
            ushort id=(ushort)triples[at];byte rank=(byte)triples[at+1];
            if(grants.TryGetValue(id,out byte prior)&&prior!=rank)throw new InvalidDataException("Actual initial grant has conflicting ranks");grants[id]=rank;
        }
        string jobListPath=SourceSkillList(resources.ReadText("skill/skilllist.lst",1024*1024))[job];
        var jobList=SourceSkillList(resources.ReadText(jobListPath,1024*1024));var sources=new List<InitialSkillSource>();var skills=new List<LocalLearnedSkill>();
        ushort[] shortcuts=[0,1,2,6,7,8,9,10,11,3,4,5];int active=0,unbound=102;
        foreach(var grant in grants)
        {
            if(!jobList.TryGetValue(grant.Key,out string? path))throw new InvalidDataException($"Actual initial skill absent: job={job},id={grant.Key},list={jobListPath}");
            string text=resources.ReadText(path,1024*1024);
            string first=SourceSection(text,"type").Trim(' ','\t','\r','\n','`','[',']').ToLowerInvariant();
            string second=SourceSection(text,"skill type").Trim(' ','\t','\r','\n','`','[',']').ToLowerInvariant();
            if(first is not ("" or "active" or "passive") || second is not ("" or "active" or "passive")
                || first.Length>0&&second.Length>0&&first!=second || first.Length==0&&second.Length==0)
                throw new InvalidDataException("Actual granted skill has no unambiguous type: "+path);
            bool isActive=(first.Length>0?first:second)=="active";
            ushort slot=isActive&&active<shortcuts.Length?shortcuts[active++]:checked((ushort)unbound++);
            skills.Add(new(grant.Key,grant.Value,slot));sources.Add(new(grant.Key,grant.Value,isActive,path,HashBytes(resources.Read(path,1024*1024))));
        }
        int[] points=SourceNumbers(SourceSection(resources.ReadText("etc/sptable.etc",1024*1024),"sp table"));
        if(points.Length==0 || points.Length%2!=0)throw new InvalidDataException("Actual SP table has incomplete level/award pairs");
        var sp=new Dictionary<byte,ushort>();for(int at=0;at<points.Length;at+=2)
        {
            if(points[at] is <=0 or >byte.MaxValue || points[at+1] is <0 or >ushort.MaxValue || !sp.TryAdd((byte)points[at],(ushort)points[at+1]))
                throw new InvalidDataException("Actual SP table has invalid/duplicate level");
        }
        return new(skills.ToArray(),sp[1],characterPath,jobListPath,sources.ToArray());
    }
    private static Dictionary<int,string> SourceSkillList(string text)
    {
        var result=new Dictionary<int,string>();foreach(Match row in Regex.Matches(text,@"(-?\d+)\s+`([^`\r\n]+)`"))
        {
            int id=int.Parse(row.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);string path=row.Groups[2].Value.Replace('\\','/');
            if(!path.StartsWith("skill/",StringComparison.OrdinalIgnoreCase))path="skill/"+path;
            if(!result.TryAdd(id,path))throw new InvalidDataException("Duplicate actual skill-list identity");
        }
        if(result.Count==0)throw new InvalidDataException("Actual skill list is empty");return result;
    }
    private static string SourceSection(string text,string tag)
    {
        var headings=Regex.Matches(text,@"(?im)^[ \t]*\["+Regex.Escape(tag)+@"\][ \t]*\r?$");
        if(headings.Count>1)throw new InvalidDataException("Repeated actual resource section: "+tag);if(headings.Count==0)return "";
        string rest=text[(headings[0].Index+headings[0].Length)..];var next=Regex.Match(rest,@"(?m)^[ \t]*\[/?[^\]\r\n]+\]");
        return (next.Success?rest[..next.Index]:rest).Trim();
    }
    private static int[] SourceNumbers(string text)=>Regex.Split(text.Trim(),@"\s+").Where(s=>s.Length>0)
        .Select(s=>int.Parse(s,System.Globalization.NumberStyles.AllowLeadingSign,System.Globalization.CultureInfo.InvariantCulture)).ToArray();
    private static string HashBytes(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private static async Task ReadFarmingCounts(Socket socket,ushort sequence)
    {
        var counts=await LocalEntryTests.ReadExpected(socket,0,1734,sequence);
        // Empty-receipt limits include the four Black Purgatory daily routes.
        Check.Bytes(Convert.FromHexString("0902E1F50506B0E1F50503B1E1F50503B2E1F50502B3E1F505020AE3F505010BE3F505010CE3F505010DE3F50501"),counts.Body);
    }
    private static async Task<WirePacket> AnnualRoster(Socket socket,ushort sequence=1)
    {
        var roster=await LocalEntryTests.List(socket,sequence);
        Check.Bytes(new byte[5],(await LocalEntryTests.ReadExpected(socket,0,LocalAdventurePackets.NameNotice,sequence)).Body);
        Check.Bytes(new byte[4],(await LocalEntryTests.ReadExpected(socket,0,1767,sequence)).Body);
        return roster;
    }
    private static async Task ReadNativeLogin(Socket socket,int port)
    {
        long before=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await socket.ConnectAsync(IPAddress.Loopback,port);
        var notice=await LocalEntryTests.ReadExpected(socket,0,1,0);
        var fields=LocalEntryTests.ReadClock(notice.Body,out _);
        Check.Equal(19UL,fields[8]);Check.Equal(0UL,fields[7]);
        Check.True((long)fields[11]>=before&&(long)fields[11]<=DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        await LocalEntryTests.Send(socket,1,[7,8,9],0);
        var login=await LocalEntryTests.ReadExpected(socket,1,1,0);
        Check.Equal(54,login.Body.Length);Check.Bytes([1,1,1,1,1],login.Body[..5]);
        Check.Equal(9U,BinaryPrimitives.ReadUInt32LittleEndian(login.Body.AsSpan(9)));
        Check.Equal("127.0.0.1",Encoding.ASCII.GetString(login.Body.AsSpan(13,9)));
        uint peerKey=BinaryPrimitives.ReadUInt32LittleEndian(login.Body.AsSpan(5));
        uint listener=BinaryPrimitives.ReadUInt32LittleEndian(login.Body.AsSpan(22));
        Check.True(peerKey!=0&&listener is >0 and <=65535&&listener!=port);
        Check.Equal(listener,BinaryPrimitives.ReadUInt32LittleEndian(login.Body.AsSpan(26)));
    }
    private static void AssertInitialActor(byte[] body,ushort id,LocalCharacterTemplate template,InitialSkills initial)
    {
        var actor=LocalEntryTests.WalkActor(body,1,channel:19);Check.Equal(id,actor.Id);Check.Equal(0UL,actor.Experience);Check.Equal(0,actor.Wear.Count);
        Check.Equal((uint)template.Stats.Get("hp_max"),BinaryPrimitives.ReadUInt32LittleEndian(actor.Stats));
        Check.Equal((uint)template.Stats.Get("mp_max"),BinaryPrimitives.ReadUInt32LittleEndian(actor.Stats.AsSpan(4)));
        var r=new InitialCursor(body);r.Byte(1);r.Word(1);r.Byte(0);r.Byte(19);r.Zero(16);r.Word(id);r.Qword(0);
        r.Dword(92);Check.Bytes(actor.Stats,r.Raw(92));r.Byte(0);r.Byte(0);r.Dword(0);
        r.Byte(0); // Empty worn jade list follows the ordinary equipment rows.
        // Native0374CEE0 consumes the selected BUFF skill here, independently of the actor identity above.
        r.Word(0);r.Byte(0);r.Dword(0);r.Dword(0);r.Byte(255);
        for(int tree=0;tree<2;tree++)
        {r.Byte(checked((byte)initial.Skills.Length));foreach(var skill in initial.Skills){r.Word(skill.Id);r.Byte(skill.Level);}}
        r.Byte(0);r.Zero(5);r.Dword(0);r.Dword(0);r.Dword(0);r.Byte(0);r.Byte(0);r.End();
    }
    private static void AssertInitialCashLimits(byte[] body)
    {
        var r=new InitialCursor(body);uint count=r.U32();Check.True(count is >0 and <=4096);uint previous=0;
        for(uint i=0;i<count;i++)
        {
            uint code=r.U32(),reset=r.U32(),remaining=r.U32();
            Check.True(code>previous&&code<=int.MaxValue);previous=code;
            Check.True(reset is >0 and <=int.MaxValue);Check.True(remaining is >0 and <=255);
        }
        r.End();
    }
    private static void AssertInitialAccountWallet(byte[] body)
    {
        var r=new InitialCursor(body);r.Byte(1);r.Dword(1_000_000);r.Dword(0);r.Dword(0);r.End();
    }
    private static void AssertInitialContainer(byte[] body,uint coin=0,ushort personalCapacity=8)
    {
        var r=new InitialCursor(body);byte list=r.U8();
        switch(list)
        {
            case 0:
                r.Word(0);r.Word(2);for(ushort slot=0;slot<2;slot++){r.Word(slot);r.Dword(slot);r.Dword(slot==1?coin:0);r.Zero(143);}break;
            case 1:r.Word(0);r.Word(0);break;
            case 2:r.Word(personalCapacity);r.Word(0);r.Byte(0);break;
            case 7:r.Word(0);break;
            default:throw new InvalidDataException("Unexpected initial container list: "+list);
        }
        r.End();
    }
    private static void AssertEmptyWorn(byte[] body,ushort[] slots)
    {
        var r=new InitialCursor(body);r.Byte(3);r.Word(checked((ushort)slots.Length));
        foreach(ushort slot in slots){r.Word(slot);r.Dword(uint.MaxValue);r.Dword(0);r.Zero(143);}r.End();
    }
    private static void AssertEmptyBuffRegistration(byte[] body)
    {
        // The first ready projection restores the saved selection and all native
        // equipment parts. A new character has no selected skill or saved part.
        var r=new InitialCursor(body);r.Word(0);r.Byte(38);
        for(byte part=0;part<38;part++){r.Byte(0);r.Byte(part);r.Byte(49);r.Word(ushort.MaxValue);}
        r.End();
    }
    private sealed record ProtoField(int Number,byte Wire,ulong Scalar,byte[] Message);
    private static ProtoField[] Proto(byte[] body)
    {
        var r=new InitialCursor(body);var fields=new List<ProtoField>();
        ulong Var()
        {
            ulong value=0;for(int n=0;n<10;n++)
            {byte part=r.U8();if(n==9 && part>1)throw new InvalidDataException("Protobuf varint overflow");value|=(ulong)(part&127)<<(7*n);if(part<128)return value;}
            throw new InvalidDataException("Unterminated protobuf varint");
        }
        while(r.Offset<body.Length)
        {
            ulong key=Var();int number=checked((int)(key>>3));byte wire=(byte)(key&7);if(number<=0)throw new InvalidDataException("Protobuf field zero");
            fields.Add(wire switch{0=>new(number,wire,Var(),[]),2=>new(number,wire,0,r.Raw(checked((int)Var()))),_=>throw new InvalidDataException("Unexpected initial protobuf wire type")});
        }
        r.End();return fields.ToArray();
    }
    private static ProtoField[] LengthPrefixedProto(byte[] body)
    {var r=new InitialCursor(body);byte[] payload=r.Raw(checked((int)r.U32()));r.End();return Proto(payload);}
    private static void Scalar(ProtoField field,int number,ulong value)
    {Check.Equal(number,field.Number);Check.Equal((byte)0,field.Wire);Check.Equal(value,field.Scalar);Check.Equal(0,field.Message.Length);}
    private static void AssertInitialSkills(byte[] body,InitialSkills initial)
    {
        var root=LengthPrefixedProto(body);Check.Equal(3,root.Length);Scalar(root[0],1,19);
        for(int tree=1;tree<=2;tree++)
        {
            Check.Equal(2,root[tree].Number);Check.Equal((byte)2,root[tree].Wire);var fields=Proto(root[tree].Message);
            Check.Equal(2+initial.Skills.Length,fields.Length);Scalar(fields[0],1,initial.Sp);Scalar(fields[1],2,0);
            for(int at=0;at<initial.Skills.Length;at++)
            {
                var entry=fields[at+2];Check.Equal(3,entry.Number);Check.Equal((byte)2,entry.Wire);var row=Proto(entry.Message);Check.Equal(3,row.Length);
                var skill=initial.Skills[at];Scalar(row[0],1,skill.Slot);Scalar(row[1],2,skill.Id);Scalar(row[2],3,skill.Level);
            }
        }
        Check.Bytes(root[1].Message,root[2].Message);
    }
    private static ushort[] AssertAvailableQuests(byte[] body,PvfResourceProvider resources,ResourceIndex index)
    {
        var fields=LengthPrefixedProto(body);Check.True(fields.Length>=2);Scalar(fields[0],1,21);Scalar(fields[1],2,1);var ids=new List<ushort>();
        foreach(var field in fields.Skip(2))
        {
            Check.Equal(4,field.Number);Check.Equal((byte)0,field.Wire);Check.True(field.Scalar is >0 and <30000);
            ushort id=(ushort)field.Scalar;Check.True(ids.Count==0 || id>ids[^1],"Quest manual identities must be ordered and unique");ids.Add(id);
            Check.True(index.Entries.TryGetValue(id,out string? path),"Projected quest must exist in the actual PVF index");
            var q=LocalQuestCatalog.Parse(id,resources.ReadText(path!,1024*1024));
            Check.True(q.UnsupportedReason is null && q.Kind!=LocalQuestKind.Unsupported);
            Check.True(q.MinimumLevel<=1 && q.MaximumLevel>=1 && q.Job is -1 or 0 && q.Grow is -1 or 0);
            Check.Equal((ushort)0,q.Parent);Check.True(q.Required.IsEmpty && q.Answers.IsEmpty);
            bool Matches(LocalQuestTarget t)=>(t.Job<0||t.Job==0)&&(t.Grow<0||t.Grow==0)&&(t.Awakening<0||t.Awakening==0);
            Check.True(q.Targets.IsEmpty || q.Targets.Any(Matches));Check.True(!q.NonTargets.Any(Matches));
        }
        return ids.ToArray();
    }
    private sealed class InitialCursor(byte[] body)
    {
        public int Offset {get;private set;}
        public byte[] Raw(int count)
        {if(count<0 || count>body.Length-Offset)throw new InvalidDataException("Truncated initial field at "+Offset);byte[] bytes=body.AsSpan(Offset,count).ToArray();Offset+=count;return bytes;}
        public byte U8()=>Raw(1)[0];public ushort U16()=>BinaryPrimitives.ReadUInt16LittleEndian(Raw(2));public uint U32()=>BinaryPrimitives.ReadUInt32LittleEndian(Raw(4));
        public ulong U64()=>BinaryPrimitives.ReadUInt64LittleEndian(Raw(8));
        public void Byte(byte expected)=>Check.Equal(expected,U8());public void Word(ushort expected)=>Check.Equal(expected,U16());public void Dword(uint expected)=>Check.Equal(expected,U32());
        public void Qword(ulong expected)=>Check.Equal(expected,U64());
        public void Zero(int count)=>Check.True(Raw(count).All(b=>b==0),"Nonzero reserved initial bytes");
        public void End(){if(Offset!=body.Length)throw new InvalidDataException("Unread initial body bytes at "+Offset);}
    }
    private static async Task<object> ReadInitialTown(Socket socket,ushort sequence,ushort id,ushort x,ushort y,LocalCharacterTemplate template,string entry,
        InitialSkills initial,PvfResourceProvider resources,ResourceIndex questIndex)
    {
        // Read each independent native event row and the optional BattlePass extra.
        var eventVisibility=await LocalEntryTests.ReadExpected(socket,0,108,sequence);
        var eventReader=new InitialCursor(eventVisibility.Body);ushort eventCount=eventReader.U16();
        Check.True(eventCount is 10 or 11);var activeEvents=new List<ushort>();
        for(int i=0;i<eventCount;i++)
        {activeEvents.Add(eventReader.U16());eventReader.Dword(0);eventReader.Dword(0);eventReader.Dword(0);eventReader.Byte(0);}
        Check.True(activeEvents.SequenceEqual(new ushort[]{4171,2554,2156,266,2535,414,2284,462,482,2449})
            ||activeEvents.SequenceEqual(new ushort[]{4171,2520,2554,2156,266,2535,414,2284,462,482,2449}));
        byte extra=eventReader.U8();Check.True(extra is 0 or 1);
        // Permanent BattlePass keeps2520 without a deadline; dated schedules use the extra.
        if(extra==1){Check.True(activeEvents.Contains(2520));eventReader.Word(2520);Check.True(eventReader.U32() is >0 and <=int.MaxValue);eventReader.Zero(44);}
        eventReader.End();
        var ack=await LocalEntryTests.ReadExpected(socket,1,120,sequence);Check.Bytes([0,0],ack.Body);
        var index=await LocalEntryTests.ReadExpected(socket,0,376,sequence);
        byte[] reference=SyntheticSceneIndexFrame;
        Check.Equal(reference.Length,index.Raw.Length);Check.Bytes(reference[..7],index.Raw[..7]);Check.Bytes(reference[13..],index.Raw[13..]);
        Check.Bytes([0,0,0],index.Body);
        var mode0=await LocalEntryTests.ReadExpected(socket,0,2,sequence);Check.Equal((byte)0,mode0.Body[0]);
        var mode1=await LocalEntryTests.ReadExpected(socket,0,2,sequence);Check.Equal((byte)1,mode1.Body[0]);
        LocalEntryTests.AssertEmptyActorBody(mode0.Body,0,id,"HOSTENTRY",channel:19,mode0SkillStyle:255);
        AssertInitialActor(mode1.Body,id,template,initial);
        Check.Equal(92U,BinaryPrimitives.ReadUInt32LittleEndian(mode1.Body.AsSpan(31)));
        Check.Equal(checked((uint)template.Stats.Get("hp_max")),BinaryPrimitives.ReadUInt32LittleEndian(mode1.Body.AsSpan(35)));
        // ReadExpected checks the expected sequence and native marker16 header
        // or independent bitwise CRC before decoding each actual TCP frame. Expectations come from the
        // original complete pair and fixed native builder, not the Next writer.
        var completed=await LocalEntryTests.ReadExpected(socket,0,124,sequence);AssertSceneCompleteFrame(completed.Raw);
        var scene=await LocalEntryTests.ReadExpected(socket,0,120,sequence);Check.Equal(18,scene.Raw.Length);Check.Bytes([0,0],scene.Body);
        var position=await LocalEntryTests.ReadExpected(socket,0,22,sequence);var positionReader=new InitialCursor(position.Body);
        positionReader.Word(id);positionReader.Word(x);positionReader.Word(y);positionReader.Byte(5);positionReader.Word(100);positionReader.End();
        var area=await LocalEntryTests.ReadExpected(socket,0,23,sequence);var areaReader=new InitialCursor(area.Body);
        areaReader.Word(id);areaReader.Dword(38);areaReader.Byte(1);areaReader.Word(x);areaReader.Word(y);areaReader.Byte(5);areaReader.Byte(0);areaReader.End();
        var wallet=await LocalEntryTests.ReadExpected(socket,0,53,sequence);Check.Equal(13,wallet.Body.Length);
        AssertInitialAccountWallet(wallet.Body);
        var town=await LocalEntryTests.ReadExpected(socket,0,24,sequence);Check.Equal(12,town.Body.Length);
        var townReader=new InitialCursor(town.Body);townReader.Byte(38);townReader.Byte(1);townReader.Word(1);townReader.Word(id);
        townReader.Word(x);townReader.Word(y);townReader.Byte(5);townReader.Byte(0);townReader.End();
        var locks=await LocalEntryTests.ReadExpected(socket,0,376,sequence);
        Check.Equal(516,locks.Body.Length);Check.Equal(512U,BinaryPrimitives.ReadUInt32LittleEndian(locks.Body));
        Check.True(locks.Body.AsSpan(4).ToArray().Select((b,i)=>b==(i is 186 or 187?(byte)0:(byte)255)).All(value=>value));
        var skills=await LocalEntryTests.ReadExpected(socket,0,19,sequence);AssertInitialSkills(skills.Body,initial);
        var bag=await LocalEntryTests.ReadExpected(socket,0,13,sequence);AssertInitialContainer(bag.Body,coin:10);
        var worn=await LocalEntryTests.ReadExpected(socket,0,14,sequence);AssertEmptyWorn(worn.Body,[12,13,14,15,16,17,18,19,20,21,22,23,24,25,32]);
        var assetsWallet=await LocalEntryTests.ReadExpected(socket,0,53,sequence);Check.Bytes(wallet.Body,assetsWallet.Body);
        CommerceIntegrationTests.AssertMileageSnapshot((await LocalEntryTests.ReadExpected(socket,0,413,sequence)).Body);
        var cashLimits=await LocalEntryTests.ReadExpected(socket,0,851,sequence);AssertInitialCashLimits(cashLimits.Body);
        var cargo=await LocalEntryTests.ReadExpected(socket,0,13,sequence);Check.Equal((byte)2,cargo.Body[0]);AssertInitialContainer(cargo.Body,personalCapacity:152);
        // Native N13 special containers clear cached jade/compass rows even
        // for an empty character; each uses list U8 and count U16 only.
        var jade=await LocalEntryTests.ReadExpected(socket,0,13,sequence);Check.Bytes([47,0,0],jade.Body);
        var compass=await LocalEntryTests.ReadExpected(socket,0,13,sequence);Check.Bytes([48,0,0],compass.Body);
        var avatar=await LocalEntryTests.ReadExpected(socket,0,13,sequence);Check.Equal((byte)1,avatar.Body[0]);AssertInitialContainer(avatar.Body);
        var pet=await LocalEntryTests.ReadExpected(socket,0,13,sequence);Check.Equal((byte)7,pet.Body[0]);AssertInitialContainer(pet.Body);
        var creatures=await LocalEntryTests.ReadExpected(socket,0,105,sequence);var creatureReader=new InitialCursor(creatures.Body);creatureReader.Byte(0);creatureReader.End();
        var artifacts=await LocalEntryTests.ReadExpected(socket,0,14,sequence);AssertEmptyWorn(artifacts.Body,[27,28,29]);
        var petWorn=await LocalEntryTests.ReadExpected(socket,0,14,sequence);AssertEmptyWorn(petWorn.Body,[26]);
        var avatarWorn=await LocalEntryTests.ReadExpected(socket,0,14,sequence);AssertEmptyWorn(avatarWorn.Body,Enumerable.Range(0,12).Select(n=>(ushort)n).ToArray());
        var mailbox=await LocalEntryTests.ReadExpected(socket,0,97,sequence);var mailReader=new InitialCursor(mailbox.Body);mailReader.Byte(0);mailReader.Byte(0);mailReader.Word(0);mailReader.Word(0);mailReader.End();
        var alarm=await LocalEntryTests.ReadExpected(socket,0,99,sequence);var alarmReader=new InitialCursor(alarm.Body);alarmReader.Word(0);alarmReader.End();
        var active=await LocalEntryTests.ReadExpected(socket,0,561,sequence);var activeReader=new InitialCursor(active.Body);activeReader.Dword(0);activeReader.End();
        var available=await LocalEntryTests.ReadExpected(socket,0,21,sequence);ushort[] availableIds=AssertAvailableQuests(available.Body,resources,questIndex);
        // Only marker16 zeroes sequence; surrounding notices retain the request sequence.
        var cleared=await LocalEntryTests.ReadExpected(socket,0,356,0);Check.True(cleared.Compressed,"Initial quest clearflags must use native marker16 compression");
        using var clearInput=new MemoryStream(cleared.Body);using var clearZlib=new ZLibStream(clearInput,CompressionMode.Decompress);
        byte[] clearPlain=new byte[30004];clearZlib.ReadExactly(clearPlain);Check.Equal(-1,clearZlib.ReadByte());
        var clearedReader=new InitialCursor(clearPlain);clearedReader.Dword(30000);clearedReader.Zero(30000);clearedReader.End();
        Check.Bytes([0,0,0,0,0,0],(await LocalEntryTests.ReadExpected(socket,0,1141,sequence)).Body);
        var expansion=await LocalEntryTests.ReadExpected(socket,0,938,sequence);Check.Bytes([0],expansion.Body);
        var energy=await LocalEntryTests.ReadExpected(socket,0,1929,sequence);Check.Bytes([0,0,0,0],energy.Body);
        await ReadFarmingCounts(socket,sequence);
        var passFrames=new List<WirePacket>();
        // Inactive season still projects its unpurchased level1 state once per owner.
        // Returning to the roster within that same owner must not re-send it.
        if(entry!="ReturnAndReselect")
        {
            var passInfo=await LocalEntryTests.ReadExpected(socket,0,1850,sequence);
            var level1=new byte[21];level1[4]=1;Check.Bytes(level1,passInfo.Body);passFrames.Add(passInfo);
            var claims=await LocalEntryTests.Read(socket);
            if(claims.Opcode==1851)
            {
                Check.Equal((byte)0,claims.Class);Check.Equal(sequence,claims.Sequence);Check.Equal(505,claims.Body.Length);
                for(int row=0;row<42;row++)
                {
                    var mission=new InitialCursor(claims.Body.AsSpan(row*12,12).ToArray());
                    Check.True(mission.U16()>0);mission.Zero(2);Check.True(mission.U32()<=int.MaxValue);
                    Check.True(mission.U8()<=1);Check.True(mission.U8()<=1);mission.Zero(2);mission.End();
                }
                Check.True(claims.Body[504]<=1);passFrames.Add(claims);
                claims=await LocalEntryTests.ReadExpected(socket,0,1852,sequence);
            }
            Check.Equal((byte)0,claims.Class);Check.Equal((ushort)1852,claims.Opcode);Check.Equal(sequence,claims.Sequence);
            Check.Bytes(new byte[28],claims.Body);passFrames.Add(claims);
        }
        var crystalSelection=await LocalEntryTests.ReadExpected(socket,0,889,sequence);Check.Bytes([0,255],crystalSelection.Body);
        var collectionFrames=new List<WirePacket>();
        for(byte box=1;box<=11;box++)
        {
            var state=await LocalEntryTests.ReadExpected(socket,0,1018,sequence);
            Check.Bytes([box,0,0,0,0,0,(byte)(box is 10 or 11?1:0),0],state.Body);
            collectionFrames.Add(state);
        }
        var unselected=await LocalEntryTests.ReadExpected(socket,0,1018,sequence);
        Check.Bytes([0,1,0,0,0,0,0,0],unselected.Body);collectionFrames.Add(unselected);
        var rental=await LocalEntryTests.ReadExpected(socket,0,976,sequence);Check.Bytes(new byte[8],rental.Body);
        var buffRegistration=await LocalEntryTests.ReadExpected(socket,0,1361,sequence);AssertEmptyBuffRegistration(buffRegistration.Body);
        var fateCollection=await LocalEntryTests.ReadExpected(socket,0,13,sequence);Check.Bytes([44,0,0],fateCollection.Body);
        var fateCommon=await LocalEntryTests.ReadExpected(socket,0,13,sequence);Check.Bytes([45,0,0],fateCommon.Body);
        var fateState=await LocalEntryTests.ReadExpected(socket,0,2055,sequence);
        var emptyFateState=new byte[178];
        for(int rank=0;rank<7;rank++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(emptyFateState.AsSpan(17+rank*8),rank+1);
            BinaryPrimitives.WriteInt32LittleEndian(emptyFateState.AsSpan(77+rank*8),rank+1);
        }
        Check.Bytes(emptyFateState,fateState.Body);
        var summerState=await LocalEntryTests.ReadExpected(socket,0,2090,sequence);
        Check.Bytes(Convert.FromHexString("FFFFFFFF000000000000"),summerState.Body);
        var fontOwned=await LocalEntryTests.ReadExpected(socket,0,1545,sequence);
        Check.Bytes(Convert.FromHexString("02010001000000000000000000"),fontOwned.Body);
        var fontSelected=await LocalEntryTests.ReadExpected(socket,0,1546,sequence);
        Check.Bytes(Convert.FromHexString("0201000000"),fontSelected.Body);
        Check.Bytes([0,1],(await LocalEntryTests.ReadExpected(socket,0,183,sequence)).Body);
        Check.Bytes([1,1],(await LocalEntryTests.ReadExpected(socket,0,183,sequence)).Body);
        return new{Entry=entry,Sequence=sequence,InitialOrder=new[]{"108event","ACK120","376","Mode0","Mode1","124","120","22","23","53","24",
                "376locks","19skills","13bag","14ordinaryworn","53assetswallet","413mileage","851cashlimits","13cargo2","13jade47","13compass48","13avatar","13pet","105creatures","14artifacts","14petworn","14avatarworn","97mail","99alarm","561active","21available","356cleared","1141replacement","938expansion","1929energy","1734counts","1850pass","1851missions","1852claims","889crystal","1018collectboxes","976rental","1361buff","13collection44","13common45","2055fate","2090summer","1545fonts","1546font"}.Where(label=>(passFrames.Count!=0||label is not ("1850pass" or "1851missions" or "1852claims"))&&(label!="1851missions"||passFrames.Any(frame=>frame.Opcode==1851))).ToArray(),
            AckRawHex=Convert.ToHexString(ack.Raw),IndexRawHex=Convert.ToHexString(index.Raw),
            Mode0RawHex=Convert.ToHexString(mode0.Raw),Mode1RawHex=Convert.ToHexString(mode1.Raw),
            SceneCompleteRawHex=Convert.ToHexString(completed.Raw),OrdinaryN9Frames=0,
            ActorId=id,TownRawHex=Convert.ToHexString(town.Raw),BagRawHex=Convert.ToHexString(bag.Raw),
            GameplayFrames=new[]{eventVisibility,worn,assetsWallet,cashLimits,cargo,jade,compass,avatar,pet,creatures,artifacts,petWorn,avatarWorn,mailbox,alarm,active,available,cleared,skills,crystalSelection,rental,buffRegistration,fateCollection,fateCommon,fateState,expansion,energy,summerState,fontOwned,fontSelected}
                .Concat(passFrames).Concat(collectionFrames).Select(frame=>new{frame.Opcode,RawHex=Convert.ToHexString(frame.Raw)}).ToArray(),AvailableQuestIds=availableIds,
            IndependentConsumer="Every complete body consumed; actual character grants and job-list skill types; no production writer golden",ClientUI="NOT_OBSERVED"};
    }
    private static void AssertSceneCompleteFrame(byte[] raw)
    {
        byte[] reference=SyntheticSceneCompleteFrame;
        Check.Equal(16,raw.Length);Check.Bytes(reference[..7],raw[..7]);Check.Bytes(reference[13..],raw[13..]);
    }
    private static void AssertLegacyActorDisplayFrame(byte[] raw,ushort id,byte group,byte channel)
    {
        byte[] reference=SyntheticActorDisplayFrame;
        Check.Equal(26,raw.Length);Check.Bytes(reference[..3],raw[..3]);Check.Equal(26U,BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(3)));
        Check.Bytes(reference[13..16],raw[13..16]);
        var body=raw.AsSpan(16);Check.Equal(10,body.Length);
        Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(body));
        Check.Equal((ushort)9999,BinaryPrimitives.ReadUInt16LittleEndian(body[2..]));
        Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(body[4..]));
        Check.Bytes([group,channel,0],body[6..9].ToArray());Check.Equal((byte)3,body[9]);
    }
    private static async Task ReadTownReplay(Socket socket,ushort sequence)
    {
        // Completed opening admits TownReady on the first C120. Subsequent
        // C120 only acknowledges; RejectQuest's heartbeat is the ordered wire
        // barrier that rejects any duplicate actor or inventory projections.
        Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,sequence)).Body);
    }
    private static async Task HeartbeatBarrier(Socket socket,ushort sequence,bool gaugeExpected=true)
    {
        byte[] body=new byte[17];uint tick=0xA0B00000U+sequence;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13),tick);
        await LocalEntryTests.Send(socket,1715,body,sequence);var reply=await LocalEntryTests.ReadExpected(socket,1,1715,sequence);
        Check.Equal(5,reply.Body.Length);Check.Equal((byte)1,reply.Body[0]);Check.Equal(tick,BinaryPrimitives.ReadUInt32LittleEndian(reply.Body.AsSpan(1)));
        if(gaugeExpected)Check.Bytes([0,0,0,0],(await LocalEntryTests.ReadExpected(socket,0,1987,sequence)).Body);
    }
    private static async Task<object> RejectQuest(Socket socket,ushort sequence,MySqlConnectionFactory database,string trace,LocalEntryStatus syncStatus,string boundary,
        ushort previousSyncSequence,DateTimeOffset passStarted,CancellationToken token)
    {
        // A heartbeat is only an owner/send queue barrier. The diagnostic sink
        // enqueues records asynchronously, so wait separately for a complete
        // matching sync outcome from this process pass before reading its state.
        await HeartbeatBarrier(socket,checked((ushort)(sequence+200)),gaugeExpected:true);
        ObservedLocalState? beforeCandidate=null;
        await Check.Eventually(()=>
        {
            beforeCandidate=TryReadObservedState(trace,"LocalEntry"+syncStatus,120,previousSyncSequence,passStarted);
            return beforeCandidate!=null;
        },"Actual Host sync outcome did not reach the diagnostic file");
        var before=beforeCandidate ?? throw new InvalidDataException("Actual Host sync state is missing");
        string databaseBefore=await DatabaseSnapshot(database,token);
        Check.Equal((int)LocalEntryPhase.TownReady,before.Phase);Check.True(before.Character!=null && before.CharacterRevision!=null);
        await LocalEntryTests.Send(socket,31,UnknownQuestBody,sequence);
        var reply=await LocalEntryTests.ReadExpected(socket,1,31,sequence);
        Check.Equal(19,reply.Raw.Length);Check.Bytes([0,7,0],reply.Body);
        var native=LauncherCompatibility.ReceiveView(reply);Check.Equal((ushort)31,native.NativeOpcode);Check.Bytes([0,7,0],native.Body);
        var result=RequestParser.NativeResult(native.Body);Check.Equal((byte)0,result.Result);Check.Equal((ushort?)7,result.Error);Check.Equal(0,result.Payload.Length);
        await HeartbeatBarrier(socket,checked((ushort)(sequence+300)),gaugeExpected:true);
        ObservedQuestRejection? afterCandidate=null;
        await Check.Eventually(()=>
        {
            afterCandidate=TryReadQuestRejection(trace,sequence,passStarted,before.Connection);
            return afterCandidate!=null;
        },"Actual Host quest rejection outcome did not reach the diagnostic file");
        var after=afterCandidate ?? throw new InvalidDataException("Actual Host rejected quest state is missing");
        string databaseAfter=await DatabaseSnapshot(database,token);
        Check.Equal(ushort.MaxValue,after.QuestId);Check.Equal((ushort)7,after.Error);Check.Equal(before.CharacterRevision,after.Revision);
        Check.True(!string.IsNullOrWhiteSpace(after.Reason));Check.Equal(databaseBefore,databaseAfter);
        return new{Boundary=boundary,Sequence=sequence,PreviousSyncSequence=previousSyncSequence,SyncStatus=syncStatus.ToString(),PassStarted=passStarted,Status="Rejected_UnknownQuest",RequestBodyHex=Convert.ToHexString(UnknownQuestBody),RequestOrigin="ReservedUnknownIdentity",
            ReplyRawHex=Convert.ToHexString(reply.Raw),NativeReplyBodyHex=Convert.ToHexString(native.Body),Result=result.Result,Error=result.Error,
            ObservedStateBefore=before,ObservedStateAfter=after,DatabaseBefore=databaseBefore,DatabaseAfter=databaseAfter,
            DatabaseUnchanged=true,ObservedCharacterRevisionUnchanged=true,MemoryEvidence="Module result revision plus complete isolated database facts; no whole-process memory read"};
    }
    private sealed record ObservedQuestRejection(ushort QuestId,ushort Error,long? Revision,string Reason);
    private static ObservedQuestRejection? TryReadQuestRejection(string trace,ushort sequence,DateTimeOffset notBefore,string connection)
    {
        using var input=new FileStream(trace,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);using var reader=new StreamReader(input);
        string text=reader.ReadToEnd();string[] lines=text.Split('\n');ObservedQuestRejection? last=null;
        int complete=text.EndsWith('\n')?lines.Length:lines.Length-1;
        for(int index=0;index<complete;index++)
        {
            if(string.IsNullOrWhiteSpace(lines[index]))continue;using var row=JsonDocument.Parse(lines[index]);var value=row.RootElement;
            if(value.GetProperty("Outcome").GetString()!="LocalQuestsRejected" || value.GetProperty("Opcode").GetInt32()!=31
                || value.GetProperty("Connection").GetString()!=connection || value.GetProperty("Time").GetDateTimeOffset()<notBefore
                || BinaryPrimitives.ReadUInt16LittleEndian(Convert.FromHexString(value.GetProperty("RawHex").GetString()!).AsSpan(11))!=sequence)continue;
            var detail=value.GetProperty("Detail");if(detail.ValueKind!=JsonValueKind.String || !detail.GetString()!.StartsWith('{'))continue;
            using var state=JsonDocument.Parse(detail.GetString()!);var fields=state.RootElement;
            last=new(fields.GetProperty("QuestId").GetUInt16(),fields.GetProperty("Error").GetUInt16(),
                fields.GetProperty("Revision").ValueKind==JsonValueKind.Null?null:fields.GetProperty("Revision").GetInt64(),fields.GetProperty("Reason").GetString()!);
        }
        return last;
    }
    private sealed record ObservedLocalState(string Connection,string Account,long Epoch,int Phase,long? Character,
        long? CharacterRevision,long? X,long? Y,long? Town,long? Area,long? Direction);
    private static ObservedLocalState? TryReadObservedState(string trace,string outcome,ushort opcode,ushort sequence,DateTimeOffset notBefore,string? connection=null)
    {
        using var input=new FileStream(trace,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);using var reader=new StreamReader(input);
        string text=reader.ReadToEnd();string[] lines=text.Split('\n');ObservedLocalState? last=null;
        // Only an incomplete final line may be pending in the live writer.
        int complete=text.EndsWith('\n')?lines.Length:lines.Length-1;
        for(int index=0;index<complete;index++)
        {
            if(string.IsNullOrWhiteSpace(lines[index]))continue;using var row=JsonDocument.Parse(lines[index]);var value=row.RootElement;
            string actualConnection=value.GetProperty("Connection").GetString()!;
            if(value.GetProperty("Outcome").GetString()!=outcome || value.GetProperty("Opcode").GetInt32()!=opcode
                || (connection!=null && connection!=actualConnection)
                || value.GetProperty("Time").GetDateTimeOffset()<notBefore
                || BinaryPrimitives.ReadUInt16LittleEndian(Convert.FromHexString(value.GetProperty("RawHex").GetString()!).AsSpan(11))!=sequence)continue;
            // Dispatch also records the same outcome with null Detail; it is
            // not the module's state diagnostic and cannot satisfy this wait.
            if(value.GetProperty("Detail").ValueKind==JsonValueKind.Null)continue;
            // A complete module diagnostic must contain its required fields.
            // Malformed JSON or missing fields fail instead of being retried.
            string detail=value.GetProperty("Detail").GetString()!;
            using var state=JsonDocument.Parse(detail);var fields=state.RootElement;var account=fields.GetProperty("Account");
            long? Optional(string name)=>fields.GetProperty(name).ValueKind==JsonValueKind.Null?null:fields.GetProperty(name).GetInt64();
            last=new(actualConnection,account.GetString()!,fields.GetProperty("Epoch").GetInt64(),fields.GetProperty("Phase").GetInt32(),
                Optional("Character"),Optional("CharacterRevision"),Optional("X"),Optional("Y"),Optional("Town"),Optional("Area"),Optional("Direction"));
        }
        return last;
    }
    private static async Task Eof(Socket socket)
    {using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));try{Check.Equal(0,await socket.ReceiveAsync(new byte[1],SocketFlags.None,timeout.Token));}catch(SocketException){Check.True(true);}}
    private static async Task Capture(StreamReader reader,ConcurrentQueue<string> lines){while(await reader.ReadLineAsync() is {} line)lines.Enqueue(line);}
    private static string Hash(string path){using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream));}
    private static string NormalizeHostPath(string path)
    {
        if(path.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase))path=@"\\"+path[8..];
        else if(path.StartsWith(@"\\?\",StringComparison.Ordinal))path=path[4..];
        return Path.GetFullPath(path);
    }
    private sealed record InputIdentity(string Path,long Bytes,string Sha256);
}
