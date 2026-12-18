using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

public sealed record LocalRaidSharedCurrencyPolicy(string Policy,uint Item,long AccountWeeklyLimit,long CharacterWeeklyLimit,
    byte HourUtc8,DayOfWeek WeeklyDay,string SourcePath,string SourceSha256,string Identity)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool UnlimitedRewards {get;init;}
}
public sealed record LocalRaidSharedCurrencyClip(LocalRaidSharedCurrencyPolicy Policy,long WeekStart,long Requested,long Granted,
    long AccountBefore,long CharacterBefore);

public static partial class LocalRaidRewardRules
{
    public static string CurrencyPolicyIdentity(LocalRaidSharedCurrencyPolicy policy)
        =>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Freeze(policy with {Identity=""}))));
    public static long CurrencyAmount(LocalRaidFrozenReward reward,uint item)
        =>reward.Grants.Where(grant=>grant.Template.TemplateId==item).Aggregate(0L,(sum,grant)=>checked(sum+grant.Count));
    public static LocalRaidFrozenReward ClipCurrency(LocalRaidFrozenReward source,uint item,long allowed)
    {
        if(allowed<0||allowed>CurrencyAmount(source,item))throw new InvalidDataException("Currency allowance exceeds actual frozen source grant");
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();long remaining=allowed;
        var channels=source.GrantChannels.IsDefault?null:ImmutableArray.CreateBuilder<string>();
        for(int i=0;i<source.Grants.Length;i++)
        {
            var grant=source.Grants[i];
            if(grant.Template.TemplateId==item)
            {
                uint take=checked((uint)Math.Min(remaining,grant.Count));
                if(take==0)continue;
                remaining-=take;grant=grant with {Count=take};
            }
            grants.Add(grant);
            channels?.Add(source.GrantChannels[i]);
        }
        return source with {Grants=grants.ToImmutable(),GrantChannels=channels?.ToImmutable()??default};
    }
    public static long CurrencyWeek(LocalRaidSharedCurrencyPolicy policy,DateTimeOffset at)
        =>Buckets(new(policy.Policy,"SourceRewardV1 explicit common weekly reset",1,1,policy.HourUtc8,policy.WeeklyDay,true,false),at).Week;
    public static void ValidateCurrencyClip(LocalRaidSharedCurrencyClip clip,DateTimeOffset at)
    {
        var p=clip.Policy;
        if(p.Item!=10308807||p.AccountWeeklyLimit!=4000||p.CharacterWeeklyLimit!=650||p.HourUtc8!=6||p.WeeklyDay!=DayOfWeek.Saturday
            ||p.Policy!="SourceRewardV1:SharedRaidCurrency:Sat06Utc8"||p.SourcePath!="etc/raid/raidrewardlimit.etc"
            ||p.SourceSha256 is not {Length:64}||!p.SourceSha256.All(Uri.IsHexDigit)||p.Identity!=CurrencyPolicyIdentity(p)
            ||clip.WeekStart!=CurrencyWeek(p,at)||clip.Requested<=0||clip.AccountBefore<0||clip.CharacterBefore<0
            ||clip.Granted!=(p.UnlimitedRewards?clip.Requested:Math.Min(clip.Requested,Math.Min(Math.Max(0,p.AccountWeeklyLimit-clip.AccountBefore),
                Math.Max(0,p.CharacterWeeklyLimit-clip.CharacterBefore)))))
            throw new InvalidDataException("Frozen shared currency budget/source/clip is inconsistent");
    }
    private static void ValidateCurrencyManifest(LocalRaidRewardCompletion completion)
    {
        foreach(var member in completion.Members)
            if(member.CurrencyClip is {} clip)
            {
                ValidateCurrencyClip(clip,completion.CompletedAt);
                if(!member.Eligible||member.DailyRewardAlreadyEarned||CurrencyAmount(member.Reward,clip.Policy.Item)!=clip.Granted)
                    throw new InvalidDataException("Currency clip does not match the actual eligible entitlement grant");
            }
    }
    private static LocalRaidRewardCompletion ValidateCurrencyPrepared(LocalRaidRewardCompletion actual,LocalRaidRewardCompletion baseline,
        LocalRaidSharedCurrencyPolicy? policy)
    {
        if(actual.Members.Length!=baseline.Members.Length)throw new InvalidDataException("Currency preparation changed the complete real roster");
        var members=baseline.Members.ToBuilder();
        for(int index=0;index<members.Count;index++)
        {
            var m=actual.Members[index];var original=baseline.Members[index];long requested=CurrencyAmount(original.Reward,10308807);
            var reward=original.Reward;
            if(m.CurrencyClip is {} clip)
            {
                ValidateCurrencyClip(clip,actual.CompletedAt);
                // Historical capped and unlimited clips retain their exact
                // original mode even after the host option changes.
                if(policy is null||clip.Policy with {UnlimitedRewards=policy.UnlimitedRewards,Identity=policy.Identity}!=policy||clip.Requested!=requested)
                    throw new InvalidDataException("Currency preparation changed a source draw or lacks its exact prepared resource policy");
                reward=ClipCurrency(original.Reward,policy.Item,clip.Granted);
            }
            else if(requested>0&&m.Eligible&&!m.DailyRewardAlreadyEarned)
                throw new InvalidDataException("An eligible source currency grant requires its durable cross-raid budget clip");
            members[index]=original with {Reward=reward,CurrencyClip=m.CurrencyClip,DailyRewardAlreadyEarned=m.DailyRewardAlreadyEarned};
        }
        return baseline with {Members=members.ToImmutable(),Manifest=actual.Manifest};
    }
}
