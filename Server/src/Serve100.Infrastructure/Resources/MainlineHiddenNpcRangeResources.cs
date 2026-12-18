using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Same-client visibility statements were independently audited across the
// complete quest index. Any additional or changed relevant source fails closed.
internal static class MainlineHiddenNpcRangeResources
{
    private static readonly TimeSpan Timeout=TimeSpan.FromSeconds(1);
    internal const string RonHash="9F156DC4A87870DCEA801570E50BE7FF4513514EFD667E561D0CC7123410A6DF";
    internal const string GrandisHash="ACAEFB908BE7D1984E79F4CC8113629809C3829158E27903CC5315B4C52337A3";
    private static readonly ImmutableDictionary<ushort,string> RonSources=new Dictionary<ushort,string>
    {
        [6300]="A81FA241B1C5C5E571CAB49A72D68CCAC5CC55A5BF20C8496E62D39B3D707D46",
        [6302]="71103C9BF362E867CBDBC619CE5FEFD23A841E800524DFE6ADCF770FE0958B88"
    }.ToImmutableDictionary();
    private static readonly ImmutableDictionary<ushort,string> GrandisSources=new Dictionary<ushort,string>
    {
        [12160]="817FF039E6EEAA0A6ABAF897C199E2A6374C457102852563B3B8E21BE8A9A448",
        [12166]="F706780FE81BBB5A740B47B53388029187E6E254DC2ED915BC2F73A5D261DE75",
        [12303]="CA3219208C27EECFA95BFCA20AE84B9B56AF3E6DD57C62A7AB60540477105316",
        [12311]="9F7B9EE364294B9D8B6C26336CB7C0EB86EEE9F63DED4511174BA7555A386F3B",
        [12312]="752DD7BE8076E06FF798CADF7B1E5015D47317E0FAD62EBAFA6A816D43C0BAC7",
        [12315]="287878AC4493FF718E7DEEFFD3927292FA0EABEEB9956BAABC64858EF0B10980",
        [12323]="DF4BCECC7418E4BB027E455D865EA9FAA1FAAF2A3B6B45DF6CAB53BA6FE36931",
        [12384]="11031D74B61D9C1C4282D79E29FD05B990E8F8052C888E4E81987FB7B829410A",
        [12401]="8916F91F41592D182B0746DE0C0C5583E93B79544CA6316B4672389E2CF06470"
    }.ToImmutableDictionary();

