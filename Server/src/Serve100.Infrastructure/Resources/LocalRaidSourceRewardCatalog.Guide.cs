using System.Collections.Immutable;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;
public sealed partial class LocalRaidSourceRewardCatalog
{
    private ImmutableDictionary<(byte,LocalRaidMode),LocalRaidRewardSource> PrepareGuide(byte type,LocalRaidRewardSource normal)
    {
        if(!_stages.TryGet(type,LocalRaidMode.Guide,out var program))return ImmutableDictionary<(byte,LocalRaidMode),LocalRaidRewardSource>.Empty;
        if(program.Mode!=LocalRaidMode.Guide||program.Source!=normal.Source||normal.UnavailableReason is not null
            ||program.Common.RaidMemberMax!=1)throw new InvalidDataException("Guide rewards require the complete reviewed Prey declaration");
        var phases=ImmutableArray.CreateBuilder<LocalRaidRewardPhase>();
        foreach(var stage in program.Stages)
        {
            var rows=stage.RewardDefinitionsOpaque.Select((row,index)=>Parse(row,index)).ToArray();
            // Same explicit base policy as ordinary Ozma: the selector3 pool
            // remains outside local rewards; its native selector is unproven.
            var included=rows.Where(row=>!(type==7&&row.Channel=="party_card"&&row.Selector==3)).ToArray();
            if(included.Any(row=>row.Selector!=-1||row.Channel is not ("party_card" or "squad_item" or "pcroom_card" or "pcroom_card_a" or "privilege_card" or "trophy_shop" or "bidding_item")))
                throw new InvalidDataException("Guide reward selector or audience is outside the reviewed base policy");
            var pools=included.Where(row=>row.Channel is "party_card" or "squad_item").GroupBy(row=>row.Channel)
                .Select(group=>new LocalRaidRewardPool(SourceRewardV1+(type==3?":prey-guide:":":raid-"+type+"-guide:")+group.Key,LocalRaidRewardAudience.EveryEligibleMember,group.ToImmutableArray())).ToImmutableArray();
            _gifts.Prepare(pools.SelectMany(pool=>pool.Rows).Select(row=>row.BoosterId));
            foreach(var row in pools.SelectMany(pool=>pool.Rows))
            {
                if(row.BoosterId==490022791&&_gifts.Get(row.BoosterId) is null&&!_raidBoosters.ContainsKey(row.BoosterId))
                    PrepareOzmaEpicBooster(490022791,"9D47BD9D867801ACFE60AC24B0B25E5C8D5546856F391A8790CDF2ACE2642AFD");
                var gift=GetBooster(row.BoosterId);
                if(!gift.RandomUse||gift.RandomPools.IsDefaultOrEmpty||gift.RandomPools.SelectMany(pool=>pool.Entries).Any(entry=>entry.Weight>0
                    &&(entry.Reward.UnavailableReason is not null||entry.Reward.SpecialProduct is not null)))
                    throw new InvalidDataException("Guide base booster is not fully consumed: "+row.BoosterId);
            }
            phases.Add(new(stage.WireIndex,stage.MinimalDungeonClearCount??program.Common.TotalMinimalDungeonClearCount??throw new InvalidDataException("Missing guide clear count"),
                type==6?LocalRaidRewardCountScope.CurrentPhase:LocalRaidRewardCountScope.Cumulative,stage.RankDefinitionsOpaque,stage.RewardDefinitionsOpaque,pools,
                type==3?"Local SourceRewardV1 Prey Guide: exact SINGLE phase base party_card/squad_item pools; named privilege/PC-room channels excluded":"Local SourceRewardV1 Guide: exact SINGLE phase base party_card/squad_item pools; named privilege/PC-room channels and Ozma selector3 excluded"){HasRewards=rows.Length!=0});
        }
        var raid=_raids.Definitions.Single(row=>row.Type==type);
        LocalRaidRewardRetrySource? retry=null;
        if(ReadRetry(raid.NativeRules) is not null)
        {
            var match=System.Text.RegularExpressions.Regex.Match(raid.NativeRules,@"(?im)^\s*\[SINGLE RETRY ITEM\]\s*\r?\n\s*(\d+)\s+(\d+)\s*$");
            if(!match.Success)throw new InvalidDataException("Missing exact guide retry item");
            retry=new(uint.Parse(match.Groups[1].Value),uint.Parse(match.Groups[2].Value));
        }
        var phaseRows=phases.ToImmutable();
        string identity=Hash(LocalRaidRewardRules.Freeze(new {program.Source,program.Mode,reset=normal.Reset with {UnlimitedChallenges=false,GuaranteedGoldCards=false,MaterialMultiplier=0},Retry=retry,
            normal.DailyAccountEntryLimit,Phases=phaseRows}));
        var source=new LocalRaidRewardSource(type,program.Source,identity,normal.Reset,phaseRows,null)
            {Mode=LocalRaidMode.Guide,Retry=retry,DailyAccountEntryLimit=normal.DailyAccountEntryLimit};
        return ImmutableDictionary<(byte,LocalRaidMode),LocalRaidRewardSource>.Empty.Add((type,LocalRaidMode.Guide),source);
    }
}
