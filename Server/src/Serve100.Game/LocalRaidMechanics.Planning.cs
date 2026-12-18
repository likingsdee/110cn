using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial class LocalRaidMechanicsPlanner
{
    public ImmutableArray<StageRuntimeDomainRequest> Plan(StageDomainPlanningContext context,StageAction action,CancellationToken token)
    {
        try{return PlanCore(context,action,token);}
        catch(Exception error)when(sharedContext is not null&&SharedDomainFault(error)){throw Invalid(error.Message);}
    }
    private ImmutableArray<StageRuntimeDomainRequest> PlanCore(StageDomainPlanningContext context,StageAction action,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(context.Scope!=stage.Scope||context.InputVersion!=stage.Version||context.ClockTick<stage.ClockTick
            ||!Frozen(action)||!CanPlan(action))throw Invalid("Domain action is absent from this exact current stage registry.");
        var current=Fold(context.PlannedDomainRequests,token,sharedTick:context.ClockTick);
        if(sharedHpDefinition?.CanPlan(action)==true)return SharedHp(context,action,current,token);
        if(preyAreaDefinition?.CanPlan(action)==true)return Prey(context,action,current,token);
        if(sharedContext is not null&&SharedCanPlan(action))return PlanShared(context,action,current,token);
        if(vmSymbols.CanPlan(action))return [vmSymbols.Plan(stage,context,action,Identity,token)];
        if(OzmaSanityDefinition.IsSanity(action))
        {
            var sanity=current.Sanity!;
            Guid operation=Operation(context.PlannedDomainRequests.Count);
            var planned=new OzmaSanityPlanner().Plan(sanityDefinition!,sanity,
                new(stage.Scope,sanity.Version,operation,context.ClockTick,before.Members,[action]),sanityPolicy!,token);
            return [new LocalRaidSanityEffect(stage.Scope,stage.Version,Identity,sanity,planned)];
        }
        if(action is StageSirocoSetBossType or StageSirocoChangeBossType)
            return Siroco(context,action,current,token);
        var ship=current.Ship!;
        foreach(var (key,value) in new (int,int)[]{(201,ship.Hp),(203,ship.FromArea),(204,ship.ToArea),
            (205,checked((int)ship.ArrivalUnixSeconds)),(206,ship.Invincible?1:0),(207,ship.ArmorRaw)})
            if(context.Symbols.GetValueOrDefault(key)!=value)throw Invalid("VM and ship have different current owner values.");
        PreyShipCommand command;
        if(action is StagePreySlenikon)
        {
            if(context.SymbolDelta is not null)throw Invalid("SLENIKON is not a script symbol-write classification.");
            command=new PreyShipSlenikon();
        }
        else
        {
            if(context.SymbolDelta is not {Symbol.Key:206,Symbol.Name:"SLENIKON INVINCIBILITY"} delta
                ||delta.After is not (0 or 1)||delta.Before!=(ship.Invincible?1:0))
                throw Invalid("Ship protection requires its exact current native0/1 script delta.");
            command=new PreyShipSetInvincible(delta.After==1);
        }
        var shipInput=new PreyShipInput(stage.Scope,ship.Version,new(context.ClockTick,unixSeconds),command,context.Symbols);
        var shipPlan=sharedContext is null?PreyShipPlanner.Plan(shipDefinition!,ship,shipInput,shipPolicy!,token)
            :LocalRaidSharedSourceServices.SharedShipPlan(shipDefinition!,ship,shipInput,shipPolicy!,token);
        var effects=ImmutableArray.CreateBuilder<StageRuntimeDomainRequest>();
        effects.Add(new LocalRaidShipEffect(stage.Scope,stage.Version,Identity,ship,shipPlan));
        foreach(var delta in shipPlan.Deltas)
        {
            token.ThrowIfCancellationRequested();
            // The script write itself owns its target; the VM applies it after
            // this calculation. Other calculated values join this same plan.
            if(context.SymbolDelta?.Symbol.Key==delta.Key)continue;
            var symbol=program.Symbols.Values.Single(s=>s.Key==delta.Key);
            int actual=context.Symbols.GetValueOrDefault(delta.Key);
            if(delta.Before is {} expected&&actual!=expected)throw Invalid("VM and ship no longer share the same current calculated value.");
            effects.Add(new StageDomainSymbolValueRequest(symbol,actual,delta.After,Identity));
        }
        return effects.ToImmutable();
    }
    private Guid Operation(int prefixCount)
        =>new(Convert.FromHexString(OzmaSanityIdentity.Hash(w=>
        {w.Write(evidence.ToByteArray());w.Write(stage.Version);w.Write(prefixCount);})).AsSpan(0,16));
}
