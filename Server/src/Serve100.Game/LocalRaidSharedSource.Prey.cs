using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

public sealed partial class LocalRaidSharedSourceServices
{
    internal static LocalRaidMechanicsSnapshot ObservePrey(LocalRaidSharedPlanningContext context,LocalRaidMechanicsSnapshot mechanics)
    {
        if(mechanics.PreyAreas is not {} areas||mechanics.PreyPresence is not {} presence)return mechanics;
        var definition=PreyAreaSpawnDefinition.Freeze(context.Program,PreyDungeonTypeBindings.Freeze(context.Program));
        var policy=PreyAreaSpawnPolicy.LocalV1(context.TimestampFrequency,0);
        var actual=Runs(context);
        // A run's originally admitted member vector remains stable through partial departures.
        // Presence is removed only for the accepted whole-run terminal; cleared result scenes retain a placement hold.
        foreach(var old in presence.Runs.ToArray())
        {
            var run=actual.Values.SingleOrDefault(value=>value.RunId==old.RunId&&value.PartyId==old.PartyId);
            if(run is not null&&run.Occupies&&!run.Cleared)continue;
            bool cleared=run?.Cleared==true;
            var protection=cleared&&run!.Occupies?PreyAreaTerminalProtection.Retain:PreyAreaTerminalProtection.Release;
            var proof=new PreyAreaRunEndProof(context.Stage.Scope,context.EvidenceId,context.Stage.Version,
                cleared?PreyAreaRunEndKind.Cleared:PreyAreaRunEndKind.GaveUp,old,presence,protection);
            var next=presence with {Version=checked(presence.Version+1),Runs=presence.Runs.Remove(old),
                PlacementHolds=protection==PreyAreaTerminalProtection.Retain?presence.PlacementHolds.Add(new(old,context.EvidenceId)):presence.PlacementHolds};
            var frame=new StageDomainPlanningContext(context.Stage.Scope,context.Stage.Version,context.Tick,context.Stage.Symbols,context.Stage.Dungeons,null);
            var plan=PreyAreaSpawnPlanner.Plan(definition,areas,new(context.Stage.Scope,areas.Version,PresenceOperation(context,old.RunId,"end"),areas.OwnerSeed,
                frame,next,new(context.Tick,context.Utc.ToUnixTimeSeconds()),new PreyAreaRunEnded(proof)),policy);
            areas=plan.After;presence=next;
        }
        var observed=actual.Values.Where(run=>run.Occupies&&!run.Cleared).OrderBy(run=>run.PartyId).Select(run=>
        {
            var old=presence.Runs.SingleOrDefault(value=>value.RunId==run.RunId&&value.PartyId==run.PartyId);if(old is not null)return old;
            var slots=areas.Areas.Where(value=>value.Value.Dungeon==(int)run.Prepared.Dungeon).ToArray();
            if(slots.Length!=1)throw Bad("Actual Prey entry must own one real current source placement");
            return new PreyAreaRunBinding(slots[0].Key,new(checked((int)run.Prepared.Dungeon)),run.PartyId,run.RunId,
                run.Members.Select(member=>member.Identity.Uid).ToImmutableArray());
        }).ToImmutableArray();
        var holds=presence.PlacementHolds.Where(hold=>actual.Values.Any(run=>run.RunId==hold.Run.RunId&&run.Occupies&&run.Cleared)).ToImmutableArray();
        if(!observed.SequenceEqual(presence.Runs)||!holds.SequenceEqual(presence.PlacementHolds))
        {
            var next=presence with {Version=checked(presence.Version+1),Runs=observed,PlacementHolds=holds};
            var frame=new StageDomainPlanningContext(context.Stage.Scope,context.Stage.Version,context.Tick,context.Stage.Symbols,context.Stage.Dungeons,null);
            var plan=PreyAreaSpawnPlanner.Plan(definition,areas,new(context.Stage.Scope,areas.Version,PresenceOperation(context,Guid.Empty,"observe"),areas.OwnerSeed,
                frame,next,new(context.Tick,context.Utc.ToUnixTimeSeconds()),new PreyAreaObservePresence(presence,context.EvidenceId)),policy);
            areas=plan.After;presence=next;
        }
        return areas==mechanics.PreyAreas&&presence==mechanics.PreyPresence?mechanics:mechanics with {PreyAreas=areas,PreyPresence=presence};
    }
    private static Guid PresenceOperation(LocalRaidSharedPlanningContext context,Guid run,string role)
        =>new(SHA256.HashData(Encoding.UTF8.GetBytes(context.EvidenceId.ToString("N")+":"+run.ToString("N")+":"+role)).AsSpan(0,16));
}
