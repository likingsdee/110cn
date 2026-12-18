using System.Collections.Immutable;

namespace Serve100.Game;

internal sealed record LocalRaidSharedPlannerBinding(LocalRaidSharedPlanningContext Context,SirocoGateSourceBindings? Gates,LocalRaidSharedOzmaNativeBindings? OzmaNative);

public sealed partial class LocalRaidMechanicsPlanner
{
    private static bool SharedDomainFault(Exception error)=>error is OzmaDomainException or OzmaSanityException or PreyShipException or PreyAreaSpawnException or SirocoSharedHpException;
    private readonly LocalRaidSharedPlanningContext? sharedContext;
    private readonly SirocoGateSourceBindings? sharedGates;
    private readonly OzmaDomainDefinition? sharedOzma;
    private readonly LocalRaidSharedOzmaNativeBindings? sharedOzmaNative;
    private readonly SirocoSharedHpDefinition? sharedFutureHp;
    private readonly SirocoSharedHpPlan? sharedDelegatedReport;
    internal StageOwnerSymbolValue? SharedDelegatedFact=>sharedDelegatedReport is {} plan
        ?plan.OwnerFact??new StageOwnerSymbolValue(plan.Effects.Single().Delta.Symbol,plan.Effects.Single().Delta.After):null;
    public LocalRaidMechanicsPlanner(LocalRaidSharedPlanningContext context,SirocoBossFormSourceBindings? forms,SirocoGateSourceBindings? gates,LocalRaidSharedOzmaNativeBindings? ozmaNative=null)
        :this(context.Program,context.Stage,context.Mechanics,context.EvidenceId,context.TimestampFrequency,context.Utc.ToUnixTimeSeconds(),forms,null,new LocalRaidSharedPlannerBinding(context,gates,ozmaNative))
    {
        if(context.Stage.Scope.SourceIdentity!=StageRuntimeKernel.SourceIdentity(context.Program)||context.Tick<context.Stage.ClockTick
            ||context.Mechanics.Scope!=context.Stage.Scope)throw Invalid("Shared source context has another current source, scope or paired clock");
        if(program.RaidType==6)
        {
            if(forms is null||forms.SourceIdentity!=stage.Scope.SourceIdentity
                ||program.Mode!=LocalRaidMode.Guide&&(gates is null||gates.SourceIdentity!=stage.Scope.SourceIdentity)
                ||program.Mode==LocalRaidMode.Guide&&gates is not null)
                throw Invalid("Ordinary shared Siroco needs its actual prepared gate and form source bindings");
        }
        if(program.RaidType==3)before=LocalRaidSharedSourceServices.ObservePrey(context,before);
        if(program.RaidType==7&&sharedOzmaNative is not null)
        {
            if(sharedOzmaNative.SourceIdentity!=stage.Scope.SourceIdentity)throw Invalid("Native Ozma consumers belong to another actual source");
            foreach(var run in LocalRaidSharedSourceServices.Runs(context).Values.Where(LocalRaidSharedSourceServices.OzmaBossRun))
                if(!sharedOzmaNative.Matches(run.Prepared))throw Invalid("Native Ozma actor run changed its prepared source or layout");
        }
        if(context.SourceSymbol is {Key:>=227 and <=229} report&&stage.Scope is {RaidType:6,StageIndex:1})
        {
            sharedDelegatedReport=PrepareSharedReport(context,report);
            before=before with {SirocoSharedHp=sharedDelegatedReport.After};
        }
    }
    private SirocoSharedHpPlan PrepareSharedReport(LocalRaidSharedPlanningContext context,LocalRaidSharedSourceSymbolInput report)
    {
        var run=context.BeforeRun??throw Invalid("A shared HP report requires its actual before run");
        if(sharedHpDefinition is null||sharedHpPolicy is null||before.SirocoSharedHp is not {} child||before.SirocoForms is not {} forms
            ||sirocoBindings is null||context.Member is not {} reporter||report.Mode!=0||!run.Occupies||run.Cleared
            ||!run.Members.Any(member=>member.Identity==reporter&&member.Life==LocalRaidSharedMemberLife.Ready))throw Invalid("No actual active bound Siroco form run for this report");
        var binding=sharedHpDefinition.Bindings.SingleOrDefault(value=>(uint)value.DamageSymbol.Key==report.Key)
            ??throw Invalid("Unknown exact Siroco damage stream");
        if((uint)binding.Dungeon.Value!=run.Prepared.Dungeon)throw Invalid("Damage stream belongs to another source dungeon");
        var slot=sirocoBindings.Slots.Single(value=>value.Dungeon==binding.Dungeon);
        if(!forms.SymbolValues.TryGetValue(slot.TypeSymbol.Key,out int form)||!stage.Symbols.TryGetValue(slot.TypeSymbol.Key,out int vmForm)||form!=vmForm)
            throw Invalid("Native controller report lacks the actual matching current source form assignment");
        var expected=sirocoBindings.Forms.SingleOrDefault(value=>value.TypeValue==form)??throw Invalid("Current actual source form has not been assigned");
        ValidateSharedSirocoNativeForms(sirocoBindings);
        var controller=LocalRaidSharedSourceServices.SharedSirocoController(run);
        var registered=new SirocoSharedHpRun(run.PartyId,run.RunId,run.RoomGeneration,reporter.Uid,
            run.Members.Where(member=>member.Life!=LocalRaidSharedMemberLife.Exited).Select(member=>member.Identity.Uid).ToImmutableArray(),binding.Dungeon,
            0,0,form,sirocoBindings.Identity,true){NativeController=new(controller.Actor,controller.Monster.Code,run.Prepared.SourceHash,
                run.Prepared.Layout.ResourceHash,sirocoBindings.ProcSource,expected)};
        var frame=new SirocoSharedHpFrame(stage.Scope,stage.Version,new(context.Tick,context.Utc.ToUnixTimeSeconds()),before.Members,stage.Symbols,stage.Dungeons);
        var input=new SirocoSharedHpInput(stage.Scope,child.Version,Operation(-1),context.EvidenceId,Identity,frame,report:new(report.Mode,report.Key,report.Value,
            context.Runtime!.NextCursor,child.Streams[(int)report.Key].ResetGeneration,registered));
        try{return SirocoSharedHpPlanner.Plan(sharedHpDefinition,child,input,sharedHpPolicy);}
        catch(SirocoSharedHpException error){throw Invalid(error.Message);}
    }
    private static void ValidateSharedSirocoNativeForms(SirocoBossFormSourceBindings bindings)
    {
        var expected=new (int Type,int Code,string Path,string Hash)[]
        {
            (0,109011149,"Monster/KContents2/Siroco_raid_hard/Phase2/Boss/Ghili/Wordless_Sirocco_Ghili.mob","ED9212B58AB86CF4271A987A7B9703AF6D6CB1AFDA103F1385195309786102FB"),
            (1,109011279,"Monster/KContents2/Siroco_raid_hard/Phase2/Boss/siroco_reste/siroco_reste.mob","B22CADDB933F58E036409CDA052BAFA02DA325F9C97A7075A331C14B3D1C250D"),
            (2,109011144,"Monster/KContents2/Siroco_raid_hard/Phase2/Boss/Leveche/Leveche.mob","3D163297406F0A6BFDF9D909A8894EEA7F760F27DB4E3181A45B7338F33C8A6C")
        };
        string proc="Monster/KContents2/Siroco_raid_hard/Phase2/Boss/Siroco_Dummy/Action/Proc.act";
        string procHash="8A2394ABFD2C02A949B8A88A76B965C6E65DA0528879958050F19B2099066934";
        if(bindings.Mode is LocalRaidMode.Guide or LocalRaidMode.Hard)
        {
            bool guide=bindings.Mode==LocalRaidMode.Guide;
            string prefix=guide?"Monster/KContents2/Siroco_raid_guide/Phase2/Boss/":"Monster/KContents2/Siroco_raid_hard_CHN/Phase2/Boss/";
            expected=guide?[
                (0,109011973,prefix+"Ghili/Wordless_Sirocco_Ghili.mob","5422349C5D1AC3EA1F224B8E519D904613772E56DE73CDA7869DBBDCEBEB67BC"),
                (1,109012035,prefix+"siroco_reste/siroco_reste.mob","8665A4A990F62B9D7C66F657204A97CE2C661099F70F6EAD7F34F737BECA9F74"),
                (2,109011972,prefix+"Leveche/Leveche.mob","9C1314E1BDF0312437D2F1553B8E72ACF232B782A46F09819680F2BE60B4D8E6")]:[
                (0,109011794,prefix+"Ghili/Wordless_Sirocco_Ghili.mob","ED9212B58AB86CF4271A987A7B9703AF6D6CB1AFDA103F1385195309786102FB"),
                (1,109011856,prefix+"siroco_reste/siroco_reste.mob","B22CADDB933F58E036409CDA052BAFA02DA325F9C97A7075A331C14B3D1C250D"),
                (2,109011793,prefix+"Leveche/Leveche.mob","8BF45D4B56C985C25065270781B0B239FD2A5107C01CDAAAECC72BA5E6A94E0F")];
            proc=prefix+"Siroco_Dummy/Action/Proc.act";
            procHash=guide?"BBBCE1F34CA994DDE73001E66542DE676BE59644698096273E47B29A3307272F":"8C65A1C7210BD8FA827A996E061017393C54F90FC0FD04C13BB1EDEFD5E925E5";
        }
        static bool ValidDigest(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
        if(bindings.Forms.Length!=3||expected.Any(row=>!bindings.Forms.Any(form=>form.TypeValue==row.Type&&form.MonsterIndex==row.Code
            &&form.MonsterSource.ResourcePath.Equals(row.Path,StringComparison.OrdinalIgnoreCase)&&ValidDigest(form.MonsterSource.EntrySha256)))
            ||!bindings.ProcSource.ResourcePath.Equals(proc,StringComparison.OrdinalIgnoreCase)
            ||!ValidDigest(bindings.ProcSource.EntrySha256))
            throw Invalid("Native controller requires the exact three source form mobs and original source Proc");
    }
    private bool? SharedCoversMechanic(StageMechanic mechanic)
    {
        if(sharedContext is null)return null;
        return mechanic switch
        {
            StageMechanic.ScriptSymbolEffects=>true,
            StageMechanic.SirocoSharedHp=>sharedFutureHp is not null,
            StageMechanic.PreyIsysDebuff=>program.RaidType==3&&LocalRaidSharedSourceServices.HasPreyDebuffSource(program),
            StageMechanic.OzmaPatterns=>sharedOzma is not null&&sharedOzmaNative is not null,
            StageMechanic.OzmaSubtractMax or StageMechanic.OzmaMapAdmission=>sharedOzma is not null,
            StageMechanic.AntonMechanics=>program.RaidType==0,
            StageMechanic.LukeMechanics=>program.RaidType==1,
            StageMechanic.FiendwarMechanics=>program.RaidType==2,
            _=>null
        };
    }
    public string? AreaStateRaw(StageDomainPlanningContext context,int areaIndex,CancellationToken token)
    {
        if(program.RaidType!=2||sharedContext is null)return null;
        var current=before.FiendwarDomain??FiendwarDomainPlanner.Create(stage.Scope,program,before.Members,sharedContext.Runtime?.Origin.OwnerSeed??0);
        var snap=FiendwarDomainPlanner.WorkingSnapshot(program,context,current);
        return FiendwarDomainPlanner.AreaStateRaw(program,snap,areaIndex);
    }
    public bool ShouldDeferTimer(StageTimerKey key,long clockTick)
        =>program.RaidType==2&&before.FiendwarDomain is {} fw&&FiendwarDomainPlanner.ShouldDeferTimer(fw,key);
    private bool SharedCanPlan(StageAction action)=>sharedContext is not null&&Declared(action)
        &&!(action is StageSetSymbol {Target.Key:206}&&shipDefinition is not null)&&(action is
        StageSetSymbol or StageAssignSymbol or StageSubtractSymbol or StageKickDungeon
        ||action is StageAntonOpenRandomHatchery&&program.RaidType==0
        ||action is StageLukeFailPhase or StageLukePhaseEnd or StageLukeResetSanctumObject&&program.RaidType==1
        ||(action is StageFiendwarCreateEnemy or StageFiendwarCreateMonsters or StageFiendwarCreateMerchant or StageFiendwarDeleteAllEnemy
            or StageFiendwarDeleteMonster or StageFiendwarMoveEnemy or StageFiendwarWarningEnemy or StageFiendwarFail
            or StageFiendwarBossPatternInit or StageFiendwarSingleCreateEnemy or StageFiendwarSingleCreateMonster)&&program.RaidType==2
        ||action is StageSubtractMax or StageOzmaEmblemAdventRandomParty or StageOzmaPatternCounterStartTime&&sharedOzma is not null
        ||action is StageOzmaLastPatternStart&&sharedOzma is not null&&sharedOzmaNative is not null);
    private int SharedDungeonTypeCount(StageDomainPlanningContext context,string type,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(context.Scope!=stage.Scope||context.InputVersion!=stage.Version||context.ClockTick<stage.ClockTick||type.Length==0)
            throw Invalid("Shared occupancy query left its current source/VM prefix");
        var declarations=program.Stages.Single(phase=>phase.WireIndex==stage.Scope.StageIndex).Dungeons;
        if(!declarations.Any(dungeon=>dungeon.TypeRaw==type))throw Invalid("Occupancy type is absent from the actual phase");
        var kicks=context.PlannedDomainRequests.OfType<LocalRaidSharedKickRequest>().Select(request=>(uint)request.SourceAction.Dungeon.Value).ToHashSet();
        bool allKicked=context.PlannedDomainRequests.OfType<LocalRaidSharedScriptEffect>().Any(request=>request.Delta.Symbol.Name=="KICK OUT CHARACTER"&&request.Delta.After==1);
        return allKicked?0:LocalRaidSharedSourceServices.Runs(sharedContext!).Values.Count(run=>run.Occupies&&!run.Cleared&&!kicks.Contains(run.Prepared.Dungeon)
            &&declarations.Any(dungeon=>(uint)dungeon.Id.Value==run.Prepared.Dungeon&&dungeon.TypeRaw==type));
    }
    private ImmutableArray<StageRuntimeDomainRequest> PlanShared(StageDomainPlanningContext context,StageAction action,
        LocalRaidMechanicsSnapshot current,CancellationToken token)
    {
        if(sharedContext is null)throw Invalid("No actual shared source context");
        if(action is StageKickDungeon kick)return [new LocalRaidSharedKickRequest(stage.Scope,stage.Version,evidence,Identity,context.PlannedDomainRequests.Count,kick){Issuer=this,IssuedAction=kick}];
        if(action is StageSetSymbol or StageAssignSymbol or StageSubtractSymbol)
        {
            if(context.SymbolDelta is not {} delta||!program.Symbols.TryGetValue(delta.Symbol.Name,out var known)||known!=delta.Symbol)
                throw Invalid("Source write needs its exact canonical checked VM delta");
            return [new LocalRaidSharedScriptEffect(stage.Scope,stage.Version,evidence,Identity,context.PlannedDomainRequests.Count,action,delta){Issuer=this,IssuedDelta=delta,IssuedAction=action}];
        }
        if(action is StageAntonOpenRandomHatchery hatchery)
        {
            var anton=current.AntonDomain??AntonDomainPlanner.Create(stage.Scope,sharedContext.Runtime?.Origin.OwnerSeed??0);
            return AntonDomainPlanner.PlanOpenHatchery(program,context,anton,hatchery,evidence,Identity,context.PlannedDomainRequests.Count,this);
        }
        if(action is StageLukeFailPhase or StageLukePhaseEnd or StageLukeResetSanctumObject)
        {
            var luke=current.LukeDomain??LukeDomainPlanner.Create(program,stage.Scope,sharedContext.Runtime?.Origin.OwnerSeed??0);
            return LukeDomainPlanner.PlanAction(program,context,luke,action,sharedContext.BeforeRun,evidence,Identity,context.PlannedDomainRequests.Count,this);
        }
        if(action is StageFiendwarCreateEnemy or StageFiendwarCreateMonsters or StageFiendwarCreateMerchant or StageFiendwarDeleteAllEnemy
            or StageFiendwarDeleteMonster or StageFiendwarMoveEnemy or StageFiendwarWarningEnemy or StageFiendwarFail
            or StageFiendwarBossPatternInit or StageFiendwarSingleCreateEnemy or StageFiendwarSingleCreateMonster)
        {
            var fw=current.FiendwarDomain??FiendwarDomainPlanner.Create(stage.Scope,program,before.Members,sharedContext.Runtime?.Origin.OwnerSeed??0);
            return FiendwarDomainPlanner.Plan(program,context,fw,action,evidence,Identity,context.PlannedDomainRequests.Count,this);
        }
        if(sharedOzma is null||current.SharedSource?.OzmaDomain is not {} domain)throw Invalid("Ozma source operation lacks its actual phase2 domain snapshot");
        var frame=LocalRaidSharedSourceServices.OzmaFrame(sharedContext,context.Symbols,context.ClockTick,sharedOzma);
        var input=new OzmaDomainInput(stage.Scope,domain.Version,Operation(context.PlannedDomainRequests.Count),evidence,domain.OwnerSeed,action,frame);
        var policy=sharedOzmaNative is null?OzmaDomainPolicy.SharedNativeV1(timestampFrequency):OzmaDomainPolicy.SharedNativeLastPatternV1(timestampFrequency);
        var plan=OzmaDomainPlanner.Plan(sharedOzma,domain,input,policy,token);
        var result=ImmutableArray.CreateBuilder<StageRuntimeDomainRequest>();
        result.Add(new LocalRaidSharedOzmaRequest(stage.Scope,stage.Version,evidence,Identity,context.PlannedDomainRequests.Count,domain,input,plan){Issuer=this,IssuedInput=input,IssuedPlan=plan});
        foreach(var value in plan.Changes)result.Add(new StageDomainSymbolValueRequest(value.Symbol,value.Before,value.After,Identity));
        return result.ToImmutable();
    }
    private LocalRaidMechanicsSnapshot FoldShared(LocalRaidMechanicsSnapshot current,StageRuntimeDomainRequest request,int ordinal,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();if(sharedContext is null)throw Invalid("Shared source effect cannot be consumed by a legacy registry");
        switch(request)
        {
            case LocalRaidSharedScriptEffect effect when ReferenceEquals(effect.Issuer,this)&&effect.Scope==stage.Scope&&effect.StageVersion==stage.Version
                &&effect.EvidenceId==evidence&&effect.BindingIdentity==Identity&&effect.PrefixOrdinal==ordinal&&Frozen(effect.SourceAction)
                &&ReferenceEquals(effect.IssuedDelta,effect.Delta)&&ReferenceEquals(effect.IssuedAction,effect.SourceAction):
                return MirrorSharedShipWrite(current,effect.Delta);
            case LocalRaidSharedKickRequest effect when ReferenceEquals(effect.Issuer,this)&&effect.Scope==stage.Scope&&effect.StageVersion==stage.Version
                &&effect.EvidenceId==evidence&&effect.BindingIdentity==Identity&&effect.PrefixOrdinal==ordinal&&Frozen(effect.SourceAction)
                &&ReferenceEquals(effect.IssuedAction,effect.SourceAction):return current;
            case LocalRaidSharedOzmaRequest effect when ReferenceEquals(effect.Issuer,this)&&effect.Scope==stage.Scope&&effect.StageVersion==stage.Version
                &&effect.EvidenceId==evidence&&effect.BindingIdentity==Identity&&effect.PrefixOrdinal==ordinal
                &&ReferenceEquals(effect.IssuedInput,effect.Input)&&ReferenceEquals(effect.IssuedPlan,effect.Plan)
                &&current.SharedSource is {} source&&source.OzmaDomain==effect.Before&&effect.Input.ExpectedVersion==effect.Before.Version:
                return current with {SharedSource=source with {OzmaDomain=effect.Plan.After}};
            case LocalRaidAntonHatcheryRequest effect when ReferenceEquals(effect.Issuer,this)&&effect.Scope==stage.Scope&&effect.StageVersion==stage.Version
                &&effect.EvidenceId==evidence&&effect.BindingIdentity==Identity&&effect.PrefixOrdinal==ordinal
                &&Frozen(effect.SourceAction):
                return current with {AntonDomain=effect.After};
            case LocalRaidLukeActionRequest effect when ReferenceEquals(effect.Issuer,this)&&effect.Scope==stage.Scope&&effect.StageVersion==stage.Version
                &&effect.EvidenceId==evidence&&effect.BindingIdentity==Identity&&effect.PrefixOrdinal==ordinal
                &&Frozen(effect.SourceAction):
                return current with {LukeDomain=effect.After};
            case LocalRaidFiendwarActionRequest effect when ReferenceEquals(effect.Issuer,this)&&effect.Scope==stage.Scope&&effect.StageVersion==stage.Version
                &&effect.EvidenceId==evidence&&effect.BindingIdentity==Identity&&effect.PrefixOrdinal==ordinal
                &&Frozen(effect.SourceAction):
                return current with {FiendwarDomain=effect.After};
            default:throw Invalid("Shared source effect does not belong to this exact concrete planner and ordered prefix");
        }
    }
    private void ValidateSharedTrace(StageExecutionPlan plan)
    {
        if(sharedContext is null)return;
        var expected=plan.Actions.Where(item=>SharedCanPlan(item.Action)&&sharedHpDefinition?.CanPlan(item.Action)!=true
            &&preyAreaDefinition?.CanPlan(item.Action)!=true).Select(item=>item.Action).ToArray();
        var actual=plan.OrderedRequests.Select(request=>request switch
        {LocalRaidSharedScriptEffect value=>value.SourceAction,LocalRaidSharedKickRequest value=>(StageAction)value.SourceAction,
            LocalRaidSharedOzmaRequest value=>value.Input.Action,LocalRaidAntonHatcheryRequest value=>value.SourceAction,
            LocalRaidLukeActionRequest value=>value.SourceAction,LocalRaidFiendwarActionRequest value=>value.SourceAction,_=>null}).Where(action=>action is not null).ToArray();
        if(expected.Length!=actual.Length||expected.Where((action,index)=>!ReferenceEquals(action,actual[index])).Any())
            throw Invalid("Shared source requests must consume every actual ordered source action exactly once");
    }
    private LocalRaidMechanicsSnapshot MirrorSharedShipWrite(LocalRaidMechanicsSnapshot current,StageSymbolDelta delta)
    {
        if(program.RaidType==0&&stage.Scope.StageIndex==1&&delta.Symbol.Key==110)
        {
            var domain=current.AntonDomain??AntonDomainPlanner.Create(stage.Scope,sharedContext?.Runtime?.Origin.OwnerSeed??0);
            return current with {AntonDomain=AntonDomainPlanner.OnBarrierChanged(domain,delta.After,stage.ClockTick,timestampFrequency)};
        }
        if(program.RaidType!=3||current.Ship is not {} ship)return current;
        var next=delta.Symbol.Key switch
        {
            201=>ship with {Hp=delta.After,ArmorRaw=delta.After>6000?0:delta.After>2000?1:2,DamageRemainder=delta.After==0?0:ship.DamageRemainder},
            203=>ship with {FromArea=delta.After},204=>ship with {ToArea=delta.After},205=>ship with {ArrivalUnixSeconds=delta.After},
            207=>ship with {ArmorRaw=delta.After},_=>ship
        };
        return next==ship?current:current with {Ship=next with {Version=checked(ship.Version+1)}};
    }
}
