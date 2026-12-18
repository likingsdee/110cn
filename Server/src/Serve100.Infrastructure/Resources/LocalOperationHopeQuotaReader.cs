using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalOperationHopeQuotaReader
{
    internal static LocalOperationHopeQuota Read(PvfResourceProvider resources)
        =>Parse(resources.ReadText("etc/dungeonetc/dungeonincountinfo.etc",1024*1024));

    internal static LocalOperationHopeQuota Parse(string text)
    {
        ImmutableArray<int> Values(string tag)=>LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,tag));
        var resets=Values("special weekly reset day");
        if(resets.Length%2!=0)throw new InvalidDataException("Malformed special weekly reset table");
        var days=resets.Chunk(2).Where(pair=>pair[0]==LocalOperationHopeLayout.Dungeon).ToArray();
        if(days.Length!=1||days[0][1] is <0 or >6)throw new InvalidDataException("Missing or ambiguous Operation Hope reset day");
        var groups=Values("dungeon incount info");
        LocalOperationHopeQuota? quota=null;
        for(int at=0;at<groups.Length;)
        {
            if(groups.Length-at<2)throw new InvalidDataException("Missing dungeon entry group header");
            int kind=groups[at++],count=groups[at++];
            if(count<1||count>groups.Length-at-3)throw new InvalidDataException("Truncated dungeon entry group");
            var dungeons=groups.AsSpan(at,count);
            at+=count;
            int daily=groups[at++],reset=groups[at++],weekly=groups[at++];
            if(!dungeons.Contains((int)LocalOperationHopeLayout.Dungeon))continue;
            if(quota is not null||kind!=0||count!=1||reset!=0||daily is <1 or >255||weekly is <1 or >255)
                throw new InvalidDataException("Unsupported Operation Hope entry group");
            quota=new((byte)daily,(byte)weekly,(DayOfWeek)days[0][1]);
        }
        return quota??throw new InvalidDataException("Operation Hope entry group is absent");
    }
}
