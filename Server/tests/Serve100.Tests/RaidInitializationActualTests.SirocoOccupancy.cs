using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class RaidInitializationActualTests
{
    private delegate SirocoGateSourceBindings GateResourcePrepare(PvfResourceProvider provider,StageProgram program,
        StageArchiveIdentity archive,LocalRaidDungeonCatalog layouts,CancellationToken token);
    private static void ActualSirocoOccupancyAndGateSources(PvfResourceProvider provider,LocalRaidResourceCatalog resources,
        LocalRaidStageCatalog stages,StageArchiveIdentity archive,LocalRaidDungeonCatalog layouts)
    {
        var program=stages.Programs.Single(p=>p.RaidType==6);
        Check.True(LocalRaidSirocoOccupancyDefinition.Requires(program));
        var definition=LocalRaidSirocoOccupancyDefinition.Freeze(program);
        Check.Equal(StageRuntimeKernel.SourceIdentity(program),definition.SourceIdentity);Check.Equal(4,definition.Predicates.Length);
        Check.True(definition.Predicates.Select(p=>p.Dungeon.Value).SequenceEqual(Enumerable.Range(100000231,4)));
        // Reuse this case's exact one provider. No second archive, listener,
        // owner, actor allocator or player store is created for metadata.
        Check.Equal(121,layouts.Layouts.Length);
        var gates=layouts.Layouts.Where(d=>d.RaidType==6&&d.Stage==0&&d.Dungeon is >=100000231 and <=100000234).OrderBy(d=>d.Dungeon).ToArray();
        Check.Equal(4,gates.Length);var monsters=provider.ReadIndex("monster",1024*1024);var maps=provider.ReadIndex("map",1024*1024);
        var rows=new List<object>();var mobSources=new Dictionary<uint,object>();
        var privateMobs=new List<object>();var privateActions=new Dictionary<string,object>(StringComparer.OrdinalIgnoreCase);
        foreach(var gate in gates)
        {
            var layout=gate.PreparedLayout??throw new InvalidDataException("Actual gate layout is missing");Check.Equal(gate.Dungeon,layout.Id);
            var rooms=LocalDungeonNavigation.OrderedRooms(layout).Where(r=>r.X==layout.BossX&&r.Y==layout.BossY).ToArray();
            var bosses=rooms.SelectMany(room=>room.Monsters.Select((monster,ordinal)=>new {room,monster,ordinal}))
                .Where(x=>x.monster.Type==3&&x.monster.BlocksRoom&&!x.monster.Dummy&&x.monster.AiScriptIndex is null).ToArray();
            Check.True(bosses.Length>0,"Actual gate needs a real declared blocking Boss row");
            foreach(var row in bosses)
            {
                Check.True(monsters.Entries.TryGetValue(row.monster.Code,out var monsterPath));Check.True(maps.Entries.TryGetValue(row.room.MapId,out var mapPath));
                string mobPath=monsterPath!,actualMap=mapPath!;
                rows.Add(new {gate.Dungeon,DungeonPath=gate.Path,DungeonEntrySha256=gate.EntrySha256,gate.SourceHash,
                    LayoutHash=layout.ResourceHash,row.room.X,row.room.Y,row.room.MapId,MapPath=actualMap,MapEntrySha256=provider.Probe(actualMap).Sha256,
                    MonsterOrdinal=row.ordinal,row.monster.Code,row.monster.Level,row.monster.Type,row.monster.BlocksRoom,row.monster.Dummy,
                    MonsterPath=mobPath,MonsterEntrySha256=provider.Probe(mobPath).Sha256});
                if(!mobSources.ContainsKey(row.monster.Code))
                {
                    string text=provider.ReadText(mobPath,1024*1024);
                    var literals=Regex.Matches(text,@"`([^`\r\n]+\.act)`",RegexOptions.IgnoreCase).Cast<Match>()
                        .Select(m=>m.Groups[1].Value).Distinct(StringComparer.Ordinal).Take(128).ToArray();
                    mobSources.Add(row.monster.Code,new {Code=row.monster.Code,Path=mobPath,EntrySha256=provider.Probe(mobPath).Sha256,ActionPathLiterals=literals});
                    privateMobs.Add(new {Code=row.monster.Code,Path=mobPath,Text=text});
                    string gateAction=$"Action/Etc_0_{gate.Dungeon-100000231}.act";
                    string[] selected=["Action/Proc.act","Action/Last.act",gateAction,"Action/Etc_1.act","Action/Etc_2.act","Action/Etc_3.act"];
                    Check.True(selected.All(required=>literals.Contains(required,StringComparer.OrdinalIgnoreCase)),"Gate mob must actually declare each selected action");
                    foreach(string reference in selected)
                    {
                        string resolved=SirocoBossFormSourceAdapter.ResolveProcPath(mobPath,reference);
                        if(privateActions.ContainsKey(resolved))continue;
                        var entry=provider.Probe(resolved);Check.Equal(64,entry.Sha256.Length);
                        string actionText=provider.ReadText(resolved,1024*1024);Check.True(actionText.Length>0);
                        string utf8Sha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(actionText)));
                        privateActions.Add(resolved,new {Path=resolved,EntrySha256=entry.Sha256,DecodedUtf8Sha256=utf8Sha256,Text=actionText});
                    }
                }
            }
        }
        Check.Equal(4,privateMobs.Count);Check.Equal(9,privateActions.Count);
        // Raw decoded actions are confined to this ignored local test run.
        // They are resource evidence, never actor authority or a native packet.
        string actionFile=Path.Combine(Program.Work,"siroco-phase0-gate-action-source-evidence.json");
        File.WriteAllText(actionFile,JsonSerializer.Serialize(new {Archive=archive,SourceIdentity=StageRuntimeKernel.SourceIdentity(program),
            Source=program.Source,Phases=program.Stages.Select(s=>new {s.WireIndex,s.Source}),
            Monsters=privateMobs,Actions=privateActions.Values,ActorOrGatePolicyAvailable=false,ClientUI="NOT_OBSERVED"},new JsonSerializerOptions {WriteIndented=true}));
        Console.WriteLine("Actual Siroco gate action resource evidence: "+actionFile);
        var evidence=new {Archive=archive,SourceIdentity=StageRuntimeKernel.SourceIdentity(program),DefinitionIdentity=definition.Identity,
            Rows=rows,Monsters=mobSources.Values,ActorOrGatePolicyAvailable=false,ClientUI="NOT_OBSERVED"};
        string json=JsonSerializer.Serialize(evidence,new JsonSerializerOptions {WriteIndented=true});
        string file=Path.Combine(Program.Work,"siroco-phase0-gate-source-evidence.json");File.WriteAllText(file,json);
        Console.WriteLine("Actual Siroco four occupancy predicates and declared gate Boss rows: "+JsonSerializer.Serialize(evidence));
        // Same exact provider/catalog, now exercising the actual resource
        // adapter. Reflection records contract absence without a compile stub.
        var adapter=typeof(PvfResourceProvider).Assembly.GetType("Serve100.Infrastructure.Resources.SirocoGateSourceAdapter");
        Check.True(adapter is not null,"Siroco gate borrowed-provider source adapter is absent");
        var prepare=adapter!.GetMethod("Prepare",[typeof(PvfResourceProvider),typeof(StageProgram),typeof(StageArchiveIdentity),typeof(LocalRaidDungeonCatalog),typeof(CancellationToken)]);
        Check.True(prepare is not null,"Siroco gate source adapter signature is absent");
        var read=prepare!.CreateDelegate<GateResourcePrepare>();var bound=read(provider,program,archive,layouts,default);
        Check.Equal(StageRuntimeKernel.SourceIdentity(program),bound.SourceIdentity);Check.Equal(4,bound.Bindings.Length);Check.Equal(9,bound.Actions.Length);
        Check.Throws<InvalidDataException>(()=>read(provider,program,archive with {Bytes=archive.Bytes+1},layouts,default));
        Check.Throws<InvalidDataException>(()=>read(provider,program,archive with {Sha256=new('A',64)},layouts,default));
        using(var stopped=new CancellationTokenSource())
        {stopped.Cancel();Check.Throws<OperationCanceledException>(()=>read(provider,program,archive,layouts,stopped.Token));}
        foreach(var gate in gates)
        {
            var binding=bound.Bindings.Single(b=>(uint)b.Dungeon.Value==gate.Dungeon);
            Check.True(ReferenceEquals(gate.PreparedLayout,binding.Prepared.Layout));Check.Equal(gate.SourceHash,binding.Prepared.SourceHash);
            Check.Equal(gate.EntrySha256,binding.DungeonSource.EntrySha256);Check.Equal(6,binding.Actions.Length);
        }
        Console.WriteLine("Actual Siroco static gate source contract: "+JsonSerializer.Serialize(new {bound.Identity,bound.SourceIdentity,
            GateCount=bound.Bindings.Length,ActionCount=bound.Actions.Length,ActorAuthority=false,RuntimeAvailable=false}));
    }
}
