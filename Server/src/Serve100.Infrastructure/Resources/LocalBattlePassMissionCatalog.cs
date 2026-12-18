using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class LocalBattlePassMissionCatalog
{
    public static LocalBattlePassDefinition Apply(LocalBattlePassDefinition definition,string text,bool isClient110=false)
    {
        var missions=ImmutableDictionary.CreateBuilder<int,LocalBattlePassMissionDefinition>();
        foreach(Match block in Regex.Matches(text,@"(?s)\[mission\]\s*(.*?)\[/mission\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
        {
            // A title can contain digits, so numeric scraping would corrupt the six-field tuple.
            var tuple=Regex.Match(block.Groups[1].Value,@"^\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`([^`]*)`\s+(-?\d+)\s*$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            if(!tuple.Success)throw new InvalidDataException("Invalid Battle Pass mission tuple");
            int Number(int field)=>int.Parse(tuple.Groups[field].Value,CultureInfo.InvariantCulture);
            var mission=new LocalBattlePassMissionDefinition(Number(1),Number(2),Number(3),Number(4),tuple.Groups[5].Value,Number(6));
            if(mission.Id is <1 or >ushort.MaxValue||mission.Target<=0||mission.Experience<=0||mission.Parameter< -1
                ||string.IsNullOrWhiteSpace(mission.Title)||!missions.TryAdd(mission.Id,mission))
                throw new InvalidDataException("Invalid or duplicate Battle Pass mission definition");
        }
        int Scalar(string key)
        {
            var field=CommerceResourceTexts.Section(text,key).Trim();
            if(!int.TryParse(field,NumberStyles.None,CultureInfo.InvariantCulture,out int value)||value<=0)
                throw new InvalidDataException("Invalid Battle Pass mission scalar: "+key);
            return value;
        }
        int multiplier=Scalar("golden mission exp ratio");
        bool hasRepeat=isClient110&&text.Contains("[repeat mission]",StringComparison.Ordinal)&&!text.Contains("[weekly mission]",StringComparison.Ordinal);
        int dailyWidth=hasRepeat?3:6;
        int weeklyWidth=hasRepeat?13:6;
        int seasonWidth=hasRepeat?10:30;
        int weeklyLimit;
        if(hasRepeat&&!text.Contains("[weekly mission reward limit]",StringComparison.Ordinal))
        {
            weeklyLimit=weeklyWidth;
        }
        else
        {
            weeklyLimit=Scalar("weekly mission reward limit");
            if(weeklyLimit>weeklyWidth)throw new InvalidDataException("Battle Pass weekly claim limit exceeds selected missions");
        }
        ImmutableArray<int> Ids(string key)
        {
            var values=CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,key));
            if(values.Any(v=>v<=0||v>ushort.MaxValue||v!=Math.Truncate(v)))throw new InvalidDataException("Invalid Battle Pass mission IDs: "+key);
            return values.Select(v=>(int)v).ToImmutableArray();
        }
        ImmutableArray<ImmutableArray<int>> Groups(string key,int width)
        {
            var ids=Ids(key);if(ids.IsEmpty||ids.Length%width!=0)throw new InvalidDataException("Incomplete Battle Pass mission combination: "+key);
            return ids.Chunk(width).Select(row=>row.ToImmutableArray()).ToImmutableArray();
        }
        // Raw rows are retained. Selection of one complete valid row is a user-approved local rule;
        // malformed/duplicate-ID rows are never silently rewritten into a different combination.
        return definition with
        {
            Missions=missions.ToImmutable(),
            GoldenMissionExpRatio=multiplier,
            WeeklyMissionRewardLimit=weeklyLimit,
            DailyMissionCount=dailyWidth,
            WeeklyMissionCount=weeklyWidth,
            SeasonMissionCount=seasonWidth,
            DailyMissionRows=Groups("daily mission",dailyWidth),
            WeeklyMissionRows=Groups(hasRepeat?"repeat mission":"weekly mission",weeklyWidth),
            SeasonMissionIds=Ids("season mission")
        };
    }
}
