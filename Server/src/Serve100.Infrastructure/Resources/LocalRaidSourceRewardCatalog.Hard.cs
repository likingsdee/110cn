using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;
public sealed partial class LocalRaidSourceRewardCatalog
{
    private ImmutableDictionary<(byte,LocalRaidMode),LocalRaidRewardSource> PrepareHard(byte type,LocalRaidRewardSource normal)
    {
        if(!_stages.TryGet(type,LocalRaidMode.Hard,out var program))return ImmutableDictionary<(byte,LocalRaidMode),LocalRaidRewardSource>.Empty;
        if(type!=6||program.Mode!=LocalRaidMode.Hard||program.Source!=normal.Source||normal.UnavailableReason is not null
            ||program.Common.RaidPartyMax!=4)throw new InvalidDataException("Hard rewards require the complete reviewed Siroco declaration");
        var phases=ImmutableArray.CreateBuilder<LocalRaidRewardPhase>();
        foreach(var stage in program.Stages)
        {
            var rows=stage.RewardDefinitionsOpaque.Select((row,index)=>Parse(row,index)).ToArray();
            foreach(var row in rows)
            {
                if(row.Channel is "party_card" or "squad_item")
                {
                    if(row.Selector!=-1)throw new InvalidDataException("Hard base reward selector is outside the reviewed base policy");
                }
                else if(row.Channel is "pcroom_card" or "pcroom_card_a" or "privilege_card" or "trophy_shop")
                {
                    if(row.Selector!=-1)throw new InvalidDataException("Hard excluded reward selector is outside the reviewed base policy");
                }
                else if(row.Channel=="bidding_item")
                {
                    if(row.Selector!=0)throw new InvalidDataException("Hard bidding reward selector is outside the reviewed base policy");
                }
                else throw new InvalidDataException("Hard reward audience is outside the reviewed base policy");
            }
            var pools=rows.Where(row=>row.Channel is "party_card" or "squad_item").GroupBy(row=>row.Channel)
                .Select(group=>new LocalRaidRewardPool(SourceRewardV1+":raid-"+type+"-hard:"+group.Key,
                    LocalRaidRewardAudience.EveryEligibleMember,group.ToImmutableArray())).ToImmutableArray();
            _gifts.Prepare(pools.SelectMany(pool=>pool.Rows).Select(row=>row.BoosterId));
            foreach(var row in pools.SelectMany(pool=>pool.Rows))
            {
                var gift=GetBooster(row.BoosterId);
                if(!gift.RandomUse||gift.RandomPools.IsDefaultOrEmpty||gift.RandomPools.SelectMany(pool=>pool.Entries).Any(entry=>entry.Weight>0
                    &&(entry.Reward.UnavailableReason is not null||entry.Reward.SpecialProduct is not null)))
                    throw new InvalidDataException("Hard base booster is not fully consumed: "+row.BoosterId);
            }
            phases.Add(new(stage.WireIndex,stage.MinimalDungeonClearCount??program.Common.TotalMinimalDungeonClearCount??throw new InvalidDataException("Missing hard clear count"),
                LocalRaidRewardCountScope.CurrentPhase,stage.RankDefinitionsOpaque,stage.RewardDefinitionsOpaque,pools,
                "Local SourceRewardV1 Siroco Hard: exact HARD phase base party_card/squad_item pools; named privilege/PC-room/trophy_shop/bidding channels excluded"){HasRewards=rows.Length!=0});
        }
        var raid=_raids.Definitions.Single(row=>row.Type==type);
        LocalRaidRewardRetrySource? retry=null;
        if(ReadRetry(raid.NativeRules) is not null)
        {
            var match=System.Text.RegularExpressions.Regex.Match(raid.NativeRules,@"(?im)^\s*\[HARD RETRY ITEM\]\s*\r?\n\s*(\d+)\s+(\d+)\s*$");
            if(!match.Success)throw new InvalidDataException("Missing exact hard retry item");
            retry=new(uint.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture),uint.Parse(match.Groups[2].Value,CultureInfo.InvariantCulture));
        }
        var phaseRows=phases.ToImmutable();
        string identity=Hash(LocalRaidRewardRules.Freeze(new {program.Source,program.Mode,reset=normal.Reset with {UnlimitedChallenges=false,GuaranteedGoldCards=false,MaterialMultiplier=0},Retry=retry,
            normal.DailyAccountEntryLimit,Phases=phaseRows}));
        var source=new LocalRaidRewardSource(type,program.Source,identity,normal.Reset,phaseRows,null)
            {Mode=LocalRaidMode.Hard,Retry=retry,DailyAccountEntryLimit=normal.DailyAccountEntryLimit};
        return ImmutableDictionary<(byte,LocalRaidMode),LocalRaidRewardSource>.Empty.Add((type,LocalRaidMode.Hard),source);
    }
}
