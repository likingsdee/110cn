using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class LocalRaidSharedOzmaNativeSourceAdapter
{
    public static LocalRaidSharedOzmaNativeBindings Prepare(PvfResourceProvider resources,StageProgram program,
        LocalRaidDungeonCatalog dungeons,CancellationToken token=default)
    {
        LocalRaidSharedOzmaNativeSourceInput Actual(string path)
        {
            token.ThrowIfCancellationRequested();var probe=resources.Probe(path);
            return new(path,probe.Bytes,probe.Sha256);
        }
        if(program.RaidType!=7||program.Mode is not (LocalRaidMode.Normal or LocalRaidMode.Guide))
            throw new InvalidDataException("Ozma native adapter requires an implemented exact mode");
        if(program.Mode==LocalRaidMode.Guide)
        {
            var guide=ImmutableArray.CreateBuilder<LocalRaidSharedOzmaNativeDungeonInput>();
            foreach(var expected in LocalRaidSharedOzmaNativeBindings.RequiredGuideDungeonSources.OrderBy(pair=>pair.Key))
            {
                byte stage=expected.Key==400001555?(byte)1:(byte)0;
                if(!dungeons.TryGet(7,program.Mode,stage,expected.Key,out var prepared))
                    throw new InvalidDataException("Ozma Guide native binding needs every actual selected-mode dungeon");
                var layout=dungeons.AllLayouts.Single(row=>row.RaidType==7&&row.Mode==program.Mode&&row.Stage==stage&&row.Dungeon==expected.Key);
                var constants=expected.Key==400001555?resources.ReadRequiredNativeConstants(layout.Path,
                    LocalRaidSharedOzmaNativeBindings.RequiredConstants.Keys.Append("c:guide")):ImmutableDictionary<string,int>.Empty;
                guide.Add(new(prepared,Actual(layout.Path),constants));
            }
            return LocalRaidSharedOzmaNativeBindings.FreezeGuide(program,guide.ToImmutable(),
                LocalRaidSharedOzmaNativeBindings.RequiredGuideSources.Select(source=>Actual(source.Path)).ToImmutableArray(),
                allowDynamicSourceHashes:resources.BudgetPolicy.IsClient110);
        }
        var rows=ImmutableArray.CreateBuilder<LocalRaidSharedOzmaNativeDungeonInput>();
        foreach(var expected in LocalRaidSharedOzmaNativeBindings.RequiredDungeonSources.OrderBy(pair=>pair.Key))
        {
            if(!dungeons.TryGetOrdinary(7,1,expected.Key,out var prepared))
                throw new InvalidDataException("Ozma native binding needs the actual prepared throne dungeon");
            var layout=dungeons.Layouts.Single(row=>row.RaidType==7&&row.Stage==1&&row.Dungeon==expected.Key);
            rows.Add(new(prepared,Actual(layout.Path),resources.ReadRequiredNativeConstants(layout.Path,
                LocalRaidSharedOzmaNativeBindings.RequiredConstants.Keys)));
        }
        var scripts=LocalRaidSharedOzmaNativeBindings.RequiredScriptSources.Select(source=>Actual(source.Path)).ToImmutableArray();
        return LocalRaidSharedOzmaNativeBindings.Freeze(program,rows.ToImmutable(),scripts,
            allowDynamicSourceHashes:resources.BudgetPolicy.IsClient110);
    }
}
