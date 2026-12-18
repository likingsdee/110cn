namespace Serve100.Game;

/// <summary>Explicit type5 scope. Ordinary party capture and town permissions remain independent.</summary>
public static class LocalEvildomWarPartyRules
{
    public static bool Selection(SessionSnapshot snapshot,int channelId)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();var channel=snapshot.Get<LocalChannelState>();
        return snapshot.Active&&account is {Phase:LocalEntryPhase.Selected,Selected:{Gameplay.Initialized:true} character}
            &&LocalEntryRules.Owns(account,account.OwnerGuid)&&!LocalTutorialRules.Pending(character)
            &&channelId==54&&channel is {Kind:LocalChannelKind.SpecialLobby,Ready:true,Position:{Town:67,Area:1 or 2}}
            &&channel.SpecialChannelId==channelId&&character.Level>=95;
    }

    public static bool Ready(SessionSnapshot snapshot,int channelId)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();
        return Selection(snapshot,channelId)&&account!.Selected!.Gameplay.Progression.Hp>0
            &&snapshot.Get<LocalEvildomWarMemberState>()?.Current(account,snapshot.Get<LocalChannelState>())!=true
            &&snapshot.Get<LocalDungeonState>() is not {Phase:not LocalDungeonPhase.Idle}
            &&snapshot.Get<LocalTownRecovery>()?.Current(account)!=true
            &&snapshot.Get<LocalFateState>()?.Current(account)!=true
            &&!(snapshot.Get<LocalArcadeState>() is {Closed:false} arcade&&arcade.BelongsTo(account));
    }
}
