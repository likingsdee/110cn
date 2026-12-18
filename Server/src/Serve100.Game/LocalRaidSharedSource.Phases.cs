using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial class LocalRaidSharedSourceServices
{
    internal static int PhaseBreakSeconds(StageProgram program)
        =>program.Mode==LocalRaidMode.Guide&&program.Common.PhaseBreakTimeRaw>10?10:program.Common.PhaseBreakTimeRaw;
    private LocalRaidSharedSourceMaterialization StartPrey(LocalRaidSharedPlanningContext context,StageExecutionState stage,
        LocalRaidMechanicsSnapshot mechanics,ImmutableDictionary<Guid,LocalRaidSharedRun> runs,ImmutableArray<LocalRaidSharedSourceEffect>.Builder effects)
    {
        if(stage.Scope is not {RaidType:3,StageIndex:0}||mechanics.SharedSource is not {PreparationStarted:false} source)
            throw Bad("Source preparation can execute once in the actual ordinary Prey phase0");
        mechanics=mechanics with {SharedSource=source with {PreparationStarted=true,StartAtTick=null}};
        if(context.Program.Symbols.Values.SingleOrDefault(s=>s.Key==140) is not {Key:140} prepSymbol)
        {
            if(context.Program.Mode==LocalRaidMode.Guide||context.Program.Special.PreyShip is null)
                return new(stage,mechanics,runs,LocalRaidSharedRuntimePhase.Running,effects.ToImmutable());
            throw Bad("Ordinary Prey preparation requires symbol 140");
        }
        // Explicit local owner policy: PREPARE RAID is a one-shot request latch. The exact declared rule owns the spawn/move effects.
        var step=context with {Stage=stage,Mechanics=mechanics,Runtime=context.Runtime! with {Stage=stage,Mechanics=mechanics,Runs=runs},EvidenceId=Guid.NewGuid()};
        var planner=CreatePlanner(step);var dependencies=Dependencies(context.Program,planner,context.TimestampFrequency);
        var plan=new StageRuntimeKernel().Plan(context.Program,stage,new(stage.Scope,stage.Version,context.Tick,step.EvidenceId,
            new StagePreyPreparationPulse(prepSymbol)),dependencies);
        var result=MaterializeExternal(step,plan,planner.Materialize(plan,dependencies));
        effects.Add(new LocalRaidSharedVmStepEffect(plan.Scope,step.EvidenceId,FreezeForPublication(plan)));effects.AddRange(result.Effects);
        return result with {Effects=effects.ToImmutable()};
    }
    private LocalRaidSharedSourceMaterialization NextPhase(LocalRaidSharedPlanningContext context,StageExecutionState cleared,
        LocalRaidMechanicsSnapshot oldMechanics,ImmutableDictionary<Guid,LocalRaidSharedRun> runs,
        ImmutableArray<LocalRaidSharedSourceEffect>.Builder effects)
    {
        var oldSource=oldMechanics.SharedSource??throw Bad("No actual previous phase lifecycle snapshot");
        var runtime=context.Runtime??throw Bad("No actual central phase owner");
        if(!cleared.Cleared||cleared.Scope.StageIndex!=0||oldSource.NextPhaseAtTick is not {} due||context.Tick<due)
            throw Bad("Next phase needs the actual previous clear and source intermission deadline");
        var scope=cleared.Scope with {StageIndex=1,PhaseGeneration=checked(cleared.Scope.PhaseGeneration+1)};
        // Every previous attempt has already received a real terminal effect. It cannot rebind into the new phase.
        runs=ImmutableDictionary<Guid,LocalRaidSharedRun>.Empty;
        var fresh=StageRuntimeKernel.Create(context.Program,scope) with {ClockTick=context.Tick};
        var symbols=cleared.Symbols;
        foreach(var dungeon in context.Program.Stages.Single(phase=>phase.WireIndex==1).Dungeons)
            if(dungeon.HpBinding is {} phaseHp)symbols=symbols.SetItem(phaseHp.Symbol.Key,scope.RaidType==7?0:phaseHp.InitialValueRaw);
        if(scope.RaidType==1)
        {
            int tier=LukeDomainPlanner.ComputeEnergyControlTier(context.Program,cleared.Symbols);
            if(context.Program.Symbols.Values.FirstOrDefault(s=>s.Key==133) is {Key:133})
                symbols=symbols.SetItem(133,tier);
        }
        fresh=fresh with {Symbols=symbols};
        var members=oldMechanics.Members;var mechanics=new LocalRaidMechanicsSnapshot(scope,members);
        ulong seed=runtime.Origin.OwnerSeed;
        if(scope.RaidType==0)
            mechanics=mechanics with {AntonDomain=AntonDomainPlanner.Create(scope,seed)};
        if(scope.RaidType==1)
            mechanics=mechanics with {LukeDomain=LukeDomainPlanner.Create(context.Program,scope,seed)};
        if(scope.RaidType==3)
        {
            PreyShipSnapshot? ship=null;
            if(oldMechanics.Ship is not null||context.Program.Special.PreyShip is not null)
            {
                int retained=cleared.Symbols.GetValueOrDefault(208,oldMechanics.Ship?.Hp??throw Bad("No actual retained ship HP"));
                ship=PreyShipPlanner.Initialize(PreyShipDefinition.Freeze(context.Program),scope,new(context.Tick,context.Utc.ToUnixTimeSeconds()),
                    PreyShipPolicy.LocalPerSecondRingV1(context.TimestampFrequency),new(true,PreyShipHpSeed.RetainSupplied,retained)).After with {ToArea=317};
                foreach(var value in ShipValues(ship))fresh=fresh with {Symbols=fresh.Symbols.SetItem(value.Key,value.Value)};
            }
            PreyAreaSpawnSnapshot? nextAreas=null;
            PreyAreaPresence? presence=null;
            if(oldMechanics.PreyAreas is not null)
            {
                var definition=PreyAreaSpawnDefinition.Freeze(context.Program,PreyDungeonTypeBindings.Freeze(context.Program));
                presence=new PreyAreaPresence(scope,0,[]);var frame=new StageDomainPlanningContext(scope,0,context.Tick,fresh.Symbols,fresh.Dungeons,null);
                var areas=PreyAreaSpawnPlanner.Initialize(definition,scope,seed,members,frame,presence,new(context.Tick,context.Utc.ToUnixTimeSeconds()),
                    PreyAreaSpawnPolicy.LocalV1(context.TimestampFrequency,0));
                foreach(var value in areas.Symbols)fresh=fresh with {Symbols=fresh.Symbols.SetItem(value.Symbol.Key,value.After)};
                nextAreas=areas.After;
            }
            mechanics=mechanics with {Ship=ship,PreyAreas=nextAreas,PreyPresence=presence};
        }
        if(scope.RaidType==7)
            mechanics=mechanics with {Sanity=OzmaSanityPlanner.Create(OzmaSanityDefinition.Freeze(context.Program),scope,members,context.Tick,
                OzmaSanityPolicy.LocalSeconds(context.TimestampFrequency))};
        var source=new LocalRaidSharedSourceSnapshot(scope,0,context.Tick,
            checked(context.Tick+(long)context.Program.Common.PhaseTimeOverRaw[1]*context.TimestampFrequency),
            oldSource.TotalDeadlineTick,null,null,ImmutableDictionary<Guid,ImmutableArray<OzmaDomainEffect>>.Empty);
        mechanics=mechanics with {SharedSource=source};
        var proposedRuntime=runtime with {Stage=fresh,Mechanics=mechanics,Runs=runs};
        var phaseContext=context with {Kind=LocalRaidSharedRuntimeEventKind.Activation,Stage=fresh,Mechanics=mechanics,
            Runtime=proposedRuntime,BeforeRun=null,ProposedRun=null,Member=null,Monster=null,EvidenceId=Guid.NewGuid(),SourceSymbol=null};
        if(scope.RaidType==6)mechanics=LocalRaidMechanicsPlanner.CreateSharedPhase2(phaseContext,forms(context.Program)!,gates(context.Program));
        if(scope.RaidType==7)
        {
            var native=ozmaNative?.Invoke(context.Program)??throw Bad("No exact prepared native Ozma pattern consumer binding");
            if(native.SourceIdentity!=scope.SourceIdentity)throw Bad("Native Ozma source binding changed before phase transition");
            var definition=OzmaDomainDefinition.Freeze(context.Program);
            var frame=OzmaFrame(phaseContext,fresh.Symbols,context.Tick,definition);
            mechanics=mechanics with {SharedSource=source with {OzmaDomain=OzmaDomainPlanner.Create(definition,frame,seed,OzmaDomainPolicy.SharedNativeLastPatternV1(context.TimestampFrequency))}};
        }
        phaseContext=phaseContext with {Mechanics=mechanics,Runtime=proposedRuntime with {Mechanics=mechanics}};
        var planner=CreatePlanner(phaseContext);var dependencies=Dependencies(context.Program,planner,context.TimestampFrequency);
        var plan=new StageRuntimeKernel().Plan(context.Program,fresh,new(scope,0,context.Tick,phaseContext.EvidenceId,new StageActivationFact()),dependencies);
        var projected=MaterializeExternal(phaseContext,plan,planner.Materialize(plan,dependencies));
        effects.Add(new LocalRaidSharedVmStepEffect(scope,phaseContext.EvidenceId,FreezeForPublication(plan)));
        effects.Add(new LocalRaidSharedPhaseEffect(cleared.Scope,context.EvidenceId,1,context.Tick));effects.AddRange(projected.Effects);
        return projected with {Effects=effects.ToImmutable()};
    }
    private static StageRuntimeDependencies Dependencies(StageProgram program,LocalRaidMechanicsPlanner planner,long frequency)
        =>new(planner,LocalRaidClockUnits.LocalSeconds(program,frequency),[StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
    internal static IEnumerable<(int Key,int Value)> ShipValues(PreyShipSnapshot ship)
    {
        yield return(201,ship.Hp);yield return(203,ship.FromArea);yield return(204,ship.ToArea);
        yield return(205,checked((int)ship.ArrivalUnixSeconds));yield return(206,ship.Invincible?1:0);yield return(207,ship.ArmorRaw);
    }
    internal static PreyShipPlan SharedShipPlan(PreyShipDefinition definition,PreyShipSnapshot before,PreyShipInput input,PreyShipPolicy policy,CancellationToken token=default)
    {
        if(before.StageIndex==0)return PreyShipPlanner.Plan(definition,before,input,policy,token);
        int ToLocal(int value)=>value==0?0:value is >=317 and <=320?value-16:throw Bad("Phase2 ship route is not a source fixed area317..320");
        var mapped=before with {FromArea=ToLocal(before.FromArea),ToArea=ToLocal(before.ToArea)};
        var plan=PreyShipPlanner.Plan(definition,mapped,new(input.Scope,input.ExpectedVersion,input.Moment,input.Command,input.CurrentStageSymbols),policy,token);
        var after=plan.After with {FromArea=plan.After.FromArea==0?0:plan.After.FromArea+16,
            ToArea=plan.After.ToArea>304?317:plan.After.ToArea+16};
        var old=ShipValues(before).ToDictionary(value=>value.Key,value=>value.Value);
        var changes=ShipValues(after).Where(value=>old[value.Key]!=value.Value).Select(value=>new PreyShipSymbolDelta(value.Key,old[value.Key],value.Value)).ToImmutableArray();
        return plan with {After=after,Deltas=changes};
    }
    private LocalRaidSharedSourceMaterialization AdvancePeriodic(LocalRaidSharedPlanningContext context,
        StageExecutionState stage,LocalRaidMechanicsSnapshot mechanics,ImmutableDictionary<Guid,LocalRaidSharedRun> runs,
        ImmutableArray<LocalRaidSharedSourceEffect>.Builder effects)
    {
        if(mechanics.Sanity is {} sanity&&new[]{sanity.NextAlwaysTick,sanity.NextRecoveryTick,sanity.RecoveryUntilTick}.Any(value=>value is {} tick&&tick<=context.Tick))
        {
            var healing=new OzmaSanityPlanner().Plan(OzmaSanityDefinition.Freeze(context.Program),sanity,
                new(stage.Scope,sanity.Version,Guid.NewGuid(),context.Tick,mechanics.Members,[]),OzmaSanityPolicy.LocalSeconds(context.TimestampFrequency));
            mechanics=mechanics with {Sanity=healing.After};
        }
        if(stage.Scope is {RaidType:0,StageIndex:1}&&!stage.Cleared)
        {
            var beforeAnton=mechanics.AntonDomain??AntonDomainPlanner.Create(stage.Scope,context.Runtime?.Origin.OwnerSeed??0);
            var (afterAnton,newBarrier)=AntonDomainPlanner.AdvanceShield(context.Program,stage,beforeAnton,context.Tick,context.TimestampFrequency);
            if(newBarrier is {} nextBarrier)
            {
                var stepDomain=beforeAnton with {NextShieldChargeAtTick=afterAnton.NextShieldChargeAtTick};
                mechanics=mechanics with {AntonDomain=stepDomain};
                var currentRuntime=context.Runtime is null?null:context.Runtime with {Stage=stage,Mechanics=mechanics,Runs=runs};
                var step=context with {Kind=LocalRaidSharedRuntimeEventKind.Clock,Stage=stage,Mechanics=mechanics,Runtime=currentRuntime,EvidenceId=Guid.NewGuid()};
                var planner=CreatePlanner(step);var dependencies=Dependencies(context.Program,planner,context.TimestampFrequency);
                var plan=new StageRuntimeKernel().Plan(context.Program,stage,new(stage.Scope,stage.Version,context.Tick,step.EvidenceId,
                    new StageOwnerSymbolValue(Symbol(context.Program,110),nextBarrier)),dependencies);
                var applied=MaterializeExternal(step,plan,planner.Materialize(plan,dependencies));
                mechanics=applied.Mechanics;stage=applied.Stage;runs=applied.Runs;
                effects.Add(new LocalRaidSharedVmStepEffect(plan.Scope,step.EvidenceId,FreezeForPublication(plan)));effects.AddRange(applied.Effects);
                if(applied.Phase==LocalRaidSharedRuntimePhase.Ended||stage.Scope!=context.Stage.Scope||stage.Cleared)
                    return applied with {Effects=effects.ToImmutable()};
            }
            else if(beforeAnton!=afterAnton)
            {
                mechanics=mechanics with {AntonDomain=afterAnton};
                if(beforeAnton.BarrierBrokenSymbol111!=afterAnton.BarrierBrokenSymbol111)
                {
                    int target111=afterAnton.BarrierBrokenSymbol111?1:0;
                    var targets=ImmutableArray.CreateBuilder<LocalRaidSharedRunFence>();
                    foreach(var r in runs.Values.Where(r=>r.Occupies).ToArray())
                    {
                        var old=r.Source??new(0,ImmutableDictionary<int,int>.Empty,[]);
                        runs=runs.SetItem(r.PartyId,r with {Source=old with {Version=checked(old.Version+1),NativeSymbols=old.NativeSymbols.SetItem(111,target111)}});
                        targets.Add(Fence(context,r));
                    }
                    effects.Add(new LocalRaidSharedNativeSymbolEffect(stage.Scope,context.EvidenceId,AntonDomainPlanner.NativeBarrier111,
                        beforeAnton.BarrierBrokenSymbol111?1:0,target111,targets.ToImmutable(),true));
                }
            }
        }
        if(stage.Scope.RaidType==2&&!stage.Cleared&&mechanics.FiendwarDomain is {} curFw)
        {
            foreach(var eng in curFw.Engaged.Values.ToArray())
            {
                if(!runs.TryGetValue(eng.PartyId,out var engRun)||engRun.RunId!=eng.RunId||!engRun.Occupies||engRun.Cleared)continue;
                if(FiendwarDomainPlanner.FindArea(context.Program,eng.AreaIndex) is not {LimitTimeRaw:>0 and int limitSec})continue;
                if(context.Tick<checked(eng.EnteredAtTick+(long)limitSec*context.TimestampFrequency))continue;
                var timedOutMembers=engRun.Members.Select(member=>
                {
                    if(member.Life==LocalRaidSharedMemberLife.Exited)return member;
                    effects.Add(new LocalRaidSharedReturnEffect(stage.Scope,context.EvidenceId,Fence(context,engRun),
                        LocalRaidSharedAdmissionRules.Identity(member.Identity),"fiendwar-battle-timeout",context.Tick));
                    return member with {Life=LocalRaidSharedMemberLife.Exited};
                }).ToImmutableArray();
                runs=runs.SetItem(engRun.PartyId,engRun with {Members=timedOutMembers,Phase=LocalDungeonPhase.Idle});
                var applied=RunLifecycle(context,stage,mechanics,runs,engRun,StageDungeonEventKind.GaveUp);
                mechanics=applied.Mechanics;stage=applied.Stage;runs=applied.Runs;effects.AddRange(applied.Effects);
                if(applied.Phase==LocalRaidSharedRuntimePhase.Ended||stage.Cleared)return applied with {Effects=effects.ToImmutable()};
            }
        }
        if(mechanics.Ship is not {} ship)return new(stage,mechanics,runs,LocalRaidSharedRuntimePhase.Running,effects.ToImmutable());
        var motion=SharedShipPlan(PreyShipDefinition.Freeze(context.Program),ship,new(stage.Scope,ship.Version,
            new(context.Tick,context.Utc.ToUnixTimeSeconds()),new PreyShipClock(),stage.Symbols),PreyShipPolicy.LocalPerSecondRingV1(context.TimestampFrequency));
        mechanics=mechanics with {Ship=motion.After};
        foreach(var delta in motion.Deltas)
        {
            var currentRuntime=context.Runtime is null?null:context.Runtime with {Stage=stage,Mechanics=mechanics,Runs=runs};
            var step=context with {Stage=stage,Mechanics=mechanics,Runtime=currentRuntime,EvidenceId=Guid.NewGuid()};
            var planner=CreatePlanner(step);var dependencies=Dependencies(context.Program,planner,context.TimestampFrequency);
            var plan=new StageRuntimeKernel().Plan(context.Program,stage,new(stage.Scope,stage.Version,context.Tick,step.EvidenceId,
                new StageOwnerSymbolValue(Symbol(context.Program,delta.Key),delta.After)),dependencies);
            var applied=MaterializeExternal(step,plan,planner.Materialize(plan,dependencies));
            mechanics=applied.Mechanics;stage=applied.Stage;runs=applied.Runs;
            effects.Add(new LocalRaidSharedVmStepEffect(plan.Scope,step.EvidenceId,FreezeForPublication(plan)));effects.AddRange(applied.Effects);
            if(applied.Phase==LocalRaidSharedRuntimePhase.Ended||stage.Scope!=context.Stage.Scope||stage.Cleared)
                return applied with {Effects=effects.ToImmutable()};
        }
        return new(stage,mechanics,runs,LocalRaidSharedRuntimePhase.Running,effects.ToImmutable());
    }
    private LocalRaidSharedSourceMaterialization RunFiendwarFact(LocalRaidSharedPlanningContext context,
        StageExecutionState stage,LocalRaidMechanicsSnapshot mechanics,ImmutableDictionary<Guid,LocalRaidSharedRun> runs,
        ImmutableArray<LocalRaidSharedSourceEffect>.Builder effects,StageOwnerFact fact)
    {
        var currentRuntime=context.Runtime is null?null:context.Runtime with {Stage=stage,Mechanics=mechanics,Runs=runs};
        var step=context with {Kind=LocalRaidSharedRuntimeEventKind.SourceSymbol,Stage=stage,Mechanics=mechanics,Runtime=currentRuntime,EvidenceId=Guid.NewGuid(),BeforeRun=null,ProposedRun=null,SourceSymbol=null};
        var planner=CreatePlanner(step);var dependencies=Dependencies(context.Program,planner,context.TimestampFrequency);
        var plan=new StageRuntimeKernel().Plan(context.Program,stage,new(stage.Scope,stage.Version,context.Tick,step.EvidenceId,fact),dependencies);
        var applied=MaterializeExternal(step,plan,planner.Materialize(plan,dependencies));
        effects.Add(new LocalRaidSharedVmStepEffect(plan.Scope,step.EvidenceId,FreezeForPublication(plan)));effects.AddRange(applied.Effects);
        return applied;
    }
}

public sealed partial class LocalRaidMechanicsPlanner
{
    internal static LocalRaidMechanicsSnapshot CreateSharedPhase2(LocalRaidSharedPlanningContext context,
        SirocoBossFormSourceBindings forms,SirocoGateSourceBindings? gates)
    {
        if(context.Stage.Scope is not {RaidType:6,StageIndex:1}||context.Stage.Version!=0||context.Mechanics.SirocoSharedHp is not null)
            throw Invalid("Shared phase2 source factory requires a fresh actual scoped VM");
        var bare=new LocalRaidMechanicsPlanner(context,forms,gates);
        var child=SirocoSharedHpPlanner.Create(bare.sharedHpDefinition!,new(context.Stage.Scope,context.Stage.Version,
            new(context.Tick,context.Utc.ToUnixTimeSeconds()),context.Mechanics.Members,context.Stage.Symbols,context.Stage.Dungeons),
            bare.sharedHpPolicy!,bare.Identity);
        return context.Mechanics with {SirocoSharedHp=child,SirocoForms=SirocoBossFormPlanner.Create(forms,context.Stage.Scope,
            context.Runtime!.Origin.OwnerSeed,SirocoBossFormPolicy.ForMode(context.Program.Mode))};
    }
}
