using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalRaidSharedOzmaNativeSourceInput(string Path,long Bytes,string EntrySha256);
public sealed record LocalRaidSharedOzmaNativeDungeonInput(LocalRaidDungeonDefinition Prepared,
    LocalRaidSharedOzmaNativeSourceInput Source,ImmutableDictionary<string,int> Constants);

/// <summary>Immutable matching-version actor consumers. Inputs must be actual prepared provider reads, never copies of Required* metadata.</summary>
public sealed partial class LocalRaidSharedOzmaNativeBindings
{
    public const string Policy="SharedNativeLastPatternV1";
    public LocalRaidMode Mode {get;}
    public string SourceIdentity {get;}
    public string Identity {get;}
    private readonly ImmutableDictionary<uint,(string Source,string Layout)> dungeons;
    public ImmutableArray<StageSymbol> Candidates {get;}
    private LocalRaidSharedOzmaNativeBindings(StageProgram program,ImmutableArray<LocalRaidSharedOzmaNativeDungeonInput> inputs,ImmutableArray<LocalRaidSharedOzmaNativeSourceInput> actualSources=default)
    {
        Mode=program.Mode;SourceIdentity=StageRuntimeKernel.SourceIdentity(program);
        dungeons=inputs.ToImmutableDictionary(input=>input.Prepared.Dungeon,input=>(input.Prepared.SourceHash,input.Prepared.Layout.ResourceHash));
        Candidates=ImmutableArray.Create(246,247,248).Select(key=>program.Symbols.Values.Single(symbol=>symbol.Key==key)).ToImmutableArray();
        var scriptRows=!actualSources.IsDefaultOrEmpty?actualSources:RequiredScriptSources;
        Identity=OzmaSanityIdentity.Hash(w=>
        {
            w.Write(Mode==LocalRaidMode.Guide?GuidePolicy:Policy);w.Write(SourceIdentity);
            foreach(var pair in dungeons.OrderBy(pair=>pair.Key)){w.Write(pair.Key);w.Write(pair.Value.Source);w.Write(pair.Value.Layout);}
            foreach(var source in scriptRows.OrderBy(source=>source.Path,StringComparer.Ordinal)){w.Write(source.Path);w.Write(source.Bytes);w.Write(source.EntrySha256);}
            foreach(var pair in RequiredConstants.OrderBy(pair=>pair.Key,StringComparer.Ordinal)){w.Write(pair.Key);w.Write(pair.Value);}
            if(Mode==LocalRaidMode.Guide){w.Write("c:guide");w.Write(1);foreach(var input in inputs.OrderBy(row=>row.Prepared.Dungeon)){w.Write(input.Prepared.StageIndex);w.Write(input.Source.Path);w.Write(input.Source.Bytes);w.Write(input.Source.EntrySha256);}}
        });
    }
    public bool Matches(LocalRaidDungeonDefinition prepared)=>prepared.RaidType==7&&prepared.Mode==Mode&&(Mode==LocalRaidMode.Guide?LocalRaidOzmaModeRules.IsBossDungeon(prepared):prepared.StageIndex==1)
        &&dungeons.TryGetValue(prepared.Dungeon,out var hashes)&&hashes.Source==prepared.SourceHash&&hashes.Layout==prepared.Layout.ResourceHash;
    public static LocalRaidSharedOzmaNativeBindings Freeze(StageProgram program,
        ImmutableArray<LocalRaidSharedOzmaNativeDungeonInput> dungeons,ImmutableArray<LocalRaidSharedOzmaNativeSourceInput> scripts,
        bool allowDynamicSourceHashes=false)
    {
        static InvalidDataException Bad(string text)=>new("Ozma native binding: "+text);
        static bool Digest(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
        bool Same(LocalRaidSharedOzmaNativeSourceInput actual,LocalRaidSharedOzmaNativeSourceInput expected)=>
            !string.IsNullOrWhiteSpace(actual.Path)&&actual.Path.Replace('\\','/').Equals(expected.Path,StringComparison.OrdinalIgnoreCase)
            &&(allowDynamicSourceHashes?actual.Bytes>0&&Digest(actual.EntrySha256)
                :actual.Bytes==expected.Bytes&&actual.EntrySha256 is {} hash&&hash.Equals(expected.EntrySha256,StringComparison.OrdinalIgnoreCase));
        if(program.RaidType!=7||program.Mode!=LocalRaidMode.Normal||dungeons.IsDefault||dungeons.Length!=3||scripts.IsDefault||scripts.Length!=RequiredScriptSources.Length
            ||dungeons.Any(input=>input is null||input.Prepared is null||input.Prepared.Layout is null||input.Source is null||input.Constants is null)
            ||dungeons.Select(input=>input.Prepared.Dungeon).Distinct().Count()!=3||scripts.Any(source=>source is null||string.IsNullOrWhiteSpace(source.Path))
            ||scripts.Select(source=>source.Path.Replace('\\','/')).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=scripts.Length)
            throw Bad("Complete three-dungeon and exact actor-script input set required");
        foreach(var expected in RequiredScriptSources)
            if(scripts.SingleOrDefault(source=>source.Path.Replace('\\','/').Equals(expected.Path,StringComparison.OrdinalIgnoreCase)) is not {} actual||!Same(actual,expected))
                throw Bad("An actual native actor script differs from the verified version");
        foreach(var input in dungeons)
        {
            var prepared=input.Prepared;
            if(prepared.RaidType!=7||prepared.StageIndex!=1||prepared.Layout.Id!=prepared.Dungeon||!RequiredDungeonSources.TryGetValue(prepared.Dungeon,out var expected)
                ||!Same(input.Source,expected)||!Digest(prepared.SourceHash)||!Digest(prepared.Layout.ResourceHash)
                ||RequiredConstants.Any(pair=>!input.Constants.TryGetValue(pair.Key,out int value)||value!=pair.Value))
                throw Bad("Actual DGN source or create-variable constants differ");
            uint map=prepared.Dungeon switch {100000610=>100002924,100000611=>100002926,_=>100002928};
            if(!LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(prepared.Layout)).Any(room=>room.MapId==map
                &&room.Monsters.Any(monster=>monster.Code==109010898&&monster.Type==3&&!monster.Dummy)))throw Bad("No actual source-bound native boss scene");
        }
        var phase=program.Stages.SingleOrDefault(stage=>stage.WireIndex==1)??throw Bad("No actual phase1 source");
        foreach(var (key,name,timer) in new[]{(246,"OZMA PATTERN BWHALL START",22),(247,"OZMA PATTERN 5CHAIN START",23),(248,"OZMA PATTERN ALONE START",24)})
        {
            if(!program.Symbols.TryGetValue(name,out var symbol)||symbol.Key!=key)throw Bad("Canonical source pattern key differs");
            var starters=phase.Rules.Where(rule=>rule.EventFilter is StageSymbolChangedEvent value&&value.Symbol==symbol).ToArray();
            if(starters.Length!=1||starters[0].AllPredicates is not [StageSymbolComparison {Symbol:var predicateSymbol,Comparison:StageComparison.Equal,Constant:1}]
                ||predicateSymbol!=symbol)throw Bad("Source pattern lacks its exact unconditional-phase key1 OnChange rule");
            var timers=starters[0].OrderedActions.OfType<StageSetTimer>().Where(action=>action.Key==new StageTimerKey(StageTimerFamily.Ordinary,timer,100000610)&&action.DurationRaw>0).ToArray();
            if(timers.Length!=1||!phase.Rules.Any(rule=>rule.EventFilter is StageTimerEndedEvent ended&&ended.Key==timers[0].Key
                &&rule.OrderedActions.OfType<StageSetSymbol>().Any(action=>action.Target==symbol&&action.Operation==StageSetOperation.AssignConstant&&action.Operand is StageConstantOperand {Value:0})))
                throw Bad("Source pattern lacks its actual timer and flag0 lifecycle");
        }
        return new(program,dungeons,allowDynamicSourceHashes?scripts:default);
    }
}