    internal static string VisibilityHash(PvfResourceProvider resources,uint npc)
    {
        var expected=npc==100000091?RonSources:npc==100000374?GrandisSources
            :throw new InvalidDataException("Unconfirmed hidden NPC visibility target");
        var found=new Dictionary<ushort,string>();
        string number=npc.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach(var entry in resources.ReadIndex("quest",1024*1024).Entries)
        {
            string text=resources.ReadText(entry.Value,1024*1024);
            if(!text.Contains(number,StringComparison.Ordinal))continue;
            // A legacy direct-show declaration would be a different owner.
            if(LocalGameplayResourceText.Section(text,"visible npc")==number)
                throw new InvalidDataException("Hidden NPC has an unconfirmed legacy visibility source");
            var blocks=Regex.Matches(text,@"\[npc visibility\](.*?)\[/npc visibility\]",
                RegexOptions.Singleline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,Timeout);
            bool relevant=blocks.Any(block=>Regex.Matches(block.Groups[1].Value,@"\[npc\](.*?)\[/npc\]",
                    RegexOptions.Singleline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,Timeout)
                .Any(ids=>Regex.IsMatch(ids.Groups[1].Value,@"(?<!\d)"+number+@"(?!\d)",RegexOptions.CultureInvariant,Timeout)));
            if(!relevant)continue;
            if(entry.Key is <=0 or >=30000||!expected.TryGetValue((ushort)entry.Key,out string? hash)
                ||!resources.Probe(entry.Value).Sha256.Equals(hash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Hidden NPC visibility source differs from the confirmed quest snapshot");
            found.Add((ushort)entry.Key,hash);
        }
        return ValidateSources(npc,found);
    }

    internal static string ValidateSources(uint npc,IReadOnlyDictionary<ushort,string> found)
    {
        var expected=npc==100000091?RonSources:npc==100000374?GrandisSources
            :throw new InvalidDataException("Unconfirmed hidden NPC visibility target");
        if(found.Count!=expected.Count||expected.Any(row=>!found.TryGetValue(row.Key,out string? hash)
            ||!row.Value.Equals(hash,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Hidden NPC visibility sources are incomplete or changed");
        return Hash(string.Join("\n",found.OrderBy(row=>row.Key).Select(row=>$"{row.Key}:{row.Value}")));
    }

    internal static void ValidateHidden(string text,string npcText,string npcHash,uint npc)
    {
        string expected=npc==100000091?RonHash:npc==100000374?GrandisHash
            :throw new InvalidDataException("Unconfirmed hidden NPC script");
        var list=Regex.Match(text,@"\A\s*\[hidden npc\](?<ids>.*?)\[/hidden npc\]\s*\[npc visibility quest sequence\](?<sequence>.*?)\[/npc visibility quest sequence\]\s*\z",
            RegexOptions.Singleline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,Timeout);
        if(text.Length>1024*1024||npcText.Length>1024*1024||!list.Success)
            throw new InvalidDataException("Hidden NPC resource boundaries are unsupported");
        var ids=LocalGameplayResourceText.Integers(list.Groups["ids"].Value);
        var sequence=LocalGameplayResourceText.Integers(list.Groups["sequence"].Value);
        var sources=npc==100000091?RonSources:GrandisSources;
        if(!ids.Contains((int)npc)||ids.Any(id=>id<=0)||sequence.Length%3!=0
            ||sequence.Chunk(3).Any(row=>row[0] is <=0 or >=30000||row[1] is <=0 or >=30000||row[2] is <=0 or >255
                ||sources.ContainsKey((ushort)row[0])||sources.ContainsKey((ushort)row[1]))
            ||!expected.Equals(npcHash,StringComparison.OrdinalIgnoreCase)||string.IsNullOrWhiteSpace(npcText)
            ||Regex.IsMatch(npcText,@"^[ \t]*\[/?upgrade\]",RegexOptions.Multiline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,Timeout))
            throw new InvalidDataException("Hidden NPC defaults, sequence or NPC script differs from confirmed visibility");
    }

    internal static LocalQuestNpcRangeTarget FreezeGrandis(string town,string townHash,Func<string,(string Text,string Hash)> readMap)
    {
        if(town.Length>1024*1024)throw new InvalidDataException("Hidden NPC town exceeds parser budget");
        var areas=Regex.Matches(town,@"^[ \t]*\[area\]\s*(.*?)^[ \t]*\[/area\]",
            RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,Timeout)
            .Where(row=>Regex.IsMatch(row.Groups[1].Value,@"\A\s*3\s",RegexOptions.CultureInvariant,Timeout)).ToArray();
        if(areas.Length!=1)throw new InvalidDataException("Grandis requires unique town40 area3");
        var phases=LocalGameplayResourceText.Blocks(areas[0].Groups[1].Value,"phase");
        if(phases.Length!=1)throw new InvalidDataException("Grandis phase list is missing or repeated");
        var maps=Regex.Matches(phases[0],@"`([^`]+\.map)`",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,Timeout);
        if(maps.Count<3||!string.IsNullOrWhiteSpace(Regex.Replace(phases[0],@"`[^`]+\.map`","",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,Timeout)))
            throw new InvalidDataException("Grandis phase map references are malformed");
        var shifts=LocalGameplayResourceText.Blocks(town,"phase shift");
        if(shifts.Count(block=>Regex.IsMatch(block,@"\A\s*\[condition\]\s*`\[completed quest\]`\s+12301\s*\[phase Index\]\s*2\s*\z",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,Timeout))!=1)
            throw new InvalidDataException("Grandis requires confirmed completed12301 phase2");
        string path=LocalGameplayResourceText.Path(maps[2].Groups[1].Value,"map");
        var target=TownNpcPlacements.FreezeTarget($"[area]\n3 `{path}`\n[/area]\n",townHash,readMap,100000374,40,3);
        if(target.X!=515||target.Y!=102)throw new InvalidDataException("Grandis target moved outside the confirmed quest scene");
        return target;
    }
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
