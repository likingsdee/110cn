using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public enum LocalOculusCellKind { Ordinary,GrimSeeker,Imposter,Kaiju,Soryun,Stairs }
public sealed record LocalOculusLayoutCell(LocalOculusGridPosition Position,LocalOculusCellKind Kind,uint Monster);
public sealed record LocalOculusLayout(Guid RunId,string SourceHash,uint RescueMonster,LocalDungeonDefinition Dungeon,
    ImmutableArray<LocalOculusLayoutCell> Cells);
public sealed record LocalOculusCellStatus(LocalOculusLayoutCell Cell,bool Defeated);

/// <summary>Published CN encounter counts/floor ranges, materialized once per
/// challenge. The deterministic random placement is local implementation policy;
/// it does not assign meanings to the five undocumented PVF spawn-plan columns.</summary>
public static class LocalOculusLayoutRules
{
    public const string Policy="PublishedCnOculusLayout/v2";

    public static LocalOculusModeDefinition? Resolve(ILocalOculusCatalog catalog,LocalOculusState? party)
    {
        if(party is null||catalog.Get(party.Mode) is not {} mode)return null;
        if(party.Layout is not {} layout)return mode;
        var expected=Create(mode,party.PartyId);
        if(layout.RunId!=party.PartyId||layout.SourceHash!=mode.SourceHash||layout.RescueMonster!=mode.Rules.ShopOpenMonsterId
            ||!layout.Cells.SequenceEqual(expected.Cells)||Digest(layout.Dungeon)!=Digest(expected.Dungeon))
            throw new InvalidDataException("Oculus layout differs from this challenge's complete prepared source");
        return mode with {Dungeon=layout.Dungeon};
    }

    public static LocalOculusLayout Create(LocalOculusModeDefinition mode,Guid runId)
    {
        if(!mode.UsesPublishedLayout||mode.Mode is not (2 or 6)||runId==Guid.Empty
            ||mode.Dungeon.MinimumLevel!=100||mode.SourceHash.Length!=64||mode.StartMaps.Length!=4
            ||mode.StartMaps.Select(position=>position.Floor).Distinct().Count()!=4
            ||mode.Dungeon.Rooms.Length!=47||mode.Rules.GrimSeekers.Length!=2
            ||mode.Rules.Imposters.Length!=2||mode.Rules.Kaiju.Length!=2||mode.Rules.SoryunMonsterIds.Length!=3)
            throw new InvalidDataException("Published Oculus layout requires its complete solo resources");
        var named=mode.Rules.GrimSeekers.Concat(mode.Rules.Imposters).Concat(mode.Rules.Kaiju).Select(row=>row.Id)
            .Concat(mode.Rules.SoryunMonsterIds).Append(mode.Rules.BossMonsterId).ToArray();
        if(named.Any(id=>id==0)||named.Distinct().Count()!=named.Length)
            throw new InvalidDataException("Oculus encounter families overlap or are missing");
        var rooms=mode.Dungeon.Rooms.ToDictionary(room=>new LocalOculusGridPosition(room.X,room.Y));
        if(rooms.Count!=47||mode.StartMaps.Any(position=>!rooms.ContainsKey(position))
            ||!rooms.Values.Any(room=>room.MapId==mode.ClearMapId&&new LocalOculusGridPosition(room.X,room.Y).Floor==3
                &&room.Monsters.Any(monster=>monster.Code==mode.Rules.BossMonsterId)))
            throw new InvalidDataException("Oculus source lacks its four starts or final boss");
        for(byte floor=0;floor<3;floor++)
            if(rooms.Keys.Count(position=>position.Floor==floor)!=15)
                throw new InvalidDataException("Oculus layout requires all fifteen rooms on each exploration floor");
        var draw=new Draw(runId,mode.SourceHash);var occupied=mode.StartMaps.ToHashSet();
        var cells=ImmutableArray.CreateBuilder<LocalOculusLayoutCell>();
        // Each configured encounter appears once. Two Grim Seekers occupy B1/B2;
        // each rare family occupies two distinct floors within B1..B3. Random
        // room/member order and distinct-floor choice are explicit local policy.
        PlacePair(mode.Rules.GrimSeekers,LocalOculusCellKind.GrimSeeker,[0,1]);
        PlacePair(mode.Rules.Imposters,LocalOculusCellKind.Imposter,[0,1,2]);
        PlacePair(mode.Rules.Kaiju,LocalOculusCellKind.Kaiju,[0,1,2]);
        Place(2,LocalOculusCellKind.Soryun,mode.Rules.SoryunMonsterIds[0]);
        for(byte floor=0;floor<3;floor++)Place(floor,LocalOculusCellKind.Stairs,0);
        var ordered=cells.OrderBy(cell=>cell.Position.Y).ThenBy(cell=>cell.Position.X).ToImmutableArray();
        foreach(var stair in ordered.Where(cell=>cell.Kind==LocalOculusCellKind.Stairs))
        {
            byte floor=stair.Position.Floor;
            if(mode.Rules.MoveObjects.Length<=floor||mode.Rules.MoveObjects[floor].Id==0
                ||!mode.WarpConditions.Contains(new(stair.Position,mode.StartMaps.Single(position=>position.Floor==floor+1))))
                throw new InvalidDataException("Oculus selected staircase has no prepared native warp edge");
        }
        string hash=Hash(Policy+"\n"+mode.SourceHash+"\n"+runId.ToString("N")+"\n"+JsonSerializer.Serialize(ordered));
        var materialized=rooms.Values.OrderBy(room=>room.Y).ThenBy(room=>room.X).ToImmutableArray();
        var start=materialized.Single(room=>room.X==mode.Dungeon.Start.X&&room.Y==mode.Dungeon.Start.Y);
        var dungeon=mode.Dungeon with {Rooms=materialized,Start=start,ResourceHash=hash};
        return new(runId,mode.SourceHash,mode.Rules.ShopOpenMonsterId,dungeon,ordered);

        void PlacePair(ImmutableArray<LocalOculusResourceValue> family,LocalOculusCellKind kind,byte[] floors)
        {
            Shuffle(floors);uint[] monsters=family.Select(row=>row.Id).ToArray();Shuffle(monsters);
            for(int index=0;index<monsters.Length;index++)Place(floors[index],kind,monsters[index]);
        }
        void Shuffle<T>(T[] values)
        {for(int index=values.Length-1;index>0;index--){int other=draw.Next(index+1);(values[index],values[other])=(values[other],values[index]);}}
        void Place(byte floor,LocalOculusCellKind kind,uint monster)
        {
            var choices=rooms.Keys.Where(position=>position.Floor==floor&&!occupied.Contains(position)
                    &&(kind==LocalOculusCellKind.Stairs||mode.EventSpawnMaps.Contains(rooms[position].MapId)
                        &&rooms[position].Monsters is [{AiScriptIndex:null,NativeSpawnIndex:null,Level:>0,BlocksRoom:true,Dummy:false},..]))
                .OrderBy(position=>position.Y).ThenBy(position=>position.X).ToArray();
            if(choices.Length==0)throw new InvalidDataException("Oculus floor has no unoccupied encounter room");
            var position=choices[draw.Next(choices.Length)];occupied.Add(position);cells.Add(new(position,kind,monster));
            if(kind==LocalOculusCellKind.Stairs)return;
            var room=rooms[position];
            // N29's ordinary source0 also creates the supplied code/level, then
            // initializes it through the real map row (position, AI and combat
            // participation). Source10000 instead marks an event actor and
            // skips that ordinary initialization; it is not a Boss spawn slot.
            // Keep the source row's PVF level rather than the player's level.
            rooms[position]=room with {Monsters=[new(monster,room.Monsters[0].Level,3)]};
        }
    }

