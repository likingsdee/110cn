namespace Serve100.Game;

/// <summary>Scope for the existing party owner in the two resource-backed raid
/// lobbies. This grants topology authority, never admission or asset writes.</summary>
public static class LocalBlackExileLobbyRules
{
    internal static LocalChannelState Return(LocalChannelState channel,ushort character,LocalTownPoint destination)
        =>channel with {Position=destination,PendingPlacement=false,
            LastTransition=channel.Position is {} from&&!LocalTownRules.SameArea(from,destination)
                ?new(character,from,destination,false):null};

    public static async Task<LocalEntryOutcome?> ReturnDepartedAsync(LocalPartyWorld world,ILocalEntryStore store,
        LocalPartyIdentity identity,byte waiting,LocalTownPoint recruiting,CancellationToken token)
    {
        if(!identity.IsCurrent(false))return null;
        var reservations=new List<SessionReservation>();
        try
        {
            foreach(var session in new[]{world.Owner,identity.Session}.OrderBy(s=>s.Id))
                reservations.Add(await session.ReserveAsync(token));
            var snapshot=reservations.Single(r=>r.Session==identity.Session).Snapshot;
            var parties=reservations.Single(r=>r.Session==world.Owner).Snapshot.Get<LocalPartyWorldState>();
            if(!identity.IsCurrent(false)||parties is null||parties.For(identity) is not null
                ||snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
                ||snapshot.Get<LocalAccountSnapshot>() is not {} account
                ||snapshot.Get<LocalChannelState>() is not {Position:{} current} channel
                ||!Qualified(account,channel)||current.Town!=recruiting.Town||current.Area!=waiting)return null;
            await store.ValidateLocalCharacterAsync(account,token);
            var outcome=new LocalEntryOutcome(LocalEntryStatus.SpecialLobbyAreaChanged,account)
                {Channel=Return(channel,identity.Character,recruiting)};
            var effects=reservations.Select(r=>new CommandEffect("LocalRaidLobby",r.Session==identity.Session?outcome:null)).ToArray();
            return SessionCoordination.TryCommit(reservations,effects,()=>true,token) is null?null:outcome;
        }
        catch(LocalEntryLeaseException){identity.Session.Cancel();return null;}
        catch(OperationCanceledException) when(!token.IsCancellationRequested&&!identity.Session.Snapshot.Active){return null;}
        finally{foreach(var reservation in reservations)await reservation.DisposeAsync();}
    }

    public static bool Qualified(LocalAccountSnapshot account,LocalChannelState? channel)
        =>account is {Phase:LocalEntryPhase.Selected,Selected:{} character}
            &&channel is {Kind:LocalChannelKind.SpecialLobby,SpecialChannelId:72 or 73,Ready:true,PendingPlacement:false,Position:{} point}
            &&LocalSpecialChannelRules.Find(channel.SpecialChannelId) is {} definition
            &&LocalSpecialChannelRules.Eligible(definition,character,channel.RelaxedClient110Admission)
            &&point.Town==definition.Town&&point.Area is 0 or 1 or 2;
}
