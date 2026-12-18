using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class StageCompilationException(string message) : Exception(message);

// Startup-only, stateless, text-only compiler. Input entry hashes are supplied by the
// resource provider's Probe; decoded-text and normalized-scope hashes are separate.
public sealed class LocalRaidStageTextCompiler
{
    public StageProgram Compile(byte raidType, string rulePath, string rawRules, string rulesHash,
        string rawSymbols, string symbolsHash, StageArchiveIdentity? archiveIdentity = null)
    {
        if (raidType is not (0 or 1 or 2 or 3 or 6 or 7)) throw new StageCompilationException("Only raid types 0/1/2/3/6/7 are supported.");
        if (string.IsNullOrWhiteSpace(rulePath)) throw new StageCompilationException("Missing rule resource path.");
        ValidateHash(rulesHash); ValidateHash(symbolsHash);
        if(archiveIdentity is not null)
        {
            ValidateHash(archiveIdentity.Sha256);
            if(archiveIdentity.Bytes<=0)throw new StageCompilationException("Invalid archive byte size.");
        }
        var program=new Parser(raidType, rulePath, rawRules, rulesHash, rawSymbols, symbolsHash).Parse();
        return archiveIdentity is null?program:program with {Source=program.Source with {Archive=archiveIdentity}};
    }
    public StageProgram Compile(byte raidType,string rulePath,string rawRules,string rulesHash,string rawSymbols,string symbolsHash,
        LocalRaidMode mode,StageArchiveIdentity? archiveIdentity=null)
    {
        if(mode==LocalRaidMode.Normal)return Compile(raidType,rulePath,rawRules,rulesHash,rawSymbols,symbolsHash,archiveIdentity);
        if(!(raidType is 2 or 3 or 6 or 7&&mode==LocalRaidMode.Guide||raidType==6&&mode==LocalRaidMode.Hard))throw new StageCompilationException("This raid mode has no implemented source dialect");
        ValidateHash(rulesHash);ValidateHash(symbolsHash);
        if(archiveIdentity is not null){ValidateHash(archiveIdentity.Sha256);if(archiveIdentity.Bytes<=0)throw new StageCompilationException("Invalid archive size");}
        var program=new Parser(raidType,rulePath,rawRules,rulesHash,rawSymbols,symbolsHash,mode).Parse();
        return archiveIdentity is null?program:program with {Source=program.Source with {Archive=archiveIdentity}};
    }
    private static void ValidateHash(string hash)
    {
        if (hash is null || hash.Length != 64 || !hash.All(Uri.IsHexDigit))
            throw new StageCompilationException("Entry SHA256 must contain exactly 64 hexadecimal characters.");
    }
    private sealed class Parser
    {
        private const int MaximumTextCharacters = 1048576;
        private static readonly Regex TagPattern = new(@"^\[([^\[\]]+)\]$", RegexOptions.CultureInvariant);
        private readonly byte raidType;
        private readonly LocalRaidMode mode;
        private readonly string path;
        private readonly string[] lines;
        private readonly ImmutableDictionary<string, StageSymbol> symbols;
        private readonly StageResourceIdentity identity;
        private readonly List<Row> rows;
        private sealed record Row(string Tag, ImmutableArray<StageRawAtom> Atoms, int Line, int EndLine);

