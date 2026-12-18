using System.Text.RegularExpressions;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class AwakeningScriptResourceTests
{
    // These independent source hashes bind the terminal-policy evidence to the
    // matched PVF. They do not turn a client report into a server observation.
    internal static void ActualResources(PvfResourceProvider provider)
    {
        string mirrorHash = provider.Probe("Cinematic/Dungeon/KContents1/Room_For_Memory2/Room_For_Memory2.cmt").Sha256;
        bool timedMirrors = mirrorHash == "1E77BDC17B50499FAF4DEF8E4A362E78DB6D2E1B9CE9821CCFA55E948952DCCE";
        Check.True(timedMirrors || mirrorHash == "815AAF31A3900523B5BEDC4C3B58E97721E309554531C52A4679B26522509D2D");
        foreach(var (path,hash) in new (string,string)[]
        {
            ("Cinematic/Dungeon/KContents3/Siroco/Q_12301_100001118.cmt","0DE05E7C4654976C983083C967F0D359F9638A866F2FB3E46CA378941DDE1212"),
            ("Cinematic/Dungeon/KContents1/Room_For_Memory2/Room_For_Memory3.cmt","856B2C062E7F9C209119F7FB276DB75064A8900C40E709654B8A126BE7836874"),
            ("Map/KContents1/Room_For_Memory2/Action/Room_For_Memory3.act","9061DEF1C8687F28F6D7ADFF834B2E077509F0BA7BE46BBEE6EAB2D77E3F2309"),
            ("PassiveObject/KContents1/Room_For_Memory2/Mirror.obj","0310529B313CA742DE77474D455360C0429376CBBEF413BD58262BFF211F0D55"),
            ("PassiveObject/KContents1/Room_For_Memory2/Action/Cinematic.act","5F136651386F61212C17AE0E8D0F457403869BA5A0687A50AB7DDE81F7E93E02"),
            ("AICharacter/KContents1/Room_For_Memory2/blond_tyler/Action/Last.act","9A24C46CFDDBF61AD03D68AC3ADC17F06725DEB657684F0AFCD89F778D8268B5"),
            ("AICharacter/KContents1/Room_For_Memory2/odo/action/Last.act","9A24C46CFDDBF61AD03D68AC3ADC17F06725DEB657684F0AFCD89F778D8268B5"),
            ("AICharacter/KContents1/Room_For_Memory2/bihwarang/Action/Last.act","9A24C46CFDDBF61AD03D68AC3ADC17F06725DEB657684F0AFCD89F778D8268B5")
        })Check.Equal(hash,provider.Probe(path).Sha256);
        var dungeons=provider.ReadIndex("dungeon",1024*1024);var maps=provider.ReadIndex("map",1024*1024);
        var monsters=provider.ReadIndex("monster",1024*1024);var cinematics=provider.ReadIndex("cinematic",1024*1024);
        foreach(var (id,map,x,drops,quest) in new (uint,uint,byte,bool,ushort)[]{(100000194,100000355,1,true,6422),(100000325,100001118,0,false,12301)})
        {
            var definition=LocalDungeonCatalog.ParseDefinition(id,provider.ReadText(dungeons.Entries[id],1024*1024),
                key=>provider.ReadText(maps.Entries[key],1024*1024),code=>monsters.Entries.ContainsKey(code),0)!;
            var terminal=definition.Rooms.Single(room=>room.MapId==map);
            Check.Equal(x,terminal.X);Check.Equal((byte)0,terminal.Y);
            Check.True(terminal.Monsters[0] is {Code:107009972,Level:100,Type:3,Dummy:true});
            Check.Equal(drops,definition.DisableDrops);Check.True(!definition.DisableExperience);
            Check.True(definition.QuestConnections.SetEquals([quest]));
            if(quest==6422)
            {
                Check.True(terminal.MapAliases.Contains(100000442));
                Check.True(terminal.CinematicLayer is {MapId:100000442});
                Check.True(terminal.CinematicLayer!.Monsters.SequenceEqual(terminal.Monsters));
            }
            else Check.Equal(1,terminal.Monsters.Count(monster=>monster.BlocksRoom));
        }
        string routes=provider.ReadText(cinematics.Entries[13805],1024*1024);
        var branches=Regex.Matches(routes,@"(?m)^\[GROW CINEMATIC INDEX\]\s*(\d+)\s+(\d+)\s+(\d+)");
        Check.Equal(62,branches.Count);
        var checkedMovies = new HashSet<int>();
        var professions = new HashSet<(string,string)>();
        var replayIndexes = new HashSet<int>();
        int dialogueCount = timedMirrors ? CheckMirrorTiming(routes) : 0;
        foreach(Match branch in branches)
        {
            Check.True(professions.Add((branch.Groups[1].Value,branch.Groups[2].Value)));
            int id=int.Parse(branch.Groups[3].Value);var visited=new HashSet<int>();
            while(id!=13806)
            {
                Check.True(visited.Add(id)&&visited.Count<=2,"Awakening movie branch must terminate at the layer transition");
                string movie=provider.ReadText(cinematics.Entries[id],1024*1024);
                Check.True(!Regex.IsMatch(movie,@"(?m)^\[CREATE (?:APC|AI CHARACTER|MONSTER)\]"));
                if (timedMirrors && checkedMovies.Add(id))
                {
                    dialogueCount += CheckMirrorTiming(movie);
                    foreach (Match replay in Regex.Matches(movie, @"\[REPLAY INDEX\]\s*(\d+)"))
                        replayIndexes.Add(int.Parse(replay.Groups[1].Value));
                }
                var next=Regex.Matches(movie,@"(?m)^\[CINEMATIC INDEX\]\s*(\d+)");
                Check.Equal(1,next.Count);id=int.Parse(next[0].Groups[1].Value);
            }
        }
        if (timedMirrors)
        {
            Check.Equal(63, checkedMovies.Count);
            Check.Equal(69, dialogueCount);
            Check.True(replayIndexes.SetEquals(Enumerable.Range(1,36)));
        }
    }

    private static int CheckMirrorTiming(string movie)
    {
        var dialogues = Regex.Matches(movie, @"(?s)\[DIALOG\](.*?)\[/DIALOG\]");
        foreach (Match dialogue in dialogues)
            Check.True(Regex.IsMatch(dialogue.Value, @"\[TIME\]\s*[1-9]\d*\s*\[/DIALOG\]"));

        var scenes = Regex.Matches(movie, @"(?s)\[SCENE\](.*?)\[/SCENE\]");
        for (int i = 1; i < scenes.Count; ++i)
        {
            if (!scenes[i].Value.Contains("[BEFORE SCENE END]")) continue;
            string previous = scenes[i-1].Value;
            Check.True(!Regex.IsMatch(previous, @"\[(USE SKILL|USE APC ACTION|/DAMAGE)\]"));
            Check.True(!Regex.IsMatch(previous, @"\[SIT\][^\[]*\[NOW\]\s*\[HOLD TIME\]\s*\d+\s*\[LOOP COUNT\]\s*\d+\s*\[INFINITE MODE\]\s*1\b"));
        }
        return dialogues.Count;
    }
}
