using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Freezes the native Exile mode lists and maps; all source inputs remain read only.</summary>
public sealed class LocalExileCatalog : ILocalExileCatalog
{
    private const int Budget=1024*1024;
    public const string RulesPath="etc/semiraid/mtrangeofexile/mtrangeofexile.cos";
    private static readonly (ushort Mode,uint Counter,uint[] Ids)[] Supported=
    [
        (0,100000381,[100000377,100000490,100000379,100000380,100000381]),
        (2,100000386,[100000382,100000383,100000384,100000385,100000386]),
        (6,100000381,[100002664,100002665,100002666,100002667,100002668])
    ];
    private readonly PvfResourceProvider? _resources;
    private readonly bool _unlimitedChallenges;
    private readonly object _gate=new();
    private ImmutableArray<LocalExileModeDefinition> _modes;
    public LocalExileCatalog(PvfResourceProvider resources,bool unlimitedChallenges=false)
    {_resources=resources??throw new ArgumentNullException(nameof(resources));_unlimitedChallenges=unlimitedChallenges;}
    private LocalExileCatalog(ImmutableArray<LocalExileModeDefinition> modes)=>_modes=modes;
    public int Prepare()
    {
        lock(_gate)
        {
            if(!_modes.IsDefault)return _modes.Length;
            var resources=_resources!;
            var dungeons=resources.ReadIndex("dungeon",Budget);var maps=resources.ReadIndex("map",Budget);
            var monsters=resources.ReadIndex("monster",Budget);var aics=resources.ReadIndex("aicharacter",Budget);
            var texts=new Dictionary<uint,string>();
            foreach(uint id in Supported.SelectMany(row=>row.Ids))
            {
                if(!dungeons.Entries.TryGetValue(id,out string? path))throw new InvalidDataException($"Exile dungeon {id} is missing from its index");
                texts.Add(id,resources.ReadText(path,Budget));
            }
            var mapTexts=new Dictionary<uint,string>();
            string ReadMap(uint id)
            {
                if(mapTexts.TryGetValue(id,out string? text))return text;
                if(mapTexts.Count>=15*256||!maps.Entries.TryGetValue(id,out string? path))
                    throw new InvalidDataException($"Exile map {id} is missing or exceeds preparation capacity");
                text=resources.ReadDungeonMapText(path,Budget);mapTexts.Add(id,text);return text;
            }
            _modes=Build(resources.ReadText(RulesPath,Budget),texts,ReadMap,id=>monsters.Entries.ContainsKey(id),id=>aics.Entries.ContainsKey(id));
            if(_unlimitedChallenges)_modes=_modes.Select(mode=>mode with {Rules=mode.Rules with {UnlimitedChallenges=true}}).ToImmutableArray();
            return _modes.Length;
        }
    }
    public ImmutableArray<LocalExileModeDefinition> Modes
    {
        get{lock(_gate){if(_modes.IsDefault)throw new InvalidOperationException("Exile catalog must be prepared before use");return _modes;}}
    }
    public LocalExileModeDefinition? Get(ushort mode)=>Modes.SingleOrDefault(row=>row.Mode==mode);
    public LocalExileDungeonDefinition? FindDungeon(uint id)=>Modes.SelectMany(row=>row.Dungeons).SingleOrDefault(row=>row.Dungeon.Id==id);
    internal static LocalExileCatalog Parse(string rules,IReadOnlyDictionary<uint,string> dungeons,Func<uint,string> readMap,
        Func<uint,bool> knownMonster,Func<uint,bool>? knownAic=null)=>new(Build(rules,dungeons,readMap,knownMonster,knownAic));

