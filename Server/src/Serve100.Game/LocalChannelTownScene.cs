namespace Serve100.Game;

/// <summary>A frozen, session-owned lobby location; never the character's saved town.</summary>
public sealed record LocalChannelTownScene(Guid Owner,long Epoch,ushort CharacterId,LocalTownPoint Position)
{
    public LocalChannelKind Kind {get;init;}=LocalChannelKind.SpecialLobby;
    public ushort ChannelId {get;init;}=69;
    public long SelectionGeneration {get;init;}
    public bool RelaxedClient110Admission {get;init;}

    public static bool RequiresScene(CommandContext context)
        =>context.Snapshot.Get<LocalChannelState>() is {Kind:not LocalChannelKind.Town};

    public static LocalChannelTownScene? CaptureTown(CommandContext context,LocalAccountSnapshot account)
        =>CaptureTown(context.Snapshot,context.SessionId,account);

    public static LocalChannelTownScene? CaptureTown(SessionSnapshot snapshot,Guid sessionId,LocalAccountSnapshot account)
        =>CaptureTown(snapshot,sessionId,account,false);

    internal static LocalChannelTownScene? CaptureTown(SessionSnapshot snapshot,Guid sessionId,LocalAccountSnapshot account,bool campService)
    {
        var channel=snapshot.Get<LocalChannelState>();
        if(!LocalEntryRules.Owns(account,sessionId)||account.Selected is not {} character
            ||channel is not {Ready:true,PendingPlacement:false,Position:{} point})return null;
        ushort id=channel.Kind switch
        {
            LocalChannelKind.SpecialLobby=>channel.SpecialChannelId,
            LocalChannelKind.Oculus=>63,
            _=>LocalRaidLobbyRules.ChannelType(channel.Kind)
        };
        if(id==0)return null;
        var run=snapshot.Get<LocalDungeonState>();
        if(run is not null&&run.Owner==account.OwnerGuid&&run.Epoch==account.Epoch&&run.CharacterId==character.Id
                &&run.Phase!=LocalDungeonPhase.Idle
            ||snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||snapshot.Get<LocalFateState>()?.Current(account)==true
            ||snapshot.Get<LocalArcadeState>() is {Closed:false} arcade&&arcade.BelongsTo(account))return null;
        var raid=snapshot.Get<LocalRaidState>();
        if(raid?.Current(account,channel)==true&&raid.Phase is LocalRaidPhase.Preparing or LocalRaidPhase.Running)
        {
            // Only the repair/NPC purchase caller can opt in. A shared camp
            // is not a general town for inventory, trading or other features.
            if(!campService||raid is not {Phase:LocalRaidPhase.Running,RaidType:6 or 7,Mode:LocalRaidMode.Normal or LocalRaidMode.Hard}
                ||snapshot.Get<LocalRaidSharedPlayerProjection>() is not {Runtime:{Phase:LocalRaidSharedRuntimePhase.Running} runtime} view
                ||view.Identity.OwnerGuid!=sessionId||view.Identity.Uid!=character.Id||view.Identity.Epoch!=account.Epoch
                ||view.Identity.SelectionGeneration!=channel.SelectionGeneration||view.Raid?.RaidId!=raid.RaidId
                ||runtime.RaidId!=raid.RaidId||runtime.Stage.Scope.RaidType!=raid.RaidType
                ||!LocalRaidLobbyRules.SameArea(point,runtime.Reservation.Lobby.WaitingPoint)
                ||view.Run?.Members.Any(m=>m.Identity==view.Identity&&m.Life!=LocalRaidSharedMemberLife.Exited)==true
                ||LocalRaidSharedSettlementGate.Pending(runtime))return null;
        }
        var oculus=snapshot.Get<LocalOculusState>();
        if(oculus?.Current(account,channel)==true&&oculus.Phase is LocalOculusPhase.Starting or LocalOculusPhase.Running)return null;
        var scene=new LocalChannelTownScene(account.OwnerGuid,account.Epoch,character.Id,point)
            {Kind=channel.Kind,ChannelId=id,SelectionGeneration=channel.SelectionGeneration,RelaxedClient110Admission=channel.RelaxedClient110Admission};
        return scene.Matches(account)?scene:null;
    }

