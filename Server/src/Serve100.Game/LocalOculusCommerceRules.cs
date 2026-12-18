namespace Serve100.Game;

/// <summary>Rescue permission belongs to the admitted scene and its permanent
/// deaths. Resource preparation and client NPC visibility grant no permission.</summary>
public static class LocalOculusCommerceRules
{
    public static bool IsDungeon(LocalDungeonState? run)=>run?.Definition?.Id is
        LocalOculusRewardRules.Normal or LocalOculusRewardRules.Guide or LocalOculusRewardRules.Single;

    public static LocalDungeonRoom RequireRoom(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalChannelState? channel,LocalOculusState? party,LocalDungeonState? run,LocalTownRecovery? recovery,
        ILocalOculusCatalog catalog,long timestamp,long frequency)
        =>RequireRoom(account,assets,channel,party,run,recovery,catalog,timestamp,frequency,out _);

    internal static LocalDungeonRoom RequireRoom(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalChannelState? channel,LocalOculusState? party,LocalDungeonState? run,LocalTownRecovery? recovery,
        ILocalOculusCatalog catalog,long timestamp,long frequency,out LocalDungeonRepairSource repairSource)
    {
        if(account.Phase!=LocalEntryPhase.TownReady||party?.Current(account,channel)!=true||party.Phase!=LocalOculusPhase.Running||party.Scenes is null
            ||party.Scenes.Parked is not null||party.Scenes.ResumeSelected||run?.Current(account)!=true
            ||!IsDungeon(run)||run.RunId!=party.PartyId||run.Phase!=LocalDungeonPhase.Ready||run.DungeonCleared
            ||run.InCinematicLayer||run.Death is not null||recovery?.Current(account)==true
            ||account.Selected is not {Gameplay.Initialized:true} character||character.Gameplay.Progression.Hp==0
            ||run.Room is not {} room||!run.InitializedRooms.Contains((room.X,room.Y)))
            throw new InvalidDataException("Oculus merchant requires its living loaded admitted scene");
        var mode=LocalOculusLayoutRules.Resolve(catalog,party)??throw new InvalidDataException("Oculus merchant mode is unavailable");
        var proof=LocalOculusRitualRules.Proof(account,assets,party,mode,run,timestamp,frequency);
        if(proof.Expired)throw new InvalidDataException("An expired Oculus challenge cannot use its merchant");
        if(LocalDungeonNavigation.OrderedRooms(run.Definition!).SingleOrDefault(value=>value.X==room.X&&value.Y==room.Y)!=room)
            throw new InvalidDataException("Oculus merchant room is outside its current scene definition");
        var kaiju=mode.Rules.Kaiju;
        if(kaiju.IsDefaultOrEmpty||kaiju.Any(value=>value.Id==0||value.Id>int.MaxValue)
            ||kaiju.Select(value=>value.Id).Distinct().Count()!=kaiju.Length
            ||kaiju.Min(value=>value.Id)!=mode.Rules.ShopOpenMonsterId)
            throw new InvalidDataException("Oculus merchant kaiju gate differs from the matched native resource rule");
        uint rescue=mode.Rules.ShopOpenMonsterId;
        var declared=LocalDungeonNavigation.OrderedRooms(party.Scenes.Admission.Definition!)
            .Where(value=>value.Monsters.Any(monster=>monster.Code==rescue)).ToArray();
        if(declared.Length!=1||declared[0].Monsters.Count(monster=>monster.Code==rescue)!=1)
            throw new InvalidDataException("Oculus merchant rescue requires one unambiguous original monster source");
        LocalDungeonRoom? rescued=null;string? rescueKey=null;
        foreach(var source in LocalOculusSceneRules.Sources(party,run))
            foreach(var sourceRoom in LocalDungeonNavigation.OrderedRooms(source.Definition!))
                for(int index=0;index<sourceRoom.Monsters.Length;index++)
                    if(sourceRoom.Monsters[index].Code==rescue)
                    {
                        ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(source with {Room=sourceRoom})+index));
                        if(!source.DeadActors.Contains(actor))continue;
                        _=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,source,sourceRoom,actor);
                        if(rescued is not null)throw new InvalidDataException("Oculus merchant rescue has repeated named deaths");
                        rescued=sourceRoom;rescueKey=LocalDungeonCombatRules.DeathKey(source,sourceRoom,actor);
                    }
        if(rescued is null)throw new InvalidDataException("Oculus merchant has not been formally rescued in this challenge");
        // Native K flag1 admits another quadrant, or UI8 at the rescue cell.
        // This is server qualification, not proof that N1770/UI8 was displayed.
        if(new LocalOculusGridPosition(rescued.X,rescued.Y).Floor==new LocalOculusGridPosition(room.X,room.Y).Floor
            &&(rescued.X!=room.X||rescued.Y!=room.Y))
            throw new InvalidDataException("Oculus merchant is absent from another room in its rescue quadrant");
        repairSource=new(run.RunId,run.Definition!.Id,mode.Mode,mode.SourceHash,run.Definition.ResourceHash,
            party.Scenes.Generation,room.X,room.Y,mode.Rules.ShopNpcId,rescueKey!);
        return room;
    }
}
