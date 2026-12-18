using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

// Intact reward sources only. Target selection, reinforcement and random-box use
// remain with their own consumers; no use parameter becomes an instance attribute.
internal static class LocalPvfBattlePassRewardAcquisition
{
    private static readonly HashSet<string> Fields=new(StringComparer.Ordinal)
    {
        "name","explain","flavor text","grade","rarity","usable job","/usable job",
        "attach type","minimum level","icon","field image","stackable type","move wav",
        "expiration date","usable period","stack limit","cool time","action type","/action type",
        "action usable place","/action usable place","check usable itemlevel",
        "equipment amplify reinforcement ticket","equipment reinforcement ticket"
    };
    internal static bool Matches(GiftResourceScript script)
    {
        string type=script.Section("stackable type");
        bool ticket=type=="`[etc]` 1"&&script.Fields.Any(f=>f.Name is
            "equipment amplify reinforcement ticket" or "equipment reinforcement ticket");
        bool box=type=="`[legacy]` 0"&&script.Section("action type").StartsWith("`[rune random box]`",StringComparison.Ordinal);
        if(!ticket&&!box)return false;
        if(script.Fields.Any(f=>!Fields.Contains(f.Name))||script.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1))
            throw new InvalidDataException("Battle Pass reward has unsupported acquisition metadata");
        if(ticket)
        {
            var rows=script.Fields.Where(f=>f.Name is "equipment amplify reinforcement ticket" or "equipment reinforcement ticket").ToArray();
            if(rows.Length!=1||!Regex.IsMatch(rows[0].Value,@"^\d+\s+\d+\s+`fixed`\s+-1$",RegexOptions.CultureInvariant)
                ||script.Fields.Any(f=>f.Name=="action type"))
                throw new InvalidDataException("Battle Pass equipment-ticket source is incomplete");
            string levels=script.Section("check usable itemlevel");
            if(levels.Length!=0&&!Regex.IsMatch(levels,@"^\d+\s+\d+$",RegexOptions.CultureInvariant))
                throw new InvalidDataException("Battle Pass ticket use-level metadata is malformed");
        }
        else if(!Regex.IsMatch(script.Section("action type"),@"^`\[rune random box\]`\s+(0|2)\s+[1-9]\d*$",RegexOptions.CultureInvariant)
            ||script.Fields.Any(f=>f.Name is "equipment amplify reinforcement ticket" or "equipment reinforcement ticket"))
            throw new InvalidDataException("Battle Pass rune-box source is incomplete");
        return true;
    }
}
