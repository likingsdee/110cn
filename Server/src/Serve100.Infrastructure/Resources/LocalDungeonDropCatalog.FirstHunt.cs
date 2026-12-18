using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;
public sealed partial class LocalDungeonDropCatalog
{
    public ILocalDungeonFirstHuntPolicy? FirstHuntPolicy=>Current.FirstHunts;
    // First-hunt identity covers ordinary drops plus quest-only and static chest
    // sources. 110CN currently prepares 4108 total rows, of which only 3743
    // consume ordinary drop pools; keep their independent 4096-row bound.
    private const int MaximumFirstHuntDefinitions = 8192;
    private static ImmutableArray<LocalDungeonDefinition> FirstHuntDefinitions(IEnumerable<LocalDungeonDefinition> definitions)
    {
        var rows=definitions.Take(MaximumFirstHuntDefinitions+1).OrderBy(d=>d.Id).ThenBy(d=>d.MazeIndex).ToImmutableArray();
        if(rows.IsEmpty||rows.Length>MaximumFirstHuntDefinitions)
            throw new InvalidDataException($"First-hunt source preparation capacity is invalid: observed={rows.Length}, maximum={MaximumFirstHuntDefinitions}");
        if(rows.FirstOrDefault(d=>!HashValid(d.ResourceHash)
            ||d.ResourceVariant!=0&&d.Id!=LocalWisdomRules.Dungeon&&!LocalRubyCurse.Supported(d.Id)) is {} invalid)
            throw new InvalidDataException($"First-hunt source identity is invalid: dungeon={invalid.Id}, maze={invalid.MazeIndex}, variant={invalid.ResourceVariant}");
        // Different quest qualifications may reference the same prepared maze.
        // Preserve every exact candidate, but never merge different resources.
        if(rows.GroupBy(d=>(d.Id,d.MazeIndex,d.ResourceVariant))
            .Any(group=>group.Select(d=>d.ResourceHash).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any()))
            throw new InvalidDataException("First-hunt aliases reference conflicting maze resources");
        return rows;
    }
    private static Snapshot WithFirstHunts(Snapshot snapshot,ImmutableArray<LocalDungeonDefinition> sources)
    {
        if(snapshot.Native is not {} native||native.Auxiliary.FirstBossNamedMobHunting.IsEmpty)return snapshot;
        var policy=new FirstHuntSource(sources,native.Auxiliary.FirstBossNamedMobHunting,snapshot.MonsterTemplates);
        return snapshot with {FirstHunts=policy,Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Hash+"\n"+policy.Hash)))};
    }
    private sealed class FirstHuntSource:ILocalDungeonFirstHuntPolicy
    {
        private readonly ImmutableDictionary<(uint,byte,uint),ImmutableArray<LocalDungeonDefinition>> _current;
        private readonly ImmutableDictionary<(uint,byte,string),ImmutableArray<LocalDungeonDefinition>> _history;
        private readonly LocalMonsterTemplateDropCatalog? _monsters;
        public string Hash {get;}
        public uint BossMultiplier {get;}
        public uint NamedMultiplier {get;}
        internal FirstHuntSource(ImmutableArray<LocalDungeonDefinition> definitions,ImmutableArray<int> weights,
            LocalMonsterTemplateDropCatalog? monsters)
        {
            if(weights.Length!=2||weights.Any(w=>w<0))throw new InvalidDataException("First-hunt weights require two nonnegative native integers");
            BossMultiplier=(uint)weights[0];NamedMultiplier=(uint)weights[1];_monsters=monsters;
            _current=definitions.GroupBy(d=>(d.Id,d.MazeIndex,d.ResourceVariant)).ToImmutableDictionary(g=>g.Key,g=>g.ToImmutableArray());
            _history=definitions.GroupBy(d=>(d.Id,d.MazeIndex,d.ResourceHash.ToUpperInvariant()))
                .ToImmutableDictionary(g=>g.Key,g=>g.ToImmutableArray());
            string rows=string.Join('\n',definitions.OrderBy(d=>d.Id).ThenBy(d=>d.MazeIndex).ThenBy(d=>d.ResourceVariant)
                .Select(d=>$"{d.Id}:{d.MazeIndex}:{d.ResourceVariant}:{d.Difficulty}:{string.Join(',',d.SelectableDifficulties)}:{d.UsesOrdinaryRewards}:{d.UsesOrdinaryMonsterDrops}:{d.DisableDrops}:{d.ResourceHash}"));
            string identity=LocalDungeonFirstHuntRules.Version+"\n"+BossMultiplier.ToString(CultureInfo.InvariantCulture)+"/"
                +NamedMultiplier.ToString(CultureInfo.InvariantCulture)+"\n"+(monsters?.Hash??"no-mon-metadata")+"\n"+rows;
            Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        }
        public bool IsNamed(uint code)=>LocalDungeonFirstHuntRules.LegacyNamed(code)||_monsters?.IsNamed(code)==true;
        public bool Matches(LocalDungeonDefinition definition)=>_current.TryGetValue((definition.Id,definition.MazeIndex,definition.ResourceVariant),out var known)
            &&known.Any(candidate=>candidate.MatchesPreparedVariant(definition));
        public bool TryHistoricalDifficulty(LocalDungeonDeathReceiptInput input,out byte difficulty)
        {
            difficulty=0;
            if(!_history.TryGetValue((input.Dungeon,input.MazeIndex,input.ResourceHash.ToUpperInvariant()),out var definitions))return false;
            var matches=definitions.Where(d=>d.Difficulty<=4&&LocalDungeonNavigation.OrderedRooms(d).Any(room=>room.X==input.RoomX&&room.Y==input.RoomY
                &&LocalDungeonCombatRules.RoomMaps(room).SequenceEqual(input.Maps)
                &&room.Monsters.Any(m=>m.Code==input.Code&&m.Type==input.Type&&m.BlocksRoom==input.BlocksRoom
                    &&!m.Dummy&&m.AiScriptIndex is null&&m.HellPhase==0)))
                .SelectMany(d=>d.SelectableDifficulties.Prepend(d.Difficulty)).Distinct().ToArray();
            if(matches.Length!=1)return false;
            difficulty=matches[0];return true;
        }
    }
}
