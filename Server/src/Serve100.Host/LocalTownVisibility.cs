using System.Collections.Frozen;
using Serve100.Game;

namespace Serve100.Host;

internal static class LocalTownVisibility
{
    internal static FrozenSet<int> RaidChannelIds { get; } =
        LocalChannelCatalog.PublishedLobbies(includeSpecialLobbies: false, includeRaids: true)
            .Select(channel => (int)channel.Id).ToFrozenSet();

    internal static bool IndexedRaidChannel(int channelId) => RaidChannelIds.Contains(channelId);

    // Empty denotes the public recruitment area. A private area without a current raid has no audience.
    internal static Guid? RaidAudience(SessionSnapshot snapshot,LocalAccountSnapshot account,LocalChannelState channel,int channelId)
    {
        if(channel.PendingPlacement||channel.SelectionGeneration<=0||channel.Position is not {} point
            ||(channelId,channel.Kind,point.Town,point.Area) is not
                ((LocalChannelCatalog.AntonId,LocalChannelKind.Anton,19,1 or 2)
                or (LocalChannelCatalog.LukeId,LocalChannelKind.Luke,32,3 or 4)
                or (LocalChannelCatalog.FiendwarId,LocalChannelKind.Fiendwar,57,1)
                or (LocalChannelCatalog.FiendwarId,LocalChannelKind.Fiendwar,57,>=2 and <=31 or >=33 and <=43)
                or (LocalChannelCatalog.PreyId,LocalChannelKind.Prey,59,>=1 and <=5)
                or (LocalChannelCatalog.SirocoId,LocalChannelKind.Siroco,83,1 or 2)
                or (LocalChannelCatalog.SirocoGuideId,LocalChannelKind.SirocoGuide,83,1 or 2)
                or (LocalChannelCatalog.OzmaId,LocalChannelKind.Ozma,98,1 or 2)
                or (LocalChannelCatalog.OzmaGuideId,LocalChannelKind.OzmaGuide,98,1 or 2)))
            return null;
        if(point.Area==(channel.Kind==LocalChannelKind.Luke?3:1))return Guid.Empty;
        var raid=snapshot.Get<LocalRaidState>();
        return raid is not null&&raid.Current(account,channel)&&raid.Members.Contains(account.Selected!.Id)?raid.RaidId:null;
    }

    // Seria uses one resource area for each character's private room. Matching
    // map coordinates alone must not create a shared player audience there.
    internal static bool SharedArea(LocalTownPoint left,LocalTownPoint right)
        =>SharedArea(left.Town,left.Area,right.Town,right.Area);
    internal static bool PrivateRoom(ushort town,ushort area)=>town==38&&area==1;
    internal static bool SharedArea(ushort leftTown,ushort leftArea,ushort rightTown,ushort rightArea)
        =>!PrivateRoom(leftTown,leftArea)&&leftTown==rightTown&&leftArea==rightArea;
}
