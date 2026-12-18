using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Prepares the three base Oculus modes once; request paths only query immutable data.</summary>
public sealed class LocalOculusCatalog : ILocalOculusCatalog
{
    private const int Budget=1024*1024;
    private const string RulesPath="etc/semiraid/theoculus/theoculus.etc";
    private static readonly (ushort Mode,uint Dungeon,string Plan)[] Supported=
        [(0,100000007,"normal"),(2,400000389,"guide"),(6,100002669,"single")];
    private readonly PvfResourceProvider? _resources;
    private readonly bool _unlimitedChallenges;
    private readonly object _gate=new();
    private ImmutableArray<LocalOculusModeDefinition> _modes;

    public LocalOculusCatalog(PvfResourceProvider resources,bool unlimitedChallenges=false)
    {_resources=resources??throw new ArgumentNullException(nameof(resources));_unlimitedChallenges=unlimitedChallenges;}
    private LocalOculusCatalog(ImmutableArray<LocalOculusModeDefinition> modes)=>_modes=modes;

    public int Prepare()
    {
        lock(_gate)
        {
            if(!_modes.IsDefault)return _modes.Length;
            var resources=_resources!;
            var dungeons=resources.ReadIndex("dungeon",Budget);
            var maps=resources.ReadIndex("map",Budget);
            var monsters=resources.ReadIndex("monster",Budget);
            var aics=resources.ReadIndex("aicharacter",Budget);
            var texts=new Dictionary<uint,string>();
            foreach(var (_,id,_) in Supported)
            {
                if(!dungeons.Entries.TryGetValue(id,out string? path))throw new InvalidDataException("Oculus dungeon is missing from its resource index");
                texts.Add(id,resources.ReadText(path,Budget));
            }
            var mapTexts=new Dictionary<uint,string>();
            string ReadMap(uint id)
            {
                if(mapTexts.TryGetValue(id,out string? text))return text;
                if(mapTexts.Count>=3*256||!maps.Entries.TryGetValue(id,out string? path))
                    throw new InvalidDataException("Oculus map is missing or exceeds preparation capacity");
                text=resources.ReadDungeonMapText(path,Budget);mapTexts.Add(id,text);return text;
            }
            _modes=Build(resources.ReadText(RulesPath,Budget),texts,ReadMap,
                id=>monsters.Entries.ContainsKey(id),id=>aics.Entries.ContainsKey(id));
            if(_unlimitedChallenges)_modes=_modes.Select(mode=>mode with {Rules=mode.Rules with {UnlimitedChallenges=true}}).ToImmutableArray();
            return _modes.Length;
        }
    }

    public ImmutableArray<LocalOculusModeDefinition> Modes
    {
        get
        {
            lock(_gate)
            {
                if(_modes.IsDefault)throw new InvalidOperationException("Oculus catalog must be prepared before use");
                return _modes;
            }
        }
    }
    public LocalOculusModeDefinition? Get(ushort mode)=>Modes.SingleOrDefault(row=>row.Mode==mode);

    internal static LocalOculusCatalog Parse(string rules,IReadOnlyDictionary<uint,string> dungeons,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,bool>? knownAic=null)
        =>new(Build(rules,dungeons,readMap,knownMonster,knownAic));

