using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class LocalDungeonCinematicBindings
{
    private ImmutableArray<LocalDungeonCinematicDestroyRule> AventusTerminal(LocalDungeonRoom room)
    {
        var evidence=new List<string>();
        string Read(string path,bool map=false)
        {
            string text=map?resources.ReadDungeonMapText(path,Budget):resources.ReadText(path,Budget);
            evidence.Add(path);evidence.Add(Hash(text));return text;
        }
        static string Normalize(string text)=>Regex.Replace(text,@"\s+"," ",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2)).Trim();
        static void Require(bool valid,string source)
        {if(!valid)throw new InvalidDataException("Aventus quest12424 cinematic binding changed: "+source);}
        string Action(string path,string text,string expected)
        {
            var reference=All(text,@"^\[basic action\]\s*`([^`]+)`");
            Require(reference.Count==1&&reference[0].Groups[1].Value==expected,"action reference");
            return Read(path[..(path.LastIndexOf('/')+1)]+expected);
        }
        string basePath=_index.Entries[room.MapId],map=Read(basePath,true);
        Read(_index.Entries[room.CinematicLayer!.MapId],true);
        Require(Normalize(Action(basePath,map,"Action/100003323.act"))==
            "[TRIGGER] [ON START MAP] [DO BEHAVIOR] [ME] 0 [/TRIGGER] [BEHAVIOR] [CINEMATIC] 12973 [/BEHAVIOR]","opening action");
        var monsters=resources.ReadIndex("monster",Budget).Entries;
        foreach(var (code,movie) in new (uint,uint)[]{(109012976,12974),(109013004,12975)})
        {
            var death=All(Read(monsters[code]),@"^\[die cinematic\]\s*(\d+)\s*`([^`]+)`");
            Require(death.Count==1&&death[0].Groups[1].Value==movie.ToString()&&death[0].Groups[2].Value=="stay","battle death movie");
        }
        // These actors are invincible companions, never a source of kill rewards.
        foreach(uint code in new uint[]{109012883,109012884,109012887,109012888})
            Require(Read(monsters[code]).Contains("[non outline invincible]",StringComparison.Ordinal),"companion immunity");
        foreach(var (movie,mapId,x,y) in new (uint,uint,int,int)[]{(12974,100003323,137,208),(12975,100003348,1311,424)})
        {
            string text=Read(_movies.Entries[movie]);
            if(movie==12974)
                Require(All(text,@"\[ACTOR\]\s*\[TYPE\]\s*\[MONSTER\]\s*\[INDEX\]\s*5\s*\[POS\]\s*257\s+291\s*\[/ACTOR\]\s*\[DESTROY\]\s*\[IS SHOW DIE\]\s*1\s*\[IS REWARD\]\s*0\s*\[/DESTROY\]").Count==1,"early proxy destruction");
            var maps=All(text,@"^\[MAP\]\s*(\d+)");var changes=All(text,@"\[CHANGE MAP\]\s*(.*?)\[/CHANGE MAP\]");
            Require(maps.Count==1&&maps[0].Groups[1].Value==mapId.ToString()&&changes.Count==1
                &&Normalize(changes[0].Groups[1].Value)==$"[X MIN] {x} [X MAX] {x} [Y MIN] {y} [Y MAX] {y} [Z MIN] 0 [Z MAX] 0 [CHARACTER VIEW] 1","battle transition movie");
        }
        var passives=All(map,@"\[passive object\]\s*(.*?)\[/passive object\]");
        Require(passives.Count==1&&Regex.IsMatch(passives[0].Groups[1].Value,@"\b109080041\s+1311\s+424\s+0\b"),"return position trigger");
        // The native passive list contains unrelated empty entries. Resolve
        // only this exact unique reference, without accepting a malformed target.
        var passive=All(Read("list/passiveobject.lst"),@"(?:^|\s)109080041\s+`([^`]+)`");
        Require(passive.Count==1,"return passive object reference");
        string passivePath=passive[0].Groups[1].Value.Replace('\\','/');
        string trigger=Action(passivePath,Read(passivePath),"Action/Distance.act");
        Require(Normalize(trigger)=="[TRIGGER] [LIMIT] 1 [CHECK TIME] 100 [WHICH] [ALL CHARACTER TEAM] [CHECKUP] [DISTANCE] [<=] [2] [/CHECKUP] [DO BEHAVIOR] [ME] 0 [/TRIGGER] [BEHAVIOR] [CINEMATIC] 12976 [/BEHAVIOR]","return distance action");
        string final=Read(_movies.Entries[12976]);var finalMaps=All(final,@"^\[MAP\]\s*(\d+)");
        var groups=All(final,@"\[GROUP INFO\]((?:(?!\[/GROUP INFO\]).)*)\[/GROUP INFO\]\s*\[/ACTOR\]\s*\[DESTROY\]\s*\[IS SHOW DIE\]\s*0\s*\[IS REWARD\]\s*1\s*\[/DESTROY\]");
        Require(finalMaps.Count==1&&finalMaps[0].Groups[1].Value==room.MapId.ToString()&&groups.Count==1,"final movie destruction");
        var members=All(groups[0].Groups[1].Value,@"\[ACTOR\]\s*\[TYPE\]\s*\[MONSTER\]\s*\[INDEX\]\s*(\d+)");
        Require(members.Select(m=>int.Parse(m.Groups[1].Value)).Order().SequenceEqual(Enumerable.Range(0,7)),"final movie actors");
        string hash=Hash(string.Join('\n',evidence));
        // The boss already has a real death; proxy index5 can be cleaned earlier
        // by the native movie. Only the surviving companions and dummy are final.
        return new byte[]{1,2,3,4,6}.Select(index=>new LocalDungeonCinematicDestroyRule(index,12976,0,hash)).ToImmutableArray();
    }
}
