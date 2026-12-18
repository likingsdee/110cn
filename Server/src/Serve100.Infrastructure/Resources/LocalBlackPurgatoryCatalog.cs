using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Read-only complete native layouts. Raw rates remain source data, never invented reward probabilities.</summary>
public sealed class LocalBlackPurgatoryCatalog : ILocalBlackPurgatoryCatalog
{
    public const string RulesPath="etc/semiraid/blackpurgatory/blackpurgatory.etc";
    private const int Budget=1024*1024;
    private static readonly (ushort Mode,uint Dungeon,string Kind,int Mazes)[] Supported=
        [(0,100000521,"normal",3),(2,100000526,"guide",2),(5,100000527,"squad",2),(6,100002663,"single",3)];
    private readonly PvfResourceProvider? _resources;
    private readonly bool _unlimitedChallenges;
    private readonly object _gate=new();
    private ImmutableArray<LocalBlackPurgatoryModeDefinition> _modes;
    public LocalBlackPurgatoryCatalog(PvfResourceProvider resources,bool unlimitedChallenges=false)
    {_resources=resources??throw new ArgumentNullException(nameof(resources));_unlimitedChallenges=unlimitedChallenges;}
    private LocalBlackPurgatoryCatalog(ImmutableArray<LocalBlackPurgatoryModeDefinition> modes)=>_modes=modes;
    public int Prepare()
    {
        lock(_gate)
        {
            if(!_modes.IsDefault)return _modes.Length;
            var resources=_resources!;var dungeons=resources.ReadIndex("dungeon",Budget);var maps=resources.ReadIndex("map",Budget);
            var monsters=resources.ReadIndex("monster",Budget);var aics=resources.ReadIndex("aicharacter",Budget);
            var texts=Supported.ToDictionary(row=>row.Dungeon,row=>dungeons.Entries.TryGetValue(row.Dungeon,out string? path)
                ?resources.ReadText(path,Budget):throw new InvalidDataException("Black Purgatory dungeon index is missing"));
            var mapTexts=new Dictionary<uint,string>();
            string ReadMap(uint id)
            {
                if(mapTexts.TryGetValue(id,out string? text))return text;
                if(mapTexts.Count>=256||!maps.Entries.TryGetValue(id,out string? path))throw new InvalidDataException("Black Purgatory map is absent or exceeds capacity");
                text=resources.ReadDungeonMapText(path,Budget);mapTexts.Add(id,text);return text;
            }
            _modes=Build(resources.ReadText(RulesPath,Budget),texts,ReadMap,id=>monsters.Entries.ContainsKey(id),id=>aics.Entries.ContainsKey(id),
                ReadQuota(resources.ReadText("etc/dungeonetc/dungeonincountinfo.etc",Budget)));
            if(_unlimitedChallenges)_modes=_modes.Select(mode=>mode with {Rules=mode.Rules with {UnlimitedChallenges=true}}).ToImmutableArray();
            return _modes.Length;
        }
    }
    public ImmutableArray<LocalBlackPurgatoryModeDefinition> Modes
    {get {lock(_gate)return !_modes.IsDefault?_modes:throw new InvalidOperationException("Black Purgatory catalog must be prepared before use");}}
    public LocalBlackPurgatoryModeDefinition? Get(ushort mode)=>Modes.SingleOrDefault(row=>row.Mode==mode);
    internal static LocalBlackPurgatoryCatalog Parse(string rules,IReadOnlyDictionary<uint,string> dungeons,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,bool> knownAic,LocalBlackPurgatoryEntryQuota? quota=null)
        =>new(Build(rules,dungeons,readMap,knownMonster,knownAic,quota));
    private static ImmutableArray<LocalBlackPurgatoryModeDefinition> Build(string text,IReadOnlyDictionary<uint,string> dungeons,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,bool> knownAic,LocalBlackPurgatoryEntryQuota? quota=null)
    {
        Bound(text);var result=ImmutableArray.CreateBuilder<LocalBlackPurgatoryModeDefinition>();
        foreach(var (mode,id,kind,mazeCount) in Supported)
        {
            if(ModeScalar(text,"dungeon index",mode)!=id||!dungeons.TryGetValue(id,out string? dungeon))throw new InvalidDataException("Black Purgatory mode dungeon mismatch");
            Bound(dungeon);
            if(LocalGameplayResourceText.Tag(Section(dungeon,"dungeon type"))!="black purgatory")throw new InvalidDataException("Black Purgatory dungeon type mismatch");
            var rules=new LocalBlackPurgatoryModeRules
            {
                EntryQuota=quota,NeedFatigue=U16(Positive(ModeScalar(text,"need fatigue",mode))),PlayTimeSeconds=Positive(ModeScalar(text,"limit play time",mode)),
                WarningPlayTimeSeconds=Positive(ModeScalar(text,"warning play time",mode)),MinimumMembers=U8(Positive(ModeScalar(text,"limit minimum member count",mode))),
                RecruitingArea=Area(text,"recruiting area"),WaitingArea=Area(text,"waiting area"),
                MovieTime=Positive(Scalar(text,"movie time")),EnterTime=Positive(Scalar(text,"enter time")),DisconnectWaitTime=Positive(Scalar(text,"disconnect wait time")),
                DisconnectRetryItemId=Id(ModeScalar(text,"disconnect retry item",mode)),BossMonsterId=Id(ModeScalar(text,"boss monster index",mode)),
                DarkMonsterIds=ModeIds(text,"dark monster index",mode),FollowerMonsterIds=ModeIds(text,"follower monster index",mode),
                ChieftainMonsterIds=ModeIds(text,"chieftain monster index",mode,true),NamedMonsterIds=ModeIds(text,"named monster index",mode,true),
                RescueTriggerMonsterId=Id(ModeScalar(text,"apc rescue trigger monster index",mode)),
                SourceCoinLimit=U8(Positive(Scalar(dungeon,"coin limit"))),SourcePathgateObjectsRaw=Values(dungeon,"pathgate object"),SourceHash=Hash(text+"\n"+dungeon+"\n"+quota?.SourceHash)
            };
            if(rules.MinimumMembers>4||rules.WarningPlayTimeSeconds>=rules.PlayTimeSeconds||rules.SourcePathgateObjectsRaw.Length!=10)
                throw new InvalidDataException("Black Purgatory admission or pathgate declaration is unsupported");
            foreach(uint monster in rules.DarkMonsterIds.Concat(rules.FollowerMonsterIds).Concat(rules.ChieftainMonsterIds).Concat(rules.NamedMonsterIds)
                .Append(rules.BossMonsterId).Append(rules.RescueTriggerMonsterId))if(!knownMonster(monster))throw new InvalidDataException("Black Purgatory role references missing monster");
            var mazeSections=Regex.Split(dungeon,@"(?im)^\[maze info\]\s*$");
            if(mazeSections.Length!=mazeCount+1)throw new InvalidDataException("Black Purgatory maze count changed");
            var plans=Plans(text,kind);if(plans.Length!=mazeCount)throw new InvalidDataException("Black Purgatory maze-specific rules count mismatch");
            var warps=Warps(dungeon);var mazes=ImmutableArray.CreateBuilder<LocalBlackPurgatoryMazeDefinition>();
            for(int at=0;at<mazeCount;at++)
            {
                string mazeText=mazeSections[at+1];
                var events=ImmutableDictionary.CreateBuilder<uint,ImmutableArray<LocalBlackPurgatoryEventPosition>>();
                var definition=LocalDungeonCatalog.ParseDefinition(id,dungeon,map=>
                {
                    string mapText=readMap(map);Bound(mapText);var blocks=LocalGameplayResourceText.Blocks(mapText,"event monster position");
                    if(blocks.Length>1)throw new InvalidDataException("Black Purgatory event position declaration is repeated");
                    if(blocks.Length==1)
                    {
                        var values=LocalGameplayResourceText.Integers(blocks[0]);
                        if(values.Length==0||values.Length%3!=0||values.Length>192)throw new InvalidDataException("Black Purgatory event positions require complete XYZ triples");
                        events.Add(map,Enumerable.Range(0,values.Length/3).Select(i=>new LocalBlackPurgatoryEventPosition(values[i*3],values[i*3+1],values[i*3+2])).ToImmutableArray());
                    }
                    return mapText;
                },knownMonster,at,true,knownAic)??throw new InvalidDataException("Black Purgatory maze is absent");
                if(definition.MinimumLevel!=100||definition.Difficulty!=2||!definition.QuestConnections.IsEmpty)throw new InvalidDataException("Black Purgatory level difficulty or qualification mismatch");
                var starts=Positions(Values(mazeText,"start map"));var clear=Values(mazeText,"clear map");
                if(clear.Length!=2)throw new InvalidDataException("Black Purgatory clear map width is invalid");
                uint clearMap=Id(clear[0]);
                if(definition.Rooms.Count(room=>room.MapId==clearMap&&room.X==definition.BossX&&room.Y==definition.BossY)!=1)
                    throw new InvalidDataException("Black Purgatory terminal map and boss position disagree");
                ValidateSpecification(mazeText,definition);Reachable(definition,starts,warps);var plan=plans[at];
                var mapIds=definition.Rooms.Select(room=>room.MapId).ToHashSet();
                if(plan.BreakInMapIds.Concat(plan.DarkMonsterMapIds).Concat(plan.SelectApcMapIds).Concat(plan.FixedApcMapIds).Any(map=>!mapIds.Contains(map))
                    ||plan.BreakInMonsterIds.Any(monster=>!knownMonster(monster)))throw new InvalidDataException("Black Purgatory maze plan references absent map or monster");
                if(plan.BreakInMapIds.Concat(plan.DarkMonsterMapIds).Concat(plan.SelectApcMapIds).Concat(plan.FixedApcMapIds).Any(map=>!events.ContainsKey(map)))
                    throw new InvalidDataException("Black Purgatory dynamic map has no event spawn positions");
                string hash=Hash("BlackPurgatory/v1\n"+mode+"\n"+rules.SourceHash+"\n"+plan.SourceHash+"\n"+definition.ResourceHash);
                definition=definition with {UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,EntryFatigueCost=rules.NeedFatigue,RoomFatigueCost=0,SelectableDifficulties=[2],ResourceHash=hash};
                mazes.Add(new(definition,starts,warps,clearMap,clear[1],events.ToImmutable(),plan,hash));
            }
            result.Add(new(mode,id,rules,mazes.ToImmutable()));
        }
        return result.ToImmutable();
    }
    private static ImmutableArray<LocalBlackPurgatoryMazeRules> Plans(string text,string kind)
    {
        string body=Section(text,"maze specific info");var headers=Regex.Matches(body,@"(?im)^\[(normal|guide|squad|single)\][ \t]*$");
        if(headers.Count!=4||headers.Cast<Match>().Select(row=>row.Groups[1].Value).Distinct().Count()!=4)throw new InvalidDataException("Black Purgatory maze plan modes are invalid");
        int at=Enumerable.Range(0,headers.Count).Single(i=>headers[i].Groups[1].Value==kind);
        string part=body[(headers[at].Index+headers[at].Length)..(at+1<headers.Count?headers[at+1].Index:body.Length)];
        var rows=Regex.Matches(part,@"\G\s*\[maze\]\s*(.*?)\[/maze\]\s*",RegexOptions.Singleline);
        if(rows.Count==0||rows[^1].Index+rows[^1].Length!=part.Length)throw new InvalidDataException("Black Purgatory maze plan is incomplete");
        return rows.Select(row=>
        {
            string value=row.Groups[1].Value;var rates=OptionalValues(value,"break-in rate");
            var maps=OptionalValues(value,"break-in map index").Select(Id).ToImmutableArray();
            var monsters=OptionalValues(value,"break-in monster index").Select(Id).ToImmutableArray();
            if(rates.Length!=maps.Length||rates.Any(rate=>rate is <0 or >100)||rates.Length!=0&&monsters.Length!=rates.Length*2)
                throw new InvalidDataException("Black Purgatory break-in plan columns disagree");
            return new LocalBlackPurgatoryMazeRules(rates,maps,OptionalValues(value,"dark monster map index").Select(Id).ToImmutableArray(),
                OptionalValues(value,"select map index for apc").Select(Id).ToImmutableArray(),Values(value,"fix map index for apc").Select(Id).ToImmutableArray(),monsters,Hash(value));
        }).ToImmutableArray();
    }
    private static void ValidateSpecification(string text,LocalDungeonDefinition definition)
    {
        string body=Section(text,"map specification");var rows=Regex.Matches(body,@"\G\s*`(?:map|boss)`\s+(\d+)\s+(\d+)\s+(\d+)\s*");
        if(rows.Count!=definition.Rooms.Length||rows.Count==0||rows[^1].Index+rows[^1].Length!=body.Length
            ||rows.Cast<Match>().Select(row=>(row.Groups[1].Value,row.Groups[2].Value)).Distinct().Count()!=rows.Count)
            throw new InvalidDataException("Black Purgatory map specification is incomplete or repeated");
    }
    private static ImmutableArray<LocalBlackPurgatoryWarpCondition> Warps(string text)
    {
        var blocks=LocalGameplayResourceText.Blocks(text,"warp map condition");if(blocks.Length==0)return [];
        if(blocks.Length!=1)throw new InvalidDataException("Black Purgatory warp list is repeated");string body=blocks[0];
        var rows=Regex.Matches(body,@"\G\s*\[source grid pos\]\s+(\d+)\s+(\d+)\s+\[dest grid pos\]\s+(\d+)\s+(\d+)\s*");
        if(rows.Count==0||rows.Count>256||rows[^1].Index+rows[^1].Length!=body.Length)throw new InvalidDataException("Black Purgatory warp list is incomplete");
        var result=rows.Select(row=>new LocalBlackPurgatoryWarpCondition(new(U8(Int(row.Groups[1].Value)),U8(Int(row.Groups[2].Value))),new(U8(Int(row.Groups[3].Value)),U8(Int(row.Groups[4].Value))))).ToImmutableArray();
        // The shipped branched route declares the terminal (13,1)->(14,1)
        // edge twice. Keep both source rows; traversal only tests membership.
        return result;
    }
    private static void Reachable(LocalDungeonDefinition definition,ImmutableArray<LocalBlackPurgatoryGridPosition> starts,ImmutableArray<LocalBlackPurgatoryWarpCondition> warps)
    {
        var rooms=definition.Rooms.ToDictionary(room=>new LocalBlackPurgatoryGridPosition(room.X,room.Y));
        if(starts.Any(start=>!rooms.ContainsKey(start))||warps.Any(edge=>!rooms.ContainsKey(edge.Source)||!rooms.ContainsKey(edge.Destination)))throw new InvalidDataException("Black Purgatory start or warp leaves maze");
        var visited=new HashSet<LocalBlackPurgatoryGridPosition>{starts[0]};var pending=new Queue<LocalBlackPurgatoryGridPosition>();pending.Enqueue(starts[0]);
        while(pending.TryDequeue(out var source))foreach(var target in rooms)
        {
            (int exit,int entry)=((int)target.Key.X-source.X,(int)target.Key.Y-source.Y) switch {(1,0)=>(1,4),(0,-1)=>(2,8),(-1,0)=>(4,1),(0,1)=>(8,2),_=>(0,0)};
            if((exit!=0&&(rooms[source].Gates&exit)!=0&&(target.Value.Gates&entry)!=0||warps.Any(edge=>edge.Source==source&&edge.Destination==target.Key))&&visited.Add(target.Key))pending.Enqueue(target.Key);
        }
        if(visited.Count!=rooms.Count)throw new InvalidDataException("Black Purgatory maze has unreachable rooms");
    }
    private static ImmutableArray<LocalBlackPurgatoryGridPosition> Positions(ImmutableArray<int> values)
    {
        if(values.Length==0||values.Length%2!=0||values.Length>512)throw new InvalidDataException("Black Purgatory coordinate list is invalid");
        var result=Enumerable.Range(0,values.Length/2).Select(i=>new LocalBlackPurgatoryGridPosition(U8(values[i*2]),U8(values[i*2+1]))).ToImmutableArray();
        if(result.Distinct().Count()!=result.Length)throw new InvalidDataException("Black Purgatory start is repeated");return result;
    }
    private static ImmutableArray<uint> ModeIds(string text,string tag,ushort mode,bool optional=false)
    {
        var result=ModeRows(text,tag,mode,optional).Select(row=>Id(row[1])).ToImmutableArray();
        if(result.Distinct().Count()!=result.Length)throw new InvalidDataException("Black Purgatory role identity is repeated: "+tag);return result;
    }
    private static int ModeScalar(string text,string tag,ushort mode)
    {
        var rows=ModeRows(text,tag,mode);var values=rows.Select(row=>row[1]).Distinct().ToArray();
        if(values.Length!=1||rows.Length!=1&&tag!="limit minimum member count")throw new InvalidDataException("Black Purgatory conflicting or repeated mode scalar: "+tag);return values[0];
    }
    private static ImmutableArray<ImmutableArray<int>> ModeRows(string text,string tag,ushort mode,bool optional=false)
    {
        var result=ImmutableArray.CreateBuilder<ImmutableArray<int>>();
        foreach(string block in LocalGameplayResourceText.Blocks(text,tag))
        {
            var values=LocalGameplayResourceText.Integers(block);if(values.Length==0||values.Length%2!=0||values.Length>4096)throw new InvalidDataException("Black Purgatory mode row width invalid: "+tag);
            for(int at=0;at<values.Length;at+=2)if(values[at]==mode)result.Add(values.Slice(at,2));
        }
        if(!optional&&result.Count==0)throw new InvalidDataException("Black Purgatory mode rule missing: "+tag);return result.ToImmutable();
    }
    private static LocalBlackPurgatoryAreaPosition Area(string text,string tag)
    {var row=Values(text,tag);if(row.Length!=4)throw new InvalidDataException("Black Purgatory area width invalid");return new(U8(row[0]),U8(row[1]),U16(row[2]),U16(row[3]));}
    private static ImmutableArray<int> OptionalValues(string text,string tag)=>LocalGameplayResourceText.Blocks(text,tag).Length==0?[]:Values(text,tag);
    private static ImmutableArray<int> Values(string text,string tag)
    {var result=LocalGameplayResourceText.Integers(Section(text,tag));if(result.Length>4096)throw new InvalidDataException("Black Purgatory declaration exceeds capacity");return result;}
    private static string Section(string text,string tag)
    {var blocks=LocalGameplayResourceText.Blocks(text,tag);return blocks.Length==1?blocks[0]:throw new InvalidDataException("Black Purgatory declaration missing or repeated: "+tag);}
    private static int Scalar(string text,string tag)
    {var values=Values(text,tag);return values.Length==1?values[0]:throw new InvalidDataException("Black Purgatory scalar width invalid: "+tag);}
    private static int Int(string value)=>int.Parse(value,CultureInfo.InvariantCulture);
    private static int Positive(int value)=>value>0?value:throw new InvalidDataException("Black Purgatory value must be positive");
    private static uint Id(int value)=>(uint)Positive(value);
    private static byte U8(int value)=>value is >=0 and <=255?(byte)value:throw new InvalidDataException("Black Purgatory value exceeds U8");
    private static ushort U16(int value)=>value is >=0 and <=65535?(ushort)value:throw new InvalidDataException("Black Purgatory value exceeds U16");
    private static void Bound(string text){if(text.Length>Budget)throw new InvalidDataException("Black Purgatory text exceeds capacity");}
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static LocalBlackPurgatoryEntryQuota ReadQuota(string text)
    {
        Bound(text);var values=Values(text,"dungeon incount info");LocalBlackPurgatoryEntryQuota? found=null;
        for(int at=0;at<values.Length;)
        {
            int start=at;if(values.Length-at<2)throw new InvalidDataException("Dungeon incount group header is truncated");
            int kind=values[at++],count=values[at++];
            if(count is <1 or >256||values.Length-at<count+3)throw new InvalidDataException("Dungeon incount group is truncated");
            var ids=values.Slice(at,count);at+=count;int daily=values[at++],reset=values[at++],weekly=values[at++];
            if(!ids.Contains(100000521))continue;
            if(found is not null||kind!=0||!ids.SequenceEqual(new[]{100000521,100000526,100000527,100002663})||daily!=1||reset!=0||weekly!=2)
                throw new InvalidDataException("Black Purgatory shared incount group changed");
            found=new((byte)daily,(byte)weekly,values.Slice(start,at-start),Hash(text));
        }
        return found??throw new InvalidDataException("Black Purgatory shared incount group is missing");
    }
}
