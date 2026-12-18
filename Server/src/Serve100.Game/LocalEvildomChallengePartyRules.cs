namespace Serve100.Game;

/// <summary>CN type66 has its own native town and ordinary wire party, separate from type54.</summary>
public static class LocalEvildomChallengePartyRules
{
    public static bool Selection(SessionSnapshot snapshot,int channelId)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();var channel=snapshot.Get<LocalChannelState>();
        return snapshot.Active&&account is {Phase:LocalEntryPhase.Selected,Selected:{Gameplay.Initialized:true} character}
            &&LocalEntryRules.Owns(account,account.OwnerGuid)&&!LocalTutorialRules.Pending(character)
            &&channelId==66&&channel is {Kind:LocalChannelKind.SpecialLobby,Ready:true,SpecialChannelId:66,Position:{Town:124,Area:1 or 2}}
            &&character.Level>=95;
    }
    public static bool Ready(SessionSnapshot snapshot,int channelId)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();
        return Selection(snapshot,channelId)&&account!.Selected!.Gameplay.Progression.Hp>0
            &&snapshot.Get<LocalDungeonState>() is not {Phase:not LocalDungeonPhase.Idle}
            &&snapshot.Get<LocalTownRecovery>()?.Current(account)!=true
            &&snapshot.Get<LocalFateState>()?.Current(account)!=true
            &&!(snapshot.Get<LocalArcadeState>() is {Closed:false} arcade&&arcade.BelongsTo(account));
    }
}
