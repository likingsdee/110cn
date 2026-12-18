using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private static LocalDungeonDefinition PrepareFrostGate(PvfResourceProvider resources,LocalDungeonDefinition definition,
        ResourceIndex maps,ResourceIndex monsters)
    {
        if(definition.Id!=9||definition.MazeIndex!=1||resources.BudgetPolicy.IsClient110)return definition;
        string mapPath=maps.Entries[76155],map=resources.ReadText(mapPath,Budget);
        var reference=Matches(Section(map,"basic action"),"`([^`]+)`").ToArray();
        if(reference.Length!=1||reference[0].Groups[1].Value.Replace('\\','/')!="Action/Map_76155.act")
            throw new InvalidDataException("Frost gate map action binding changed");
        string actionPath=mapPath[..(mapPath.LastIndexOf('/')+1)]+reference[0].Groups[1].Value;
        string moviePath=resources.ReadIndex("cinematic",Budget).Entries[7],monsterPath=monsters.Entries[107000909];
        string action=resources.ReadText(actionPath,Budget),movie=resources.ReadText(moviePath,Budget),monster=resources.ReadText(monsterPath,Budget);
        return FreezeFrostGate(definition,map,action,movie,monster,mapPath,actionPath,moviePath,monsterPath);
    }
    internal static LocalDungeonDefinition FreezeFrostGate(LocalDungeonDefinition definition,string map,string action,string movie,string monster,
        string mapPath="map",string actionPath="action",string moviePath="cinematic",string monsterPath="monster")
    {
        var room=definition.Rooms.SingleOrDefault(r=>r.X==2&&r.Y==1&&r.MapId==76155);
        if(definition.Id!=9||definition.MazeIndex!=1||!definition.QuestConnections.SetEquals(new ushort[]{3148})
            ||definition.BossX!=3||definition.BossY!=1||room is null||room.Monsters.Length!=1
            ||room.Monsters[0] is not {Code:107000909,Level:11,Type:3,Dummy:true,BlocksRoom:true,AiScriptIndex:null}
            ||!LocalDungeonCombatRules.RoomMaps(room).SequenceEqual(new uint[]{76155}))
            throw new InvalidDataException("Frost gate differs from its exact quest maze and controller");
        var triggers=Matches(action,@"^\[TRIGGER\]\s*(.*?)^\[/TRIGGER\]").ToArray();
        var behaviors=Matches(action,@"^\[BEHAVIOR\]\s*(.*?)^\[/BEHAVIOR\]").ToArray();
        if(triggers.Length!=2||behaviors.Length!=2
            ||!Match(triggers[0].Groups[1].Value,@"\A\s*\[ON START MAP\]\s*\[DO BEHAVIOR\]\s*(?:`ME`|\[ME\])\s*0\s*\z").Success
            ||!Match(behaviors[0].Groups[1].Value,@"\A\s*\[CINEMATIC\]\s*7\s*\z").Success
            ||!Match(triggers[1].Groups[1].Value,@"\A\s*\[ON END CINEMATIC\]\s*7\s*\[WHICH\]\s*\[PLAYER\]\s*\[DELAY DO BEHAVIOR\]\s*\[CHECKUP OBJECT\]\s*1\s+100\s*\z").Success
            ||!Match(behaviors[1].Groups[1].Value,@"\A\s*\[MOVE MAP\]\s*3\s+1\s+130\s+210\s+0\s*\[IS STATE CHECK\]\s*0\s*\[/MOVE MAP\]\s*\z").Success
            ||!Numbers(Section(movie,"MAP")).SequenceEqual(new long[]{76155})
            ||!Match(movie,@"\[ACTOR\]\s*\[TYPE\]\s*\[MONSTER\]\s*\[INDEX\]\s*0\s*\[POS\]\s*855\s+233\s*\[/ACTOR\]\s*\[DESTROY\]\s*\[IS SHOW DIE\]\s*0\s*\[/DESTROY\]").Success
            ||!Numbers(Block(map,"monster")).SequenceEqual(new long[]{107000909,1,0,855,233,0,1,1}))
            throw new InvalidDataException("Frost gate cinematic completion or controller DESTROY binding changed");
        // Read-only preparation freezes the action, movie and controller alongside
        // the existing map snapshot. No script parsing takes place in the owner.
        string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        return definition with {ResourceHash=Hash(string.Join('\n',"FrostCinematicGate/v1",definition.ResourceHash,
            mapPath,Hash(map),actionPath,Hash(action),moviePath,Hash(movie),monsterPath,Hash(monster)))};
    }
}
