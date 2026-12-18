using System.Collections.Immutable;
namespace Serve100.Game;

// Explicit implementation qualification, separate from the native mode enum.
public static class LocalRaidModeRules
{
    public static bool Supported(byte type,LocalRaidMode mode)=>type is 0 or 1 or 2 or 3 or 6 or 7&&mode==LocalRaidMode.Normal
        ||type is 2 or 3 or 6 or 7&&mode==LocalRaidMode.Guide
        ||type==6&&mode==LocalRaidMode.Hard;
    public static bool ValidRecruitRoles(LocalRaidMode mode,byte roles)=>mode switch
    {
        LocalRaidMode.Normal or LocalRaidMode.Hard=>roles is >=1 and <=7,
        LocalRaidMode.Guide=>roles<=7,
        _=>false
    };
    public static bool TryCreate(LocalRaidCreateCommand request,LocalRaidLobbyDefinition lobby,out LocalRaidMode mode)
    {
        if(request.RaidType!=lobby.RaidType||request.SingleSubtypeRaw!=0||request.SingleRaw>1||request.HardRaw>1
            ||request.SingleRaw==1&&request.HardRaw==1)
        {
            mode=LocalRaidMode.Normal;
            return false;
        }
        mode=request.SingleRaw==1?LocalRaidMode.Guide
            :request.HardRaw==1?LocalRaidMode.Hard
            :LocalRaidMode.Normal;
        if(LocalRaidLobbyRules.IsGuideChannel(lobby.ChannelType)&&mode!=LocalRaidMode.Guide)
            return false;
        if(!Supported(request.RaidType,mode)||!ValidRecruitRoles(mode,request.RecruitRoles))
            return false;
        return mode switch
        {
            LocalRaidMode.Normal=>true,
            LocalRaidMode.Guide=>lobby.HasSingleCost&&!lobby.SingleEntryCosts.IsDefaultOrEmpty,
            LocalRaidMode.Hard=>lobby.ChannelType==67&&!lobby.HardEntryCosts.IsDefaultOrEmpty,
            _=>false
        };
    }
    public static LocalRaidLobbyDefinition Lobby(LocalRaidLobbyDefinition source,LocalRaidMode mode)
        =>mode==LocalRaidMode.Normal&&!LocalRaidLobbyRules.IsGuideChannel(source.ChannelType)?source
            :source.RaidType is 2 or 3 or 6 or 7&&mode==LocalRaidMode.Guide
                &&source.HasSingleCost&&!source.SingleEntryCosts.IsDefaultOrEmpty
                ?source with {MinimumMembers=1,MaximumMembers=1,MaximumParties=1,NormalEntryCosts=source.SingleEntryCosts,
                    WaitingPoint=source.SingleWaitingPoint??source.WaitingPoint}
            :source.RaidType==6&&mode==LocalRaidMode.Hard&&!LocalRaidLobbyRules.IsGuideChannel(source.ChannelType)
                &&!source.HardEntryCosts.IsDefaultOrEmpty
                ?source with {NormalEntryCosts=source.HardEntryCosts,
                    MaximumParties=source.HardMaximumParties is >0 and <=10?(byte)source.HardMaximumParties:source.MaximumParties}
            :throw new InvalidDataException("No complete implemented source for this raid mode");
    // Explicit local route policy, frozen by the original owner seed. Native
    // SINGLE TYPE and SINGLE RAID TYPE supply the two branch meanings.
    public static int PreyGuideRoute(ulong seed)=>(int)(seed&1);
    public static int PreyTower(LocalRaidMode mode,int ordinal)=>mode==LocalRaidMode.Guide?291100388+ordinal:4993+ordinal;
    public static uint PreyBossMap(LocalRaidMode mode)=>mode==LocalRaidMode.Guide?292106342U:306001666U;
    public static uint PreyBoss(LocalRaidMode mode)=>mode==LocalRaidMode.Guide?291100397U:5003U;
}
