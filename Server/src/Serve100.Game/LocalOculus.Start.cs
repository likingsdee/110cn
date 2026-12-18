namespace Serve100.Game;

/// <summary>Local server scheduling for the native countdown presentation.
/// The generic native notice has a 5000 ms completion cap; it does not grant
/// admission. The commercial server's notification timing is not asserted.</summary>
public static class LocalOculusStartRules
{
    public const int CountdownMilliseconds=5000;
    public static bool Due(LocalOculusState party,long observed,long frequency)
    {
        if(party.Phase!=LocalOculusPhase.Starting||party.Mode is not (2 or 6))return false;
        if(party.ArmedAtTimestamp<0||frequency<=0||observed<party.ArmedAtTimestamp)
            throw new InvalidDataException("Oculus countdown lacks its monotonic source");
        return ((decimal)observed-party.ArmedAtTimestamp)*1000>=((decimal)frequency*CountdownMilliseconds);
    }
}

public sealed partial class LocalOculusExecutor
{
    private async ValueTask<CommandEffect> StartAfterCountdown(LocalOculusClockCommand command,CommandContext context,
        LocalAccountSnapshot account,LocalOculusState party,CancellationToken token)
    {
        CommandEffect Ignored()=>new("LocalOculus",new LocalOculusOutcome(LocalOculusStatus.ClockIgnored,account,party));
        var channel=context.Snapshot.Get<LocalChannelState>();
        if(!enabled||!party.Current(account,channel)||command.RunId!=party.PartyId
            ||!LocalOculusStartRules.Due(party,_time.GetTimestamp(),_time.TimestampFrequency))return Ignored();
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        var durable=await store.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);token.ThrowIfCancellationRequested();
        if(durable.Selected?.Id!=account.Selected?.Id||durable.Selected?.Revision!=account.Selected?.Revision)
            throw new LocalEntryLeaseException();
        var mode=LocalOculusLayoutRules.Resolve(catalog,party);
        var previous=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        CommandEffect Failed(string? reason)=>new("LocalOculus",new LocalOculusOutcome(LocalOculusStatus.Failed,account,
            party with {Phase=LocalOculusPhase.Failed,ArmedAtTimestamp=0},true,reason)
            {ResetSelector=OwnsSelector(previous,account,party,channel)?LocalDungeonState.Empty:null});
        if(mode is null||mode.SourceHash!=party.SourceHash||account.Selected is not {} selected
            ||previous.Phase!=LocalDungeonPhase.Idle&&!OwnsSelector(previous,account,party,channel))
            return Failed("Oculus countdown no longer owns its prepared first entry");
        // No client C15/C16 is manufactured. This transient grant belongs only
        // to this internal command; COMMIT publishes the admitted Loading run.
        var selection=previous.Phase==LocalDungeonPhase.Idle
            ?new LocalDungeonState(context.SessionId,account.Epoch,selected.Id,LocalDungeonPhase.Selecting,
                OculusSelectorGate,[mode.Dungeon.Id],mode.Dungeon){RunId=party.PartyId,PartyMemberCount=checked((byte)party.Members.Length)}
            :previous;
        var effect=await Enter(new(mode.Dungeon.Id,true,0){Difficulty=4},context,account,token,selection);
        if(effect.Prepared is {} prepared)return new("LocalDungeon",Prepared:new CountdownPrepared(prepared,Failed));
        return effect.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Rejected} rejected
            ?Failed(rejected.Reason):effect;
    }

    private sealed class CountdownPrepared(IPreparedCommandEffect inner,Func<string?,CommandEffect> failed) : IPreparedCommandEffect
    {
        public CommandEffect Success=>inner.Success;
        public CommandEffect? Commit()
        {
            // Only a known rollback returns an effect. Unknown COMMIT keeps its
            // original exception and the existing owner retirement behavior.
            var result=inner.Commit();
            if(result?.Outcome is not LocalDungeonOutcome {Result:LocalDungeonStatus.Rejected} rejected)return result;
            var outcome=(LocalOculusOutcome)failed(rejected.Reason).Outcome!;
            // Failed COMMIT may publish no state. The connection clock follows
            // with a separate party-fenced cancellation under the serial owner.
            return new("LocalOculus",outcome with {Apply=false,ResetSelector=null});
        }
        public void Dispose()=>inner.Dispose();
    }
}