    public static bool ReadyTown(LocalAccountSnapshot account,LocalChannelTownScene? scene=null)
        =>scene is null?account.Phase==LocalEntryPhase.TownReady:scene.Matches(account);

    public bool IsClient110Scene=>RelaxedClient110Admission||LocalSpecialChannelRules.IsClient110(ChannelId);

    public static bool ReadyTownOrClient110Lobby(LocalAccountSnapshot account,LocalChannelTownScene? scene=null)
        =>account.Phase==LocalEntryPhase.TownReady||scene is {IsClient110Scene:true}&&scene.Matches(account);

    // Audited channel-area0 maps are Seria scenes except Town79 (Time/Space).
    // The current NPC catalog independently verifies placement and visibility.
    public bool IsSeriaRoom=>Position.Area==0&&Position.Town!=79;
    public string TownIdentity=>$"channel{ChannelId}:{Position.Town}:{Position.Area}:selection{SelectionGeneration}";

    public LocalCharacter TownCharacter(LocalAccountSnapshot account)
    {
        RequireTown(account);
        return account.Selected! with {Town=Position.Town,Area=Position.Area,X=Position.X,Y=Position.Y,Direction=Position.Direction};
    }

    public void RequireTown(LocalAccountSnapshot account)
    {
        if(!Matches(account))throw new InvalidDataException("Town item scene differs from its confirmed living channel owner");
    }

    private bool Matches(LocalAccountSnapshot account)
    {
        if(account.OwnerGuid!=Owner||account.Epoch!=Epoch||account.Selected is not {Gameplay.Initialized:true} character
            ||character.Id!=CharacterId||character.Gameplay.Progression.Hp==0||Position.Direction>7
            ||SelectionGeneration<0)return false;
        if(Kind==LocalChannelKind.SpecialLobby)
            return account.Phase==LocalEntryPhase.Selected&&LocalSpecialChannelRules.Find(ChannelId) is {} special
                &&Position.Town==special.Town&&special.AllowsArea(Position.Area)&&LocalSpecialChannelRules.Eligible(special,character,RelaxedClient110Admission);
        if(Kind==LocalChannelKind.Oculus)
            return account.Phase==LocalEntryPhase.TownReady&&ChannelId==63&&Position is {Town:81,Area:<=2}
                &&LocalOculusLobbyRules.Eligible(character,RelaxedClient110Admission);
        ushort expected=LocalRaidLobbyRules.ChannelType(Kind);
        var raid=Kind switch
        {
            LocalChannelKind.SirocoGuide=>LocalSpecialChannelRules.SirocoGuideChannel,
            LocalChannelKind.OzmaGuide=>LocalSpecialChannelRules.OzmaGuideChannel,
            _=>LocalSpecialChannelRules.Find(expected)
        };
        return account.Phase==LocalEntryPhase.TownReady&&expected!=0&&ChannelId==expected
            &&raid is not null&&Position.Town==raid.Town
            &&(Position.Area==0||Position.Area==raid.LobbyArea||Position.Area==(ushort)(raid.LobbyArea+1)
                ||Kind==LocalChannelKind.Fiendwar&&Position.Area is >=2 and <=31 or >=33 and <=43)
            &&LocalSpecialChannelRules.Eligible(raid,character,RelaxedClient110Admission);
    }
}

public partial interface ILocalAssetsStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareTownSceneGameplayChangeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalChannelTownScene scene,CancellationToken token)
        =>throw new NotSupportedException("Channel town use requires its frozen scene in the existing asset transaction");
}
