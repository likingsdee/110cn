using System.Collections.Immutable;

namespace Serve100.Game;

// Quest3275: movie425 changes scene; movie426 destroys the shared Direzie actor.
// This is a quest-specific cinematic completion, not an ordinary combat kill.
public static class LocalNoireCinematic
{
    public static bool SharedLayer(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>definition is {Id:239,MazeIndex:2}&&definition.QuestConnections.SetEquals([3275])
            &&room is {MapId:70168,X:5,Y:0}&&room.MapAliases.SetEquals([70171])
            &&room.Monsters.Length==1&&room.Monsters[0] is {Code:70150,Type:3,Dummy:true,BlocksRoom:true,AiScriptIndex:null}
            &&room.CinematicLayer is {MapId:70171,X:5,Y:0} layer
            &&layer.Monsters.SequenceEqual([room.Monsters[0] with {Dummy=false}])
            &&layer.Companions.Length==1&&layer.Companions[0] is {Code:6517,CreditsPlayerKills:false};

    public static bool Loaded(LocalDungeonState run)=>run.InCinematicLayer&&run.Room is {} room
        &&SharedLayer(run.Definition,room)&&run.InitializedLayers.Contains((room.X,room.Y));

    public static bool Quest(LocalQuestDefinition quest)=>quest is {Id:3275,Parent:0,Kind:LocalQuestKind.HuntMonster}
        &&quest.Data.SequenceEqual([239,-1,70150,1])&&quest.DestinationDungeons.Contains(239);

    public static void ValidateSource(LocalDungeonDeathReceiptInput input)
    {
        if(input is not {Dungeon:239,MazeIndex:2,RoomX:5,RoomY:0,MapId:70168,Code:70150,Type:3,Dummy:true,BlocksRoom:true}
            ||!input.Maps.SequenceEqual([70168U,70171U])
            ||input.ScriptTerminal is not {QuestId:3275,Cinematic:{Index:0,Movie:426,TriggerIndex:null}})
            throw new InvalidDataException("Noire completion differs from its final cinematic source");
    }

    public static LocalCharacter Advance(LocalCharacter character,LocalScriptTerminalProof proof,string key,ILocalQuestCatalog quests)
    {
        var quest=quests.Get(3275)??throw new InvalidDataException("Noire quest is unavailable");
        if(!Quest(quest)||proof is not {QuestId:3275,Cinematic:{Index:0,Movie:426,TriggerIndex:null}}
            ||proof.QuestHash!=quest.Hash||!character.Gameplay.Quests.Active.TryGetValue(3275,out var active))
            throw new InvalidDataException("Noire completion lacks its frozen hunt objective");
        LocalQuestsRules.ValidateActive(quest,active);
        return character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with
            {Active=character.Gameplay.Quests.Active.SetItem(3275,active with {Remaining=[0],Receipts=active.Receipts.Add(key)})}}};
    }
}
