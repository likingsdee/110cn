using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    internal static ImmutableArray<LocalDungeonDefinition> BuildRuby(string world,string parameters,Func<uint,string> readDungeon,
        Func<uint,string> readMap,Func<uint,bool> knownMonster)
    {
        var floors=Numbers(Block(parameters,"floor dungeon index"));
        if(Scalar(parameters,"worldmap index",0)!=180||Scalar(parameters,"enterable level",0)!=100||Scalar(parameters,"max floor count",0)!=60
            ||floors.Length!=120||!floors.Chunk(2).Select(row=>row[0]).SequenceEqual(Enumerable.Range(1,60).Select(floor=>(long)floor))
            ||!floors.Chunk(2).Select(row=>checked((uint)row[1])).SequenceEqual(LocalRubyCurse.Ids))
            throw new InvalidDataException("Ruby ordered floor parameters changed");
        var selector=ParseSkySelector(world);var result=ImmutableArray.CreateBuilder<LocalDungeonDefinition>(600);
        foreach(uint id in LocalRubyCurse.Ids)
        {
            byte floor=LocalRubyCurse.Floor(id);string text=readDungeon(id);
            var mazes=Regex.Split(text,@"(?im)^\[maze info\]\s*$").Skip(1).ToArray();
            if(selector.Count(row=>row.Dungeon==id&&row.Quest==-1&&!row.InProgress)!=1||mazes.Length!=2
                ||Scalar(text,"minimum required level",0)!=100||Scalar(text,"basis level",0)!=135
                ||Scalar(text,"designate dungeon difficulty",0)!=2||Scalar(text,"difficulty",0)!=2
                ||Scalar(text,"minimum enter fatigue",0)!=1||Scalar(text,"character coin limit",-1)!=0
                ||!Match(text,@"^\[curse of bloodyfruit dungeon\]").Success
                ||Scalar(Block(text,"dungeon clear result"),"result board",-1)!=0||Scalar(Block(text,"dungeon clear result"),"reward card",-1)!=0)
                throw new InvalidDataException("Ruby floor lacks its native solo fixed-difficulty no-board entrance");
            uint next=floor==60?0:LocalRubyCurse.Ids[floor];
            var rawNext=Numbers(Block(text,"next",optional:true));
            uint nativeNext=rawNext.Length==0?0:checked((uint)rawNext[0]);
            if(floor==60?rawNext.Length!=0:rawNext.Length!=3||rawNext[1]!=0||rawNext[2]!=2||nativeNext!=(floor==23?9707:next))
                throw new InvalidDataException("Ruby linked-floor source differs from its ordered native table");
            for(int maze=0;maze<2;maze++)
            {
                var random=Block(mazes[maze],"random boss map");
                var bosses=Numbers(Block(random,floor==58?"multiple boss index":"boss index"));
                var positions=Numbers(Block(random,"appear map"));
                if(bosses.Length!=(floor==58?3:1)||bosses.Any(code=>code<=0||code>uint.MaxValue||!knownMonster((uint)code))
                    ||positions.Length!=10||positions.Chunk(2).Select(row=>(row[0],row[1])).Distinct().Count()!=5)
                    throw new InvalidDataException("Ruby random boss source is incomplete");
                for(int variant=0;variant<5;variant++)
                {
                    byte x=Width(positions[2*variant]),y=Width(positions[2*variant+1]);
                    string preparedText=Regex.Replace(text,@"(?ms)^\[boss map\]\s*4\s+4\s*\[/boss map\]",$"[boss map]\n{x} {y}\n[/boss map]");
                    var definition=ParseDefinition(id,preparedText,readMap,knownMonster,maze,mainline:true)
                        ??throw new InvalidDataException("Ruby floor maze is absent");
                    var room=definition.Rooms.SingleOrDefault(room=>room.X==x&&room.Y==y)
                        ??throw new InvalidDataException("Ruby boss candidate has no native room");
                    var events=Numbers(Block(readMap(room.MapId),"event monster position"));
                    if(events.Length<3*bosses.Length||events.Length%3!=0||events.Length>192||definition.Rooms.Length!=10
                        ||definition.Rooms.SelectMany(row=>row.Monsters).Any(monster=>monster.Type==3||monster.AiScriptIndex is not null)
                        ||definition.EntryFatigueCost!=2||definition.RoomFatigueCost!=0||!definition.QuestConnections.IsEmpty)
                        throw new InvalidDataException("Ruby floor lacks its event boss room or entry-only fatigue");
                    var actors=room.Monsters.AddRange(bosses.Select((code,index)=>new LocalDungeonMonster((uint)code,135,3){NativeSpawnIndex=10000U+(uint)index}));
                    var rooms=definition.Rooms.Select(row=>row==room?row with {Monsters=actors}:row).ToImmutableArray();
                    string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(LocalRubyCurse.Policy+"\n"+world+"\n"+parameters+"\n"+text+"\n"+definition.ResourceHash)));
                    var bound=definition with {Rooms=rooms,Start=rooms.Single(row=>row.X==definition.Start.X&&row.Y==definition.Start.Y),
                        RubyFloor=new(floor,next,nativeNext),ResourceVariant=(uint)(maze*5+variant+1),ResourceHash=hash,UsesOrdinaryRewards=false,SelectableDifficulties=[2]};
                    LocalMainlineDungeonCatalog.RequireReachable(bound);result.Add(bound);
                }
            }
        }
        return result.MoveToImmutable();
    }
    internal static LocalDungeonCatalog ParseRubyResources(string world,string parameters,Func<uint,string> readDungeon,
        Func<uint,string> readMap,Func<uint,bool> knownMonster)=>new(null!){_snapshot=new(
            ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>>.Empty,ImmutableDictionary<ushort,SkyBranch>.Empty)
            {Ruby=BuildRuby(world,parameters,readDungeon,readMap,knownMonster)}};
    internal static LocalRubyResources ParseRubyRules(string parameters)
    {
        long[] Read(string tag)=>Numbers(Block(parameters,tag));
        var items=Read("boss reward item").Select(id=>checked((uint)id)).ToImmutableArray();
        var prize=Read("boss reward").Chunk(6).Select(row=>new LocalRubyTier(checked((int)row[0]),
            row.Skip(1).Select((weight,index)=>new LocalRubyWeight(items[index],checked((ulong)weight))).ToImmutableArray())).ToImmutableArray();
        var jumping=Read("jumping rate").Chunk(2).ToArray();
        var jumps=LocalGameplayResourceText.Blocks(Block(parameters,"jumping floor rate"),"detail").Select(text=>
        {
            var values=Numbers(text);int index=1;ImmutableArray<LocalRubyWeight> weights=[];
            while(index<values.Length)
            {int count=checked((int)values[index++]);if(count is <2 or >4||index+count-1>values.Length)throw new InvalidDataException("Ruby jump weights are incomplete");
                weights=values.Skip(index).Take(count-1).Select((weight,i)=>new LocalRubyWeight((uint)i+2,checked((ulong)weight))).ToImmutableArray();index+=count-1;}
            return new LocalRubyJump(checked((int)values[0]),checked((int)jumping.Single(row=>row[0]==values[0])[1]),weights);
        }).ToImmutableArray();
        var hidden=Read("hidden dungeon info");
        var rates=Read("hidden dungeon rate").Chunk(3).Select(row=>new LocalRubyHiddenRate(checked((int)row[0]),checked((int)row[1]),checked((int)row[2]))).ToImmutableArray();
        var hiddenPrizes=LocalGameplayResourceText.Blocks(Block(parameters,"hidden reward"),"reward group").SelectMany((group,kind)=>
            LocalGameplayResourceText.Blocks(group,"reward info").Select(info=>
            {
                var bounds=Numbers(Block(info,"floor bound"));var table=Numbers(Block(info,"reward table"));
                if(bounds.Length!=2||table.Length is not (5 or 10))throw new InvalidDataException("Ruby hidden reward source is incomplete");
                return new LocalRubyHiddenReward(kind,checked((int)bounds[0]),checked((int)bounds[1]),table.Chunk(5).Select(row=>row.Select((weight,i)=>new LocalRubyWeight(items[i],checked((ulong)weight))).ToImmutableArray()).ToImmutableArray());
            })).ToImmutableArray();
        if(!items.SequenceEqual(new uint[]{10312271,10312272,10312273,10312274,10319996})||prize.Length!=12
            ||!prize.Select(row=>row.Floor).SequenceEqual(Enumerable.Range(1,12).Select(i=>i*5))
            ||prize.Any(row=>row.Weights.Sum(weight=>(decimal)weight.Weight)!=100)||jumps.Length!=3
            ||!jumps.Select(row=>row.Floor).SequenceEqual(new[]{20,40,60})||jumps.Any(row=>row.Rate is <0 or >100||row.Distances.Sum(weight=>(decimal)weight.Weight)!=100)
            ||hidden.Length!=12||hidden[^1]!=0||hidden.Take(11).Distinct().Count()!=11||hidden.Take(11).Any(id=>!LocalRubyRoutes.Hidden(checked((uint)id)))
            ||rates.Length!=60||!rates.Select(row=>row.Floor).SequenceEqual(Enumerable.Range(1,60))||rates.Any(row=>row.Rate is <0 or >100000||row.Reserved<0)
            ||hiddenPrizes.Any(row=>row.Rolls.Any(roll=>roll.Sum(weight=>(decimal)weight.Weight)>100)))throw new InvalidDataException("Ruby route and checkpoint resources changed shape");
        var result=new LocalRubyResources(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(parameters))),prize,jumps,rates,hidden.Take(11).Select(id=>(uint)id).ToImmutableArray(),
            checked((int)Scalar(parameters,"hidden upgraded named rate",-1)),checked((int)Scalar(parameters,"hidden boss rate",-1)),
            checked((int)Scalar(parameters,"hidden minimum floor named",-1)),checked((int)Scalar(parameters,"hidden minimum floor boss",-1)),
            checked((int)Scalar(parameters,"hidden prevent continuously appear",-1)),hiddenPrizes,items)
        {
            Compound=new(Read("reward compound rate").Chunk(3).Select(row=>row.Length==3
                ?new LocalRubyCompoundTier(checked((uint)row[0]),checked((int)row[1]),checked((int)row[2]))
                :throw new InvalidDataException("Ruby compound tier is incomplete")).ToImmutableArray(),
                Read("compound add info").Chunk(3).Select(row=>row.Length==3
                    ?new LocalRubyCompoundLimit(checked((int)row[0]),checked((int)row[1]),checked((int)row[2]))
                    :throw new InvalidDataException("Ruby compound limit is incomplete")).ToImmutableArray(),
                Read("compound probability info").Select(value=>checked((int)value)).ToImmutableArray())
        };
        LocalRubyCompound.Validate(result.Compound);
        if(result.UpgradedRate is <0 or >10000||result.BossRate is <0 or >10000||result.Cooldown is <0 or >60
            ||result.NamedMinimum is <1 or >60||result.BossMinimum<result.NamedMinimum||result.BossMinimum>60
            ||Scalar(parameters,"hidden minimum floor upgraded named",-1)!=result.NamedMinimum)
            throw new InvalidDataException("Ruby hidden qualification parameters are unsupported");
        return result;
    }
    internal static ImmutableArray<LocalDungeonDefinition> BuildRubyHidden(string parameters,Func<uint,string> readDungeon,Func<uint,string> readMap,Func<uint,bool> knownMonster)
    {
        var rules=ParseRubyRules(parameters);var result=ImmutableArray.CreateBuilder<LocalDungeonDefinition>(11);
        foreach(uint id in rules.HiddenIds)
        {
            string text=readDungeon(id);var definition=ParseDefinition(id,text,readMap,knownMonster,mainline:true)??throw new InvalidDataException("Ruby hidden maze is absent");
            if(definition.Difficulty!=2||definition.EntryFatigueCost!=3||definition.RoomFatigueCost!=0||Scalar(text,"character coin limit",-1)!=0
                ||!Match(text,@"^\[curse of bloodyfruit dungeon\]").Success||definition.Rooms.Length!=(id==100000650?7:4)
                ||!definition.Rooms.Single(row=>row.X==definition.BossX&&row.Y==definition.BossY).Monsters.Any(monster=>monster.Type==3)
                ||definition.Rooms.SelectMany(room=>room.Monsters).Any(monster=>monster.AiScriptIndex is not null))
                throw new InvalidDataException("Ruby hidden solo route is incomplete");
            var bound=definition with {RubyFloor=new(0,0,0),RubyResources=rules,UsesOrdinaryRewards=false,SelectableDifficulties=[2],
                ResourceHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rules.Hash+definition.ResourceHash+text)))};
            LocalMainlineDungeonCatalog.RequireReachable(bound);result.Add(bound);
        }
        return result.MoveToImmutable();
    }
}
