using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalOperationHopeMissionRow(ushort Id,uint Monster,uint Material,uint Quantity,string SourceHash);

public interface ILocalOperationHopeRewardCatalog
{
    string Hash {get;}
    LocalDungeonCardRewardPlan PlanCard(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run);
    ImmutableArray<LocalDungeonDropReward> PlanGround(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,LocalCharacter character);
}

public static class LocalOperationHopeMission
{
    public const uint Dungeon=8523;
    public const uint HiddenMonster=107001276;
    public const string CardPolicy="OperationHopeResultCard/v1";

    private static LocalOperationHopeMissionRow? Mission(LocalDungeonState run)
    {
        if(run.RunId==Guid.Empty||run.Definition is not {Id:Dungeon,OperationHope:{} layout})return null;
        if(layout.MissionRows.IsDefaultOrEmpty)throw new InvalidDataException("Operation Hope has no frozen missions");
        return layout.MissionRows[(int)(((ulong)run.Seed*(uint)layout.MissionRows.Length)>>32)];
    }

    public static ushort Select(LocalDungeonState run)=>Mission(run)?.Id??0;

    private static (LocalDungeonRoom Room,ushort Actor)? Target(LocalDungeonState run,uint code)
    {
        foreach(var room in run.Definition!.Rooms)
        {
            if(!run.InitializedRooms.Contains((room.X,room.Y)))continue;
            for(int i=0;i<room.Monsters.Length;i++)
            {
                if(room.Monsters[i].Code!=code)continue;
                ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run with {Room=room})+i));
                if(run.DeadActors.Contains(actor))return(room,actor);
            }
        }
        return null;
    }

    public static bool Completed(LocalDungeonState run)=>Mission(run) is {} mission&&
        (LocalOperationHopeMarker.Known(run,mission.Monster)?LocalOperationHopeMarker.Completed(run,mission.Monster):Target(run,mission.Monster) is not null);

    public static ushort NewlyCompleted(LocalDungeonState run,ushort actor)
    {
        if(Mission(run) is not {} mission||run.Room is not {} room
            ||!room.Monsters.Any(monster=>monster.Code==mission.Monster)||!run.DeadActors.Contains(actor))return 0;
        if(LocalOperationHopeMarker.Known(run,mission.Monster))
            return LocalOperationHopeMarker.Completed(run,mission.Monster)
                &&!LocalOperationHopeMarker.Completed(run with {DeadActors=run.DeadActors.Remove(actor)},mission.Monster)?mission.Id:(ushort)0;
        int index=actor-LocalDungeonNavigation.ActorBase(run);
        if((uint)index>=(uint)room.Monsters.Length||room.Monsters[index].Code!=mission.Monster)return 0;
        return Target(run with {DeadActors=run.DeadActors.Remove(actor)},mission.Monster) is null?mission.Id:(ushort)0;
    }

    public static LocalOperationHopeMissionRow? ClearedMission(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(!run.DungeonCleared||Mission(run) is not {} mission)return null;
        if(LocalOperationHopeMarker.Known(run,mission.Monster))
            return LocalOperationHopeMarker.Completed(run,mission.Monster,account,assets)?mission:null;
        if(Target(run,mission.Monster) is not {} target)return null;
        LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,target.Room,target.Actor);
        return mission;
    }

    public static bool IsResult(LocalDungeonState run,LocalDungeonSettlementReceiptResult result)
    {
        bool hope=run.Definition is {Id:Dungeon,OperationHope:not null,DisableClearReward:false};
        if(!hope&&result.FreeCardReward?.Policy==CardPolicy||hope&&(result.FreeCardReward?.Policy!=CardPolicy
            ||result.PaidCardReward is not null||result.CompletionReward is not null||result.SpecialReward is not null||result.OculusReward is not null))
            throw new InvalidDataException("Operation Hope result differs from its reward owner");
        return hope;
    }

    public static void ValidateGround(LocalDungeonState run,LocalDungeonMonster monster,LocalDungeonDeathReceiptInput input,
        LocalDungeonDeathReceiptResult result)
    {
        int count=monster.Code==HiddenMonster?2:1;
        if(!GroundEligible(run,monster)||run.Definition!.DisableDrops||input.ScriptTerminal is not null||input.StormCleanup is not null
            ||input.CleanupBossActor!=0||input.Version==LocalDungeonCombatRules.UnattributedVersion
            ||result.MaterialPolicy is not null||result.Luck is not null||result.FirstHunt is not null
            ||result.OculusBossPolicy is not null||result.ApcIndependentPolicy is not null
            ||result.DropRuleHash.Length!=64||result.Drops.Length!=count
            ||result.Drops.Any(drop=>drop.Reward.Template?.Kind is not (LocalItemKind.Equipment or LocalItemKind.Weapon)
                ||drop.Reward.Gold!=0||drop.Reward.ItemCount!=1))
            throw new InvalidDataException("Operation Hope ground reward conflicts with its boss death");
    }

    public static bool GroundEligible(LocalDungeonState run,LocalDungeonMonster monster)
        =>run.Definition is {Id:Dungeon,OperationHope:{} layout}&&run.Room is {} room
            &&(monster.Code==HiddenMonster||monster.Type==3&&layout.IsTerminal(room));
}
