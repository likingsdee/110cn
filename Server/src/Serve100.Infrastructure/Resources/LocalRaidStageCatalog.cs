using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Startup-only ordinary rules. The caller owns the shared provider;
/// no admission, mutable run, storage or reward ownership is introduced here.</summary>
public sealed class LocalRaidStageCatalog(PvfResourceProvider resources,LocalRaidResourceCatalog raids,
    StageArchiveIdentity? archiveIdentity=null) : ILocalRaidStageCatalog
{
    private const int Budget=1024*1024;
    private readonly object _gate=new();
    private ImmutableArray<StageProgram> _programs;
    private ImmutableArray<StageProgram> _modePrograms;
    public ImmutableArray<StageProgram> AllPrograms=>Programs.AddRange(_modePrograms);
    public ImmutableArray<StageProgram> Programs
    {
        get {lock(_gate)return _programs.IsDefault
            ?throw new InvalidOperationException("Raid stages must be prepared before querying"):_programs;}
    }
    public bool TryGetOrdinary(byte raidType,out StageProgram program)
    {
        program=Programs.FirstOrDefault(row=>row.RaidType==raidType)!;
        return program is not null;
    }
    public bool TryGet(byte raidType,LocalRaidMode mode,out StageProgram program)
    {
        program=AllPrograms.SingleOrDefault(row=>row.RaidType==raidType&&row.Mode==mode)!;return program is not null;
    }
    public int Prepare()
    {
        lock(_gate)
        {
            if(!_programs.IsDefault)return _programs.Length;
            raids.Prepare();
            var compiler=new LocalRaidStageTextCompiler();
            var next=ImmutableArray.CreateBuilder<StageProgram>(raids.Definitions.Length);
            foreach(var raid in raids.Definitions)
            {
                string symbolPath=raid.Path+".symbol";
                var program=compiler.Compile(checked((byte)raid.Type),raid.Path,raid.NativeRules,raid.Hash,
                    resources.ReadText(symbolPath,Budget),resources.Probe(symbolPath).Sha256,archiveIdentity);
                var declaredDungeons=program.Stages.SelectMany(stage=>stage.Dungeons.Select(dungeon=>dungeon.Id.Value)
                    .Concat(stage.Areas.Where(area=>area.DungeonId>0).Select(area=>area.DungeonId))).Distinct();
                if(declaredDungeons.Any(dungeonId=>!raid.Dungeons.Any(source=>source.Id==dungeonId)))
                    throw new InvalidDataException("Ordinary raid dungeon is missing from its prepared resource catalog");
                next.Add(program);
            }
            foreach(byte req in new byte[]{3,6,7})
                if(!next.Any(program=>program.RaidType==req))
                    throw new InvalidDataException("All three required ordinary raid programs must be prepared together");
            var modes=ImmutableArray.CreateBuilder<StageProgram>();
            foreach(byte type in new byte[]{2,3,6,7})
            {
                var raid=raids.Definitions.FirstOrDefault(raid=>raid.Type==type);
                if(raid is null)continue;
                var guide=compiler.Compile(type,raid.Path,raid.NativeRules,raid.Hash,
                    resources.ReadText(raid.Path+".symbol",Budget),resources.Probe(raid.Path+".symbol").Sha256,LocalRaidMode.Guide,archiveIdentity);
                var guideDungeons=guide.Stages.SelectMany(stage=>stage.Dungeons.Select(dungeon=>dungeon.Id.Value)
                    .Concat(stage.Areas.Where(area=>area.DungeonId>0).Select(area=>area.DungeonId))).Distinct();
                if(guideDungeons.Any(dungeonId=>!raid.Dungeons.Any(source=>source.Id==dungeonId)))
                    throw new InvalidDataException("Guide dungeon is missing from its exact resource catalog");
                modes.Add(guide);
            }
            if(raids.Definitions.FirstOrDefault(raid=>raid.Type==6) is {} sirocoRaid)
            {
                var hard=compiler.Compile(6,sirocoRaid.Path,sirocoRaid.NativeRules,sirocoRaid.Hash,
                    resources.ReadText(sirocoRaid.Path+".symbol",Budget),resources.Probe(sirocoRaid.Path+".symbol").Sha256,LocalRaidMode.Hard,archiveIdentity);
                var hardDungeons=hard.Stages.SelectMany(stage=>stage.Dungeons.Select(dungeon=>dungeon.Id.Value)
                    .Concat(stage.Areas.Where(area=>area.DungeonId>0).Select(area=>area.DungeonId))).Distinct();
                if(hardDungeons.Any(dungeonId=>!sirocoRaid.Dungeons.Any(source=>source.Id==dungeonId)))
                    throw new InvalidDataException("Hard dungeon is missing from its exact resource catalog");
                modes.Add(hard);
            }
            _modePrograms=modes.ToImmutable();
            // The sole publication occurs after every program and reference succeeds.
            _programs=next.ToImmutable();
            return _programs.Length;
        }
    }
}
