using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalPartyAuthorityCommand : SessionCommand
{
    public byte SemiRaidType {get;init;}
    public bool EvildomChallenge {get;init;}
}
public sealed record LocalPartyAuthorityOutcome(bool Accepted,LocalAccountSnapshot Account,string? Reason=null) : IModuleOutcome
{
    public string Status=>Accepted?"Authorized":"Rejected";
    public ImmutableArray<IModuleState> StateChanges=>[];
}

// Player identity is authorized on its existing owner before submitting a
// topology command to the shared party owner. This never changes player data.
public static class LocalPartyAuthority
{
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalEntryStore store,CommandContext context,CancellationToken token)
        =>await ExecuteAsync(store,new LocalPartyAuthorityCommand(),context,token);

    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalEntryStore store,LocalPartyAuthorityCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        if(account.Selected is null)await store.ValidateLocalOwnerAsync(account,token);
        else await store.ValidateLocalCharacterAsync(account,token);
        token.ThrowIfCancellationRequested();
        bool ready=command is {SemiRaidType:5,EvildomChallenge:false}
            ?LocalEvildomWarPartyRules.Ready(context.Snapshot,54)
            :command is {SemiRaidType:0,EvildomChallenge:true}?LocalEvildomChallengePartyRules.Ready(context.Snapshot,66)
            :command is {SemiRaidType:0,EvildomChallenge:false}&&Ready(context.Snapshot);
        return new("LocalPartyAuthority",new LocalPartyAuthorityOutcome(ready,account,
            ready?null:"Party requests require the current character in a ready ordinary town"));
    }

    public static bool Ready(SessionSnapshot snapshot)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();
        if(!snapshot.Active||account is null)return false;
        var channel=snapshot.Get<LocalChannelState>();
        bool ready=account.Selected is not null&&(account.Phase==LocalEntryPhase.TownReady&&channel is {Kind:LocalChannelKind.Town}
                ||LocalBlackExileLobbyRules.Qualified(account,channel)||LocalWeiyangEntryScene.PartyLobby(account,channel)
                ||LocalSpecialChannelRules.IsClient110PartyLobby(account,channel))
            &&snapshot.Get<LocalDungeonState>() is not {Phase:not LocalDungeonPhase.Idle}
            &&snapshot.Get<LocalTownRecovery>()?.Current(account)!=true
            &&snapshot.Get<LocalFateState>()?.Current(account)!=true
            &&!(snapshot.Get<LocalArcadeState>() is {Closed:false} arcade&&arcade.BelongsTo(account));
        return ready;
    }
}