    private static ImmutableArray<LocalExileModeDefinition> Build(string text,IReadOnlyDictionary<uint,string> dungeons,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,bool>? knownAic)
    {
        Bounded(text);string active=Block(text,"active buff");
        var activeBuff=new LocalExileActiveBuffRules(Quoted(active,"symbol"),Positive(Scalar(active,"max gauge")),
            Positive(Scalar(active,"max count")),Nonnegative(Scalar(active,"start gauge")),Positive(Scalar(active,"decrese delay")),
            Positive(Scalar(active,"cooltime")),Scalar(active,"enable dead condition"),Numbers(Field(active,"passive index")).Select(Id).ToImmutableArray());
        if(activeBuff.StartGauge>activeBuff.MaximumGauge||activeBuff.PassiveObjectIds.Length!=2||activeBuff.EnableDeadConditionRaw is not (0 or 1))
            throw new InvalidDataException("Exile active buff source is malformed");
        var shared=new LocalExileSharedRules
        {
            LastBossMonsterId=Id(Scalar(text,"last boss index")),MovieTimeSeconds=Positive(Scalar(text,"movie time")),
            DisconnectWaitTimeSeconds=Positive(Scalar(text,"disconnect wait time")),DisconnectRetryItemId=Id(Scalar(text,"disconnect retry item")),
            ReturnToVillageTimeSeconds=Positive(Scalar(text,"return to village time")),
            SubDungeonActiveBuffRate=Nonnegative(Scalar(text,"sub dungeon active buff rate")),
            SubDungeonPassiveBuffRate=Nonnegative(Scalar(text,"sub dungeon passive buff rate")),ActiveBuff=activeBuff,SourceText=text,SourceHash=Hash(text)
        };
        string table=Block(text,"dungeon table");var modeBlocks=Regex.Matches(table,@"\[dungeon\]([\s\S]*?)\[/dungeon\]",RegexOptions.IgnoreCase);
        if(modeBlocks.Count!=3||Regex.Replace(table,@"\[dungeon\][\s\S]*?\[/dungeon\]","",RegexOptions.IgnoreCase).Trim().Length!=0)
            throw new InvalidDataException("Exile requires exactly three complete mode declarations");
        var modeTexts=new Dictionary<ushort,string>();
        foreach(Match block in modeBlocks)
        {
            string modeText=block.Groups[1].Value;ushort mode=U16(Scalar(modeText,"type"));
            if(!Supported.Any(row=>row.Mode==mode)||!modeTexts.TryAdd(mode,modeText))throw new InvalidDataException("Exile mode is unsupported or repeated");
        }
        var result=ImmutableArray.CreateBuilder<LocalExileModeDefinition>(3);
        foreach(var (mode,counter,ids) in Supported)
        {
            if(!modeTexts.TryGetValue(mode,out string? modeText))throw new InvalidDataException("Exile mode declaration is missing");
            int[] list=Numbers(Block(modeText,"list"));
            if(list.Length!=10)throw new InvalidDataException("Exile mode requires five kind and dungeon pairs");
            for(int slot=0;slot<5;slot++)
                if(list[2*slot]!=(slot<3?0:slot-2)||Id(list[2*slot+1])!=ids[slot])throw new InvalidDataException("Exile native dungeon order or kind changed");
            var rules=new LocalExileModeRules
            {
                PlayTimeSeconds=Positive(Scalar(modeText,"play time")),NeedFatigue=U16(Positive(Scalar(modeText,"need fatigue"))),
                DailyEntryLimit=Positive(Scalar(modeText,"limit daily enter count")),WeeklyEntryLimit=Positive(Scalar(modeText,"limit weekly enter count")),
                WeeklyBossRewardLimit=Positive(Scalar(modeText,"limit weekly boss reward count")),
                MinimumMembers=U8(Positive(Scalar(modeText,"party member count"))),MinimumLevel=U8(Positive(Scalar(modeText,"limit level"))),
                EntryCountDungeonId=Id(Scalar(modeText,"incount dungeon index")),RecruitingArea=Area(modeText,"recruiting area"),WaitingArea=Area(modeText,"waiting area"),
                ExpectationRewardIds=Numbers(Block(modeText,"expectation reward")).Select(Id).ToImmutableArray(),SourceHash=Hash(modeText)
            };
            if(rules.EntryCountDungeonId!=counter||rules.MinimumMembers!=(mode==0?4:1)||rules.MinimumLevel!=100
                ||rules.RecruitingArea.Town!=93||rules.RecruitingArea.Area!=1||rules.WaitingArea.Town!=93||rules.WaitingArea.Area!=2)
                throw new InvalidDataException("Exile mode counter membership or lobby qualification changed");
            var definitions=ImmutableArray.CreateBuilder<LocalExileDungeonDefinition>(5);
            for(byte slot=0;slot<5;slot++)
            {
                uint id=ids[slot];if(!dungeons.TryGetValue(id,out string? source))throw new InvalidDataException($"Exile dungeon {id} is absent");Bounded(source);
                if(Regex.Matches(source,@"(?im)^\[maze info\]\s*$").Count!=1)throw new InvalidDataException("Exile dungeon requires one complete maze");
                var display=DisplayItems(source,out string mazeSource);
                // Fixed-difficulty Exile final DGN files contain display rows without
                // the ordinary five difficulty flags. Retain those rows separately;
                // the common parser must not treat them as an ordinary reward pool.
                var dungeon=LocalDungeonCatalog.ParseDefinition(id,mazeSource,readMap,knownMonster,mainline:true,knownAic:knownAic)
                    ??throw new InvalidDataException("Exile maze is absent");
                if(dungeon.MinimumLevel!=rules.MinimumLevel||dungeon.Difficulty!=4||!dungeon.QuestConnections.IsEmpty)
                    throw new InvalidDataException("Exile dungeon level difficulty or quest qualification is unsupported");
                if(!dungeon.Rooms.Any(room=>room.X==dungeon.Start.X&&room.Y==dungeon.Start.Y)
                    ||!dungeon.Rooms.Any(room=>room.X==dungeon.BossX&&room.Y==dungeon.BossY))
                    throw new InvalidDataException("Exile maze start or boss room is absent");
                string hash=Hash("ExileDungeon/v1\n"+shared.SourceHash+"\n"+mode+"\n"+Hash(source)+"\n"+dungeon.ResourceHash);
                dungeon=dungeon with {EntryFatigueCost=0,RoomFatigueCost=0,UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,
                    SelectableDifficulties=[4],ResourceHash=hash};
                definitions.Add(new(slot,(byte)list[2*slot],dungeon){SourceCoinLimit=Positive(Scalar(source,"coin limit")),
                    TimeLimitSeconds=Positive(Scalar(source,"limit time")),SourceDifficultyDropItems=display,SourceHash=hash});
            }
            var frozen=definitions.MoveToImmutable();
            result.Add(new(mode,frozen,rules,shared){SourceHash=Hash("ExileMode/v1\n"+mode+"\n"+rules.SourceHash+"\n"+
                string.Join('\n',frozen.Select(row=>row.SourceHash)))});
        }
        return result.MoveToImmutable();
    }
    private static ImmutableArray<ImmutableArray<uint>> DisplayItems(string text,out string remaining)
    {
        const string pattern=@"\[difficulty dropitem list\]([\s\S]*?)\[/difficulty dropitem list\]";
        var blocks=Regex.Matches(text,pattern,RegexOptions.IgnoreCase);remaining=text;
        if(blocks.Count==0)return [];
        if(blocks.Count!=1)throw new InvalidDataException("Exile difficulty display list is repeated");
        string body=blocks[0].Groups[1].Value;var items=Regex.Matches(body,@"\[item info\]([^\[]*)",RegexOptions.IgnoreCase);
        if(items.Count!=5||Regex.Replace(body,@"\[item info\][^\[]*","",RegexOptions.IgnoreCase).Trim().Length!=0)
            throw new InvalidDataException("Exile difficulty display list requires five complete rows");
        var rows=items.Select(item=>Numbers(item.Groups[1].Value).Select(Id).ToImmutableArray()).ToImmutableArray();
        if(rows.Any(row=>row.IsEmpty||row.Length>64))throw new InvalidDataException("Exile difficulty display row exceeds capacity");
        remaining=Regex.Replace(text,pattern,"",RegexOptions.IgnoreCase);return rows;
    }
    private static string Block(string text,string tag)
    {
        string escaped=Regex.Escape(tag);var rows=Regex.Matches(text,@"\["+escaped+@"\]([\s\S]*?)\[/"+escaped+@"\]",RegexOptions.IgnoreCase);
        if(rows.Count!=1)throw new InvalidDataException($"Exile section {tag} is missing or repeated");return rows[0].Groups[1].Value;
    }
    private static string Field(string text,string tag)
    {
        var rows=Regex.Matches(text,@"\["+Regex.Escape(tag)+@"\]([^\[]*)",RegexOptions.IgnoreCase);
        if(rows.Count!=1)throw new InvalidDataException($"Exile field {tag} is missing or repeated");return rows[0].Groups[1].Value.Trim(' ','\t','\r','\n','\0');
    }
    private static int Scalar(string text,string tag)
    {var values=Numbers(Field(text,tag));if(values.Length!=1)throw new InvalidDataException($"Exile field {tag} requires one integer");return values[0];}
    private static string Quoted(string text,string tag)
    {string value=Field(text,tag);if(value.Length<2||value[0]!='`'||value[^1]!='`'||value.AsSpan(1,value.Length-2).Contains('`'))throw new InvalidDataException("Exile symbol is malformed");return value[1..^1];}
    private static int[] Numbers(string text)
    {
        var tokens=text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);var values=new int[tokens.Length];
        for(int i=0;i<tokens.Length;i++)if(!int.TryParse(tokens[i],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out values[i]))
            throw new InvalidDataException("Exile numeric source contains an unsupported token");return values;
    }
    private static LocalExileAreaPosition Area(string text,string tag)
    {int[] values=Numbers(Field(text,tag));if(values.Length!=4)throw new InvalidDataException("Exile lobby requires four integers");return new(U8(values[0]),U8(values[1]),U16(values[2]),U16(values[3]));}
    private static void Bounded(string text){if(text.Length is 0 or >Budget)throw new InvalidDataException("Exile resource text exceeds capacity");}
    private static int Positive(int value)=>value>0?value:throw new InvalidDataException("Exile source requires a positive value");
    private static int Nonnegative(int value)=>value>=0?value:throw new InvalidDataException("Exile source requires a nonnegative value");
    private static uint Id(int value)=>value>0?(uint)value:throw new InvalidDataException("Exile resource identity is invalid");
    private static byte U8(int value)=>value is >=0 and <=byte.MaxValue?(byte)value:throw new InvalidDataException("Exile value exceeds U8");
    private static ushort U16(int value)=>value is >=0 and <=ushort.MaxValue?(ushort)value:throw new InvalidDataException("Exile value exceeds U16");
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
