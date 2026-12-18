using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class EndingCinematicResourceTests
{
    internal static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual ending resources bind eight clear targets and one entry without changing actor provenance",Actual);
    }

    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var dungeons=resources.ReadIndex("dungeon",1048576).Entries;
        var maps=resources.ReadIndex("map",1048576).Entries;
        var monsters=resources.ReadIndex("monster",1048576).Entries;
        var companions=resources.ReadIndex("aicharacter",1048576).Entries;
        var types=new LocalMonsterObjectTypes(resources,monsters);
        var bindings=new LocalDungeonCinematicBindings(resources);
        string Read(string path,bool map)=>map?resources.ReadDungeonMapText(path,1048576):resources.ReadText(path,1048576);
        LocalDungeonDefinition Parse(uint dungeon,byte maze)=>LocalDungeonCatalog.ParseDefinition(dungeon,
            resources.ReadText(dungeons[dungeon],1048576),id=>Read(maps[id],true),id=>monsters.ContainsKey(id),
            maze,true,id=>companions.ContainsKey(id),types.Lookup)!;
        foreach(var (quest,dungeon,maze,baseMap,target,movie) in new (ushort,uint,byte,uint,uint,uint)[]
        {
            (7996,291100317,9,292105261,292105275,3006),
            (6032,291100319,10,59913,59914,0),
            (6305,9610,0,655507,655508,4110),
            (12109,291100422,2,292106643,100000445,4622),
            (12307,100000326,4,100001167,100001168,13454),
            (12319,100000336,4,100001302,100001303,13952),
            (12391,100000623,0,100002318,100002319,12940),
            (12401,100000629,0,100002508,100002509,12941),
            (12421,100002482,0,100003309,100003347,12969)
        })
        {
            var raw=Parse(dungeon,maze);var before=raw.Rooms.Single(r=>r.MapId==baseMap);
            var bound=bindings.Bind(raw);var after=bound.Rooms.Single(r=>r.MapId==baseMap);
            var proof=quest==12421?after.CinematicEntry:after.CinematicClear;
            Check.True(proof is not null,$"Missing reviewed ending {quest}");
            Check.Equal(target,proof!.MapId);Check.Equal(movie,proof.Movie);
            Check.True(proof.Hash.Length==64&&proof.Hash.All(Uri.IsHexDigit));
            Check.True(raw.ResourceHash!=bound.ResourceHash);
            Check.True(after.MapAliases.SetEquals(before.MapAliases));
            if(quest==7996)
            {
                Check.True(before.Monsters[10].BlocksRoom&&!after.Monsters[10].BlocksRoom,
                    "The ACT counts only the nine hostile guards; invisible actor10 is not a required kill");
                Check.True(after.Monsters.SetItem(10,after.Monsters[10] with {BlocksRoom=true}).SequenceEqual(before.Monsters));
            }
            else Check.True(after.Monsters.SequenceEqual(before.Monsters));
            Check.True(after.CinematicLayer!.Monsters.SequenceEqual(before.CinematicLayer!.Monsters));
            Check.True(after.Companions.SequenceEqual(before.Companions));
            Check.True(after.CinematicLayer.Companions.SequenceEqual(before.CinematicLayer.Companions));
            foreach(var room in raw.Rooms)
            {
                var oldRun=Run(raw,room);var newRun=Run(bound,bound.Rooms.Single(r=>r.X==room.X&&r.Y==room.Y));
                Check.Equal(LocalDungeonNavigation.ActorBase(oldRun),LocalDungeonNavigation.ActorBase(newRun));
                Check.Equal(LocalDungeonNavigation.SceneActorBase(oldRun with {InCinematicLayer=true}),
                    LocalDungeonNavigation.SceneActorBase(newRun with {InCinematicLayer=true}));
            }
            if(quest==12421)
            {
                Check.True(after.CinematicClear is null&&after.CinematicDestroys.IsEmpty);
                Check.True(after.Monsters.Any(m=>m.BlocksRoom));
                Check.True(after.CinematicLayer.Monsters[1].BlocksRoom);
                Check.True(after.CinematicLayer.CinematicDestroys.Select(r=>r.Index).SequenceEqual(new byte[]{0,1}));
                Check.True(after.CinematicLayer.CinematicDestroys.All(r=>r.Movie==12998&&r.TriggerIndex is null&&r.Hash==proof.Hash));
            }
            else
            {
                Check.True(after.CinematicEntry is null);
                // In particular 7996's POS selector is not fabricated into a
                // layer monster death rule, and movie0 is not a C39 authority.
                Check.True(after.CinematicLayer.CinematicDestroys.IsEmpty);
            }
            // An edited resource or unrecognized parsed shape must fail closed.
            var rejected=LocalDungeonCinematicBindings.BindEndingSource(raw,(path,map)=>Read(path,map)+"\n");
            Check.True(rejected.Rooms.All(r=>r.CinematicClear is null&&r.CinematicEntry is null));
            Check.Equal(raw.ResourceHash,rejected.ResourceHash);
            var altered=before with {Gates=(byte)(before.Gates^1)};
            var changed=raw with {Rooms=raw.Rooms.Select(r=>r.MapId==baseMap?altered:r).ToImmutableArray(),
                Start=raw.Start.MapId==baseMap?altered:raw.Start};
            Check.True(LocalDungeonCinematicBindings.BindEndingSource(changed,Read).Rooms.All(r=>r.CinematicClear is null&&r.CinematicEntry is null));
            Check.True(LocalDungeonCinematicBindings.BindEndingSource(raw with {QuestConnections=ImmutableHashSet.Create((ushort)1)},Read)
                .Rooms.All(r=>r.CinematicClear is null&&r.CinematicEntry is null));
        }
        foreach(var (dungeon,maze) in new (uint,byte)[]{(100000197,0),(100000326,5),(100000336,5),(400000186,0)})
            Check.True(bindings.Bind(Parse(dungeon,maze)).Rooms.All(r=>r.CinematicClear is null&&r.CinematicEntry is null),
                "A real battle/terminal layer must retain its own death evidence");
        return Task.CompletedTask;
    }

    private static LocalDungeonState Run(LocalDungeonDefinition definition,LocalDungeonRoom room)
        =>new(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,1,[definition.Id],definition){RunId=Guid.NewGuid(),Room=room};
}
