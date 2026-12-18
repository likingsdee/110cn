using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlRaidTests
{
    // Deserialize the appended flags as old JSON readers do. This regression
    // first ran against the old implementation, which silently ignored them.
    private sealed class UnlimitedCatalog(StageProgram program,bool retryAfterFailure=true):ILocalRaidSourceRewardCatalog
    {
        private readonly CurrencyCatalog _base=new(program);
        public LocalRaidSharedCurrencyPolicy SharedCurrencyPolicy {get;}=UnlimitedCurrencyPolicy();
        public LocalRaidRewardSource Get(byte type)
        {
            var source=_base.Get(type);string reset=LocalRaidRewardRules.Freeze(source.Reset with {RetryAfterFailure=retryAfterFailure});
            return source with {DailyAccountEntryLimit=1,Reset=JsonSerializer.Deserialize<LocalRaidRewardResetPolicy>(
                reset[..^1]+",\"UnlimitedChallenges\":true}")!};
        }
        public LocalGiftBoxDefinition GetBooster(uint id)=>_base.GetBooster(id);
    }
    private static LocalRaidSharedCurrencyPolicy UnlimitedCurrencyPolicy()
    {
        string json=LocalRaidRewardRules.Freeze(CurrencyPolicy());
        var policy=JsonSerializer.Deserialize<LocalRaidSharedCurrencyPolicy>(json[..^1]+",\"UnlimitedRewards\":true}")!;
        return policy with {Identity=LocalRaidRewardRules.CurrencyPolicyIdentity(policy)};
    }
    private static Task UnlimitedCurrency()
    {
        var policy=UnlimitedCurrencyPolicy();var at=new DateTimeOffset(2026,11,13,0,0,0,TimeSpan.Zero);
        LocalRaidRewardRules.ValidateCurrencyClip(new(policy,LocalRaidRewardRules.CurrencyWeek(policy,at),200,200,5000,1000),at);
        Check.Throws<InvalidDataException>(()=>LocalRaidRewardRules.ValidateCurrencyClip(new(policy,LocalRaidRewardRules.CurrencyWeek(policy,at),200,0,5000,1000),at));
        return Task.CompletedTask;
    }
    private static async Task<LocalRaidSharedAdmissionMember> Refresh(Fixture f,LocalRaidSharedAdmissionMember member)
    {
        var account=await f.Store.ReadLocalEntryAsync(member.Identity.OwnerGuid,member.Identity.Epoch,default);
        return member with {ExpectedAccount=account,BeforeAssets=await f.Store.ReadAssetsAsync(account,default)};
    }
    private static async Task ClaimPhase(Fixture f,LocalRaidSharedAdmissionMember member,Guid raidId,byte phase)
    {
        var current=await Refresh(f,member);
        var entitlement=(await f.Store.ReadSharedRaidRewardsAsync(current.ExpectedAccount,default)).Single(row=>row.RaidId==raidId);
        var claim=LocalRaidRewardRules.Claim(current.ExpectedAccount,current.BeforeAssets,entitlement,phase);
        using var write=await f.Store.PrepareSharedRaidRewardClaimAsync(claim,default);write.Commit();
    }
    private static async Task UnlimitedCompletions()
    {
        await using var f=await Fixture.Create(1,p=>new UnlimitedCatalog(p));var original=f.Request.Members[0];
        var grant=LocalAssetsRules.PlanGrant(original.ExpectedAccount,original.BeforeAssets,new LocalAssetGrant(Fixture.Ticket,4,new(0,0)));
        using(var write=await f.Store.PrepareGameplayChangeAsync(original.ExpectedAccount,original.BeforeAssets,original.ExpectedAccount.Selected!,grant,default))write.Commit();
        LocalRaidSharedAdmissionRequest? first=null;string? firstManifest=null;
        for(int i=0;i<5;i++)
        {
            var current=await Refresh(f,original);f.Request=Request(f,current);first??=f.Request;
            var runtime=await CommittedRewardRuntime(f);
            using(var completion=await f.Store.PrepareSharedRaidCompletionAsync(new(runtime,0),default))
            {
                var result=completion.Completion.Members.Single();Check.True(result.Eligible&&!result.DailyRewardAlreadyEarned);
                Check.Equal(200L,LocalRaidRewardRules.CurrencyAmount(result.Reward,10308807));
                Check.Equal(200L,result.CurrencyClip!.Granted);completion.Commit();firstManifest??=completion.Completion.Manifest;
            }
            using(var replay=await f.Store.PrepareSharedRaidCompletionAsync(new(runtime,0),default)){Check.True(replay.Replay);replay.Commit();}
            await ClaimPhase(f,original,runtime.RaidId,0);
        }
        var final=await Refresh(f,original);
        Check.Equal(2U,final.BeforeAssets.Items.Single(item=>item.Template.TemplateId==501).Count);
        Check.Equal(1000L,final.BeforeAssets.Items.Where(item=>item.Template.TemplateId==10308807).Sum(item=>(long)item.Count));
        Check.Equal(5L,f.Scalar("SELECT COUNT(*) FROM local_raid_attempts WHERE state=2 AND credited=1"));
        Check.Equal(1000L,f.Scalar("SELECT SUM(granted) FROM local_raid_shared_currency_credits"));
        Check.Equal(0L,f.Scalar("SELECT COUNT(*) FROM local_raid_phase_reward_credits"));
        Check.Equal(firstManifest,(await f.Store.ReadSharedRaidCompletionAsync(first!.Raid.RaidId,0,default))!.Manifest);
        Check.True(await f.Store.ReadCommittedAdmissionAsync(first,default) is not null);
        using(var replay=await f.Store.PrepareSharedRaidAdmissionAsync(first,default)){Check.True(replay.Replay);replay.Commit();}
        var alt=await Alternate(f,original,1);var request=Request(f,alt);
        using(var admitted=await f.Store.PrepareSharedRaidAdmissionAsync(request,default))admitted.Commit();
        Check.Equal(6L,f.Scalar("SELECT COUNT(*) FROM local_raid_attempts"));
    }
    private static async Task UnlimitedBoundaries()
    {
        await using var f=await Fixture.Create(2,p=>new UnlimitedCatalog(p,retryAfterFailure:false));var first=f.Request;
        var failed=await CommittedRewardRuntime(f,clear:false);
        var current=await Refresh(f,first.Members[0]);var next=Request(f,current);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var blocked=await f.Store.PrepareSharedRaidAdmissionAsync(next,default);});
        using(var closed=await f.Store.PrepareSharedRaidFailureAsync(failed,default))closed.Commit();
        using(var replay=await f.Store.PrepareSharedRaidFailureAsync(failed,default)){Check.True(replay.Replay);replay.Commit();}
        await ClaimPhase(f,first.Members[0],failed.RaidId,byte.MaxValue);
        var refunded=await Refresh(f,first.Members[0]);Check.Equal(3U,refunded.BeforeAssets.Items.Single().Count);
        var entitlement=(await f.Store.ReadSharedRaidRewardsAsync(refunded.ExpectedAccount,default));Check.Equal(0,entitlement.Length);
        f.Request=Request(f,refunded);
        using(await f.Store.PrepareSharedRaidAdmissionAsync(f.Request,default)){}
        Check.Equal(2L,f.Scalar("SELECT COUNT(*) FROM local_raid_attempts"));
        Check.True(LocalItemRules.SameAssets(refunded.BeforeAssets,await f.Store.ReadAssetsAsync(refunded.ExpectedAccount,default)));
        var noTickets=refunded.BeforeAssets with {Items=[]};var lacking=refunded with {BeforeAssets=noTickets};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await f.Store.PrepareSharedRaidAdmissionAsync(Request(f,lacking),default);});
        Check.Equal(2L,f.Scalar("SELECT COUNT(*) FROM local_raid_attempts"));
    }
    private static async Task UnlimitedLegacy()
    {
        await using var f=await Fixture.Create(1,p=>new CurrencyCatalog(p));var old=f.Request;
        var reset=f.Rewards.Get(6).Reset;var currency=f.Rewards.SharedCurrencyPolicy!;
        Check.True(!LocalRaidRewardRules.Freeze(reset).Contains("UnlimitedChallenges",StringComparison.Ordinal));
        Check.True(!LocalRaidRewardRules.Freeze(currency).Contains("UnlimitedRewards",StringComparison.Ordinal));
        var runtime=await CommittedRewardRuntime(f);string manifest;
        using(var completion=await f.Store.PrepareSharedRaidCompletionAsync(new(runtime,0),default)){manifest=completion.Completion.Manifest;completion.Commit();}
        var upgraded=new MySqlStateStore(f.Lease);upgraded.BindRaidRewardCatalog(new UnlimitedCatalog(old.Program));
        Check.True(await upgraded.ReadCommittedAdmissionAsync(old,default) is not null);
        Check.Equal(manifest,(await upgraded.ReadSharedRaidCompletionAsync(old.Raid.RaidId,0,default))!.Manifest);
        using(var replay=await upgraded.PrepareSharedRaidCompletionAsync(new(runtime,0),default)){Check.True(replay.Replay);Check.Equal(manifest,replay.Completion.Manifest);replay.Commit();}
        var current=await Refresh(f,old.Members[0]);var reward=(await upgraded.ReadSharedRaidRewardsAsync(current.ExpectedAccount,default)).Single();
        Check.Equal(manifest,reward.Completions.Single().Manifest);
        using var claim=await upgraded.PrepareSharedRaidRewardClaimAsync(LocalRaidRewardRules.Claim(current.ExpectedAccount,current.BeforeAssets,reward,0),default);claim.Commit();
        Check.Equal(200L,claim.ProposedAssets.Items.Where(item=>item.Template.TemplateId==10308807).Sum(item=>(long)item.Count));
    }
    private static async Task UnlimitedLegacyActive()
    {
        await using var f=await Fixture.Create(1,p=>new CurrencyCatalog(p));var runtime=await CommittedRewardRuntime(f);
        var upgraded=new MySqlStateStore(f.Lease);upgraded.BindRaidRewardCatalog(new UnlimitedCatalog(f.Request.Program));
        f.Sql("CREATE TRIGGER reject_early_currency BEFORE INSERT ON local_raid_shared_currency_credits FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Settlement wrote before admission policy fence'");
        try
        {
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await upgraded.PrepareSharedRaidCompletionAsync(new(runtime,0),default);});
        }
        finally{f.Sql("DROP TRIGGER reject_early_currency");}
        Check.Equal(0L,f.Scalar("SELECT COUNT(*) FROM local_raid_completions"));
        Check.Equal(0L,f.Scalar("SELECT COUNT(*) FROM local_raid_reward_entitlements"));
        Check.Equal(0L,f.Scalar("SELECT COUNT(*) FROM local_raid_phase_reward_credits"));
        Check.Equal(0L,f.Scalar("SELECT COUNT(*) FROM local_raid_shared_currency_credits"));
        Check.Equal(1L,f.Scalar("SELECT COUNT(*) FROM local_raid_attempts WHERE state=0"));
        using(var original=await f.Store.PrepareSharedRaidCompletionAsync(new(runtime,0),default))original.Commit();
        Check.True(await upgraded.ReadSharedRaidCompletionAsync(runtime.RaidId,0,default) is not null);
    }
}
