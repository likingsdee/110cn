using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalOperationHopeMap(byte Area,ImmutableArray<byte> NextAreas);

/// <summary>The world selector admits one dungeon. Its map moves and region choices belong to that run.</summary>
public sealed record LocalOperationHopeLayout(ImmutableArray<ushort> Missions,
    ImmutableArray<LocalOperationHopeMissionRow> MissionRows,ImmutableDictionary<uint,LocalOperationHopeMap> Maps,
    ImmutableHashSet<uint> TerminalMaps,ushort AreaFatigue,ushort MinimumFatigue,uint HiddenChance,uint HiddenDenominator)
{
    public ImmutableDictionary<uint,LocalOperationHopeMarkerRule> Markers {get;init;}=ImmutableDictionary<uint,LocalOperationHopeMarkerRule>.Empty;
    public const uint Dungeon=8523;
    public const int Gate=77;
    public const ushort UnlockQuest=6170;

    public bool IsTerminal(LocalDungeonRoom room)=>TerminalMaps.Contains(room.MapId);

    // The DGN's nominal boss cell is a staging map. Combat and settlement
    // need the boss coordinates actually reached by this run's route.
    public static LocalDungeonDefinition EnterRoom(LocalDungeonDefinition dungeon,LocalDungeonRoom destination)=>
        dungeon.OperationHope?.IsTerminal(destination)==true?dungeon with {BossX=destination.X,BossY=destination.Y}:dungeon;

    public bool IsMapMove(LocalDungeonRoom source,LocalDungeonRoom destination,bool warp)
    {
        if(!Maps.TryGetValue(source.MapId,out var from)||!Maps.TryGetValue(destination.MapId,out var to))return false;
        return warp?from.NextAreas.Contains(to.Area):from.Area==to.Area;
    }

    public ushort MoveCost(LocalDungeonRoom source,LocalDungeonRoom destination)=>
        Maps[source.MapId].Area==Maps[destination.MapId].Area?(ushort)0:AreaFatigue;
}