        internal Parser(byte raidType, string path, string rules, string rulesHash, string symbolText, string symbolsHash,LocalRaidMode mode=LocalRaidMode.Normal)
        {
            if (rules is null || symbolText is null || rules.Length > MaximumTextCharacters || symbolText.Length > MaximumTextCharacters)
                throw new StageCompilationException("Missing/oversized text; each input is limited to 1048576 characters.");
            this.raidType=raidType;this.mode=mode; this.path=path; lines=SplitLines(rules);
            symbols=ReadSymbols(symbolText);
            identity=new(path,rulesHash.ToUpperInvariant(),Hash(rules),path+".symbol",symbolsHash.ToUpperInvariant(),Hash(symbolText));
            rows=ReadRows();
        }
        private static string[] SplitLines(string value) => value.Replace("\r\n","\n",StringComparison.Ordinal).Replace('\r','\n').Split('\n');
        private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        private StageCompilationException Error(int line,string message) => new($"{path}:{line}: {message}");
        private StageSourceSpan Span(int start,int end) => new(path,start,end,Hash(string.Join('\n',lines[(start-1)..end])+"\n"));
        private StageSourceSpan Span(Row row) => Span(row.Line,row.EndLine);
        private ImmutableDictionary<string,StageSymbol> ReadSymbols(string text)
        {
            var result=ImmutableDictionary.CreateBuilder<string,StageSymbol>(StringComparer.Ordinal);
            var keys=new HashSet<int>(); int? key=null; var source=SplitLines(text);
            for (int n=0;n<source.Length;n++)
            {
                string s=source[n].Trim(); if(s.Length==0)continue;
                if (int.TryParse(s,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int number))
                {
                    if(key.HasValue || number < 0)throw Error(n+1,"Invalid/unfinished symbol ID."); key=number; continue;
                }
                var match=TagPattern.Match(s);
                if(!match.Success || !key.HasValue || match.Groups[1].Value.StartsWith('/')) throw Error(n+1,"Malformed symbol declaration.");
                string name=match.Groups[1].Value;
                if(!keys.Add(key.Value) || !result.TryAdd(name,new(key.Value,name)))throw Error(n+1,"Duplicate symbol name/key.");
                key=null;
            }
            if(key.HasValue || result.Count==0)throw Error(source.Length,"Unfinished/empty symbol table.");
            return result.ToImmutable();
        }
        private List<Row> ReadRows()
        {
            var result=new List<Row>(); string? tag=null; int line=0,end=0;
            var atoms=ImmutableArray.CreateBuilder<StageRawAtom>();
            for(int n=0;n<lines.Length;n++)
            {
                string text=lines[n].Trim(); if(text.Length==0)continue;
                var match=TagPattern.Match(text);
                if(match.Success)
                {
                    if(tag is not null)result.Add(new(tag,atoms.ToImmutable(),line,end));
                    tag=match.Groups[1].Value;line=n+1;end=line;atoms.Clear();continue;
                }
                if(tag is null)throw Error(n+1,"Unowned text before first tag.");
                end=n+1;
                for(int at=0;at<text.Length;)
                {
                    if(char.IsWhiteSpace(text[at])) {at++;continue;}
                    int start=at;
                    if(text[at]=='`')
                    {
                        at=text.IndexOf('`',start+1); if(at<0)throw Error(n+1,"Unterminated string.");
                        at++; if(at<text.Length && !char.IsWhiteSpace(text[at]))throw Error(n+1,"Missing token separator.");
                        atoms.Add(new StageRawString(text[(start+1)..(at-1)],text[start..at],n+1));
                    }
                    else
                    {
                        while(at<text.Length && !char.IsWhiteSpace(text[at]))at++;
                        string token=text[start..at];
                        if(!int.TryParse(token,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int number))throw Error(n+1,"Unknown/non-integer token: "+token);
                        atoms.Add(new StageRawInteger(number,token,n+1));
                    }
                }
            }
            if(tag is not null)result.Add(new(tag,atoms.ToImmutable(),line,end));
            return result;
        }
        internal StageProgram Parse()
        {
            var ranges=new List<(int Start,int End)>(); int? opening=null;
            bool shipOpen=false,shipSeen=false,changeOpen=false,changeSeen=false,animationSeen=false;
            bool named=false,shipAnimation=false;
            for(int i=0;i<rows.Count;i++)
            {
                var row=rows[i];
                if(opening.HasValue)
                {
                    if(row.Tag=="PHASE")throw Error(row.Line,"Nested PHASE.");
                    if(row.Tag=="PHASE NAME")
                    {
                        if(shipAnimation)throw Error(row.Line,"Named ordinary PHASE inside ship change actions.");
                        named=true;
                    }
                    if(row.Tag=="/PHASE")
                    {
                        int start=opening.Value;
                        if(named) {Empty(rows[start]);Empty(row);ranges.Add((start,i));}
                        else if(!shipAnimation)throw Error(rows[start].Line,"Unnamed PHASE outside Prey ship change actions.");
                        opening=null;
                    }
                    continue;
                }
                // Track the sole permitted same-name animation scope once. No
                // per-PHASE forward/backward searches of the full token stream.
                if(ranges.Count==0)
                    switch(row.Tag)
                    {
                        case "SLENIKON":
                            RequireRaid(row,3);if(shipSeen)throw Error(row.Line,"Duplicate ship configuration.");
                            shipSeen=true;shipOpen=true;break;
                        case "CHANGE ACTION LIST":
                            if(!shipOpen || changeSeen)throw Error(row.Line,"Invalid/duplicate ship change actions.");
                            changeSeen=true;changeOpen=true;break;
                        case "/CHANGE ACTION LIST":
                            if(!changeOpen)throw Error(row.Line,"Orphan ship change-action closing.");changeOpen=false;break;
                        case "/SLENIKON":
                            if(!shipOpen || changeOpen)throw Error(row.Line,"Invalid ship closing.");shipOpen=false;break;
                    }
                if(row.Tag=="PHASE")
                {
                    if(shipOpen && !changeOpen)throw Error(row.Line,"PHASE outside ship change actions.");
                    if(changeOpen && animationSeen)throw Error(row.Line,"Duplicate ship animation PHASE.");
                    shipAnimation=changeOpen;named=false;opening=i;
                    if(shipAnimation)animationSeen=true;
                }
                else if(row.Tag=="/PHASE")throw Error(row.Line,"Orphan PHASE closing.");
            }
            if(opening.HasValue)throw Error(rows[opening.Value].Line,"Unclosed PHASE.");
            if(shipOpen || changeOpen)throw Error(1,"Unclosed ship animation scope.");
            if(ranges.Count is <1 or >2)throw Error(1,"Ordinary scope requires 1 or 2 named PHASE blocks.");
            for(int r=1;r<ranges.Count;r++)
                if(ranges[r].Start!=ranges[r-1].End+1)throw Error(rows[ranges[r-1].End+1].Line,"Unconsumed material between ordinary phases.");
            int suffixStart=ranges[^1].End+1;
            var excludedIds=ValidateExcludedSuffix(rows.GetRange(suffixStart,rows.Count-suffixStart));
            var prelude=rows.GetRange(0,ranges[0].Start);
            ValidatePrelude(prelude);
            var common=ParseCommon(prelude);
            if(ranges.Count!=common.PhaseMax)throw Error(1,"Ordinary PHASE count differs from PHASE MAX.");
            var ordinaryRanges=ranges.ToArray();
            if(mode!=LocalRaidMode.Normal)
            {
                var single=new List<(int Start,int End)>();
                for(int at=suffixStart;at<rows.Count;)
                {
                    if(rows[at].Tag!=(mode==LocalRaidMode.Guide?"SINGLE RAID PHASE":"RAID PHASE OF HARDMODE")){at++;continue;}
                    int start=at;_=Block(rows,ref at);single.Add((start,at-1));
                }
                if(single.Count!=common.PhaseMax)throw Error(1,"Mode scope PHASE count differs from PHASE MAX.");
                var delay=rows.Where(row=>row.Tag=="SINGLE START DELAY TIME").ToArray();
                if(raidType==3&&(delay.Length!=1||OneInt(delay[0])<0)||delay.Length>1)throw Error(1,"Guide requires its exact single start delay");
                var singleTime=rows.Where(row=>row.Tag=="SINGLE RAID TIME OVER").ToArray();
                if(singleTime.Length>1)throw Error(1,"Duplicate SINGLE RAID TIME OVER");
                ranges=single;
                common=mode==LocalRaidMode.Guide
                    ?common with {RaidMemberMax=1,RaidPartyMax=1,RaidStartMinimumMember=1,
                        StartDelayTimeRaw=delay.Length==1?OneInt(delay[0]):common.StartDelayTimeRaw}
                    :common with {RaidPartyMax=rows.Where(row=>row.Tag=="HARD RAID PARTY MAX").Select(row=>OneInt(row)).Single()};
                if(mode==LocalRaidMode.Guide&&singleTime.Length==1)
                {
                    int seconds=OneInt(singleTime[0]);
                    if(seconds<=0)throw Error(singleTime[0].Line,"SINGLE RAID TIME OVER must be positive");
                    // A raid-wide limit spans both phases. A one-phase guide uses its single phase clock.
                    common=common.PhaseMax==1?common with {PhaseTimeOverRaw=[seconds]}
                        :common with {PhaseTotalTimeOverRaw=seconds};
                }
            }
            var stages=ranges.Select((p,i)=>ParseStage(rows.GetRange(p.Start,p.End-p.Start+1),(byte)i)).ToImmutableArray();
            var ids=stages.SelectMany(s=>s.Dungeons.Select(d=>d.Id.Value).Concat(s.Areas.Where(a=>a.DungeonId>0).Select(a=>a.DungeonId))).ToHashSet();
            var declaredIds=new HashSet<int>(ids);declaredIds.UnionWith(excludedIds);
            foreach(var range in ordinaryRanges)foreach(var row in rows.GetRange(range.Start,range.End-range.Start+1).Where(row=>row.Tag=="INDEX"))declaredIds.Add(OneInt(row));
            var special=ParseSpecial(prelude,ids,declaredIds);
            stages=stages.Select(s=>s with {RequiredMechanics=AddConfigurationMechanics(s,special)}).ToImmutableArray();
            var mechanics=stages.SelectMany(s=>s.RequiredMechanics).ToImmutableHashSet().ToBuilder();
            if(special.PreyShip is not null)mechanics.Add(StageMechanic.PreySlenikon);
            if(!special.PreyIsysDebuffRaw.IsEmpty)mechanics.Add(StageMechanic.PreyIsysDebuff);
            if(special.SharedHp.Any(x=>x.IncludedInOrdinaryScope))mechanics.Add(StageMechanic.SirocoSharedHp);
            if(!special.OzmaSanityRaw.IsEmpty)mechanics.Add(StageMechanic.OzmaSanity);
            if(!special.OzmaCheckEnterDungeonRaw.IsEmpty || !special.OzmaCheckMoveMapRaw.IsEmpty)mechanics.Add(StageMechanic.OzmaMapAdmission);
            ImmutableArray<LocalRaidEntryCost>? costs=null;
            if(mode!=LocalRaidMode.Normal)
            {
                string tag=mode==LocalRaidMode.Guide?"SINGLE ENTRY COST":"HARD ENTRY COST";
                var rowsForCost=rows.Where(row=>row.Tag==tag).ToArray();
                if(rowsForCost.Length!=1||rowsForCost[0].Atoms.Length!=2||Integer(rowsForCost[0])<=0||Integer(rowsForCost[0],1)<=0)
                    throw Error(1,"Mode requires its complete positive source entry cost");
                costs=[new(checked((uint)Integer(rowsForCost[0])),checked((uint)Integer(rowsForCost[0],1)))];
            }
            return new(raidType,identity,symbols,common,special,stages,mechanics.ToImmutable()){Mode=mode,ModeEntryCosts=costs};
        }
        private StageRawRow Raw(Row row) => new(row.Tag,row.Atoms,Span(row));
        private void Arity(Row row,int n) {if(row.Atoms.Length!=n)throw Error(row.Line,$"[{row.Tag}] requires {n} atoms, found {row.Atoms.Length}.");}
        private void Empty(Row row)=>Arity(row,0);
        private int Integer(Row row,int index=0) => index<row.Atoms.Length && row.Atoms[index] is StageRawInteger v?v.Value:throw Error(row.Line,"Expected integer atom.");
        private string String(Row row,int index=0) => index<row.Atoms.Length && row.Atoms[index] is StageRawString v?v.Value:throw Error(row.Line,"Expected quoted string atom.");
        private int OneInt(Row row) {Arity(row,1);return Integer(row);}
        private string OneString(Row row) {Arity(row,1);return String(row);}
        private StageSymbol Symbol(Row row,bool empty=true)
        {
            if(!symbols.TryGetValue(row.Tag,out var symbol))throw Error(row.Line,"Unknown symbol: "+row.Tag);
            if(empty)Empty(row);return symbol;
        }
        private StageDungeonState State(Row row,int index) => String(row,index) switch
        {
            "open"=>StageDungeonState.Open,"hide"=>StageDungeonState.Hidden,"close"=>StageDungeonState.Closed,"clear"=>StageDungeonState.Cleared,
            _=>throw Error(row.Line,"Unknown dungeon state.")
        };
        private static List<Row> Block(List<Row> source,ref int index)
        {
            int start=index;string tag=source[index++].Tag;
            while(index<source.Count && source[index].Tag!="/"+tag)index++;
            if(index>=source.Count)throw new StageCompilationException($"Line {source[start].Line}: unclosed [{tag}].");
            return source.GetRange(start,index++-start+1);
        }
        private StageDefinition ParseStage(List<Row> block,byte wireIndex)
        {
            string? name=null;StageTitleImage? title=null;int? minimal=null;int? coinLimit=null;
            var dungeons=new List<StageDungeonDefinition>();var areas=new List<StageAreaDefinition>();
            var rules=new List<(List<Row> Trigger,List<Row> Behavior)>();
            var rank=ImmutableArray.CreateBuilder<StageRawRow>();var rewards=ImmutableArray.CreateBuilder<StageRawRow>();
            var singleton=new HashSet<string>();int i=1;
            while(i<block.Count-1)
            {
                var row=block[i];
                if(row.Tag is "PHASE NAME" or "TITLE IMG" or "MINIMAL DUNGEON CLEAR COUNT" or "PHASE COIN LIMIT" or "CONDITION FOR RANK" or "CLEAR REWARD ITEM")
                    if(!singleton.Add(row.Tag))throw Error(row.Line,"Duplicate phase metadata: "+row.Tag);
                switch(row.Tag)
                {
                    case "PHASE NAME": name=OneString(row);i++;break;
                    case "TITLE IMG":Arity(row,2);title=new(String(row),Integer(row,1));i++;break;
                    case "MINIMAL DUNGEON CLEAR COUNT":minimal=OneInt(row);if(minimal<0)throw Error(row.Line,"Negative minimum count.");i++;break;
                    case "PHASE COIN LIMIT":RequireRaid(row,1);coinLimit=OneInt(row);if(coinLimit<0)throw Error(row.Line,"Negative phase coin limit.");i++;break;
                    case "DUNGEON INFO":dungeons.Add(ParseDungeon(Block(block,ref i)));break;
                    case "AREA INFO":areas.Add(ParseArea(Block(block,ref i)));break;
                    case "CONDITION FOR RANK":
                    case "CLEAR REWARD ITEM":
                        string tag=row.Tag;var opaque=Block(block,ref i);Empty(opaque[0]);Empty(opaque[^1]);
                        foreach(var r in opaque.Skip(1).SkipLast(1))
                        {
                            if(tag=="CONDITION FOR RANK") {if(r.Tag!="DEAD COUNT")throw Error(r.Line,"Unknown rank field.");Arity(r,3);for(int x=0;x<3;x++)Integer(r,x);rank.Add(Raw(r));}
                            else
                            {
                                if(r.Tag!="STATE REWARD")throw Error(r.Line,"Unknown reward field.");
                                if(r.Atoms.Length is not (5 or 6) || (r.Atoms.Length==5 && raidType is 3 or 6 or 7 && String(r)!="privilege_card"))throw Error(r.Line,"Unknown reward row shape.");
                                String(r);for(int x=1;x<r.Atoms.Length;x++)Integer(r,x);rewards.Add(Raw(r));
                            }
                        }
                        break;
                    case "TRIGGER":
                        var trigger=Block(block,ref i);
                        if(i>=block.Count-1 || block[i].Tag!="BEHAVIOR")throw Error(row.Line,"TRIGGER requires immediately following BEHAVIOR.");
                        rules.Add((trigger,Block(block,ref i)));break;
                    default:throw Error(row.Line,"Unknown/orphan stage construct: "+row.Tag);
                }
            }
            if(name is null || title is null || (dungeons.Count==0 && areas.Count==0) || rules.Count==0)throw Error(block[0].Line,"Missing phase name/title/dungeons/rules.");
            var ids=dungeons.Select(d=>d.Id.Value).ToHashSet();if(ids.Count!=dungeons.Count)throw Error(block[0].Line,"Duplicate dungeon ID.");
            foreach(var area in areas)if(area.DungeonId>0)ids.Add(area.DungeonId);
            var areaIds=areas.Select(a=>a.Index).ToHashSet();if(areaIds.Count!=areas.Count)throw Error(block[0].Line,"Duplicate area ID.");
            var typed=rules.Select((r,n)=>ParseRule(r.Trigger,r.Behavior,n,ids,areaIds)).ToImmutableArray();
            var mechanics=typed.SelectMany(r=>Mechanics(r)).ToImmutableHashSet();
            return new(wireIndex,name,title,minimal,dungeons.ToImmutableArray(),rank.ToImmutable(),rewards.ToImmutable(),typed,
                typed.Where(r=>r.EventFilter is null).Select(r=>r.Ordinal).ToImmutableArray(),
                typed.Where(r=>r.OrderedActions.Any(a=>a is StageClearPhase)).Select(r=>r.Ordinal).ToImmutableArray(),mechanics,Span(block[0].Line,block[^1].EndLine))
                {RankDefinitionsPresent=singleton.Contains("CONDITION FOR RANK"),RewardDefinitionsPresent=singleton.Contains("CLEAR REWARD ITEM"),CoinLimit=coinLimit,Areas=areas.ToImmutableArray()};
        }
        private StageAreaDefinition ParseArea(List<Row> block)
        {
            RequireRaid(block[0],2);Empty(block[0]);Empty(block[^1]);
            int? index=null,worldMap=null,dungeonId=null,limitTime=null,memberMax=null;
            string? initState=null;StageSymbol? stateSymbol=null;ImmutableArray<int> moves=[];
            var flags=ImmutableArray.CreateBuilder<string>();
            for(int i=1;i<block.Count-1;)
            {
                var row=block[i];
                switch(row.Tag)
                {
                    case "AREA INDEX":index=OneInt(row);i++;break;
                    case "WORLDMAP INDEX":worldMap=OneInt(row);i++;break;
                    case "DUNGEON INDEX":dungeonId=OneInt(row);i++;break;
                    case "DUNGEON LIMIT TIME":limitTime=OneInt(row);i++;break;
                    case "MEMBER MAX":memberMax=OneInt(row);i++;break;
                    case "INIT STATE":
                        Empty(row);if(++i>=block.Count-1)throw Error(row.Line,"Missing area init state.");
                        var target=block[i++];stateSymbol=Symbol(target,false);initState=OneString(target);break;
                    case "MOVE AVAILABLE MAP":
                        var mv=Block(block,ref i);
                        if(mv.Count!=2||mv[0].Atoms.Length==0)throw Error(row.Line,"Invalid MOVE AVAILABLE MAP block.");
                        Empty(mv[^1]);moves=Enumerable.Range(0,mv[0].Atoms.Length).Select(k=>Integer(mv[0],k)).ToImmutableArray();break;
                    case "ALLY AREA":case "RADAR AREA":case "BATTERY AREA":
                    case "TOP OUTPOST AREA":case "MID OUTPOST AREA":case "BOT OUTPOST AREA":
                    case "TOP COMMAND CENTER AREA":case "MID COMMAND CENTER AREA":case "BOT COMMAND CENTER AREA":
                    case "TOP BOSS AREA":case "BOT BOSS AREA":
                        Empty(row);flags.Add(row.Tag);i++;break;
                    default:throw Error(row.Line,"Unknown AREA INFO field: "+row.Tag);
                }
            }
            if(index is null or <=0||worldMap is null||dungeonId is null||initState is null||memberMax is null or <=0||moves.IsDefaultOrEmpty)
                throw Error(block[0].Line,"Incomplete AREA INFO block.");
            return new(index.Value,worldMap.Value,dungeonId.Value,limitTime,initState,stateSymbol,moves,memberMax.Value,flags.ToImmutable(),Span(block[0].Line,block[^1].EndLine));
        }
        private StageDungeonDefinition ParseDungeon(List<Row> block)
        {
            Empty(block[0]);Empty(block[^1]);var fields=new Dictionary<string,Row>(StringComparer.Ordinal);StageHpBinding? hp=null;
            StageSymbol? destroyObj=null;(int TypeRaw,int ValueRaw)? lockout=null;
            for(int i=1;i<block.Count-1;i++)
            {
                var row=block[i];
                if(!fields.TryAdd(row.Tag,row))throw Error(row.Line,"Duplicate dungeon field.");
                if(row.Tag=="HP INFO")
                {
                    Empty(row);if(++i>=block.Count-1)throw Error(row.Line,"Missing HP binding.");var target=block[i];hp=new(Symbol(target,false),OneInt(target));
                }
                else if(row.Tag=="DESTROY OBJECT INFO")
                {
                    RequireRaid(row,1);Empty(row);if(++i>=block.Count-1)throw Error(row.Line,"Missing destroy object binding.");destroyObj=Symbol(block[i],true);
                }
                else if(row.Tag=="LOCKOUT TYPE")
                {
                    RequireRaid(row,1);Arity(row,2);lockout=(Integer(row,0),Integer(row,1));
                }
                else if(row.Tag is "INDEX" or "PARTY MAX" or "RATE" or "MEMBER RETRY TIME" or "RETURN VILLAGE TIME" or "RETRY TIME GROUP" or "SINGLE TYPE")OneInt(row);
                else if(row.Tag is "TYPE" or "INIT STATE")OneString(row);
                else throw Error(row.Line,"Unknown dungeon field: "+row.Tag);
            }
            Row Required(string key)=>fields.TryGetValue(key,out var row)?row:throw Error(block[0].Line,"Missing dungeon field: "+key);
            int? Optional(string key)=>fields.TryGetValue(key,out var row)?OneInt(row):null;
            int id=OneInt(Required("INDEX")),party=OneInt(Required("PARTY MAX"));
            if(id<=0 || party<=0 || (hp is null && raidType!=2))throw Error(block[0].Line,"Invalid dungeon ID/party max or missing HP binding.");
            return new(new(id),fields.TryGetValue("TYPE",out var t)?OneString(t):null,hp,State(Required("INIT STATE"),0),party,
                Optional("RATE"),Optional("MEMBER RETRY TIME"),Optional("RETURN VILLAGE TIME"),Optional("RETRY TIME GROUP"),Span(block[0].Line,block[^1].EndLine)){SingleType=Optional("SINGLE TYPE"),DestroyObjectSymbol=destroyObj,LockoutType=lockout};
        }
        private StageRule ParseRule(List<Row> trigger,List<Row> behavior,int ordinal,HashSet<int> dungeons,HashSet<int> areaIds)
        {
            Empty(trigger[0]);Empty(trigger[^1]);Empty(behavior[0]);Empty(behavior[^1]);
            var predicates=ImmutableArray.CreateBuilder<StagePredicate>();StageEvent? filter=null;
            for(int i=1;i<trigger.Count-1;i++)
            {
                var row=trigger[i];StageEvent? next=null;
                switch(row.Tag)
                {
                    case "ON CHANGE SYMBOL": Empty(row);var symbol=Next(trigger,ref i);next=new StageSymbolChangedEvent(Symbol(symbol),Span(row.Line,symbol.EndLine));break;
                    case "ON KILL BOSS":next=new StageBossKilledEvent(checked((uint)Positive(OneInt(row),row)),Span(row));break;
                    case "ON ENTER MAP":next=new StageMapEnteredEvent(new(Positive(OneInt(row),row)),Span(row));break;
                    case "ON CHANGE DUNGEON STATE":case "ON CLEAR DUNGEON":case "ON ENTER DUNGEON":case "ON GIVEUP DUNGEON":case "ON KICK OUT DUNGEON":
                        var kind=row.Tag switch {"ON CHANGE DUNGEON STATE"=>StageDungeonEventKind.StateChanged,"ON CLEAR DUNGEON"=>StageDungeonEventKind.Cleared,"ON ENTER DUNGEON"=>StageDungeonEventKind.Entered,"ON GIVEUP DUNGEON"=>StageDungeonEventKind.GaveUp,_=>StageDungeonEventKind.KickedOut};
                        next=new StageDungeonEvent(kind,Dungeon(OneInt(row),row,dungeons),Span(row));break;
                    case "ON CHANGE AREA STATE":case "ON GIVEUP AREA":
                        RequireRaid(row,2);int evArea=Area(OneInt(row),row,areaIds);
                        next=new StageAreaEvent(row.Tag=="ON CHANGE AREA STATE"?StageAreaEventKind.StateChanged:StageAreaEventKind.GaveUp,evArea,Span(row));break;
                    case "CHECK TIMER END":case "CHECK RAID TIMER END":Arity(row,2);next=new StageTimerEndedEvent(Timer(row,row.Tag=="CHECK TIMER END"?StageTimerFamily.Ordinary:StageTimerFamily.Raid),Span(row));break;
                    case "CHECK DUNGEON STATE":Arity(row,2);predicates.Add(new StageDungeonStateEquals(Dungeon(Integer(row),row,dungeons),State(row,1),Span(row)));break;
                    case "CHECK DUNGEON TYPE INCOUNT":Arity(row,2);predicates.Add(new StageDungeonTypeInCountEquals(String(row),Integer(row,1),Span(row)));break;
                    case "CHECK AREA STATE":RequireRaid(row,2);Arity(row,2);predicates.Add(new StageAreaStateEquals(Area(Integer(row),row,areaIds),String(row,1),Span(row)));break;
                    case "PHASE END":RequireRaid(row,1);predicates.Add(new StagePhaseEndCondition(OneInt(row),Span(row)));break;
                    case "IF":
                        Empty(row);var target=Next(trigger,ref i);var key=Symbol(target,false);StageComparison op=StageComparison.Equal;int value;
                        if(!target.Atoms.IsEmpty)value=OneInt(target);
                        else
                        {
                            var compare=Next(trigger,ref i);op=compare.Tag switch {"="=>StageComparison.Equal,"<"=>StageComparison.Less,"<="=>StageComparison.LessOrEqual,">"=>StageComparison.Greater,">="=>StageComparison.GreaterOrEqual,_=>throw Error(compare.Line,"Unknown comparison.")};
                            value=OneInt(compare);
                        }
                        predicates.Add(new StageSymbolComparison(key,op,value,Span(row.Line,trigger[i].EndLine)));break;
                    default:throw Error(row.Line,"Unknown trigger construct: "+row.Tag);
                }
                if(next is not null) {if(filter is not null)throw Error(row.Line,"Multiple event filters are ambiguous.");filter=next;}
            }
            if(filter is null && predicates.Count==0)throw Error(trigger[0].Line,"Empty trigger.");
            var actions=ImmutableArray.CreateBuilder<StageAction>();
            for(int i=1;i<behavior.Count-1;i++)
            {
                var row=behavior[i];StageSourceSpan at=Span(row);StageAction action;
                switch(row.Tag)
                {
                    case "SET":
                        Empty(row);var target=Next(behavior,ref i);var key=Symbol(target,false);StageOperand operand;StageSetOperation op=StageSetOperation.AssignConstant;
                        if(!target.Atoms.IsEmpty)operand=new StageConstantOperand(OneInt(target));
                        else
                        {
                            var arithmetic=Next(behavior,ref i);op=arithmetic.Tag switch {"+"=>StageSetOperation.Add,"-"=>StageSetOperation.Subtract,_=>throw Error(arithmetic.Line,"Unknown SET arithmetic.")};
                            if(arithmetic.Atoms.IsEmpty && op==StageSetOperation.Add)throw Error(arithmetic.Line,"Plus-symbol SET is outside the observed ordinary grammar.");
                            operand=!arithmetic.Atoms.IsEmpty?new StageConstantOperand(OneInt(arithmetic)):new StageSymbolOperand(Symbol(Next(behavior,ref i)));
                        }
                        action=new StageSetSymbol(key,op,operand,Span(row.Line,behavior[i].EndLine));break;
                    case "ASSIGN":case "SUB":case "SUB MAX":
                        Empty(row);var a=Symbol(Next(behavior,ref i));var b=Symbol(Next(behavior,ref i));
                        if(row.Tag=="SUB MAX") {var c=Symbol(Next(behavior,ref i));var d=Symbol(Next(behavior,ref i));action=new StageSubtractMax(a,b,c,d,Span(row.Line,behavior[i].EndLine));}
                        else if(row.Tag=="ASSIGN")action=new StageAssignSymbol(a,b,Span(row.Line,behavior[i].EndLine));
                        else action=new StageSubtractSymbol(a,b,Span(row.Line,behavior[i].EndLine));break;
                    case "SET DUNGEON STATE":Arity(row,2);action=new StageSetDungeonState(Dungeon(Integer(row),row,dungeons),State(row,1),at);break;
                    case "RESERVE DUNGEON STATE":Arity(row,3);action=new StageReserveDungeonState(Dungeon(Integer(row),row,dungeons),State(row,1),Nonnegative(Integer(row,2),row),at);break;
                    case "SET TIMER":case "RAID TIMER":Arity(row,3);action=new StageSetTimer(Timer(row,row.Tag=="SET TIMER"?StageTimerFamily.Ordinary:StageTimerFamily.Raid),Nonnegative(Integer(row,2),row),at);break;
                    case "RESET TIMER":case "RESET RAID TIMER":Arity(row,2);action=new StageResetTimer(Timer(row,row.Tag=="RESET TIMER"?StageTimerFamily.Ordinary:StageTimerFamily.Raid),at);break;
                    case "KICK OUT DUNGEON":case "KICK OUT DUNGEON NO PENALTY":case "KICK OUT DUNGEON CLEAR":
                        action=new StageKickDungeon(Dungeon(OneInt(row),row,dungeons),row.Tag switch {"KICK OUT DUNGEON"=>StageKickPolicy.Normal,"KICK OUT DUNGEON NO PENALTY"=>StageKickPolicy.NoPenalty,_=>StageKickPolicy.Clear},at);break;
                    case "CLEAR PHASE":Empty(row);action=new StageClearPhase(at);break;
                    case "OPEN RANDOM HATCHERY":Empty(row);RequireRaid(row,0);action=new StageAntonOpenRandomHatchery(at);break;
                    case "FAIL PHASE":Empty(row);RequireRaid(row,1);action=new StageLukeFailPhase(at);break;
                    case "PHASE END":RequireRaid(row,1);action=new StageLukePhaseEnd(OneInt(row),at);break;
                    case "RESET SANCTUM OBJECT":RequireRaid(row,1);action=new StageLukeResetSanctumObject(Dungeon(OneInt(row),row,dungeons),at);break;
                    case "CREATE ENEMY":RequireRaid(row,2);action=new StageFiendwarCreateEnemy(OneInt(row),at);break;
                    case "CREATE MONSTERS":Empty(row);RequireRaid(row,2);action=new StageFiendwarCreateMonsters(at);break;
                    case "CREATE MERCHANT":Empty(row);RequireRaid(row,2);action=new StageFiendwarCreateMerchant(at);break;
                    case "DELETE ALL ENEMY":Empty(row);RequireRaid(row,2);action=new StageFiendwarDeleteAllEnemy(at);break;
                    case "DELETE MONSTER":RequireRaid(row,2);action=new StageFiendwarDeleteMonster(OneInt(row),at);break;
                    case "MOVE ENEMY":Arity(row,2);RequireRaid(row,2);action=new StageFiendwarMoveEnemy(Integer(row),Integer(row,1),at);break;
                    case "WARNING ENEMY":RequireRaid(row,2);action=new StageFiendwarWarningEnemy(OneInt(row),at);break;
                    case "FAIL FIENDWAR":Empty(row);RequireRaid(row,2);action=new StageFiendwarFail(at);break;
                    case "BOSS PATTERN INIT":Empty(row);RequireRaid(row,2);action=new StageFiendwarBossPatternInit(at);break;
                    case "SINGLE CREATE ENEMY":Arity(row,2);RequireRaid(row,2);action=new StageFiendwarSingleCreateEnemy(Integer(row),Integer(row,1),at);break;
                    case "SINGLE CREATE MONSTER":Arity(row,2);RequireRaid(row,2);action=new StageFiendwarSingleCreateMonster(Integer(row),Integer(row,1),at);break;
                    case "RESERVE SPAWN":Arity(row,2);action=new StagePreyReserveSpawn(Integer(row),Integer(row,1),at);RequireRaid(row,3);break;
                    case "SPAWN":action=new StagePreySpawn(OneInt(row),at);RequireRaid(row,3);break;
                    case "SLENIKON":Empty(row);action=new StagePreySlenikon(at);RequireRaid(row,3);break;
                    case "SET BOSS TYPE":Empty(row);action=new StageSirocoSetBossType(at);RequireRaid(row,6);break;
                    case "CHANGE BOSS TYPE":Empty(row);action=new StageSirocoChangeBossType(at);RequireRaid(row,6);break;
                    case "SANITY GAGE RECOVERY ALWAYS":Empty(row);action=new StageOzmaSanityRecoveryAlways(at);RequireRaid(row,7);break;
                    case "INIT SANITY":action=new StageOzmaInitSanity(OneInt(row),at);RequireRaid(row,7);break;
                    case "SET SANITY MAX":action=new StageOzmaSetSanityMax(OneInt(row),at);RequireRaid(row,7);break;
                    case "SANITY GAGE RECOVERY":Empty(row);action=new StageOzmaSanityRecovery(at);RequireRaid(row,7);break;
                    case "SANITY GAGE FULL RECOVERY":Empty(row);action=new StageOzmaSanityFullRecovery(at);RequireRaid(row,7);break;
                    case "OZMA PATTERN EMBLE ADVENT RANDOM PARTY":Empty(row);action=new StageOzmaEmblemAdventRandomParty(at);RequireRaid(row,7);break;
                    case "OZMA PATTERN COUNTER START TIME":Empty(row);action=new StageOzmaPatternCounterStartTime(at);RequireRaid(row,7);break;
                    case "OZMA LAST PATTERN START":Empty(row);action=new StageOzmaLastPatternStart(at);RequireRaid(row,7);break;
                    default:throw Error(row.Line,"Unknown behavior action: "+row.Tag);
                }
                if(action is StageSubtractMax)RequireRaid(row,7);
                actions.Add(action);
            }
            if(actions.Count==0)throw Error(behavior[0].Line,"Empty behavior.");
            for(int i=0;i<actions.Count;i++)
                if(actions[i] is StageClearPhase && i!=actions.Count-1
                    && !(raidType==7&&mode==LocalRaidMode.Guide&&actions.Skip(i+1).All(action=>action is StageResetTimer))
                    && !(raidType is 1 or 2&&actions.Skip(i+1).All(action=>action is StageResetTimer or StageSetDungeonState or StageSetSymbol)))
                    throw Error(actions[i].Source.StartLine,"CLEAR PHASE must be the final action, except for approved cleanup tails.");
            return new(ordinal,filter,predicates.ToImmutable(),actions.ToImmutable(),Span(trigger[0].Line,behavior[^1].EndLine));
        }
        private Row Next(List<Row> rows,ref int index)
        {
            if(++index>=rows.Count-1)throw Error(rows[^1].Line,"Truncated expression.");return rows[index];
        }
        private int Positive(int value,Row row)=>value>0?value:throw Error(row.Line,"Expected positive ID.");
        private int Nonnegative(int value,Row row)=>value>=0?value:throw Error(row.Line,"Expected nonnegative value.");
        private StageDungeonId Dungeon(int value,Row row,HashSet<int> ids)=>ids.Contains(value)?new(value):throw Error(row.Line,"Dungeon reference is not declared in this stage: "+value);
        private int Area(int value,Row row,HashSet<int> areaIds)=>areaIds.Contains(value)?value:throw Error(row.Line,"Area reference is not declared in this stage: "+value);
        private StageTimerKey Timer(Row row,StageTimerFamily family)
            =>raidType==2&&row.Atoms.Length>=2&&row.Atoms[0] is StageRawString name
                ?new(StageTimerFamily.Named,Integer(row,1),0,name.Value)
                :new(family,Integer(row),Integer(row,1));
        private void RequireRaid(Row row,byte expected) {if(raidType!=expected)throw Error(row.Line,"Action/configuration belongs to a different raid dialect.");}
        private static IEnumerable<StageMechanic> Mechanics(StageRule rule)
        {
            if(rule.EventFilter is StageDungeonEvent or StageMapEnteredEvent or StageBossKilledEvent or StageAreaEvent)yield return StageMechanic.AuthoritativeDungeonEvents;
            if(rule.EventFilter is StageSymbolChangedEvent || rule.AllPredicates.Any(p=>p is StageSymbolComparison))yield return StageMechanic.AuthoritativeSymbolInputs;
            foreach(var action in rule.OrderedActions)
                switch(action)
                {
                    case StageSetSymbol:case StageAssignSymbol:case StageSubtractSymbol:yield return StageMechanic.ScriptSymbolEffects;break;
                    case StageAntonOpenRandomHatchery:yield return StageMechanic.AntonMechanics;break;
                    case StageLukeFailPhase:case StageLukePhaseEnd:case StageLukeResetSanctumObject:yield return StageMechanic.LukeMechanics;break;
                    case StageFiendwarCreateEnemy:case StageFiendwarCreateMonsters:case StageFiendwarCreateMerchant:case StageFiendwarDeleteAllEnemy:
                    case StageFiendwarDeleteMonster:case StageFiendwarMoveEnemy:case StageFiendwarWarningEnemy:case StageFiendwarFail:
                    case StageFiendwarBossPatternInit:case StageFiendwarSingleCreateEnemy:case StageFiendwarSingleCreateMonster:yield return StageMechanic.FiendwarMechanics;break;
                    case StagePreyReserveSpawn:case StagePreySpawn:yield return StageMechanic.PreySpawn;break;
                    case StagePreySlenikon:yield return StageMechanic.PreySlenikon;break;
                    case StageSirocoSetBossType:case StageSirocoChangeBossType:yield return StageMechanic.SirocoBossType;break;
                    case StageSubtractMax:yield return StageMechanic.OzmaSubtractMax;break;
                    case StageOzmaSanityRecoveryAlways:case StageOzmaInitSanity:case StageOzmaSetSanityMax:case StageOzmaSanityRecovery:case StageOzmaSanityFullRecovery:yield return StageMechanic.OzmaSanity;break;
                    case StageOzmaEmblemAdventRandomParty:case StageOzmaPatternCounterStartTime:case StageOzmaLastPatternStart:yield return StageMechanic.OzmaPatterns;break;
                }
        }
        private static ImmutableHashSet<StageMechanic> AddConfigurationMechanics(StageDefinition stage,StageSpecialConfiguration configuration)
        {
            var result=stage.RequiredMechanics.ToBuilder();
            if(configuration.PreyShip is not null)result.Add(StageMechanic.PreySlenikon);
            if(!configuration.PreyIsysDebuffRaw.IsEmpty)result.Add(StageMechanic.PreyIsysDebuff);
            if(configuration.SharedHp.Any(b=>b.IncludedInOrdinaryScope && stage.Dungeons.Any(d=>d.Id==b.Dungeon)))result.Add(StageMechanic.SirocoSharedHp);
            if(!configuration.OzmaSanityRaw.IsEmpty)result.Add(StageMechanic.OzmaSanity);
            if(!configuration.OzmaCheckEnterDungeonRaw.IsEmpty || !configuration.OzmaCheckMoveMapRaw.IsEmpty)result.Add(StageMechanic.OzmaMapAdmission);
            return result.ToImmutable();
        }

