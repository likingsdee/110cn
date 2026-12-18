using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Startup-only local SourceHardCountBiddingV1. Original source weights,
/// intact prize identities and raw reward columns remain unchanged.</summary>
public sealed class LocalRaidBiddingSourceCatalog:ILocalRaidBiddingSourceCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly ILocalRaidStageCatalog _stages;
    private readonly bool _isClient110;
    private ImmutableDictionary<(byte,byte),LocalRaidBiddingSource>? _sources;
    private ImmutableDictionary<(byte,LocalRaidMode,byte),LocalRaidBiddingSource> _modeSources=ImmutableDictionary<(byte,LocalRaidMode,byte),LocalRaidBiddingSource>.Empty;
    public LocalRaidBiddingSourceCatalog(PvfResourceProvider resources,ILocalRaidStageCatalog stages):this(new CommerceResourceTexts(resources),stages,resources.BudgetPolicy.IsClient110) { }
    internal LocalRaidBiddingSourceCatalog(CommerceResourceTexts resources,ILocalRaidStageCatalog stages,bool isClient110=false){_resources=resources;_stages=stages;_isClient110=isClient110;}
    public LocalRaidBiddingSource? Get(byte type,byte stage)=>_sources is {} sources?sources.GetValueOrDefault((type,stage))
        :throw new InvalidOperationException("Actual auction resources must be prepared before admission");
    public LocalRaidBiddingSource? Get(byte type,LocalRaidMode mode,byte stage)=>_sources is {} sources
        ?(mode==LocalRaidMode.Normal?sources.GetValueOrDefault((type,stage)):_modeSources.GetValueOrDefault((type,mode,stage)))
        :throw new InvalidOperationException("Actual auction resources must be prepared before admission");
    public int Prepare()
    {
        if(_sources is not null)return _sources.Count;
        const string configPath="contents/2021/ozma_raid/etc/biddingsystem.cos";
        const string expectedConfigHash="BE23CCEED65A37E124A74E817D79E41A9C5ACD0DB32B3BFBC76138063E7CE2DD";
        var next=ImmutableDictionary.CreateBuilder<(byte,byte),LocalRaidBiddingSource>();
        foreach(byte type in new byte[]{3,6,7})
        {
            if(!_stages.TryGetOrdinary(type,out var program))continue;
            foreach(var stage in program.Stages)
            {
                var rows=stage.RewardDefinitionsOpaque.Where(row=>row.Tag=="STATE REWARD"&&row.Atoms.FirstOrDefault() is StageRawString {Value:"bidding_item"}).ToArray();
                if(rows.Length==0)continue;
                // The current admitted ordinary source containing auction rows is Ozma.
                // Additional modes must provide their own admitted stage source, not an enum alias.
                if(type!=7||(!_isClient110&&program.Source.RuleEntrySha256!="AE325BE6D6C9D057B5B469D3498837AACC87A0FE50D7D406A01792F90B8AAD06")
                    ||program.Source.RuleEntrySha256 is not {Length:64}||!program.Source.RuleEntrySha256.All(Uri.IsHexDigit)
                    ||!program.Symbols.Values.Any(symbol=>symbol.Key==201&&symbol.Name=="HARDMODE CLEAR COUNT"))
                    throw new InvalidDataException("Auction has no reviewed exact stage and hard-count symbol binding");
                string configHash=_resources.Hash(configPath);
                if(!_isClient110&&configHash!=expectedConfigHash||configHash is not {Length:64}||!configHash.All(Uri.IsHexDigit))
                    throw new InvalidDataException("Auction native configuration source changed");
                var config=ParseConfiguration(_resources.Text(configPath));
                var counts=ParseCountTable(_resources.Text(program.Source.RulePath),config.MaximumLots);
                var roots=ReadRoots(rows,counts,config);
                string identity=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(LocalRaidRewardRules.Freeze(new
                    {Policy=LocalRaidBiddingRules.SourceHardCountBiddingV1,program.Source,ConfigHash=configHash,Configuration=config,Counts=counts.OrderBy(p=>p.Key),Roots=roots.OrderBy(p=>p.Key)}))));
                next.Add((type,stage.WireIndex),new(type,stage.WireIndex,identity,program.Source.RuleEntrySha256,config,counts,roots));
            }
        }
        var modeNext=ImmutableDictionary.CreateBuilder<(byte,LocalRaidMode,byte),LocalRaidBiddingSource>();
        if(_stages.TryGet(6,LocalRaidMode.Hard,out var sirocoHard))
        {
            foreach(var stage in sirocoHard.Stages)
            {
                var rows=stage.RewardDefinitionsOpaque.Where(row=>row.Tag=="STATE REWARD"&&row.Atoms.FirstOrDefault() is StageRawString {Value:"bidding_item"}).ToArray();
                if(rows.Length==0)continue;
                if(sirocoHard.Mode!=LocalRaidMode.Hard
                    ||(!_isClient110&&sirocoHard.Source.RuleEntrySha256!="B9F441E9441679F2729F46AA75A278BC0FA904E618301929480FC3AD9FD64A8A")
                    ||sirocoHard.Source.RuleEntrySha256 is not {Length:64}||!sirocoHard.Source.RuleEntrySha256.All(Uri.IsHexDigit))
                    throw new InvalidDataException("Siroco hard auction has no reviewed exact stage source binding");
                string configHash=_resources.Hash(configPath);
                if(!_isClient110&&configHash!=expectedConfigHash||configHash is not {Length:64}||!configHash.All(Uri.IsHexDigit))
                    throw new InvalidDataException("Auction native configuration source changed");
                string ruleText=_resources.Text(sirocoHard.Source.RulePath);
                var config=ParseSirocoConfiguration(_resources.Text(configPath),ruleText);
                var counts=ParseCountTable(ruleText,config.MaximumLots);
                var roots=ReadRoots(rows,counts,config);
                string identity=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(LocalRaidRewardRules.Freeze(new
                    {Policy=LocalRaidBiddingRules.SourceHardCountBiddingV1,sirocoHard.Mode,sirocoHard.Source,ConfigHash=configHash,Configuration=config,Counts=counts.OrderBy(p=>p.Key),Roots=roots.OrderBy(p=>p.Key)}))));
                modeNext.Add((6,LocalRaidMode.Hard,stage.WireIndex),new(6,stage.WireIndex,identity,sirocoHard.Source.RuleEntrySha256,config,counts,roots));
            }
        }
        _modeSources=modeNext.ToImmutable();
        _sources=next.ToImmutable();return _sources.Count;
    }
    private ImmutableDictionary<int,ImmutableArray<LocalRaidBiddingRoot>> ReadRoots(StageRawRow[] rows,
        ImmutableDictionary<int,ImmutableArray<LocalRaidBiddingCountWeight>> counts,LocalRaidBiddingConfiguration config)
    {
        var roots=ImmutableDictionary.CreateBuilder<int,ImmutableArray<LocalRaidBiddingRoot>>();
        foreach(var group in rows.GroupBy(row=>Integer(row,1)))
        {
            if(!counts.ContainsKey(group.Key))throw new InvalidDataException("Actual bidding selector lacks a count group");
            roots.Add(group.Key,group.Select(row=>
            {
                if(row.Atoms.Length!=6||Integer(row,2)<=0||Integer(row,3)<=0||Integer(row,4)!=0||Integer(row,5)!=0)
                    throw new InvalidDataException("Unconsumed auction reward source columns");
                return ReadRoot(checked((uint)Integer(row,3)),checked((ulong)Integer(row,2)),config);
            }).ToImmutableArray());
        }
        return roots.ToImmutable();
    }
    internal LocalRaidBiddingRoot ReadRoot(uint root,ulong weight,LocalRaidBiddingConfiguration config)
    {
        string path=_resources.Resolve("stackable",root);
        var template=LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(root,false,_resources.Text(path),_resources.Hash(path));
        var definition=LocalPvfGiftBoxCatalog.Parse(template,_resources.Text(path),(id,count,reason)=>
        {
            if(reason is not null)throw new InvalidDataException(reason);
            string? itemPath=_resources.TryResolve("equipment",id);bool equipment=itemPath is not null;
            itemPath??=_resources.TryResolve("stackable",id);
            if(itemPath is null)throw new InvalidDataException("Auction prize is absent from the actual indices");
            string text=_resources.Text(itemPath),hash=_resources.Hash(itemPath);
            var item=LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(id,equipment,text,hash,
                LocalPvfItemTemplates.HasQualificationField(text)?_resources.WeaponRequirementTokens(itemPath):null);
            return new(id,count,item);
        });
        if(!definition.RandomUse||definition.RandomPools.Length!=1||definition.RandomPools[0] is not {DrawCount:1,UsableJobs:ushort.MaxValue,MinimumLevel:1,MaximumLevel:255,GrowType:null})
            throw new InvalidDataException("Auction root must have one complete unconditional single-draw pool");
        var prizes=definition.RandomPools[0].Entries.Select(entry=>
        {
            var reward=entry.Reward;var item=reward.Template??throw new InvalidDataException("Auction prize requires a full intact ordinary acquisition contract");
            if(reward.SpecialProduct is not null||reward.Wallet is not null||reward.UnavailableReason is not null)
                throw new InvalidDataException("Auction source contains an unconsumed special prize");
            string itemPath=_resources.TryResolve("equipment",item.TemplateId)??_resources.Resolve("stackable",item.TemplateId);
            uint start;
            if(_isClient110)
            {
                if(!TryReadScalar(_resources.Text(itemPath),"bidding start price",out start)||start==0)
                    start=Math.Max(config.MinimumStartPrice,Math.Max(config.MinimumRaise,100_000u));
            }
            else
            {
                start=ReadScalar(_resources.Text(itemPath),"bidding start price");
                if(start==0)throw new InvalidDataException("Auction prize has no positive source start price");
            }
            return new LocalRaidBiddingPrizeWeight(entry.Weight,new(item.TemplateId,reward.Count,Math.Max(start,config.MinimumStartPrice),item,item.ResourceHash));
        }).ToImmutableArray();
        return new LocalRaidBiddingRoot(root,weight,prizes);
    }
    internal static LocalRaidBiddingConfiguration ParseConfiguration(string text)
    {
        uint U(string tag)=>ReadScalar(text,tag);
        decimal factor=ReadNumber(text,"bidding add gold percent");
        var result=new LocalRaidBiddingConfiguration(checked((int)U("bidding item max")),checked((int)U("bidding start delay time")),
            checked((int)U("bidding break time")),checked((int)U("bidding time")),checked((int)U("bidding mail prev day")),
            U("bidding start min price"),factor,U("bidding gold default"));
        if(result.MaximumLots is <1 or >5||result.StartDelaySeconds is <0 or >3600||result.BreakSeconds is <1 or >3600
            ||result.BidSeconds is <1 or >3600||result.MailPreviewDays is <1 or >365||result.MinimumStartPrice==0
            ||factor<=1||factor>2||result.MinimumRaise==0)throw new InvalidDataException("Auction configuration is outside its bounded native source");
        return result;
    }
    internal static LocalRaidBiddingConfiguration ParseSirocoConfiguration(string cosText,string ruleText)
    {
        var baseConfig=ParseConfiguration(cosText);
        // Siroco.etc preserves its native double-I tag spelling [BIDDIING MAIL PREV DAY].
        var result=baseConfig with
        {
            StartDelaySeconds=checked((int)ReadScalar(ruleText,"BIDDING START DELAY TIME")),
            BreakSeconds=checked((int)ReadScalar(ruleText,"BIDDING BREAK TIME")),
            BidSeconds=checked((int)ReadScalar(ruleText,"BIDDING WAIT TIME")),
            MailPreviewDays=checked((int)ReadScalar(ruleText,"BIDDIING MAIL PREV DAY"))
        };
        if(result.StartDelaySeconds is <0 or >3600||result.BreakSeconds is <1 or >3600
            ||result.BidSeconds is <1 or >3600||result.MailPreviewDays is <1 or >365)
            throw new InvalidDataException("Siroco auction timings are outside their bounded native source");
        return result;
    }
    internal static ImmutableDictionary<int,ImmutableArray<LocalRaidBiddingCountWeight>> ParseCountTable(string text,int maximum)
    {
        var blocks=Regex.Matches(text,@"(?is)\[BIDDING REWARD COUNT\]\s*(.*?)\s*\[/BIDDING REWARD COUNT\]");
        if(blocks.Count!=1)throw new InvalidDataException("Auction HARD count table is absent or ambiguous");
        string body=blocks[0].Groups[1].Value;var result=ImmutableDictionary.CreateBuilder<int,ImmutableArray<LocalRaidBiddingCountWeight>>();
        const string pattern=@"(?is)\[HARD\]\s*(\d+)\s*\[RATE LIST\]\s*(.*?)\s*\[/RATE LIST\]\s*\[/HARD\]";
        foreach(Match match in Regex.Matches(body,pattern))
        {
            int hard=int.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture);uint[] numbers=GiftResourceScript.Integers(match.Groups[2].Value);
            if(numbers.Length==0||numbers.Length%2!=0)throw new InvalidDataException("Malformed auction count-weight pairs");
            var rows=ImmutableArray.CreateBuilder<LocalRaidBiddingCountWeight>();
            for(int i=0;i<numbers.Length;i+=2)
            {
                if(numbers[i]==0||numbers[i]>maximum||rows.Any(row=>row.Count==numbers[i]))throw new InvalidDataException("Invalid auction lot count");
                rows.Add(new(checked((int)numbers[i]),numbers[i+1]));
            }
            if(rows.All(row=>row.Weight==0)||!result.TryAdd(hard,rows.ToImmutable()))throw new InvalidDataException("Ambiguous or empty auction HARD group");
        }
        if(result.Count==0||Regex.Replace(body,pattern,"").Trim().Length!=0)throw new InvalidDataException("Unconsumed auction count table grammar");
        return result.ToImmutable();
    }
    private static int Integer(StageRawRow row,int index)=>row.Atoms.ElementAtOrDefault(index) is StageRawInteger value?value.Value
        :throw new InvalidDataException("Auction reward integer column is absent");
    private static decimal ReadNumber(string text,string tag)
    {
        var rows=Regex.Matches(text.TrimEnd('\0'),@"(?im)^\s*\["+Regex.Escape(tag)+@"\][ \t]*(?:\r?\n[ \t]*)?(\d+(?:\.\d+)?)[ \t]*\r?$");
        if(rows.Count!=1||!decimal.TryParse(rows[0].Groups[1].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal value))
            throw new InvalidDataException("Auction scalar is absent or ambiguous: "+tag);
        return value;
    }
    private static uint ReadScalar(string text,string tag)
    {
        decimal value=ReadNumber(text,tag);
        if(value<0||value>uint.MaxValue||decimal.Truncate(value)!=value)throw new InvalidDataException("Auction integer scalar is out of range: "+tag);
        return (uint)value;
    }
    private static bool TryReadScalar(string text,string tag,out uint value)
    {
        var rows=Regex.Matches(text.TrimEnd('\0'),@"(?im)^\s*\["+Regex.Escape(tag)+@"\][ \t]*(?:\r?\n[ \t]*)?(\d+(?:\.\d+)?)[ \t]*\r?$");
        if(rows.Count==1&&decimal.TryParse(rows[0].Groups[1].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal parsed)
            &&parsed>=0&&parsed<=uint.MaxValue&&decimal.Truncate(parsed)==parsed)
        {
            value=(uint)parsed;
            return true;
        }
        value=0;
        return false;
    }
}
