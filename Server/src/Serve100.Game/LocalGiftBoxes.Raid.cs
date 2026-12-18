using System.Collections.Immutable;

namespace Serve100.Game;

public static partial class LocalGiftBoxRules
{
    // Source reward boosters are server-internal: no temporary inventory item, source debit or client choice.
    // Reuse the ordinary source-resolved pool/complete-template contracts and canonical Grant constructor.
    internal static ImmutableArray<LocalGiftBoxReward> DrawRaidRewards(LocalRaidRewardMember member,
        LocalGiftBoxDefinition definition,DateTimeOffset now,Func<ulong,ulong> random,bool preferGold=false)
    {
        if(!definition.RandomUse||!definition.Materials.IsEmpty||definition.Usage is not null
            ||definition.SetDisjointInstanceType||definition.SetBanTransportStone
            ||definition.UsableFrom is {} start&&start>now.ToUnixTimeSeconds())
            throw new InvalidDataException("Raid source booster has unsupported inventory-use conditions");
        var pools=definition.RandomPools.Where(p=>p.PermitsJob(member.Job)
            &&member.Level>=p.MinimumLevel&&member.Level<=p.MaximumLevel
            &&(p.GrowType is null||p.GrowType==(member.GrowType&15))).ToArray();
        if(pools.Length==0||pools.Length>4096)throw new InvalidDataException("No exact source reward pool matches the admitted member");
        // Check all positive outcomes before drawing. An unsupported outcome rejects the whole pool.
        foreach(var pool in pools)
        {
            if(pool.UnavailableReason is {} reason)throw new InvalidDataException(reason);
            if(pool.DrawCount is <1 or >255||pool.Entries.IsDefaultOrEmpty||pool.Entries.Length>32768)
                throw new InvalidDataException("Raid source reward pool exceeds its bounds");
            foreach(var entry in pool.Entries.Where(e=>e.Weight>0))
            {
                var r=entry.Reward;
                if(r.UnavailableReason is {} unavailable)throw new InvalidDataException(unavailable);
                if(r.Count==0||r.SpecialProduct is not null||r.Upgrades.Length!=0||r.Template is null&&r.Wallet is null
                    ||r.Template is {Kind:not LocalItemKind.Stackable}&&r.Count>56
                    ||r.Wallet is {} w&&!ValidWalletReward(r,w))
                    throw new InvalidDataException("Raid source reward lacks its complete actual asset consumer");
                if(r.Template is {} template)_=Grant(template,r.Count,now,template.Kind==LocalItemKind.Stackable?0u:1u);
            }
        }
        var result=ImmutableArray.CreateBuilder<LocalGiftBoxReward>();
        foreach(var pool in pools)
        {
            var entries=pool.Entries;
            if(preferGold)
            {
                var goldEntries=pool.Entries.Where(e=>e.Weight>0&&LocalRaidRewardRules.IsGoldReward(e.Reward,definition)).ToImmutableArray();
                if(!goldEntries.IsEmpty)entries=goldEntries;
            }
            ulong total=0;foreach(var entry in entries)total=checked(total+entry.Weight);
            if(total==0||total>long.MaxValue)throw new InvalidDataException("Raid source reward pool has no legal positive weight");
            for(int draw=0;draw<pool.DrawCount;draw++)
            {
                ulong value=random(total);if(value>=total)throw new InvalidDataException("Raid source random draw is out of range");
                foreach(var entry in entries)
                {if(value<entry.Weight){result.Add(entry.Reward);break;}value-=entry.Weight;}
                if(result.Count>4096)throw new InvalidDataException("Raid source result capacity exhausted");
            }
        }
        return result.ToImmutable();
    }
}