    public static ImmutableArray<LocalOculusCellStatus> Status(LocalOculusState party,LocalDungeonState run)
    {
        if(party.Layout is not {} layout||layout.RunId!=run.RunId||party.PartyId!=run.RunId||party.Scenes is null)
            throw new InvalidDataException("Oculus room projection requires its admitted layout owner");
        return layout.Cells.Select(cell=>
        {
            bool dead=false;
            if(cell.Monster!=0)
                foreach(var source in LocalOculusSceneRules.Sources(party,run))
                {
                    var room=source.Definition!.Rooms.Single(value=>value.X==cell.Position.X&&value.Y==cell.Position.Y);
                    for(int index=0;index<room.Monsters.Length;index++)
                        if(room.Monsters[index].Code==cell.Monster&&source.DeadActors.Contains(checked((ushort)
                            (LocalDungeonNavigation.ActorBase(source with {Room=room})+index))))dead=true;
                }
            return new LocalOculusCellStatus(cell,dead);
        }).ToImmutableArray();
    }

    private static string Digest(LocalDungeonDefinition value)=>Hash(JsonSerializer.Serialize(value));
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private sealed class Draw
    {
        private uint state;
        public Draw(Guid run,string source)
        {state=BitConverter.ToUInt32(SHA256.HashData(Encoding.UTF8.GetBytes(Policy+run.ToString("N")+source)));if(state==0)state=0x9E3779B9;}
        public int Next(int bound)
        {
            uint limit=(uint)bound,threshold=unchecked(0u-limit)%limit,value;
            do{state^=state<<13;state^=state>>17;state^=state<<5;value=state;}while(value<threshold);
            return (int)(value%limit);
        }
    }
}
