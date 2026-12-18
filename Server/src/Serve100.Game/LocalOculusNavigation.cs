namespace Serve100.Game;

/// <summary>Published floor progression under the existing admitted owner.</summary>
public static class LocalOculusNavigationRules
{
    public static LocalDungeonState Move(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalChannelState? channel,
        LocalOculusState party,LocalOculusModeDefinition mode,LocalDungeonState run,LocalTownRecovery? recovery,
        LocalDungeonMoveCommand request,long timestamp,long frequency)
    {
        if(!party.Current(account,channel)||party.Phase!=LocalOculusPhase.Running||party.Scenes is null||party.Layout is null
            ||party.Scenes.Parked is not null||party.Scenes.ResumeSelected||!run.Current(account)||run.RunId!=party.PartyId
            ||mode.Mode!=party.Mode||mode.SourceHash!=party.SourceHash||run.DungeonCleared||run.Death is not null
            ||run.InCinematicLayer||request.Layer||recovery?.Current(account)==true||account.Phase!=LocalEntryPhase.TownReady
            ||account.Selected is not {Gameplay.Initialized:true} character||character.Gameplay.Progression.Hp==0
            ||run.Room is not {} room||request.X>=10||request.Y>=6)
            throw new InvalidDataException("Oculus movement requires its living admitted base scene");
        if(LocalOculusRitualRules.Proof(account,assets,party,mode,run,timestamp,frequency).Expired)
            throw new InvalidDataException("An expired Oculus challenge cannot change rooms");
        if(run.Phase==LocalDungeonPhase.Loading&&request.X==room.X&&request.Y==room.Y)return run;
        if(run.Phase!=LocalDungeonPhase.Ready||!run.InitializedRooms.Contains((room.X,room.Y))
            ||request.X==room.X&&request.Y==room.Y)
            throw new InvalidDataException("Oculus movement requires a new destination from its loaded room");
        var source=new LocalOculusGridPosition(room.X,room.Y);var target=new LocalOculusGridPosition(request.X,request.Y);
        LocalDungeonRoom destination;
        if(source.Floor==target.Floor)destination=LocalDungeonNavigation.Destination(run,target.X,target.Y);
        else
        {
            if(!run.ClearedRooms.Contains((room.X,room.Y))&&room.Monsters.Any(monster=>monster.BlocksRoom))
                throw new InvalidDataException("Oculus stairs require this room's committed blocking deaths");
            if(source.Floor>=3||target.Floor!=source.Floor+1
                ||!party.Layout.Cells.Any(cell=>cell.Position==source&&cell.Kind==LocalOculusCellKind.Stairs)
                ||source.Floor>=mode.Rules.MoveObjects.Length||mode.Rules.MoveObjects[source.Floor].Id==0
                ||mode.StartMaps.Count(position=>position.Floor==target.Floor)!=1
                ||mode.StartMaps.Single(position=>position.Floor==target.Floor)!=target
                ||!mode.WarpConditions.Contains(new(source,target)))
                throw new InvalidDataException("Oculus movement lacks this challenge's staircase and exact next-start edge");
            if(source.Floor==2)
            {
                var soryun=party.Layout.Cells.Single(cell=>cell.Kind==LocalOculusCellKind.Soryun);
                bool killed=false;
                foreach(var scene in LocalOculusSceneRules.Sources(party,run))
                {
                    var encounter=scene.Definition!.Rooms.Single(candidate=>candidate.X==soryun.Position.X&&candidate.Y==soryun.Position.Y);
                    for(int index=0;index<encounter.Monsters.Length;index++)
                    {
                        if(encounter.Monsters[index].Code!=soryun.Monster)continue;
                        ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(scene with {Room=encounter})+index));
                        if(!scene.DeadActors.Contains(actor))continue;
                        _=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,scene,encounter,actor);killed=true;
                    }
                }
                if(!killed)throw new InvalidDataException("B3 to B4 requires the selected Soryun's committed death");
            }
            destination=run.Definition!.Rooms.Single(candidate=>candidate.X==target.X&&candidate.Y==target.Y);
        }
        return run with {Room=destination,TransitionMode=0,Phase=LocalDungeonPhase.Loading,
            Visited=run.Visited.Add((destination.X,destination.Y))};
    }
}
