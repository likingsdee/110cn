using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    internal static ImmutableArray<LocalDungeonDefinition> BuildStormLane(string world,string routes,Func<uint,string> readDungeon,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,string> readCleanup,Func<string,string> readStormText)
    {
        var normal=Numbers(Block(routes,"dungeon info"));
        var hidden=Numbers(Block(routes,"hidden dungeon info"));
        if(normal.Length!=264||normal.Chunk(2).Any(row=>row[0]!=4)
            ||!normal.Chunk(2).Select(row=>checked((uint)row[1])).SequenceEqual(LocalStormLaneRules.NormalIds)
            ||hidden.Length!=24||hidden.Chunk(2).Any(row=>row[0]!=4)
            ||!hidden.Chunk(2).Select(row=>checked((uint)row[1])).SequenceEqual(LocalStormLaneRules.HiddenIds)
            ||Scalar(routes,"hidden dungeon rate",-1)!=LocalStormLaneRules.HiddenRouteRate
            ||Scalar(routes,"recently enter dungeon count",-1)!=LocalStormLaneRules.RecentCount)
            throw new InvalidDataException("Storm Lane route identities or recent-history policy changed");
        var selectors=ParseSkySelector(world);
        var result=ImmutableArray.CreateBuilder<LocalDungeonDefinition>(LocalStormLaneRules.AllIds.Length);
        foreach(uint id in LocalStormLaneRules.AllIds)
        {
            var selector=selectors.Where(row=>row.Dungeon==id).ToArray();
            string text=readDungeon(id);
            if(selector.Length!=1||selector[0].InProgress||selector[0].Quest!=12172
                ||!Match(text,@"^\[storm lane dungeon\]").Success||Section(text,"dungeon mode script").Trim()!="`battleship`"
                ||Scalar(text,"designate dungeon difficulty",-1)!=4||Scalar(text,"difficulty",-1)!=4
                ||Scalar(text,"minimum required level",-1)!=96||Scalar(text,"basis level",-1)!=135
                ||Matches(text,@"^\[maze info\]").Count()!=1)
                throw new InvalidDataException("Storm Lane lacks its fixed native entrance qualification");
            var definition=ParseDefinition(id,text,readMap,knownMonster,mainline:true)
                ??throw new InvalidDataException("Storm Lane maze is absent");
            LocalMainlineDungeonCatalog.RequireReachable(definition);
            var boss=definition.Rooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY);
            if(!definition.QuestConnections.IsEmpty||definition.EntryFatigueCost!=8||definition.RoomFatigueCost!=0
                ||definition.DisableClearReward||boss.Monsters.Count(monster=>monster is {Type:3,Dummy:false})!=1)
                throw new InvalidDataException("Storm Lane maze lacks its ordinary boss and entry-only fatigue policy");
            var rooms=definition.Rooms.Select(room=>
            {
                var dummy=room.Monsters.Select((monster,index)=>(monster,index)).Where(row=>row.monster.Dummy).ToArray();
                if(dummy.Length==0)return room;
                string map=readMap(room.MapId),action=readCleanup(room.MapId);
                const string excluded="107000911 61150 61192 69037 109010780 70034 251 17 61143 61770 61750 61128";
                string expected="[TRIGGER] [CHECK TIME] 500 [WHICH] [MONSTER] [CHECKUP] [IS INDEX] "+excluded
                    +" [/IS INDEX] [/CHECKUP] [CHECKED NO] [=] 0 [DO BEHAVIOR] [ME] 0 [/TRIGGER]"
                    +" [BEHAVIOR] [TRIGGER] 1 [ON] [/BEHAVIOR] [TRIGGER] [ENABLE] [OFF] [WHICH] [MONSTER]"
                    +" [CHECKUP] [IS TEAM] [MONSTER TEAM] [/IS TEAM] [/CHECKUP] [DO BEHAVIOR] [CHECKUP OBJECT] 1 [/TRIGGER]"
                    +" [BEHAVIOR] [DESTROY] [TRIGGER] 1 [OFF] [/BEHAVIOR]";
                string expected110="[TRIGGER] [CHECK TIME] 500 [WHICH MONSTER] [CHECKUP] [IS INDEX] "+excluded
                    +" [/IS INDEX] [/CHECKUP] [CHECKED NO] [==] 0 [DO BEHAVIOR] `ME` 0 [/TRIGGER]"
                    +" [BEHAVIOR] [SET TRIGGER ENABLE] 1 `ON` [/BEHAVIOR] [TRIGGER] [ENABLE] `OFF` [WHICH MONSTER]"
                    +" [CHECKUP] [IS TEAM] `MONSTER TEAM` [/IS TEAM] [/CHECKUP] [DO BEHAVIOR] `CHECKUP OBJECT` 1 [/TRIGGER]"
                    +" [BEHAVIOR] [DESTROY] [SET TRIGGER ENABLE] 1 `OFF` [/BEHAVIOR]";
                string Normalize(string source)=>System.Text.RegularExpressions.Regex.Replace(source,@"\s+"," ").Trim();
                var ignored=excluded.Split(' ').Select(uint.Parse).ToHashSet();
                string normalizedAction=Normalize(action);
                if(dummy.Length!=1||dummy[0].monster is not {Type:3,BlocksRoom:true,AiScriptIndex:null}
                    ||!ignored.Contains(dummy[0].monster.Code)||(normalizedAction!=expected&&normalizedAction!=expected110)
                    ||Section(map,"basic action").Trim()!="`Action/Dummy_Boss_Kill.act`"
                    ||room.Monsters.Where((_,index)=>index!=dummy[0].index).Any(monster=>ignored.Contains(monster.Code)||monster.Dummy))
                    throw new InvalidDataException("Storm Lane dummy cleanup differs from its complete bound ACT trigger");
                var dependencies=room.Monsters.Select((_,index)=>index).Where(index=>index!=dummy[0].index).Select(index=>checked((byte)index)).ToImmutableArray();
                string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(definition.ResourceHash+"\n"+action)));
                return room with {StormCleanup=new(checked((byte)dummy[0].index),dependencies,hash)};
            }).ToImmutableArray();
            if(LocalStormLaneRules.Hidden(id))
            {
                var arrival=BindStormArrival(definition,rooms,readMap,readStormText);
                rooms=rooms.Select(room=>room.MapId==100000218?room with {StormArrival=arrival}:room).ToImmutableArray();
            }
            string identity=LocalStormLaneRules.Policy+"\n"+world+"\n"+routes+"\n"+definition.ResourceHash+"\n"
                +string.Join('\n',rooms.Where(room=>room.StormCleanup is not null).Select(room=>room.StormCleanup!.Hash))
                +"\n"+string.Join('\n',rooms.Where(room=>room.StormArrival is not null).Select(room=>room.StormArrival!.Hash));
            result.Add(definition with {Rooms=rooms,SelectableDifficulties=[4],Start=rooms.Single(room=>room.X==definition.Start.X&&room.Y==definition.Start.Y),
                ResourceHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))});
        }
        return result.MoveToImmutable();
    }
    private static LocalStormLaneArrivalRule BindStormArrival(LocalDungeonDefinition definition,ImmutableArray<LocalDungeonRoom> rooms,
        Func<uint,string> readMap,Func<string,string> readText)
    {
        var boss=rooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY);
        var tail=rooms.Where(room=>room.MapId is 100000219 or 100000220).OrderBy(room=>room.MapId).ToArray();
        if(rooms.Length!=6||boss.MapId!=100000218||boss.Monsters.Length!=7||tail.Length!=2
            ||tail.Where((room,index)=>room.X!=boss.X+index+1||room.Y!=boss.Y||!room.Monsters.IsEmpty||!room.Companions.IsEmpty).Any()
            ||rooms.Count(room=>room.StormCleanup is not null)!=1
            ||!rooms.Any(room=>room.MapId==100000447+definition.Id-100000139&&room.StormCleanup is not null)
            ||rooms.Where(room=>room.MapId is >=100000218 and <=100000220).Any(room=>!room.PassiveObjectCodes.SequenceEqual(new uint[]{109051345}))
            ||boss.Monsters[6] is not {Code:109010261,Type:3,Dummy:false,AiScriptIndex:null}
            ||boss.Monsters.Take(6).Any(monster=>monster is not {Code:63035 or 63036,Type:0,Dummy:false,AiScriptIndex:null}))
            throw new InvalidDataException("Storm Lane hidden route lacks its fourth-room Prion and empty native tail");
        const string root="monster/kcontents3/stormlane/prion/";
        string monster=readText(root+"prion.mob"),arrival=readText(root+"action/incomming_1.act"),intro=readText(root+"action/incomming.act");
        string Normalize(string value)=>System.Text.RegularExpressions.Regex.Replace(value,@"\s+"," ").Trim();
        string trigger="[FRAME] 2 2 [WHICH] [ALL MONSTER TEAM] [CHECKUP] [DISTANCE] [>=] 10 [IS NOT INDEX] 109010261"
            +" [/IS NOT INDEX] [/CHECKUP] [DO BEHAVIOR] [CHECKUP OBJECT] 2 [DO BEHAVIOR] [ME] 3";
        string trigger110="[FRAME] 2 2 [WHICH] [ALL MONSTER TEAM] [/WHICH] [CHECKUP] [DISTANCE] [>=] 10 [NOT] [IS INDEX] 109010261"
            +" [/IS INDEX] [/CHECKUP] [DO BEHAVIOR] `CHECKUP OBJECT` 2 [DO BEHAVIOR] `ME` 3";
        var behaviors=Matches(arrival,@"^\[BEHAVIOR\]\s*(.*?)^\[/BEHAVIOR\]").ToArray();
        // [TRIGGER] inside a behavior toggles another trigger; it does not
        // begin a top-level condition block with its own closing tag.
        string conditions=arrival;
        foreach(var behavior in behaviors.Reverse())conditions=conditions.Remove(behavior.Index,behavior.Length);
        var triggers=Matches(conditions,@"^\[TRIGGER\]\s*(.*?)^\[/TRIGGER\]").ToArray();
        string actualTrigger=triggers.Length==3?Normalize(triggers[2].Groups[1].Value):"";
        if(Normalize(Block(monster,"etc action"))!="`Action/Incomming.act` `Action/Incomming_1.act`"
            ||behaviors.Length!=4||Normalize(behaviors[2].Groups[1].Value)!="[SET HP] 0"
            ||triggers.Length!=3||(actualTrigger!=trigger&&actualTrigger!=trigger110))
            throw new InvalidDataException("Prion arrival differs from its complete native trigger and zero-HP behavior");
        // The intro moves the boss marker from the empty tail onto its current
        // native boss cell. It does not require clearing the two unused maps.
        var introTriggers=Matches(intro,@"^\[TRIGGER\]\s*(.*?)^\[/TRIGGER\]").ToArray();
        var introBehaviors=Matches(intro,@"^\[BEHAVIOR\]\s*(.*?)^\[/BEHAVIOR\]").ToArray();
        string cell=$"{boss.X} {boss.Y}";
        int introIndex=boss.X==3?3:boss.Y==1?4:2;
        string introTrigger100=$"[LIMIT] 1 [IS GRID] {cell} [/IS GRID] [DO BEHAVIOR] [ME] {introIndex}";
        string introTrigger110=$"[LIMIT] 1 [IS GRID] [GRID] {cell} [/IS GRID] [DO BEHAVIOR] `ME` {introIndex}";
        string introBehavior100=$"[SET MINIMAP ICON] {cell} [IMAGE] `Interface2/minimap/dungeon/TerritoryCombat.img` 22 [SET MINIMAP ICON] 4 1 [NONE] [SET MINIMAP ICON] 4 0 [NONE] [SET MINIMAP ICON] 5 0 [NONE]";
        string introBehavior110=$"[SET MINIMAP ICON] [GRID] {cell} [IMAGE] `Interface2/minimap/dungeon/TerritoryCombat.img` 22 [/SET MINIMAP ICON] [SET MINIMAP ICON] [GRID] 4 1 [INIT] [/SET MINIMAP ICON] [SET MINIMAP ICON] [GRID] 4 0 [INIT] [/SET MINIMAP ICON] [SET MINIMAP ICON] [GRID] 5 0 [INIT] [/SET MINIMAP ICON]";
        if(introTriggers.Length!=5||introBehaviors.Length!=5
            ||!introTriggers.Any(row=>Normalize(row.Groups[1].Value) is var v&&(v==introTrigger100||v==introTrigger110))
            ||!introBehaviors.Any(row=>Normalize(row.Groups[1].Value) is var b&&(b==introBehavior100||b==introBehavior110)))
            throw new InvalidDataException("Prion intro no longer identifies the native fourth room as the boss scene");
        // The ACT excludes targets closer than ten pixels; retain the exact
        // native placements rather than assuming every declared actor is hit.
        const string spawns="63035 1 0 381 206 0 1 1 `[fixed]` `[normal]` 63036 1 0 481 196 0 1 1 `[fixed]` `[normal]`"
            +" 63035 1 0 653 198 0 1 1 `[fixed]` `[normal]` 63036 1 0 517 361 0 1 1 `[fixed]` `[normal]`"
            +" 63036 1 0 671 369 0 1 1 `[fixed]` `[normal]` 63035 1 0 440 368 0 1 1 `[fixed]` `[normal]`"
            +" 109010261 1 0 504 275 0 1 1 `[fixed]` `[boss]`";
        if(Normalize(Block(readMap(100000218),"monster"))!=spawns)
            throw new InvalidDataException("Prion arrival target positions differ from its ten-pixel exclusion");
        return new(6,[0,1,2,3,4,5],Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(definition.ResourceHash+"\n"+monster+"\n"+arrival+"\n"+intro))));
    }
    internal static LocalDungeonCatalog ParseStormLaneResources(string world,string routes,Func<uint,string> readDungeon,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,string> readCleanup,Func<string,string> readStormText)
        =>new(null!){_snapshot=new(ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>>.Empty,
            ImmutableDictionary<ushort,SkyBranch>.Empty){StormLane=BuildStormLane(world,routes,readDungeon,readMap,knownMonster,readCleanup,readStormText)}};
}
