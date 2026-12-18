namespace Serve100.Game;

// A command-local scene proof. It never replaces the durable character position.
public sealed record LocalChallengeShopScene
{
    public Guid Owner {get;}
    public long Epoch {get;}
    public ushort CharacterId {get;}
    public long SelectionGeneration {get;}
    public LocalTownPoint Position {get;}
    public bool RelaxedClient110Admission {get;}
    internal LocalChallengeShopScene(LocalAccountSnapshot account,LocalChannelState channel)
    {Owner=account.OwnerGuid;Epoch=account.Epoch;CharacterId=account.Selected!.Id;SelectionGeneration=channel.SelectionGeneration;Position=channel.Position!;RelaxedClient110Admission=channel.RelaxedClient110Admission;}
    internal string ReplayScene=>$"challenge-shop:{Owner:N}:{Epoch}:{CharacterId}:{SelectionGeneration}:{Position.Town}:{Position.Area}";
}

public static class LocalChallengeShopRules
{
    public const uint Npc=400001110,Shop=400000102;
    public static bool IsProduct(LocalNpcBuyCommand request)=>request is {Npc:Npc,Shop:Shop,Template:490014135 or 490014136};

    internal static LocalChallengeShopScene? Scene(LocalAccountSnapshot account,LocalChannelState? channel,
        LocalDungeonState? dungeon,LocalTownRecovery? recovery)
        =>account is {Phase:LocalEntryPhase.Selected,Selected:{Gameplay.Initialized:true} character}
            &&character.Gameplay.Progression.Hp>0&&channel is {Kind:LocalChannelKind.SpecialLobby,SpecialChannelId:66,
                Ready:true,PendingPlacement:false,SelectionGeneration:>0,Position:{Town:124,Area:1,Direction:<=7}}
            &&LocalSpecialChannelRules.CanProjectAssets(account,channel)
            &&(dungeon is null||dungeon.Phase==LocalDungeonPhase.Idle)&&recovery?.Current(account)!=true
            ?new(account,channel):null;

    internal static LocalCharacter Buyer(LocalAccountSnapshot account,LocalChallengeShopScene scene)
    {
        if(scene.Owner==Guid.Empty||scene.Owner!=account.OwnerGuid||scene.Epoch!=account.Epoch
            ||scene.CharacterId!=account.Selected?.Id||scene.SelectionGeneration<=0
            ||scene.Position is not {Town:124,Area:1,Direction:<=7}
            ||account is not {Phase:LocalEntryPhase.Selected,Selected:{Gameplay.Initialized:true} character}
            ||character.Gameplay.Progression.Hp==0
            ||LocalSpecialChannelRules.Find(66) is not {} channel||channel.Town!=124||!LocalSpecialChannelRules.Eligible(channel,character,scene.RelaxedClient110Admission))
            throw new InvalidDataException("Challenge shop proof does not match its admitted owner and lobby");
        return character with {Town=scene.Position.Town,Area=scene.Position.Area,X=scene.Position.X,Y=scene.Position.Y,Direction=scene.Position.Direction};
    }
}