    private static ImmutableArray<LocalOculusModeDefinition> Build(string text,IReadOnlyDictionary<uint,string> dungeons,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,bool>? knownAic)
    {
        Bounded(text);
        var shared=new LocalOculusSharedRules
        {
            ImpostersBuffRaw=Values(text,"imposters buff",5),
            AttackBonusDamageRateRaw=Values(text,"attack bonus damage rate",2),
            ExtraAttackBonusDamageRateRaw=Values(text,"extra attack bonus damage rate",2),
            DisconnectWaitTime=Positive(Scalar(text,"disconnect wait time")),
            DisconnectRetryItemId=Id(Scalar(text,"disconnect retry item")),
            MovieTime=Positive(Scalar(text,"movie time")),EnterTime=Positive(Scalar(text,"enter time")),
            EffectPassiveObjectId=Id(Scalar(text,"effect passive object index")),
            EffectSettingRaw=Values(text,"effect setting",6),RepairMachineIndex=Id(Scalar(text,"repair machine index")),
            WarningPrayerRates=Values(text,"warning prayer rate",3),SourceHash=Hash(text)
        };
        var result=ImmutableArray.CreateBuilder<LocalOculusModeDefinition>(Supported.Length);
        foreach(var (mode,id,planKind) in Supported)
        {
            if(Id(ModeScalar(text,"dungeon index",mode))!=id||!dungeons.TryGetValue(id,out string? dungeonText))
                throw new InvalidDataException("Oculus mode does not resolve its declared dungeon");
            Bounded(dungeonText);
            if(Regex.Matches(dungeonText,@"(?im)^\[maze info\]\s*$").Count!=1)
                throw new InvalidDataException("Oculus base mode requires one complete maze");
            var rules=new LocalOculusModeRules
            {
                PlayTimeSeconds=Positive(ModeScalar(text,"play time",mode)),
                NeedFatigue=U16(ModeScalar(text,"need fatigue",mode)),
                DailyEntryLimit=Positive(ModeScalar(text,"limit daily enter count",mode)),
                WeeklyEntryLimit=Positive(ModeScalar(text,"limit weekly enter count",mode)),
                WeeklyBossRewardLimit=Positive(ModeScalar(text,"limit weekly boss reward count",mode)),
                MinimumMembers=U8(Positive(ModeScalar(text,"limit minimum member count",mode))),
                RecruitingArea=Area(text,"recruiting area",mode),WaitingArea=Area(text,"waiting area",mode),
                ShopNpcId=Id(ModeScalar(text,"shop npc index",mode)),
                ShopOpenMonsterId=Id(ModeScalar(text,"shop open monster index",mode)),
                BossMonsterId=Id(ModeScalar(text,"boss",mode)),LuiseMonsterId=Id(ModeScalar(text,"luise",mode)),
                RoseberyRonMonsterId=Id(ModeScalar(text,"rosebery ron",mode)),
                SoryunMonsterIds=ModeRows(text,"soryun",mode,2).Select(row=>Id(row[1])).ToImmutableArray(),
                GrimSeekers=ResourceValues(text,"grim seeker",mode),Imposters=ResourceValues(text,"imposters",mode),
                Kaiju=ResourceValues(text,"kaiju",mode),MoveObjects=ResourceValues(text,"move object",mode),
                KillCoinLimitBonuses=ResourceValues(text,"kill coin limit bonus",mode),
                KillTimeoverBonuses=ResourceValues(text,"kill timeover bonus",mode),
                NayuPassiveObjectId=Id(ModeScalar(text,"nayu passive object index",mode)),
                QuestClearCondition=ModeScalar(text,"quest clear condition",mode)
            };
            if(rules.SoryunMonsterIds.Distinct().Count()!=rules.SoryunMonsterIds.Length)
                throw new InvalidDataException("Oculus soryun rule repeats a monster identity");
            foreach(uint monster in rules.SoryunMonsterIds.Concat(new[]{rules.BossMonsterId,rules.LuiseMonsterId,
                rules.RoseberyRonMonsterId,rules.ShopOpenMonsterId}).Concat(rules.GrimSeekers.Select(row=>row.Id))
                .Concat(rules.Imposters.Select(row=>row.Id)).Concat(rules.Kaiju.Select(row=>row.Id))
                .Concat(rules.KillCoinLimitBonuses.Select(row=>row.Id)).Concat(rules.KillTimeoverBonuses.Select(row=>row.Id)))
                if(!knownMonster(monster))throw new InvalidDataException("Oculus rule references a missing monster");
            // The shared dungeon parser owns map monsters/AICs. Semiraid admission owns fatigue.
            var eventMaps=ImmutableHashSet.CreateBuilder<uint>();
            var definition=LocalDungeonCatalog.ParseDefinition(id,dungeonText,mapId=>
            {
                string mapText=readMap(mapId);
                if(Regex.IsMatch(mapText,@"(?im)^\[event monster position\]\s*$"))
                {
                    var positions=Values(mapText,"event monster position");
                    if(positions.Length%3!=0||positions.Length>3*64)
                        throw new InvalidDataException("Oculus event position list is malformed or exceeds capacity");
                    if(!positions.IsEmpty)eventMaps.Add(mapId);
                }
                return mapText;
            },knownMonster,mainline:true,knownAic:knownAic)
                ??throw new InvalidDataException("Oculus maze is absent");
            ushort rawFatigue=U16(Scalar(dungeonText,"use fatigue only start dungeon"));
            if(definition.Difficulty!=4||definition.MinimumLevel!=100||!definition.QuestConnections.IsEmpty)
                throw new InvalidDataException("Oculus base mode level difficulty or maze qualification is unsupported");
            var starts=Positions(Values(dungeonText,"start map"));
            if(starts.IsEmpty||starts.Distinct().Count()!=starts.Length)
                throw new InvalidDataException("Oculus start candidates are empty or repeated");
            ValidateMapSpecification(dungeonText,definition);
            var warps=Warps(dungeonText);
            var clear=Values(dungeonText,"clear map",2);
            uint clearMap=Id(clear[0]);
            if(definition.Rooms.Count(room=>room.MapId==clearMap)!=1)
                throw new InvalidDataException("Oculus terminal clear map is not a unique materialized room");
            var boss=Values(dungeonText,"boss map",2);
            if(!definition.Rooms.Any(room=>room.X==boss[0]&&room.Y==boss[1]&&room.MapId==clearMap))
                throw new InvalidDataException("Oculus boss and terminal clear map disagree");
            RequireReachable(definition,starts,warps);
            var plans=Plans(text,planKind);
            string hash=Hash("OculusBase/v1\n"+mode.ToString(CultureInfo.InvariantCulture)+"\n"+shared.SourceHash+"\n"+definition.ResourceHash);
            definition=definition with {UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,EntryFatigueCost=rules.NeedFatigue,RoomFatigueCost=0,
                SelectableDifficulties=[4],ResourceHash=hash};
            var prepared=new LocalOculusModeDefinition(mode,definition,rules,shared)
            {
                UsesPublishedLayout=mode is 2 or 6,
                EventSpawnMaps=eventMaps.ToImmutable(),
                StartMaps=starts,WarpConditions=warps,ClearMapId=clearMap,ClearMapRawValue=clear[1],
                SpawnPlanKind=planKind,SpawnPlans=plans,SourceDungeonEntryFatigue=rawFatigue,
                SourceCoinLimit=U8(Positive(Scalar(dungeonText,"coin limit"))),
                SourcePathgateObjectsRaw=Values(dungeonText,"pathgate object"),SourceHash=hash
            };
            _=LocalOculusCoinRules.Start(prepared);
            result.Add(prepared);
        }
        return result.MoveToImmutable();
    }

