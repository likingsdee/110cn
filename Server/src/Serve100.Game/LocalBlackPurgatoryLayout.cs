using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalBlackPurgatoryEventSpawn(uint MapId,uint MonsterId,uint NativeSpawnIndex,string Role);
public sealed record LocalBlackPurgatoryLayout(LocalBlackPurgatoryMazeDefinition Maze,LocalDungeonDefinition Dungeon,
    ImmutableArray<LocalBlackPurgatoryEventSpawn> Events,string PolicyHash);

/// <summary>Explicit local fallback: one frozen source maze, one weighted break-in and source-declared rescue anchors.
/// Source rates are relative weights here; this does not claim their undocumented native denominator.</summary>
public static class LocalBlackPurgatoryLayoutRules
{
    public const string Policy="LocalBlackPurgatoryFrozenLayout/v1";
    public static LocalBlackPurgatoryLayout Create(LocalBlackPurgatoryModeDefinition mode,Guid challenge)
    {
        if(challenge==Guid.Empty||mode.Mazes.IsDefaultOrEmpty||mode.SourceHash.Length!=64)throw new InvalidDataException("Black Purgatory layout source is unavailable");
        var digest=SHA256.HashData(Encoding.UTF8.GetBytes(Policy+challenge.ToString("N")+mode.SourceHash));uint state=BitConverter.ToUInt32(digest);if(state==0)state=1;
        uint Draw(uint bound){if(bound==0)throw new InvalidDataException("Black Purgatory draw has no candidates");state^=state<<13;state^=state>>17;state^=state<<5;return state%bound;}
        var maze=mode.Mazes[(int)Draw((uint)mode.Mazes.Length)];var rooms=maze.Dungeon.Rooms.ToDictionary(room=>room.MapId);
        var events=ImmutableArray.CreateBuilder<LocalBlackPurgatoryEventSpawn>();
        void Add(uint map,uint monster,string role)
        {
            if(!rooms.TryGetValue(map,out var room)||!maze.EventPositions.TryGetValue(map,out var positions)||positions.IsDefaultOrEmpty)
                throw new InvalidDataException("Black Purgatory event source lacks its complete map position");
            if(room.Monsters.Any(actor=>actor.Code==monster))return;
            int slot=events.Count(row=>row.MapId==map);if(slot>=positions.Length)throw new InvalidDataException("Black Purgatory event slots exhausted");
            uint source=checked((uint)(10000+slot));
            rooms[map]=room with {Monsters=room.Monsters.Add(new(monster,maze.Dungeon.BasisLevel==0?(byte)135:maze.Dungeon.BasisLevel,3){NativeSpawnIndex=source})};
            events.Add(new(map,monster,source,role));
        }
        if(!maze.Rules.BreakInRatesRaw.IsEmpty)
        {
            uint total=checked((uint)maze.Rules.BreakInRatesRaw.Sum());uint value=Draw(total);int selected=0;
            for(;selected<maze.Rules.BreakInRatesRaw.Length-1;selected++)
            {uint weight=(uint)maze.Rules.BreakInRatesRaw[selected];if(value<weight)break;value-=weight;}
            Add(maze.Rules.BreakInMapIds[selected],maze.Rules.BreakInMonsterIds[selected*2+(int)Draw(2)],"break-in");
        }
        foreach(uint map in maze.Rules.FixedApcMapIds)Add(map,mode.Rules.RescueTriggerMonsterId,"rescue");
        foreach(uint map in maze.Rules.SelectApcMapIds)Add(map,mode.Rules.RescueTriggerMonsterId,"rescue");
        foreach(var room in maze.Dungeon.Rooms.Where(room=>room.Monsters.IsEmpty&&maze.EventPositions.ContainsKey(room.MapId)))
        {
            uint monster=room.MapId==maze.ClearMapId?mode.Rules.BossMonsterId:
                maze.Rules.DarkMonsterMapIds.Contains(room.MapId)?mode.Rules.DarkMonsterIds[(int)Draw((uint)mode.Rules.DarkMonsterIds.Length)]:
                mode.Rules.FollowerMonsterIds[(int)Draw((uint)mode.Rules.FollowerMonsterIds.Length)];
            Add(room.MapId,monster,"empty-event-slot");
        }
        var ordered=rooms.Values.OrderBy(room=>room.Y).ThenBy(room=>room.X).ToImmutableArray();
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Policy+mode.SourceHash+challenge.ToString("N")+JsonSerializer.Serialize(ordered))));
        var dungeon=maze.Dungeon with {Rooms=ordered,Start=ordered.Single(room=>room.X==maze.Dungeon.Start.X&&room.Y==maze.Dungeon.Start.Y),ResourceHash=hash};
        return new(maze,dungeon,events.ToImmutable(),hash);
    }
}
