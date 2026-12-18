using System.Collections.Immutable;
using MySqlConnector;
using System.Data;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    // One writer transaction also owns phase eligibility, all member results, permanent budget and entitlements.
    private async Task<ImmutableArray<LocalRaidRewardMemberResult>> AllocateSharedRaidCurrency(MySqlConnection db,MySqlTransaction tx,
        LocalRaidRewardCompletion completion,ImmutableArray<LocalRaidRewardMemberResult> members,CancellationToken token)
    {
        var result=members.ToBuilder();var policy=_raidRewardCatalog!.SharedCurrencyPolicy;
        for(int index=0;index<result.Count;index++)
        {
            var member=result[index];if(!member.Eligible||member.DailyRewardAlreadyEarned)continue;
            long requested=LocalRaidRewardRules.CurrencyAmount(member.Reward,10308807);if(requested==0)continue;
            if(policy is null)throw new InvalidDataException("Actual source currency has no closed shared weekly budget consumer");
            long week=LocalRaidRewardRules.CurrencyWeek(policy,completion.CompletedAt);long accountBefore,characterBefore;
            using(var read=db.CreateCommand())
            {
                read.Transaction=tx;read.CommandText="""
                    SELECT
                        (SELECT COALESCE(SUM(granted),0) FROM local_raid_shared_currency_credits WHERE item_id=@item AND week_start=@week AND account=@account),
                        (SELECT COALESCE(SUM(granted),0) FROM local_raid_shared_currency_credits WHERE item_id=@item AND week_start=@week AND character_id=@uid);
                    """;
                read.Parameters.AddWithValue("@item",policy.Item);read.Parameters.AddWithValue("@week",week);
                read.Parameters.AddWithValue("@account",member.Member.Account);read.Parameters.AddWithValue("@uid",member.Member.Uid);
                using var totals=await read.ExecuteReaderAsync(token);if(!await totals.ReadAsync(token))throw new InvalidDataException("Missing shared currency budget aggregate");
                accountBefore=totals.GetInt64(0);characterBefore=totals.GetInt64(1);
            }
            long granted=policy.UnlimitedRewards?requested
                :Math.Min(requested,Math.Min(Math.Max(0,policy.AccountWeeklyLimit-accountBefore),Math.Max(0,policy.CharacterWeeklyLimit-characterBefore)));
            var clip=new LocalRaidSharedCurrencyClip(policy,week,requested,granted,accountBefore,characterBefore);
            LocalRaidRewardRules.ValidateCurrencyClip(clip,completion.CompletedAt);
            using var save=db.CreateCommand();save.Transaction=tx;
            save.CommandText="""
                INSERT INTO local_raid_shared_currency_credits(raid_id,stage_index,character_id,account,item_id,week_start,requested,granted,policy_identity,clip_json)
                VALUES(@raid,@phase,@uid,@account,@item,@week,@requested,@granted,@policy,@json);
                """;
            RaidKey(save,completion.RaidId,member.Member.Uid);save.Parameters.AddWithValue("@phase",completion.StageIndex);
            save.Parameters.AddWithValue("@account",member.Member.Account);save.Parameters.AddWithValue("@item",policy.Item);
            save.Parameters.AddWithValue("@week",week);save.Parameters.AddWithValue("@requested",requested);save.Parameters.AddWithValue("@granted",granted);
            save.Parameters.AddWithValue("@policy",policy.Identity);save.Parameters.AddWithValue("@json",LocalRaidRewardRules.Freeze(clip));
            await save.ExecuteNonQueryAsync(token);
            result[index]=member with {Reward=LocalRaidRewardRules.ClipCurrency(member.Reward,policy.Item,granted),CurrencyClip=clip};
        }
        return result.ToImmutable();
    }
    private static async Task VerifySharedRaidCurrency(MySqlConnection db,MySqlTransaction tx,LocalRaidRewardCompletion completion,CancellationToken token)
    {
        foreach(var member in completion.Members)
        {
            using var read=db.CreateCommand();read.Transaction=tx;
            read.CommandText="SELECT account,week_start,requested,granted,policy_identity,clip_json FROM local_raid_shared_currency_credits WHERE raid_id=@raid AND stage_index=@phase AND character_id=@uid AND item_id=10308807";
            RaidKey(read,completion.RaidId,member.Member.Uid);read.Parameters.AddWithValue("@phase",completion.StageIndex);
            using var row=await read.ExecuteReaderAsync(token);bool found=await row.ReadAsync(token);
            if(member.CurrencyClip is not {} clip)
            {if(found)throw new InvalidDataException("Unexpected shared budget credit without its frozen source clip");continue;}
            LocalRaidRewardRules.ValidateCurrencyClip(clip,completion.CompletedAt);
            if(!found||StrictUtf8.GetString(row.GetFieldValue<byte[]>(0))!=member.Member.Account||row.GetInt64(1)!=clip.WeekStart||row.GetInt64(2)!=clip.Requested
                ||row.GetInt64(3)!=clip.Granted||row.GetString(4)!=clip.Policy.Identity||row.GetString(5)!=LocalRaidRewardRules.Freeze(clip))
                throw new InvalidDataException("Complete durable shared currency clip facts are missing or differ from the entitlement");
        }
    }
}