    private static void ValidateMapSpecification(string text,LocalDungeonDefinition definition)
    {
        string body=Section(text,"map specification");
        var rows=Regex.Matches(body,@"\G\s*`map`\s+(\d+)\s+(\d+)\s+(\d+)\s*");
        if(rows.Count!=definition.Rooms.Length||rows.Count==0||rows[^1].Index+rows[^1].Length!=body.Length)
            throw new InvalidDataException("Oculus map specification is incomplete or contains unsupported alternatives");
        var positions=new HashSet<LocalOculusGridPosition>();var maps=new HashSet<uint>();
        foreach(Match row in rows)
        {
            var position=new LocalOculusGridPosition(U8(Integer(row.Groups[1].Value)),U8(Integer(row.Groups[2].Value)));
            if(position.X>=10||position.Y>=6||!positions.Add(position)||!maps.Add(Id(Integer(row.Groups[3].Value))))
                throw new InvalidDataException("Oculus map identity or coordinates are repeated");
        }
    }

    private static ImmutableArray<LocalOculusWarpCondition> Warps(string text)
    {
        string body=Section(text,"warp map condition");
        var rows=Regex.Matches(body,@"\G\s*\[source grid pos\]\s+(\d+)\s+(\d+)\s+\[dest grid pos\]\s+(\d+)\s+(\d+)\s*",RegexOptions.IgnoreCase);
        if(rows.Count is 0 or >256||rows[^1].Index+rows[^1].Length!=body.Length)
            throw new InvalidDataException("Oculus warp declaration is incomplete or exceeds capacity");
        var result=rows.Select(row=>new LocalOculusWarpCondition(
            new(U8(Integer(row.Groups[1].Value)),U8(Integer(row.Groups[2].Value))),
            new(U8(Integer(row.Groups[3].Value)),U8(Integer(row.Groups[4].Value))))).ToImmutableArray();
        if(result.Distinct().Count()!=result.Length)throw new InvalidDataException("Oculus warp edge is repeated");
        return result;
    }

