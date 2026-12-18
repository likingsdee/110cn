namespace Serve100.Game;

public static class LocalWeiyangCompletion
{
    public static LocalDungeonRoom BossRoom(LocalDungeonState run)
        =>LocalDungeonNavigation.OrderedRooms(run.Definition!).Single(room=>room.X==run.Definition!.BossX&&room.Y==run.Definition.BossY);
    internal static bool IsFinalBoss(LocalDungeonState run,ushort actor)
    {
        var room=BossRoom(run);
        int index=actor-LocalDungeonNavigation.ActorBase(run with {Room=room,InCinematicLayer=false});
        return index>=0&&index<room.Monsters.Length&&room.Monsters[index] is {Type:3,BlocksRoom:true,Dummy:false,NativeSpawnIndex:null,AiScriptIndex:null};
    }
    private static bool LoadedClear(LocalDungeonState run,LocalDungeonRoom room)
        =>run.InitializedRooms.Contains((room.X,room.Y))&&run.ClearedRooms.Contains((room.X,room.Y))
            &&LocalDungeonCombatRules.RoomCleared(run,room);
    public static void RequireBacktrack(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonRoom destination,bool partyFollower=false)
    {
        if(run.Death is not null&&(!partyFollower||!LocalGuildPartyDungeonCombatRules.DefeatedMember(account,assets,run)))
            throw new InvalidDataException("A defeated Weiyang member cannot initiate a move between rooms");
        _=RequireClear(account,assets,run);
        if(!LoadedClear(run,destination))throw new InvalidDataException("Completed Weiyang can only revisit loaded cleared rooms");
    }
    public static ushort RequireClear(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        LocalWeiyangEntryRules.RequireCommitted(account,assets,run);
        LocalWeiyangRunPlanner.RequireFrozenSignature(run.WeiyangEntry!.RunPlan);
        var current=BossRoom(run);
        if(run.Phase!=LocalDungeonPhase.Ready||run.Death is not null&&!LocalOperationHopeAdmission.IsWeiyangPartyRun(run)
            ||run.InCinematicLayer||!run.DungeonCleared||run.Room is not {} position
            ||!run.Definition!.Rooms.Any(room=>room.X==position.X&&room.Y==position.Y&&room.MapId==position.MapId)
            ||!LoadedClear(run,position)||!LoadedClear(run,current)
            ||run.MonsterExperienceTotals.IsDefault||run.MonsterExperienceTotals.Length!=4)
            throw new InvalidDataException("Weiyang requires its committed final-room clear and a loaded cleared current room");
        var actors=new Dictionary<ushort,(LocalDungeonRoom Room,LocalDungeonMonster Monster)>();
        foreach(var room in LocalDungeonNavigation.OrderedRooms(run.Definition))
        {
            ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
            for(int i=0;i<room.Monsters.Length;i++)actors.Add(checked((ushort)(first+i)),(room,room.Monsters[i]));
        }
        var deaths=new Dictionary<ushort,LocalDungeonDeathReceiptResult>();long lastDeathRevision=0;
        foreach(ushort actor in run.DeadActors)
        {
            if(!actors.TryGetValue(actor,out var source))throw new InvalidDataException("Weiyang clear records a death outside its frozen actor allocation");
            var result=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,source.Room,actor);
            deaths.Add(actor,result);
            // 仅按阻塞怪（BlocksRoom）统计最后死亡版本，允许 Boss 死后打破非阻塞宝箱/破坏物而不误拒换票与结算退图。
            if(source.Monster.BlocksRoom)
                lastDeathRevision=Math.Max(lastDeathRevision,assets.Receipts[LocalDungeonCombatRules.DeathKey(run,source.Room,actor)].Revision);
        }
        ushort roomFirst=LocalDungeonNavigation.ActorBase(run with {Room=current});var bosses=new List<ushort>();var clears=new List<ushort>();
        for(int i=0;i<current.Monsters.Length;i++)
        {
            var monster=current.Monsters[i];if(!monster.BlocksRoom)continue;
            ushort actor=checked((ushort)(roomFirst+i));
            if(!deaths.TryGetValue(actor,out var result))throw new InvalidDataException("Weiyang final room contains a blocking actor without permanent death");
            if(monster is {Type:3,Dummy:false,NativeSpawnIndex:null,AiScriptIndex:null})bosses.Add(actor);
            if(result.DungeonCleared)
            {
                if(!result.RoomCleared||result.ClearElapsedMilliseconds!=run.ClearElapsedMilliseconds
                    ||!result.Totals.SequenceEqual(run.MonsterExperienceTotals)
                    ||assets.Receipts[LocalDungeonCombatRules.DeathKey(run,current,actor)].Revision!=lastDeathRevision)
                    throw new InvalidDataException("Weiyang final clear clock totals or death order differs from its permanent receipt");
                clears.Add(actor);
            }
        }
        if(bosses.Count!=1||clears.Count!=1)throw new InvalidDataException("Weiyang clear lacks its unique frozen Boss and final committed clear receipt");
        return bosses[0];
    }
}
