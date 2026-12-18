using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private const string SirocoLocalPlacementPolicy="LocalFirstDeclaredTuplePairAStartPairBBossAppendV1";
    private static bool SirocoRandomSource(uint id)=>id is 100000236 or 100000261 or 100000262 or 100000263 or 100000264 or 100000272
        or 100000348 or 100000359 or 100000360 or 100000361 or 100000362 or 100000370
        or 100000392 or 100000403 or 100000404 or 100000405 or 100000406 or 100000414
        or 100000452 or 100000463 or 100000464 or 100000465 or 100000466 or 100000474;

    // PairA/PairB names retain the unverified native column semantics.
    private sealed record SirocoMazePlacement(uint Dungeon,int CoordinateRow,
        LocalRaidRandomBossCoordinates Raw,uint Monster,string MonsterEntrySha256)
    {
        internal byte[] IdentityBytes=>SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',
            SirocoLocalPlacementPolicy,Dungeon.ToString(CultureInfo.InvariantCulture),CoordinateRow.ToString(CultureInfo.InvariantCulture),
            FormattableString.Invariant($"{Raw.RawA},{Raw.RawB},{Raw.RawC},{Raw.RawD}"),Monster.ToString(CultureInfo.InvariantCulture),MonsterEntrySha256.ToUpperInvariant())));
    }
    internal sealed record SirocoRandomBossLayout(LocalDungeonDefinition Definition,string Policy,
        int CoordinateRow,LocalRaidRandomBossCoordinates OriginalRaw,uint Monster,string MonsterEntrySha256,
        int ExistingType3Count,int ExistingBlockingType3Count)
    {
        internal int FinalType3Count=>ExistingType3Count+1;
        internal int FinalBlockingType3Count=>ExistingBlockingType3Count+1;
    }

    // This is a resource materialization entry, not dungeon admission or rewards.
    // monsterEntrySha256 and knownMonster must come from the same actual provider.
    internal static SirocoRandomBossLayout ParseSirocoLocalRandomBossDefinition(byte raidType,uint id,string text,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,string> monsterEntrySha256,
        Func<uint,bool>? knownAic,Func<uint,string?> objectTypes)
        =>ParseSirocoLocalRandomBossDefinitions(raidType,id,text,readMap,knownMonster,monsterEntrySha256,knownAic,objectTypes)[0];

    internal static ImmutableArray<SirocoRandomBossLayout> ParseSirocoLocalRandomBossDefinitions(byte raidType,uint id,string text,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,string> monsterEntrySha256,
        Func<uint,bool>? knownAic,Func<uint,string?> objectTypes)
    {
        if(raidType!=6||!SirocoRandomSource(id)||text.Length>Budget||Match(text,@"(?i)^\[maze info\]\s*$").Success)
            throw new InvalidDataException("Local random Siroco placement requires an explicit indexed top-level raid source");
        foreach(string tag in new[]{"size","greed","map specification","/map specification","start map","/start map","boss map","/boss map"})
            if(Matches(text,@"^\["+Regex.Escape(tag)+@"\]\s*$").Count()!=1)
                throw new InvalidDataException("Local random Siroco source requires a complete unique declaration: "+tag);
        // The ordinary parser selects known rows; this dedicated source
        // must also reject residual grammar and validate unselected aliases.
        string specification=Block(text,"map specification");
        const string rowPattern="`(?:map|boss|layered)`\\s+(\\d+)\\s+(\\d+)\\s+(\\d+(?:\\s+\\d+)*)";
        var declaredRows=Matches(specification,rowPattern).ToArray();
        if(declaredRows.Length==0||!string.IsNullOrWhiteSpace(Regex.Replace(specification,rowPattern,"",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1))))
            throw new InvalidDataException("Local random Siroco map specification contains unsupported residual data");
        foreach(var row in declaredRows)
        foreach(Match atom in Matches(row.Groups[3].Value,@"\d+"))
        {
            if(!uint.TryParse(atom.Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint map)||map==0)
                throw new InvalidDataException("Local random Siroco map reference is invalid");
            _=readMap(map);
        }
        var declaration=LocalRaidDungeonCatalog.ParseRandomBoss(text,knownMonster)
            ??throw new InvalidDataException("Local random placement requires the actual random-boss declaration");
        string bossEntryHash=monsterEntrySha256(declaration.Monster);
        if(bossEntryHash.Length!=64||!bossEntryHash.All(Uri.IsHexDigit)||objectTypes(declaration.Monster) is not null)
            throw new InvalidDataException("Random boss requires its actual source hash and a non-object monster template");
        var results=ImmutableArray.CreateBuilder<SirocoRandomBossLayout>(declaration.Coordinates.Length);
        for(int coordinateRow=0;coordinateRow<declaration.Coordinates.Length;coordinateRow++)
        {
            var raw=declaration.Coordinates[coordinateRow];
            var placement=new SirocoMazePlacement(id,coordinateRow,raw,declaration.Monster,bossEntryHash);
            var definition=ParseMazeDefinition(id,text,text,0,readMap,knownMonster,true,knownAic,objectTypes,placement);
            if(coordinateRow==0)
            {
                var cells=definition.Rooms.Select(r=>(r.X,r.Y)).ToHashSet();
                if(declaration.Coordinates.Any(row=>!cells.Contains((row.RawA,row.RawB))||!cells.Contains((row.RawC,row.RawD))))
                    throw new InvalidDataException("Every preserved random tuple must reference actual declared map cells");
            }
            var room=definition.Rooms.Single(r=>r.X==raw.RawC&&r.Y==raw.RawD);
            if(definition.Rooms.SelectMany(r=>r.Monsters).Count(m=>m.Code==declaration.Monster)!=1
                ||room.Monsters.Count(m=>m.Code==declaration.Monster&&m.Type==3&&m.BlocksRoom&&!m.Dummy)!=1)
                throw new InvalidDataException("Materialized declared boss must be unique and actually block the selected room");
            ValidateSirocoLocalConnectivity(definition);
            definition=definition with {UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,EntryFatigueCost=0,RoomFatigueCost=0};
            results.Add(new(definition,SirocoLocalPlacementPolicy,coordinateRow,raw,declaration.Monster,bossEntryHash,
                room.Monsters.Count(m=>m.Type==3)-1,room.Monsters.Count(m=>m.Type==3&&m.BlocksRoom)-1));
        }
        return results.ToImmutable();
    }

    private static void ValidateSirocoLocalConnectivity(LocalDungeonDefinition definition)
    {
        var ordered=LocalDungeonNavigation.OrderedRooms(definition);
        var rooms=ordered.ToDictionary(r=>((int)r.X,(int)r.Y));
        var seen=new HashSet<(int,int)>{(definition.Start.X,definition.Start.Y)};
        var pending=new Queue<(int,int)>();pending.Enqueue((definition.Start.X,definition.Start.Y));
        while(pending.TryDequeue(out var at))
            foreach(var (dx,dy,exit,entry) in new[]{(1,0,1,4),(0,-1,2,8),(-1,0,4,1),(0,1,8,2)})
            {
                var target=(at.Item1+dx,at.Item2+dy);
                if(rooms.TryGetValue(target,out var next)&&(rooms[at].Gates&exit)!=0&&(next.Gates&entry)!=0&&seen.Add(target))
                    pending.Enqueue(target);
            }
        if(seen.Count!=rooms.Count||!seen.Contains((definition.BossX,definition.BossY)))
            throw new InvalidDataException("Local Siroco policy start must reach every declared room and the blocking boss through reciprocal gates");
    }
}