    private static void RequireReachable(LocalDungeonDefinition definition,ImmutableArray<LocalOculusGridPosition> starts,
        ImmutableArray<LocalOculusWarpCondition> warps)
    {
        var rooms=definition.Rooms.ToDictionary(room=>new LocalOculusGridPosition(room.X,room.Y));
        if(starts.Any(start=>!rooms.ContainsKey(start))
            ||warps.Any(edge=>!rooms.ContainsKey(edge.Source)||!rooms.ContainsKey(edge.Destination)))
            throw new InvalidDataException("Oculus start or warp endpoint leaves the declared maze");
        // Other starts are later-floor spawn candidates; entry at the first candidate
        // must reach every room through ordinary doors and declared directed edges.
        var visited=new HashSet<LocalOculusGridPosition>{starts[0]};var pending=new Queue<LocalOculusGridPosition>();pending.Enqueue(starts[0]);
        while(pending.TryDequeue(out var position))
        {
            var current=rooms[position];
            foreach(var target in rooms)
            {
                (int exit,int entry)=((int)target.Key.X-position.X,(int)target.Key.Y-position.Y) switch
                    {(1,0)=>(1,4),(0,-1)=>(2,8),(-1,0)=>(4,1),(0,1)=>(8,2),_=>(0,0)};
                bool ordinary=exit!=0&&(current.Gates&exit)!=0&&(target.Value.Gates&entry)!=0;
                bool declared=warps.Any(edge=>edge.Source==position&&edge.Destination==target.Key);
                if((ordinary||declared)&&visited.Add(target.Key))pending.Enqueue(target.Key);
            }
        }
        if(visited.Count!=rooms.Count)throw new InvalidDataException("Oculus maze contains rooms unreachable through doors and declared warps");
    }

    private static ImmutableArray<LocalOculusSpawnPlan> Plans(string text,string kind)
    {
        string body=Section(text,"spawn plan");
        var headers=Regex.Matches(body,@"(?im)^\[(normal|hard|guide|extend|single)\][ \t]*\r?$");
        if(headers.Count>16||headers.Cast<Match>().GroupBy(row=>row.Groups[1].Value,StringComparer.OrdinalIgnoreCase).Any(group=>group.Count()!=1))
            throw new InvalidDataException("Oculus spawn plan mode is repeated or exceeds capacity");
        int index=Enumerable.Range(0,headers.Count).SingleOrDefault(at=>headers[at].Groups[1].Value.Equals(kind,StringComparison.OrdinalIgnoreCase),-1);
        if(index<0)throw new InvalidDataException("Oculus spawn plan mode is missing");
        int start=headers[index].Index+headers[index].Length;
        string selected=body[start..(index+1<headers.Count?headers[index+1].Index:body.Length)];
        // The shipped script closes extend after single; retain this grammar without
        // treating the empty extend plan as a base-mode spawn plan.
        selected=Regex.Replace(selected,@"(?im)^\[/extend\][ \t]*\r?$","");
        var plans=Regex.Matches(selected,@"\G\s*\[plan\]\s*(.*?)\[/plan\]\s*",RegexOptions.IgnoreCase|RegexOptions.Singleline);
        if(plans.Count is 0 or >64||plans[^1].Index+plans[^1].Length!=selected.Length)
            throw new InvalidDataException("Oculus spawn plan list is incomplete or exceeds capacity");
        return plans.Select(plan=>
        {
            string raw=plan.Groups[1].Value.Trim();var values=LocalGameplayResourceText.Integers(raw);
            if(values.Length!=18)throw new InvalidDataException("Oculus base spawn plan must retain eighteen columns");
            var floors=new HashSet<int>();
            for(int at=0;at<18;at+=6)
            {
                if(values[at] is <1 or >3||!floors.Add(values[at])
                    ||values.Slice(at+1,5).Any(value=>value is <0 or >byte.MaxValue))
                    throw new InvalidDataException("Oculus spawn plan requires three distinct floors and five U8 slots per floor");
            }
            return new LocalOculusSpawnPlan(values,Hash(raw));
        }).ToImmutableArray();
    }