        private StageCommonConfiguration ParseCommon(List<Row> prelude)
        {
            var names=new HashSet<string>(["PHASE MAX","PHASE TIME OVER","PHASE TOTAL TIME OVER","PHASE BREAK TIME","START DELAY TIME","MOVIE END TIME","TOTAL MINIMAL DUNGEON CLEAR COUNT","RAID MEMBER MAX","RAID PARTY MAX","RAID START MINIMUM MEMBER","FIENDWAR MEMBER MAX","FIENDWAR START MINIMUM MEMBER","WAITING ROOM","DISCONN MEMBER WAIT TIME"],StringComparer.Ordinal);
            var common=new Dictionary<string,Row>(StringComparer.Ordinal);
            foreach(var row in prelude.Where(r=>names.Contains(r.Tag)))if(!common.TryAdd(row.Tag,row))throw Error(row.Line,"Duplicate common metadata.");
            Row Required(string key)=>common.TryGetValue(key,out var row)?row:throw Error(1,"Missing common metadata: "+key);
            int? Optional(string key)=>common.TryGetValue(key,out var row)?OneInt(row):null;
            ImmutableArray<int> Vector(string key,int count)
            {
                var row=Required(key);Arity(row,count);return Enumerable.Range(0,count).Select(i=>Integer(row,i)).ToImmutableArray();
            }
            int max=OneInt(Required("PHASE MAX"));if(max is <1 or >2)throw Error(Required("PHASE MAX").Line,"Ordinary phase max must be 1 or 2.");
            Row memberMaxRow=raidType==2&&common.TryGetValue("FIENDWAR MEMBER MAX",out var fwMax)?fwMax:Required("RAID MEMBER MAX");
            Row minMemberRow=raidType==2&&common.TryGetValue("FIENDWAR START MINIMUM MEMBER",out var fwMin)?fwMin:Required("RAID START MINIMUM MEMBER");
            int breakSeconds=max==1?Optional("PHASE BREAK TIME")??0:OneInt(Required("PHASE BREAK TIME"));
            return new(max,Vector("PHASE TIME OVER",max),Optional("PHASE TOTAL TIME OVER"),breakSeconds,OneInt(Required("START DELAY TIME")),Vector("MOVIE END TIME",max*2),Optional("TOTAL MINIMAL DUNGEON CLEAR COUNT"),
                OneInt(memberMaxRow),Optional("RAID PARTY MAX"),OneInt(minMemberRow),Vector("WAITING ROOM",2),OneInt(Required("DISCONN MEMBER WAIT TIME")),prelude.Select(Raw).ToImmutableArray());
        }
        private List<Row> SpecialBlock(List<Row> prelude,string tag)
        {
            var starts=prelude.Select((r,i)=>(r,i)).Where(p=>p.r.Tag==tag).ToList();
            if(starts.Count==0)return [];
            if(starts.Count>1)throw Error(starts[1].r.Line,"Duplicate special configuration.");
            int i=starts[0].i;var block=Block(prelude,ref i);Empty(block[0]);Empty(block[^1]);return block;
        }
        private StageSpecialConfiguration ParseSpecial(List<Row> prelude,HashSet<int> ordinaryIds,HashSet<int> declaredIds)
        {
            StagePreyShipConfiguration? ship=null;var shipBlock=SpecialBlock(prelude,"SLENIKON");
            if(shipBlock.Count>0)
            {
                RequireRaid(shipBlock[0],3);var fields=new Dictionary<string,Row>(StringComparer.Ordinal);ImmutableArray<StageRawRow> change=[];
                for(int i=1;i<shipBlock.Count-1;)
                {
                    var row=shipBlock[i];
                    if(row.Tag=="CHANGE ACTION LIST")
                    {
                        if(!change.IsEmpty)throw Error(row.Line,"Duplicate ship change actions.");var list=Block(shipBlock,ref i);Empty(list[0]);Empty(list[^1]);
                        if(list.Count!=6 || list[1].Tag!="PHASE" || list[2].Tag!="/PHASE" || list[3].Tag!="ARMOR" || list[4].Tag!="/ARMOR")throw Error(row.Line,"Unknown ship change-action shape.");
                        if(list[1].Atoms.Length<1 || list[3].Atoms.Length<1)throw Error(row.Line,"Missing ship animation operands.");
                        foreach(var r in new[]{list[1],list[3]})for(int a=0;a<r.Atoms.Length;a++)Integer(r,a);
                        Empty(list[2]);Empty(list[4]);change=list.Select(Raw).ToImmutableArray();continue;
                    }
                    if(row.Tag is not ("MAX HP" or "HP DECREASE" or "DEFENCE FAIL" or "SINGLE DEFENCE FAIL" or "ISYS FAIL" or "ARMOR LEVEL HP BOUNDARY") || !fields.TryAdd(row.Tag,row))throw Error(row.Line,"Unknown/duplicate ship field.");i++;
                }
                int Scalar(string tag)=>fields.TryGetValue(tag,out var r)?OneInt(r):throw Error(shipBlock[0].Line,"Missing ship field: "+tag);
                ImmutableArray<int> Pair(string tag) {if(!fields.TryGetValue(tag,out var r))throw Error(shipBlock[0].Line,"Missing ship pair: "+tag);Arity(r,2);return [Integer(r),Integer(r,1)];}
                if(change.IsEmpty)throw Error(shipBlock[0].Line,"Missing ship change actions.");
                ship=new(Scalar("MAX HP"),Pair("HP DECREASE"),Scalar("DEFENCE FAIL"),Scalar("SINGLE DEFENCE FAIL"),Scalar("ISYS FAIL"),Pair("ARMOR LEVEL HP BOUNDARY"),change,Span(shipBlock[0].Line,shipBlock[^1].EndLine));
            }
            var isys=SpecialBlock(prelude,"ISYS DEBUFF");
            if(isys.Count>0) {RequireRaid(isys[0],3);ValidateFields(isys,new Dictionary<string,int>{{"VALUE OF PATTERN SUCCESS",1},{"VALUE OF CLEAR DEBUFF DUNGEON",1},{"LIMIT TIME OF CLEAR DEBUFF DUNGEON",1}});}
            var shared=ImmutableArray.CreateBuilder<StageSharedHpBinding>();
            // Parse the alternating id/symbol token sequence without assigning row payload to the wrong tag.
            int sharedStart=prelude.FindIndex(r=>r.Tag=="BOSS HP SHARE DUNGEON");
            if(sharedStart>=0)
            {
                RequireRaid(prelude[sharedStart],6);
                if(prelude.Skip(sharedStart+1).Any(r=>r.Tag=="BOSS HP SHARE DUNGEON"))throw Error(prelude[sharedStart].Line,"Duplicate shared HP configuration.");
                int end=sharedStart;var hpBlock=Block(prelude,ref end);Empty(hpBlock[^1]);
                Arity(hpBlock[0],1);int nextId=Positive(Integer(hpBlock[0]),hpBlock[0]);var seen=new HashSet<int>();
                if(hpBlock.Count<3)throw Error(hpBlock[0].Line,"Empty shared HP bindings.");
                for(int i=1;i<hpBlock.Count-1;i++)
                {
                    var row=hpBlock[i];var damage=Symbol(row,false);
                    if(!declaredIds.Contains(nextId))throw Error(row.Line,"Shared HP dungeon is not declared in ordinary or explicitly excluded mode DungeonInfo: "+nextId);
                    if(!seen.Add(nextId))throw Error(row.Line,"Duplicate shared HP dungeon.");
                    shared.Add(new(new(nextId),damage,ordinaryIds.Contains(nextId),Span(hpBlock[i-1].Line,row.Line)));
                    if(i==hpBlock.Count-2)Empty(row);
                    else {Arity(row,1);nextId=Positive(Integer(row),row);}
                }
            }
            var sanity=SpecialBlock(prelude,"SANITY GAUGE");
            if(sanity.Count>0)
            {
                RequireRaid(sanity[0],7);ValidateFields(sanity,new Dictionary<string,int>{{"START",1},{"START MAX",1},{"LIMIT EXPAND MAX",1},{"THRONE OF THE CHAOS ENTER LIMIT",1},{"RETURN VILLAGE",1},{"REVIVAL COIN",1},{"EGO IN CHAOS MAP CLEAR",1},{"SANITY HEAL BUFF",3},{"SANITY HEAL BUFF ALWAYS",2},{"EGO IN CHAOS MAP TIME",1},{"SPECIAL EGO IN CHAOS MAP TIME",1},{"EGO IN CHAOS MAP RETURN MERCY TIME",1},{"EGO IN VICTIM MONSTER INDEX",1},{"EGO OUT VICTIM MONSTER INDEX",1},{"SPECIAL EGO IN VICTIM MONSTER INDEX",1},{"SANITY HEAL BUFF GUIDE",3},{"SANITY HEAL BUFF ALWAYS GUIDE",2}});
            }
            var enter=NumericPairBlock(prelude,"CHECK ENTER DUNGEON");var move=NumericPairBlock(prelude,"CHECK MOVE MAP");
            StageAntonConfiguration? anton=null;
            if(raidType==0)
            {
                var shield=prelude.FirstOrDefault(r=>r.Tag=="SHIELD CHARGE RATE");
                var hatch=prelude.FirstOrDefault(r=>r.Tag=="HATCHERY INFO");
                var cheat=prelude.FirstOrDefault(r=>r.Tag=="EXCEPT CHEAT DUNGEON");
                if(shield is not null||hatch is not null)
                {
                    int rateA=shield is not null?Integer(shield,0):17,rateB=shield is not null?Integer(shield,1):34;
                    int pool=hatch is not null?Integer(hatch,0):0,pick=hatch is not null?Integer(hatch,1):0;
                    var dgns=hatch is not null?Enumerable.Range(2,hatch.Atoms.Length-2).Select(idx=>new StageDungeonId(Integer(hatch,idx))).ToImmutableArray():[];
                    StageDungeonId? exceptDgn=cheat is not null?new StageDungeonId(Integer(cheat,0)):null;
                    anton=new(rateA,rateB,pool,pick,dgns,exceptDgn);
                }
            }
            StageLukeConfiguration? luke=null;
            if(raidType==1)
            {
                var timerCnt=prelude.FirstOrDefault(r=>r.Tag=="SANCTUM TIMER COUNT");
                var cards=prelude.FirstOrDefault(r=>r.Tag=="CARD SET MAP INFO");
                var destroyThr=prelude.FirstOrDefault(r=>r.Tag=="1PHASE OBJ DESTROY");
                var buffCnt=prelude.FirstOrDefault(r=>r.Tag=="DUNGEON RANDOM MAX BUFF COUNT");
                int defIdx=prelude.FindIndex(r=>r.Tag=="DEFAULT OBJECT COUNT");
                int birth=0,extinct=0,spread=0;
                if(defIdx>=0)
                {
                    var defBlk=Block(prelude,ref defIdx);
                    foreach(var child in defBlk.Skip(1).SkipLast(1))
                    {
                        if(child.Tag=="BIRTH SANCTUM")birth=Integer(child,0);
                        else if(child.Tag=="EXTINCTION SANCTUM")extinct=Integer(child,0);
                        else if(child.Tag=="SPREAD SANCTUM")spread=Integer(child,0);
                    }
                }
                luke=new(timerCnt is not null?Integer(timerCnt,0):0,birth,extinct,spread,
                    cards is not null?Enumerable.Range(0,cards.Atoms.Length).Select(idx=>Integer(cards,idx)).ToImmutableArray():[],
                    destroyThr is not null?Enumerable.Range(0,destroyThr.Atoms.Length).Select(idx=>Integer(destroyThr,idx)).ToImmutableArray():[],
                    buffCnt is not null?Enumerable.Range(0,buffCnt.Atoms.Length).Select(idx=>Integer(buffCnt,idx)).ToImmutableArray():[]);
            }
            StageFiendwarConfiguration? fiendwar=null;
            if(raidType==2)
            {
                var imprisonRow=prelude.FirstOrDefault(r=>r.Tag=="DIE IMPRISON TIME");
                var enemyRateRow=prelude.FirstOrDefault(r=>r.Tag=="ENEMY CREATE RATE");
                var merchantPosRow=prelude.FirstOrDefault(r=>r.Tag=="MERCHANT CREATE POS");
                var guideRow=prelude.FirstOrDefault(r=>r.Tag=="GUIDE INFO");
                var radarRow=prelude.FirstOrDefault(r=>r.Tag=="RADAR SKILL ATTACK BONUS BUFF RATE");
                var batteryRow=prelude.FirstOrDefault(r=>r.Tag=="BATTERY DEFENCE DEBUFF RATE");
                var imprison=imprisonRow is not null?Enumerable.Range(0,imprisonRow.Atoms.Length).Select(idx=>Integer(imprisonRow,idx)).ToImmutableArray():[20,30,50,80,120];
                var enemyRates=enemyRateRow is not null?Enumerable.Range(0,enemyRateRow.Atoms.Length/2).Select(idx=>(Integer(enemyRateRow,idx*2),Integer(enemyRateRow,idx*2+1))).ToImmutableArray():[(1,30000),(2,30000),(3,30000),(4,10000)];
                var merchantPos=merchantPosRow is not null?Enumerable.Range(0,merchantPosRow.Atoms.Length/3).Select(idx=>(Integer(merchantPosRow,idx*3),Integer(merchantPosRow,idx*3+1),Integer(merchantPosRow,idx*3+2))).ToImmutableArray():[];
                var guide=guideRow is not null?Enumerable.Range(0,guideRow.Atoms.Length/3).Select(idx=>(Integer(guideRow,idx*3),Integer(guideRow,idx*3+1),Integer(guideRow,idx*3+2))).ToImmutableArray():[];
                fiendwar=new(imprison,enemyRates,merchantPos,guide,radarRow is not null?Integer(radarRow,0):20,batteryRow is not null?Integer(batteryRow,0):20);
            }
            Row? retryRow;
            if(mode==LocalRaidMode.Hard)
            {
                var hardRetry=rows.Where(r=>r.Tag=="HARD RETRY ITEM").ToArray();
                if(hardRetry.Length>1)throw Error(hardRetry[1].Line,"Duplicate HARD RETRY ITEM.");
                retryRow=hardRetry.Length==1?hardRetry[0]:prelude.FirstOrDefault(r=>r.Tag=="RETRY ITEM");
            }
            else retryRow=prelude.FirstOrDefault(r=>r.Tag=="RETRY ITEM");
            var retryCost=retryRow is not null?new LocalRaidEntryCost(checked((uint)Integer(retryRow,0)),checked((uint)Integer(retryRow,1))):null;
            return new(ship,isys.Select(Raw).ToImmutableArray(),shared.ToImmutable(),sanity.Select(Raw).ToImmutableArray(),enter,move){Anton=anton,Luke=luke,Fiendwar=fiendwar,RetryCost=retryCost};
        }
        private void ValidateFields(List<Row> block,Dictionary<string,int> expected)
        {
            var seen=new HashSet<string>(StringComparer.Ordinal);
            foreach(var row in block.Skip(1).SkipLast(1))
            {
                if(!expected.TryGetValue(row.Tag,out int count) || !seen.Add(row.Tag))throw Error(row.Line,"Unknown/duplicate configuration field.");
                Arity(row,count);for(int i=0;i<count;i++)Integer(row,i);
            }
            if(seen.Count!=expected.Count)throw Error(block[0].Line,"Incomplete configuration block.");
        }
        private void ValidatePrelude(List<Row> prelude)
        {
            var common=new HashSet<string>(["PHASE MAX","PHASE TIME OVER","PHASE TOTAL TIME OVER","PHASE BREAK TIME","START DELAY TIME","MOVIE END TIME","TOTAL MINIMAL DUNGEON CLEAR COUNT","RAID MEMBER MAX","RAID PARTY MAX","RAID START MINIMUM MEMBER","FIENDWAR MEMBER MAX","FIENDWAR START MINIMUM MEMBER","WAITING ROOM","DISCONN MEMBER WAIT TIME"],StringComparer.Ordinal);
            var scalars=new Dictionary<string,int>(StringComparer.Ordinal){{"WAITING ROOM NPC",2},{"DAILY ACCOUNT ENTER LIMIT",1},{"GARDEN CLEAR ATTACK BONUS BUFF RATE",3},{"MAGIC TOWER 1",1},{"MAGIC TOWER 2",1},{"RETRY",1},{"RETRY ITEM",2},{"WEEKLY CLEAR COUNT",1},{"HARD WEEKLY CLEAR COUNT",1},{"ACHIEVE CONDITION HARD DGN CNT",1},{"SHARE DUNGEON FAIL COUNT LIMIT",1},{"BIDDING START DELAY TIME",1},{"BIDDING BREAK TIME",1},{"BIDDIING MAIL PREV DAY",1},{"BIDDING WAIT TIME",1},{"BIDDING WARNING TIME",1},{"BIDDING TIME",1},
                {"SHIELD CHARGE RATE",2},{"DUNGEON RANDOM MAX BUFF COUNT",3},{"SANCTUM TIMER COUNT",1},{"RADAR SKILL ATTACK BONUS BUFF RATE",1},{"BATTERY DEFENCE DEBUFF RATE",1},{"VILLAGE MOVE SPEED TIME",1},{"VILLAGE MOVE SPEED RATE",1}};
            var special=new HashSet<string>(["SLENIKON","ISYS DEBUFF","BOSS HP SHARE DUNGEON","SANITY GAUGE","CHECK ENTER DUNGEON","CHECK MOVE MAP"],StringComparer.Ordinal);
            var vectors=new Dictionary<string,int>(StringComparer.Ordinal){{"ENTRY COST",2},{"DIE IMPRISON TIME",5},{"REVIVAL TIME",2},{"EGO IN CHAOS MAP GRID",4},{"SPECIAL EGO IN CHAOS MAP GRID",4},{"SINGLE EGO IN CHAOS MAP GRID",4},
                {"HATCHERY INFO",6},{"EXCEPT CHEAT DUNGEON",1},{"CARD SET MAP INFO",-3},{"1PHASE OBJ DESTROY",-3},{"GUIDE INFO",-3},{"ENEMY CREATE RATE",-2},{"MERCHANT CREATE RATE",-3},{"MERCHANT CREATE POS",-3}};
            var seen=new HashSet<string>(StringComparer.Ordinal);
            for(int i=0;i<prelude.Count;)
            {
                var row=prelude[i];if(!seen.Add(row.Tag))throw Error(row.Line,"Duplicate prelude construct.");
                if(common.Contains(row.Tag)) {i++;continue;}
                if(scalars.TryGetValue(row.Tag,out int count)) {Arity(row,count);for(int a=0;a<count;a++)Integer(row,a);i++;continue;}
                if(special.Contains(row.Tag)) {Block(prelude,ref i);continue;}
                if(vectors.TryGetValue(row.Tag,out int size))
                {
                    var block=Block(prelude,ref i);
                    bool validShape=size<0?row.Atoms.Length%(-size)==0:row.Tag.EndsWith("MAP GRID",StringComparison.Ordinal)?row.Atoms.Length%size==0:row.Atoms.Length==size;
                    if(block.Count!=2 || row.Atoms.Length==0 || !validShape)throw Error(row.Line,"Invalid opaque vector configuration.");
                    for(int a=0;a<row.Atoms.Length;a++)Integer(row,a);Empty(block[^1]);continue;
                }
                if(row.Tag=="DEFAULT OBJECT COUNT")
                {
                    RequireRaid(row,1);var block=Block(prelude,ref i);Empty(block[0]);Empty(block[^1]);
                    foreach(var child in block.Skip(1).SkipLast(1))
                    {
                        if(child.Tag is not ("BIRTH SANCTUM" or "EXTINCTION SANCTUM" or "SPREAD SANCTUM"))throw Error(child.Line,"Unknown default object field.");
                        Arity(child,2);Integer(child,0);Integer(child,1);
                    }
                    continue;
                }
                if(row.Tag=="FORCE CHANGE DIFFICULTY DUNGEON LIST")
                {
                    RequireRaid(row,1);var block=Block(prelude,ref i);Empty(block[^1]);
                    for(int a=0;a<row.Atoms.Length;a++)Integer(row,a);continue;
                }
                if(row.Tag=="BIDDING REWARD COUNT")
                {
                    var block=Block(prelude,ref i);Empty(block[0]);Empty(block[^1]);
                    for(int b=1;b<block.Count-1;)
                    {
                        if(block[b].Tag!="HARD")throw Error(block[b].Line,"Unknown bidding configuration.");var hard=Block(block,ref b);
                        if(hard.Count!=4 || hard[1].Tag!="RATE LIST" || hard[2].Tag!="/RATE LIST" || hard[1].Atoms.Length==0 || hard[1].Atoms.Length%2!=0)throw Error(hard[0].Line,"Invalid bidding row.");
                        OneInt(hard[0]);for(int a=0;a<hard[1].Atoms.Length;a++)Integer(hard[1],a);Empty(hard[2]);Empty(hard[3]);
                    }
                    continue;
                }
                throw Error(row.Line,"Unknown prelude construct: "+row.Tag);
            }
        }
        private HashSet<int> ValidateExcludedSuffix(List<Row> suffix)
        {
            // These other-mode bodies are explicit scope exclusions. They are lexed,
            // bounded and balanced, but never compiled into ordinary definitions.
            var modes=new HashSet<string>(["SINGLE RAID PHASE","RAID PHASE OF HARDMODE","SINGLE APC RAID PHASE"],StringComparer.Ordinal);
            var dungeonIds=new HashSet<int>();
            var scalar=new Dictionary<string,int>(StringComparer.Ordinal){{"SINGLE RETRY ITEM",2},{"SINGLE LIMIT DUNGEON INDEX",1},{"SINGLE MAGIC TOWER 1",1},{"SINGLE MAGIC TOWER 2",1},{"SINGLE START DELAY TIME",1},{"HARD RETRY ITEM",2},{"HARD RAID PARTY MAX",1},{"SINGLE RAID TIME OVER",1},{"SINGLE WAITING ROOM",2},{"select raid mode data",6}};
            for(int i=0;i<suffix.Count;)
            {
                var row=suffix[i];
                if(modes.Contains(row.Tag))
                {
                    var block=Block(suffix,ref i);Empty(block[0]);Empty(block[^1]);
                    // Only extract bounded dungeon identities. Other-mode rules and
                    // metadata remain explicitly outside ordinary semantic coverage.
                    for(int child=1;child<block.Count-1;)
                    {
                        if(block[child].Tag!="DUNGEON INFO") {child++;continue;}
                        var dungeon=Block(block,ref child);Empty(dungeon[0]);Empty(dungeon[^1]);
                        var declarations=dungeon.Skip(1).SkipLast(1).Where(r=>r.Tag=="INDEX").ToArray();
                        if(declarations.Length!=1)throw Error(dungeon[0].Line,"Excluded-mode DungeonInfo requires exactly one INDEX identity.");
                        dungeonIds.Add(Positive(OneInt(declarations[0]),declarations[0]));
                    }
                    continue;
                }
                if(scalar.TryGetValue(row.Tag,out int size)) {Arity(row,size);for(int a=0;a<size;a++)Integer(row,a);i++;continue;}
                if(row.Tag is "SINGLE ENTRY COST" or "HARD ENTRY COST" or "CHANNEL SLOT EXPECTED REWARD ITEM")
                {
                    var block=Block(suffix,ref i);
                    if(block.Count!=2 || (row.Tag=="CHANNEL SLOT EXPECTED REWARD ITEM"?row.Atoms.Length==0:row.Atoms.Length!=2))throw Error(row.Line,"Invalid excluded configuration shape.");
                    for(int a=0;a<row.Atoms.Length;a++)Integer(row,a);Empty(block[^1]);continue;
                }
                throw Error(row.Line,"Unknown/unconsumed construct outside ordinary phases: "+row.Tag);
            }
            return dungeonIds;
        }
        private ImmutableArray<StageRawRow> NumericPairBlock(List<Row> prelude,string tag)
        {
            int start=prelude.FindIndex(r=>r.Tag==tag);if(start<0)return [];
            RequireRaid(prelude[start],7);int i=start;var block=Block(prelude,ref i);
            if(block.Count!=2 || block[0].Atoms.Length==0 || block[0].Atoms.Length%2!=0)throw Error(block[0].Line,"Invalid map admission pair list.");
            for(int a=0;a<block[0].Atoms.Length;a++)Integer(block[0],a);Empty(block[1]);return block.Select(Raw).ToImmutableArray();
        }
    }
}
