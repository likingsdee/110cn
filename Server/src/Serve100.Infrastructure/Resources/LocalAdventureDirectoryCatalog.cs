using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class LocalAdventureDirectoryCatalog
{
    public const string Path="etc/adventurersystem/adventurersystem2018.etc";
    private static readonly string[] Jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief",
        "at fighter","at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"];
    private static readonly string[] Jobs110=[..Jobs,"archer"];
    public static LocalAdventureDirectory Read(PvfResourceProvider provider,ILocalProgressionCatalog? progression=null)
    {
        int budget=provider.BudgetPolicy.MaxScriptBytes;
        string arad=provider.ReadText("aradadventure/aradadvinfo.evt",budget);
        string daily=CommerceResourceTexts.Section(CommerceResourceTexts.Block(arad,"adventure token reward"),"connect").Trim();
        if(!uint.TryParse(daily,out uint tokens)||tokens is 0 or >int.MaxValue)throw new InvalidDataException("Invalid Arad daily token award");
        return Parse(provider.ReadText(Path,budget),LocalAdventureChallengeResources.Read(provider),tokens,progression,provider.BudgetPolicy.IsClient110);
    }

    public static LocalAdventureDirectory Parse(string source,ImmutableArray<LocalAdventureChallenge> challenges=default,uint dailyTokens=0,ILocalProgressionCatalog? progression=null)
        =>Parse(source,challenges,dailyTokens,progression,isClient110:false);

    internal static LocalAdventureDirectory Parse(string source,ImmutableArray<LocalAdventureChallenge> challenges,uint dailyTokens,ILocalProgressionCatalog? progression,bool isClient110)
    {
        string list=CommerceResourceTexts.Block(source,"expert list");
        string[] jobs=isClient110?Jobs110:Jobs;
        int maxGroupId=isClient110?64:20;
        int collectingStart=int.MaxValue;
        if(isClient110)
        {
            string marker=CommerceResourceTexts.Section(list,"collecting mission start index").Trim();
            if(marker.Length!=0&&int.TryParse(marker,out int start)&&start>=0)collectingStart=start;
        }
        var professions=ImmutableDictionary.CreateBuilder<ushort,byte>();
        var groups=new HashSet<byte>();
        foreach(Match group in Regex.Matches(list,@"(?is)\[group\]\s*(\d+)\s+`[^`]+`(.*?)\[/group\]"))
        {
            byte id=byte.Parse(group.Groups[1].Value);
            if(id>=maxGroupId||!groups.Add(id))throw new InvalidDataException("Invalid adventure collection group");
            string body=group.Groups[2].Value;
            var entries=Regex.Matches(body,@"(?im)^\s*\[info\]\s*`\[([^\]]+)\]`\s+`([^`]+)`\s+(\d+)\s+");
            if(entries.Count is <1 or >5||entries.Count!=Regex.Matches(body,@"(?i)\[info\]").Count)
                throw new InvalidDataException("Incomplete adventure collection group");
            bool collectingMissionGroup=isClient110&&id>=collectingStart;
            foreach(Match row in entries)
            {
                int job=Array.IndexOf(jobs,row.Groups[1].Value);
                int branch=int.Parse(row.Groups[3].Value);
                if(job<0||branch is <1 or >5||row.Groups[2].Value!=(job is 9 or 10?"second realization":"second awakening")||
                    (!collectingMissionGroup&&!professions.TryAdd((ushort)(job<<8|branch),id)))
                    throw new InvalidDataException("Unsupported adventure collection profession");
            }
        }
        if(groups.Count==0||groups.Count!=Regex.Matches(list,@"(?i)\[group\]").Count)
            throw new InvalidDataException("Adventure profession groups are missing or truncated");
        return new(professions.ToImmutable(),progression){Challenges=challenges.IsDefault?[]:challenges,DailyAradTokens=dailyTokens};
    }
}
