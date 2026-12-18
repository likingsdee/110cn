using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalAdventureChallengeResources
{
    private const string Root="etc/adventurersystem/";
    private const string Conditions=Root+"challengemission/";
    private static readonly Regex DisplayRow=new(@"\G\s*(\d+)\s+(\d+)\s+([1-4])\s+`[^`]*`\s+(\d+)\s+`[^`]*`\s+\d+\s+\d+\s+[01](?=\s|$)");
    private static readonly Regex IndexRow=new(@"\G\s*(\d+)\s+`([A-Za-z0-9_/.-]+\.chl)`");
    private static readonly Regex SimpleGoal=new(@"\A\s*\[condition type\]\s*`\[(adventure level|create character)\]`\s*\[main condition\]\s*(\d+)\s*\[/condition type\](?:\s*\[reward data\]\s*\[/reward data\])+\s*\z");

    public static ImmutableArray<LocalAdventureChallenge> Read(PvfResourceProvider provider)
    {
        var display=CommerceResourceTexts.Block(provider.ReadText(Root+"adventurechallenge.etc",1024*1024),"challenge list").Trim();
        var index=provider.ReadText(Conditions+"challenge.lst",1024*1024).Trim();
        var goals=new Dictionary<ushort,(string Kind,uint Target)>();
        foreach(var row in Rows(index,IndexRow))
        {
            var path=row.Groups[2].Value;
            if(path.Split('/').Any(part=>part is "" or "." or ".."))throw new InvalidDataException("Invalid adventure challenge path");
            var match=SimpleGoal.Match(provider.ReadText(Conditions+path,65536));
            uint target=match.Success?uint.Parse(match.Groups[2].Value):0;
            if((match.Success&&target==0)||!goals.TryAdd(ushort.Parse(row.Groups[1].Value),(match.Groups[1].Value,target)))
                throw new InvalidDataException("Invalid adventure challenge condition");
        }
        var result=ImmutableArray.CreateBuilder<LocalAdventureChallenge>();
        foreach(var row in Rows(display,DisplayRow))
        {
            ushort id=ushort.Parse(row.Groups[1].Value),category=ushort.Parse(row.Groups[2].Value);
            if(id==0||category==0||!goals.Remove(id,out var goal))throw new InvalidDataException("Unmatched adventure challenge");
            // The four 1002 descriptions specify owning level-100 characters in this region.
            bool rosterGoal=category==1002&&id is >=5 and <=8&&goal.Kind=="create character"&&goal.Target==uint.Parse(row.Groups[4].Value);
            result.Add(new(id,category,byte.Parse(row.Groups[3].Value),goal.Kind=="adventure level"?goal.Target:null)
                {RequiredMaxLevelCharacters=rosterGoal?goal.Target:null});
        }
        if(result.Count==0||goals.Count!=0)throw new InvalidDataException("Incomplete adventure challenge catalog");
        return [..result.OrderBy(row=>row.Id)];
    }

    private static IEnumerable<Match> Rows(string text,Regex pattern)
    {
        for(int at=0;at<text.Length;)
        {
            var row=pattern.Match(text,at);
            if(!row.Success)throw new InvalidDataException("Invalid adventure challenge catalog row");
            yield return row;
            at+=row.Length;
        }
    }
}
