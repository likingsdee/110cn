using System.Collections.Immutable;
using System.Text;

namespace Serve100.Game;

public sealed partial class LocalRaidInitialization
{
    public const string PolicyIdentity="LocalSourceBoundPhase0CompleteSeedBeforeInitialRulesWithPresenceV2";
    internal const string HpKind="SourceHpInfo",StateKind="SourceDungeonState",ShipKind="LocalPreyShip",AreaKind="LocalPreyArea";
    private static InvalidDataException Invalid(string message)=>new(message);
    private static bool Digest(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    private static readonly UTF8Encoding StrictUtf8=new(false,true);
    private static void Text(string? value,string field,int maximum=4096)
    {
        if(string.IsNullOrEmpty(value)||value.Length>maximum||value.Contains('\0'))throw Invalid("Invalid "+field+" text.");
        try{_=StrictUtf8.GetByteCount(value);}catch(EncoderFallbackException error){throw new InvalidDataException("Invalid UTF16 in "+field+".",error);}
    }
    private static void SourceIdentity(StageResourceIdentity source)
    {
        if(source is null||source.Archive is not {} archive||archive.Bytes<=0||!Digest(archive.Sha256)
            ||!Digest(source.RuleEntrySha256)||!Digest(source.RuleTextUtf8Sha256)||!Digest(source.SymbolEntrySha256)||!Digest(source.SymbolTextUtf8Sha256))
            throw Invalid("Complete rule/symbol/archive identity required.");
        Text(source.RulePath,"rule path",1024);Text(source.SymbolPath,"symbol path",1024);
        if(source.RulePath.IndexOfAny(['\r','\n'])>=0||source.SymbolPath.IndexOfAny(['\r','\n'])>=0)throw Invalid("Source paths contain a record separator.");
    }
    private static void SourceSpan(StageSourceSpan span,string path,StageSourceSpan? parent=null)
    {
        if(span is null||span.ResourcePath!=path||span.StartLine<=0||span.EndLine<span.StartLine||!Digest(span.NormalizedLfUtf8Sha256)
            ||parent is not null&&(span.StartLine<parent.StartLine||span.EndLine>parent.EndLine))throw Invalid("Invalid source witness span.");
    }
    private static void ScopeAndInput(StageExecutionScope scope,ImmutableArray<ushort> members,Guid evidence,long tick,
        DateTimeOffset utc,long frequency)
    {
        if(scope is null||scope.Owner==Guid.Empty||scope.RaidId==Guid.Empty||scope.Epoch<=0||scope.PhaseGeneration<=0
            ||scope.StageIndex!=0||scope.RaidType is not (0 or 1 or 2 or 3 or 6 or 7)||!Digest(scope.SourceIdentity))throw Invalid("A fresh ordinary phase0 owner scope is required.");
        if(members.IsDefaultOrEmpty||members.Length>64||members.Any(uid=>uid is 0 or ushort.MaxValue)||members.Distinct().Count()!=members.Length)
            throw Invalid("Actual unique bounded member UID roster required.");
        if(evidence==Guid.Empty||tick<0||frequency is <=0 or >1_000_000_000||utc.Offset!=TimeSpan.Zero
            ||utc.ToUnixTimeSeconds() is <0 or >int.MaxValue)throw Invalid("Explicit evidence, UTC instant and bounded paired clock required.");
    }
    private static bool PreyControl(int key)=>key is >=201 and <=208 or >=220 and <=223 or >=301 and <=320 or >=401 and <=420;
    private static StageSymbol Canonical(StageProgram p,StageSymbol symbol)
    {
        Text(symbol.Name,"symbol");
        if(symbol.Key<0||!p.Symbols.TryGetValue(symbol.Name,out var actual)||actual!=symbol)throw Invalid("HP/control symbol is not canonical in this source.");
        return actual;
    }
    private static void AddSeed(Dictionary<int,StageInitialSymbolValue> values,StageSymbol symbol,int value,string kind)
    {
        var proposed=new StageInitialSymbolValue(symbol,value,kind);
        if(values.TryGetValue(symbol.Key,out var existing))
        {if(existing!=proposed)throw Invalid("Conflicting initial symbol authorities or values.");}
        else values.Add(symbol.Key,proposed);
    }
    private static bool SanityAction(StageAction a)=>a is StageOzmaInitSanity or StageOzmaSetSanityMax or StageOzmaSanityRecovery
        or StageOzmaSanityFullRecovery or StageOzmaSanityRecoveryAlways;
    private static LocalRaidInitialization PrepareCore(StageProgram p,StageExecutionScope scope,ImmutableArray<ushort> members,
        Guid evidence,long tick,DateTimeOffset utc,long frequency,ulong seed,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(p is null||p.Source is null||p.Common is null||p.Special is null||p.Symbols is null||p.Stages.IsDefaultOrEmpty
            ||p.Common.PhaseMax is <1 or >2||p.Stages.Length!=p.Common.PhaseMax||p.Stages.Any(s=>s is null)
            ||!p.Stages.Select(s=>s.WireIndex).Order().SequenceEqual(Enumerable.Range(0,p.Common.PhaseMax).Select(n=>(byte)n))
            ||p.RequiredMechanics is null)throw Invalid("Complete ordinary source and phase declarations required.");
        SourceIdentity(p.Source);ScopeAndInput(scope,members,evidence,tick,utc,frequency);
        if(p.RaidType!=scope.RaidType||scope.SourceIdentity!=StageRuntimeKernel.SourceIdentity(p)
            ||p.Common.RaidMemberMax is <1 or >64||members.Length>p.Common.RaidMemberMax||p.Symbols.Count>4096
            ||p.Symbols.Select(x=>x.Value.Key).Distinct().Count()!=p.Symbols.Count)throw Invalid("Source, roster bound or canonical symbol table differs.");
        foreach(var pair in p.Symbols){token.ThrowIfCancellationRequested();if(pair.Key!=pair.Value.Name)throw Invalid("Noncanonical symbol name.");_=Canonical(p,pair.Value);}
        foreach(var stage in p.Stages){SourceSpan(stage.Source,p.Source.RulePath);if(stage.Dungeons.IsDefault||stage.Rules.IsDefault||stage.RequiredMechanics is null)throw Invalid("Incomplete phase arrays.");}
        var current=p.Stages.Single(s=>s.WireIndex==0);
        if(current.Dungeons.Length>256||current.Dungeons.Select(d=>d.Id).Distinct().Count()!=current.Dungeons.Length)throw Invalid("Duplicate/oversized phase0 dungeon sources.");
        var hp=ImmutableArray.CreateBuilder<StageInitialHpSource>();var values=new Dictionary<int,StageInitialSymbolValue>();
        foreach(var d in current.Dungeons)
        {
            token.ThrowIfCancellationRequested();
            if(d is null||d.Id.Value<=0||!Enum.IsDefined(d.InitialState))throw Invalid("Invalid initial dungeon declaration.");
            if(d.HpBinding is {} hpBinding)
            {
                if(hpBinding.InitialValueRaw<0)throw Invalid("Invalid initial script HP declaration.");
                SourceSpan(d.Source,p.Source.RulePath,current.Source);var symbol=Canonical(p,hpBinding.Symbol);
                if(p.RaidType==3&&PreyControl(symbol.Key))throw Invalid("Prey script HP aliases a reserved control symbol.");
                hp.Add(new(d.Id,hpBinding,d.InitialState,d.Source){SingleType=d.SingleType});
                AddSeed(values,symbol,p.RaidType==7?0:hpBinding.InitialValueRaw,HpKind);
            }
            else if(p.RaidType!=2)throw Invalid("Invalid initial script HP/state declaration.");
            else SourceSpan(d.Source,p.Source.RulePath,current.Source);
        }
        if(p.Mode==LocalRaidMode.Guide)
        {
            if(p.RaidType is not (2 or 3 or 6 or 7)||members.Length!=1)throw Invalid("Guide initialization needs its exact single member");
            if(p.RaidType is 2 or 3)AddSeed(values,Canonical(p,new(129,"SINGLE RAID TYPE")),LocalRaidModeRules.PreyGuideRoute(seed),"LocalPreyGuideRouteV1");
        }
        StageExecutionState baseline;
        try{baseline=StageRuntimeKernel.Create(p,scope);}catch(StageRuntimeException error){throw new InvalidDataException("Fresh Kernel baseline rejected source/scope.",error);}
        var required=p.RequiredMechanics.Union(p.Stages.SelectMany(s=>s.RequiredMechanics));
        var actions=p.Stages.SelectMany(s=>s.Rules).SelectMany(r=>r.OrderedActions).ToArray();
        bool shipDeclared=p.Special.PreyShip is not null||required.Contains(StageMechanic.PreySlenikon)
            ||actions.Any(a=>a is StagePreySlenikon or StageSetSymbol {Target.Key:206,Target.Name:"SLENIKON INVINCIBILITY"});
        bool areasDeclared=required.Contains(StageMechanic.PreySpawn)||actions.Any(a=>a is StagePreyReserveSpawn or StagePreySpawn);
        bool sanityDeclared=!p.Special.OzmaSanityRaw.IsDefaultOrEmpty||required.Contains(StageMechanic.OzmaSanity)||actions.Any(SanityAction);
        PreyShipSnapshot? ship=null;OzmaSanitySnapshot? sanity=null;PreyAreaSpawnSnapshot? areas=null;PreyAreaPresence? preyPresence=null;
        try
        {
            if(shipDeclared)
            {
                if(p.RaidType!=3||p.Special.PreyShip is null)throw Invalid("Declared ship requires ordinary Prey configuration.");
                SourceSpan(p.Special.PreyShip.Source,p.Source.RulePath);
                ship=PreyShipPlanner.Initialize(PreyShipDefinition.Freeze(p),scope,new(tick,utc.ToUnixTimeSeconds()),
                    PreyShipPolicy.LocalPerSecondRingV1(frequency),new(false,PreyShipHpSeed.Maximum)).After;
                foreach(var item in ShipValues(ship))AddSeed(values,Canonical(p,item.Symbol),item.Value,ShipKind);
            }
            if(sanityDeclared)
            {
                if(p.RaidType!=7||p.Special.OzmaSanityRaw.IsDefaultOrEmpty)throw Invalid("Declared sanity requires ordinary Ozma configuration.");
                foreach(var row in p.Special.OzmaSanityRaw)SourceSpan(row.Source,p.Source.RulePath);
                sanity=OzmaSanityPlanner.Create(OzmaSanityDefinition.Freeze(p),scope,members,tick,OzmaSanityPolicy.LocalSeconds(frequency),token);
            }
            if(areasDeclared)
            {
                if(p.RaidType!=3)throw Invalid("Declared Prey areas require ordinary Prey source.");
                var definition=PreyAreaSpawnDefinition.Freeze(p,PreyDungeonTypeBindings.Freeze(p));
                var context=new StageDomainPlanningContext(scope,0,tick,values.ToImmutableDictionary(x=>x.Key,x=>x.Value.Value),baseline.Dungeons,null);
                preyPresence=new(scope,0,[]);
                var planned=PreyAreaSpawnPlanner.Initialize(definition,scope,seed,members,context,preyPresence,new(tick,utc.ToUnixTimeSeconds()),PreyAreaSpawnPolicy.LocalV1(frequency,0),token);
                areas=planned.After;
                // Existing HP witness is the same source authority; it is not a second seed or actor HP.
                foreach(var d in planned.Dungeons)
                {
                    if(!hp.Any(h=>h.Dungeon==d.Dungeon&&h.HpBinding.Symbol==d.HpSymbol&&h.HpBinding.InitialValueRaw==d.HpAfter&&h.InitialState==d.StateAfter))throw Invalid("Area initialization introduced another HP/state authority.");
                    AddSeed(values,d.HpSymbol,d.HpAfter,HpKind);
                }
                foreach(var item in AreaValues(areas))AddSeed(values,Canonical(p,item.Symbol),item.Value,AreaKind);
            }
        }
        catch(PreyShipException error){throw new InvalidDataException("Declared ship initialization rejected source.",error);}
        catch(PreyAreaSpawnException error){throw new InvalidDataException("Declared area initialization rejected source.",error);}
        catch(OzmaSanityException error){throw new InvalidDataException("Declared sanity initialization rejected source.",error);}
        LukeDomainSnapshot? lukeDomain=p.RaidType==1?LukeDomainPlanner.Create(p,scope,seed):null;
        if(lukeDomain is {} luke)
        {
            AddSeed(values,Canonical(p,new(130,"CARD SET PATTERN A")),luke.CardPatternA,"LocalLukeCardSetV1");
            AddSeed(values,Canonical(p,new(131,"CARD SET PATTERN B")),luke.CardPatternB,"LocalLukeCardSetV1");
            AddSeed(values,Canonical(p,new(132,"CARD SET PATTERN C")),luke.CardPatternC,"LocalLukeCardSetV1");
        }
        var mechanics=new LocalRaidMechanicsSnapshot(scope,members,ship,sanity)
        {
            PreyAreas=areas,
            PreyPresence=preyPresence,
            AntonDomain=p.RaidType==0?AntonDomainPlanner.Create(scope,seed):null,
            LukeDomain=lukeDomain,
            FiendwarDomain=p.RaidType==2?FiendwarDomainPlanner.Create(scope,p,members,seed):null
        };
        var initialDungeons=current.Dungeons.OrderBy(d=>d.Id.Value)
            .Select(d=>new StageInitialDungeonState(d.Id,baseline.Dungeons[d.Id],d.InitialState,StateKind)).ToImmutableArray();
        var image=new LocalRaidInitializationImage(PolicyIdentity,"",p.Source,scope,evidence,tick,utc,frequency,seed,members,
            hp.OrderBy(h=>h.Dungeon.Value).ToImmutableArray(),values.Values.OrderBy(v=>v.Symbol.Key).ToImmutableArray(),
            initialDungeons,mechanics){Mode=p.Mode};
        image=image with {Identity=ImageIdentity(image)};ValidateImage(image);token.ThrowIfCancellationRequested();
        return new(p,baseline,image);
    }
    private static IEnumerable<(StageSymbol Symbol,int Value)> ShipValues(PreyShipSnapshot s)
    {
        yield return(new(201,"SLENIKON HP"),s.Hp);yield return(new(203,"SLENIKON FROM AREA"),s.FromArea);
        yield return(new(204,"SLENIKON TO AREA"),s.ToArea);yield return(new(205,"SLENIKON ARRIVAL TIME"),checked((int)s.ArrivalUnixSeconds));
        yield return(new(206,"SLENIKON INVINCIBILITY"),s.Invincible?1:0);yield return(new(207,"SLENIKON ARMOR LEVEL"),s.ArmorRaw);
    }
    private static IEnumerable<(StageSymbol Symbol,int Value)> AreaValues(PreyAreaSpawnSnapshot s)
    {
        foreach(var pair in s.Areas.OrderBy(p=>p.Key))
        {yield return(new(pair.Key,$"AREA_{pair.Key-300}"),pair.Value.Dungeon);yield return(new(pair.Key+100,$"AREA_{pair.Key-300}_DGN_TYPE"),pair.Value.TypeRaw);}
        foreach(var (id,key) in new[]{(4993,220),(4994,222)})
        {int actual=LocalRaidModeRules.PreyTower(s.Mode,id-4993);yield return(new(key,$"{id} MAGIC TOWER SPAWN POSITION"),s.Reservations.TryGetValue(actual,out var r)?r.TargetArea:0);yield return(new(key+1,$"{id} MAGIC TOWER SPAWN TIME"),r?.DeadlineUnixSeconds??0);}
    }
}
