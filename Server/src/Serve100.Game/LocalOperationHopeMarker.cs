using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalOperationHopeMarkerRule(ImmutableHashSet<uint> Arm,ImmutableHashSet<uint> Targets);

public static class LocalOperationHopeMarker
{
    public const uint HiddenBossTracker=107002931;
    public static bool Known(LocalDungeonState run,uint code)=>run.Definition?.OperationHope?.Markers.ContainsKey(code)==true;

    internal static bool ExitReport(uint dungeon,uint code,LocalDungeonDeathCommand report)=>
        dungeon==LocalOperationHopeLayout.Dungeon&&report.ReportedOwnerKey==ushort.MaxValue
        &&report.CompleteBody is {Length:74} body&&body[30]==0&&LocalDungeonCombatRules.BodyMatches(report)
        &&(code==HiddenBossTracker&&body[68]==7||code is >=109006519 and <=109006522&&body[68] is 0 or 7);

    public static bool Completed(LocalDungeonState run,uint code,LocalAccountSnapshot? account=null,LocalAssetsSnapshot? assets=null)
    {
        if(run.Definition?.OperationHope is not {} layout||!layout.Markers.TryGetValue(code,out var rule))return false;
        foreach(var room in run.Definition.Rooms)
        {
            if(!run.InitializedRooms.Contains((room.X,room.Y))||!room.Monsters.Any(monster=>monster.Code==code)
                ||!room.Monsters.Any(monster=>rule.Arm.Contains(monster.Code)))continue;
            int first=LocalDungeonNavigation.ActorBase(run with {Room=room});
            var actors=room.Monsters.Select((monster,index)=>(monster.Code,index)).Where(row=>rule.Targets.Contains(row.Code))
                .Select(row=>checked((ushort)(first+row.index))).ToArray();
            if(actors.Length==0||!actors.All(run.DeadActors.Contains))continue;
            if(account is not null&&assets is not null)
                foreach(ushort actor in actors)LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
            return true;
        }
        return false;
    }

    public static bool Released(LocalDungeonState run,LocalDungeonRoom room,uint code,LocalDungeonDeathCommand report)
    {
        if(run.Definition?.OperationHope is not {} layout||!layout.Markers.TryGetValue(code,out var rule)
            ||!ExitReport(run.Definition.Id,code,report)||!room.Monsters.Any(m=>rule.Arm.Contains(m.Code)))return false;
        int first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        var required=room.Monsters.Select((m,i)=>(m.Code,i)).Where(row=>rule.Targets.Contains(row.Code)).ToArray();
        return required.Length>0&&required.All(row=>run.DeadActors.Contains(checked((ushort)(first+row.i))));
    }

    public static void RequireHiddenBossDeath(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonRoom room,long? trackerRevision=null)
    {
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        for(int i=0;i<room.Monsters.Length;i++)
        {
            if(room.Monsters[i].Code!=LocalOperationHopeMission.HiddenMonster)continue;
            ushort actor=checked((ushort)(first+i));
            LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
            if(trackerRevision is {} revision&&assets.Receipts[LocalDungeonCombatRules.DeathKey(run,room,actor)].Revision>=revision)
                throw new InvalidDataException("Operation Hope hidden tracker must follow its boss death");
        }
    }
}