    private static ImmutableArray<LocalOculusGridPosition> Positions(ImmutableArray<int> values)
    {
        if(values.Length==0||values.Length%2!=0||values.Length>512)throw new InvalidDataException("Invalid Oculus coordinate list");
        var result=ImmutableArray.CreateBuilder<LocalOculusGridPosition>(values.Length/2);
        for(int at=0;at<values.Length;at+=2)result.Add(new(U8(values[at]),U8(values[at+1])));
        return result.MoveToImmutable();
    }
    private static LocalOculusAreaPosition Area(string text,string tag,ushort mode)
    {
        var rows=ModeRows(text,tag,mode,5);
        if(rows.Length!=1)throw new InvalidDataException("Oculus mode area is absent or repeated");
        var row=rows[0];return new(U8(row[1]),U8(row[2]),U16(row[3]),U16(row[4]));
    }
    private static ImmutableArray<LocalOculusResourceValue> ResourceValues(string text,string tag,ushort mode)
    {
        var result=ModeRows(text,tag,mode,3).Select(row=>new LocalOculusResourceValue(Id(row[1]),row[2])).ToImmutableArray();
        if(result.Select(row=>row.Id).Distinct().Count()!=result.Length)
            throw new InvalidDataException("Oculus rule repeats a resource identity");
        return result;
    }
    private static int ModeScalar(string text,string tag,ushort mode)
    {
        var rows=ModeRows(text,tag,mode,2);
        if(rows.Length!=1)throw new InvalidDataException("Oculus mode scalar is absent or repeated: "+tag);
        return rows[0][1];
    }
    private static ImmutableArray<ImmutableArray<int>> ModeRows(string text,string tag,ushort mode,int width)
    {
        var values=Values(text,tag);
        if(values.IsEmpty||values.Length%width!=0||values.Length>4096)
            throw new InvalidDataException("Oculus mode row has an invalid width: "+tag);
        var result=ImmutableArray.CreateBuilder<ImmutableArray<int>>();
        for(int at=0;at<values.Length;at+=width)
        {
            if(values[at] is <0 or >ushort.MaxValue)throw new InvalidDataException("Oculus mode key exceeds native width");
            if(values[at]==mode)result.Add(values.Slice(at,width));
        }
        if(result.Count==0)throw new InvalidDataException("Oculus mode rule is absent: "+tag);
        return result.ToImmutable();
    }
    private static ImmutableArray<int> Values(string text,string tag,int? count=null)
    {
        var values=LocalGameplayResourceText.Integers(Section(text,tag));
        if(values.Length>4096||count is {} expected&&values.Length!=expected)
            throw new InvalidDataException("Oculus declaration width is invalid: "+tag);
        return values;
    }
    private static string Section(string text,string tag)
    {
        var blocks=LocalGameplayResourceText.Blocks(text,tag);
        if(blocks.Length!=1)throw new InvalidDataException("Oculus declaration is absent or repeated: "+tag);
        return blocks[0];
    }
    private static int Scalar(string text,string tag)=>Values(text,tag,1)[0];
    private static int Integer(string text)=>int.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out int value)
        ?value:throw new InvalidDataException("Oculus integer exceeds native width");
    private static int Positive(int value)=>value>0?value:throw new InvalidDataException("Oculus rule must be positive");
    private static uint Id(int value)=>value>0?(uint)value:throw new InvalidDataException("Oculus resource identity must be positive");
    private static byte U8(int value)=>value is >=0 and <=byte.MaxValue?(byte)value:throw new InvalidDataException("Oculus value exceeds U8");
    private static ushort U16(int value)=>value is >=0 and <=ushort.MaxValue?(ushort)value:throw new InvalidDataException("Oculus value exceeds U16");
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static void Bounded(string text)
    {if(text.Length>Budget)throw new InvalidDataException("Oculus text exceeds preparation capacity");}
}
