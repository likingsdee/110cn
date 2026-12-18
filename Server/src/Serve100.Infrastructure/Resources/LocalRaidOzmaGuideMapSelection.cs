using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Immutable parser input, not authority to create a room or mutate a run.
public sealed record LocalRaidRoomMapSelection(LocalRaidMode Mode,uint Dungeon,byte X,byte Y,
    ImmutableArray<uint> Candidates,uint Selected,string Policy,string SourceIdentity,string DungeonTextSha256,string MapTextSha256)
{
    public string Identity=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',
        new[]{Policy,((int)Mode).ToString(CultureInfo.InvariantCulture),Dungeon.ToString(CultureInfo.InvariantCulture),
            X.ToString(CultureInfo.InvariantCulture),Y.ToString(CultureInfo.InvariantCulture),
            string.Join(',',Candidates),Selected.ToString(CultureInfo.InvariantCulture),SourceIdentity,DungeonTextSha256,MapTextSha256}))));
}

public static class LocalRaidOzmaGuideMapSelection
{
    public const string Policy=LocalRaidOzmaModeRules.GuideMapPolicy;
    private static readonly uint[] ExpectedCandidates=[400004357,400004360];
    public static LocalRaidRoomMapSelection? Prepare(StageProgram program,uint dungeon,string text,Func<uint,string> readMap)
    {
        if(program.RaidType!=7||program.Mode!=LocalRaidMode.Guide||dungeon!=400001553)return null;
        var stage=program.Stages.SingleOrDefault(row=>row.WireIndex==0);
        if(stage is null||!stage.Dungeons.Any(row=>row.Id.Value==dungeon)
            ||!stage.Rules.Any(rule=>rule.EventFilter is StageBossKilledEvent {Monster:109012560} killed
                &&killed.Source.ResourcePath==program.Source.RulePath&&rule.Source.ResourcePath==program.Source.RulePath))
            throw new InvalidDataException("Guide map choice requires its same-source stage and ON KILL BOSS target");
        var selection=new LocalRaidRoomMapSelection(program.Mode,dungeon,2,0,ExpectedCandidates.ToImmutableArray(),400004360,
            Policy,StageRuntimeKernel.SourceIdentity(program),Hash(text),Hash(readMap(400004360)));
        Validate(7,dungeon,program.Mode,text,selection);
        string map=readMap(selection.Selected);
        var blocks=Rows(map,@"^\[monster\]\s*(.*?)^\[/monster\]\s*$",RegexOptions.Singleline);
        if(blocks.Count!=1||!Regex.IsMatch(blocks[0].Groups[1].Value,
            @"\A\s*109012560\s+\d+\s+-?\d+\s+-?\d+\s+-?\d+\s+-?\d+\s+1\s+1\s+`\[fixed\]`\s+`\[dummy\]`\s+`\[boss\]`\s*\z",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
            throw new InvalidDataException("Guide selected map must retain its declared static dummy boss");
        return selection;
    }
    internal static void Validate(byte raidType,uint dungeon,LocalRaidMode mode,string text,LocalRaidRoomMapSelection selection)
    {
        if(raidType!=7||mode!=LocalRaidMode.Guide||selection.Mode!=mode||dungeon!=400001553||selection.Dungeon!=dungeon
            ||selection.X!=2||selection.Y!=0||selection.Selected!=400004360||selection.Policy!=Policy
            ||selection.Candidates.IsDefault||!selection.Candidates.SequenceEqual(ExpectedCandidates)
            ||!IsHash(selection.SourceIdentity)||!IsHash(selection.MapTextSha256)||selection.DungeonTextSha256!=Hash(text)
            ||text.Length>1024*1024||Rows(text,@"^\[maze info\]\s*$").Count!=1)
            throw new InvalidDataException("Guide map selection scope or original source differs");
        var blocks=Rows(text,@"^\[map specification\]\s*(.*?)^\[/map specification\]\s*$",RegexOptions.Singleline);
        if(blocks.Count!=1)throw new InvalidDataException("Guide choice requires one complete map declaration");
        var candidates=Rows(blocks[0].Groups[1].Value,@"`(map|boss|layered)`\s+(\d+)\s+(\d+)\s+(\d+)")
            .Cast<Match>().Where(row=>row.Groups[2].Value=="2"&&row.Groups[3].Value=="0").ToArray();
        if(candidates.Length!=2||candidates.Any(row=>row.Groups[1].Value!="map")
            ||!candidates.Select(row=>uint.Parse(row.Groups[4].Value,CultureInfo.InvariantCulture)).SequenceEqual(ExpectedCandidates))
            throw new InvalidDataException("Guide selected cell must preserve both real map candidates in source order");
    }
    internal static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static bool IsHash(string value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    private static MatchCollection Rows(string text,string expression,RegexOptions extra=RegexOptions.None)
        =>Regex.Matches(text,expression,RegexOptions.Multiline|RegexOptions.CultureInvariant|extra,TimeSpan.FromSeconds(1));
}
