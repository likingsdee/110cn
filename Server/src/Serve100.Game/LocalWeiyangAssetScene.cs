namespace Serve100.Game;

// A session-owned channel position, never a replacement for the saved town.
public sealed record LocalWeiyangAssetScene(Guid Owner,long Epoch,ushort CharacterId,LocalTownPoint Position)
{
    public ushort ChannelId { get; init; } = 69;
    public bool RelaxedClient110Admission { get; init; }

    public static LocalWeiyangAssetScene? Capture(CommandContext context,LocalAccountSnapshot account)
    {
        if(account.Phase!=LocalEntryPhase.Selected)
        {LocalEquipmentCraftRules.RequireTown(account);return null;}
        var channel=context.Snapshot.Get<LocalChannelState>();
        var run=context.Snapshot.Get<LocalDungeonState>();
        bool allowedChannel=channel is {Kind:LocalChannelKind.SpecialLobby,Ready:true,PendingPlacement:false,Position:not null}
            &&(channel.SpecialChannelId==69
                ||((channel.RelaxedClient110Admission||LocalSpecialChannelRules.IsClient110(channel.SpecialChannelId))
                    &&LocalSpecialChannelRules.Find(channel.SpecialChannelId) is not null));
        if(!LocalEntryRules.Owns(account,context.SessionId)
            ||!allowedChannel
            ||account.Selected is not {} character
            ||run is not null&&run.Owner==account.OwnerGuid&&run.Epoch==account.Epoch&&run.CharacterId==character.Id&&run.Phase!=LocalDungeonPhase.Idle
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true)
            throw new InvalidDataException("Weiyang assets require the confirmed channel69 lobby without an active run or recovery");
        var scene=new LocalWeiyangAssetScene(account.OwnerGuid,account.Epoch,character.Id,channel!.Position!)
            {ChannelId=channel.SpecialChannelId,RelaxedClient110Admission=channel.RelaxedClient110Admission};
        scene.Require(account);return scene;
    }

    public void Require(LocalAccountSnapshot account)
    {
        bool relaxed110=RelaxedClient110Admission||LocalSpecialChannelRules.IsClient110(ChannelId);
        var definition=LocalSpecialChannelRules.Find(ChannelId);
        bool validPoint=relaxed110
            ?definition is not null&&Position.Direction<=7&&Position.Town==definition.Town&&definition.AllowsArea(Position.Area)
            :ChannelId==69&&Position is {Town:126,Area:1 or 2,Direction:<=7};
        if(account.Phase!=LocalEntryPhase.Selected||account.OwnerGuid!=Owner||account.Epoch!=Epoch
            ||account.Selected is not {} character||character.Id!=CharacterId
            ||definition is null||!validPoint
            ||!LocalSpecialChannelRules.Eligible(definition,character,RelaxedClient110Admission)
            ||character.Gameplay.Progression.Hp==0)
            throw new InvalidDataException("Weiyang asset scene differs from its living selected owner and native lobby");
    }
}
