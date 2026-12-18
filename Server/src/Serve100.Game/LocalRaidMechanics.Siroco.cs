using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial class LocalRaidMechanicsPlanner
{
    private ImmutableArray<StageRuntimeDomainRequest> Siroco(StageDomainPlanningContext context,StageAction action,
        LocalRaidMechanicsSnapshot current,CancellationToken token)
    {
        if(context.SymbolDelta is not null||current.SirocoForms is not {} forms||sirocoBindings is null)
            throw Invalid("Siroco form action requires its already prepared phase2 snapshot.");
        foreach(var symbol in sirocoBindings.Slots.Select(slot=>slot.TypeSymbol).Append(sirocoBindings.Origin))
            if(context.Symbols.GetValueOrDefault(symbol.Key)!=forms.SymbolValues.GetValueOrDefault(symbol.Key))
                throw Invalid("VM and current Siroco form choices disagree.");
        var planned=new SirocoBossFormPlanner().Plan(sirocoBindings,forms,
            new(stage.Scope,forms.Version,Operation(context.PlannedDomainRequests.Count),forms.OwnerSeed,action),sirocoPolicy!,token);
        var requests=ImmutableArray.CreateBuilder<StageRuntimeDomainRequest>();
        requests.Add(new LocalRaidSirocoFormEffect(stage.Scope,stage.Version,Identity,forms,planned));
        foreach(var change in planned.Changes)
        {
            token.ThrowIfCancellationRequested();int actual=context.Symbols.GetValueOrDefault(change.Symbol.Key);
            if(change.Before is {} expected&&actual!=expected)
                throw Invalid("Siroco calculated choice does not match the current VM value.");
            requests.Add(new StageDomainSymbolValueRequest(change.Symbol,actual,change.After,Identity));
        }
        return requests.ToImmutable();
    }
}
