using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlRaidTests
{
    private sealed class QuotaCatalog(StageProgram program):ILocalRaidSourceRewardCatalog
    {
        private readonly RewardCatalog _base=new(program);
        public LocalRaidRewardSource Get(byte type)=>_base.Get(type) with {DailyAccountEntryLimit=1};
        public LocalGiftBoxDefinition GetBooster(uint id)=>_base.GetBooster(id);
    }
    private sealed class CurrencyCatalog(StageProgram program):ILocalRaidSourceRewardCatalog
    {
        private readonly RewardCatalog _base=new(program);
        public LocalRaidSharedCurrencyPolicy SharedCurrencyPolicy {get;}=CurrencyPolicy();
        public LocalRaidRewardSource Get(byte type)=>_base.Get(type);
        public LocalGiftBoxDefinition GetBooster(uint id)=>new(RewardCatalog.RewardTemplate(id),-1,[])
        {RandomUse=true,RandomPools=[new(1,[new(1,new(10308807,200,RewardCatalog.RewardTemplate(10308807)))])]} ;
    }
    private static LocalRaidSharedCurrencyPolicy CurrencyPolicy()
    {
        var policy=new LocalRaidSharedCurrencyPolicy("SourceRewardV1:SharedRaidCurrency:Sat06Utc8",10308807,4000,650,6,DayOfWeek.Saturday,
            "etc/raid/raidrewardlimit.etc","CF1D9A87C4E52631D69854FE6951EDCB640AE3B6100BDC2167E231DE9116DDFA","");
        return policy with {Identity=LocalRaidRewardRules.CurrencyPolicyIdentity(policy)};
    }
    private static async Task<LocalRaidSharedAdmissionMember> Alternate(Fixture f,LocalRaidSharedAdmissionMember original,int ordinal)
    {
        var id=original.Identity;var account=await f.Store.ReadLocalEntryAsync(id.OwnerGuid,id.Epoch,default);
        using(var list=await f.Store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
        {list.Commit();account=list.Proposed;}
        var prior=original.ExpectedAccount.Selected!;
        using(var create=await f.Store.PrepareCreateAsync(account,"ALT"+(char)('A'+ordinal),new(prior.Job,prior.Stats,new('A',64)){Gameplay=prior.Gameplay},1,default))
        {create.Commit();account=create.Proposed;}
        ushort uid=account.Characters.Max(c=>c.Id);
        f.Sql("UPDATE local_entry_characters SET level=100 WHERE id="+uid);
        account=await f.Store.ReadLocalEntryAsync(id.OwnerGuid,id.Epoch,default);
        using(var select=await f.Store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single(c=>c.Id==uid)},false,default))
        {select.Commit();account=select.Proposed;}
        var assets=await f.Store.ReadAssetsAsync(account,default);
        using(var grant=await f.Store.PrepareGameplayChangeAsync(account,assets,account.Selected!,LocalAssetsRules.PlanGrant(account,assets,new LocalAssetGrant(Fixture.Ticket,3,new(0,0))),default))
        {grant.Commit();account=grant.ProposedAccount;assets=grant.ProposedAssets;}
        return original with {Identity=id with {Uid=uid},ExpectedAccount=account,BeforeAssets=assets};
    }
    private static LocalRaidSharedAdmissionRequest Request(Fixture f,LocalRaidSharedAdmissionMember member,DateTimeOffset? time=null)
    {
        var old=f.Request;Guid raidId=Guid.NewGuid();var identity=member.Identity;
        var raid=old.Raid with {RaidId=raidId,Leader=identity,Members=[new(identity,member.ExpectedAccount.Selected!.Name,2,1,100,1,0,Guid.Empty,member.BeforeAssets.Revision)]};
        var party=old.Parties[0] with {PartyId=Guid.NewGuid(),RaidId=raidId,Leader=identity,Members=[new(identity,0)]};
        var image=LocalRaidInitialization.Prepare(old.Program,old.InitializationImage.Scope with {RaidId=raidId},[identity.Uid],Guid.NewGuid(),0,
            time??old.InitializationImage.ActivatedAtUtc,1,123).Image;
        return old with {Raid=raid,Parties=[party],InitializationImage=image,Members=[member]};
    }
    private static async Task AccountQuota()
    {
        await using var f=await Fixture.Create(1,p=>new QuotaCatalog(p));var original=f.Request.Members[0];
        var runtime=await CommittedRewardRuntime(f,clear:false);
        using(var close=await f.Store.PrepareSharedRaidFailureAsync(runtime,default))close.Commit();
        var alt=await Alternate(f,original,1);var request=Request(f,alt);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await f.Store.PrepareSharedRaidAdmissionAsync(request,default);});
        Check.Equal(1L,f.Scalar("SELECT COUNT(*) FROM local_raid_attempts"));
        Check.True(LocalItemRules.SameAssets(alt.BeforeAssets,await f.Store.ReadAssetsAsync(alt.ExpectedAccount,default)));
        var next=Request(f,alt,f.Request.InitializationImage.ActivatedAtUtc.AddDays(1));
        using(var admitted=await f.Store.PrepareSharedRaidAdmissionAsync(next,default))admitted.Commit();
        Check.Equal(2L,f.Scalar("SELECT COUNT(*) FROM local_raid_attempts"));
        var policy=CurrencyPolicy();
        Check.Equal(7*86400L,LocalRaidRewardRules.CurrencyWeek(policy,new(2026,11,14,6,0,0,TimeSpan.FromHours(8)))-LocalRaidRewardRules.CurrencyWeek(policy,new(2026,11,14,5,59,59,TimeSpan.FromHours(8))));
    }
    private static async Task CurrencyConcurrency()
    {
        await CharacterCurrencyCap();
        await using var f=await Fixture.Create(1,p=>new CurrencyCatalog(p));var original=f.Request.Members[0];
        var initial=f.Request;var historical=new List<(LocalRaidSharedRuntime Runtime,LocalRaidSharedAdmissionMember Member)>();
        // Six different real characters of the same account carry valid 650
        // historical budget each. The two remaining characters race for 100.
        for(int i=0;i<6;i++)
        {
            var member=i==0?original:await Alternate(f,original,i);
            f.Request=i==0?initial:Request(f,member);
            var runtime=await CommittedRewardRuntime(f,clear:false);historical.Add((runtime,member));
            using(var close=await f.Store.PrepareSharedRaidFailureAsync(runtime,default))close.Commit();
        }
        var policy=CurrencyPolicy();long week=LocalRaidRewardRules.CurrencyWeek(policy,initial.InitializationImage.ActivatedAtUtc);
        using(var db=await f.Database.Factory.OpenAsync(default))
        {
            for(int i=0;i<historical.Count;i++)
            {
                var h=historical[i];using var seed=db.CreateCommand();
                seed.CommandText="INSERT INTO local_raid_shared_currency_credits(raid_id,stage_index,character_id,account,item_id,week_start,requested,granted,policy_identity,clip_json) VALUES(@raid,15,@uid,@account,10308807,@week,650,650,@policy,@json)";
                seed.Parameters.AddWithValue("@raid",h.Runtime.RaidId.ToString("N"));seed.Parameters.AddWithValue("@uid",h.Member.Identity.Uid);
                seed.Parameters.AddWithValue("@account",h.Member.Identity.Account);seed.Parameters.AddWithValue("@week",week);seed.Parameters.AddWithValue("@policy",policy.Identity);
                seed.Parameters.AddWithValue("@json",LocalRaidRewardRules.Freeze(new LocalRaidSharedCurrencyClip(policy,week,650,650,i*650,0)));
                await seed.ExecuteNonQueryAsync();
            }
        }
        var left=await Alternate(f,original,7);f.Request=Request(f,left);var first=await CommittedRewardRuntime(f);
        var right=await Alternate(f,original,8);f.Request=Request(f,right);var second=await CommittedRewardRuntime(f);
        async Task<long> Settle(LocalRaidSharedRuntime runtime)
        {
            using var prepared=await f.Store.PrepareSharedRaidCompletionAsync(new(runtime,0),default);
            long granted=prepared.Completion.Members.Single().CurrencyClip!.Granted;prepared.Commit();return granted;
        }
        var results=await Task.WhenAll(Settle(first),Settle(second));
        Check.Equal(100L,results.Sum());Check.Equal(4000L,f.Scalar("SELECT SUM(granted) FROM local_raid_shared_currency_credits"));
        foreach(var runtime in new[]{first,second})
        {using var repeat=await f.Store.PrepareSharedRaidCompletionAsync(new(runtime,0),default);Check.True(repeat.Replay);repeat.Commit();}
        Check.Equal(4000L,f.Scalar("SELECT SUM(granted) FROM local_raid_shared_currency_credits"));
    }
    private static async Task CharacterCurrencyCap()
    {
        await using var f=await Fixture.Create(1,p=>new CurrencyCatalog(p));var runtime=await CommittedRewardRuntime(f);
        var member=f.Request.Members[0];var policy=CurrencyPolicy();
        long week=LocalRaidRewardRules.CurrencyWeek(policy,runtime.CompletedPhases[0].CompletedAt);
        using(var db=await f.Database.Factory.OpenAsync(default))
        {
            using var seed=db.CreateCommand();
            seed.CommandText="INSERT INTO local_raid_shared_currency_credits(raid_id,stage_index,character_id,account,item_id,week_start,requested,granted,policy_identity,clip_json) VALUES(@raid,15,@uid,@account,10308807,@week,600,600,@policy,@json)";
            seed.Parameters.AddWithValue("@raid",runtime.RaidId.ToString("N"));seed.Parameters.AddWithValue("@uid",member.Identity.Uid);
            seed.Parameters.AddWithValue("@account",member.Identity.Account);seed.Parameters.AddWithValue("@week",week);
            seed.Parameters.AddWithValue("@policy",policy.Identity);seed.Parameters.AddWithValue("@json",LocalRaidRewardRules.Freeze(new LocalRaidSharedCurrencyClip(policy,week,600,600,0,0)));
            await seed.ExecuteNonQueryAsync();
        }
        using(var complete=await f.Store.PrepareSharedRaidCompletionAsync(new(runtime,0),default))
        {Check.Equal(50L,complete.Completion.Members.Single().CurrencyClip!.Granted);complete.Commit();}
        using(var repeat=await f.Store.PrepareSharedRaidCompletionAsync(new(runtime,0),default))
        {Check.True(repeat.Replay);Check.Equal(50L,repeat.Completion.Members.Single().CurrencyClip!.Granted);repeat.Commit();}
        Check.Equal(650L,f.Scalar("SELECT SUM(granted) FROM local_raid_shared_currency_credits"));
    }
    private static async Task UnknownCompletion()
    {
        await using var f=await Fixture.Create(2);var runtime=await CommittedRewardRuntime(f);
        using var prepared=await f.Store.PrepareSharedRaidCompletionAsync(new(runtime,0),default);
        var actual=Transaction(prepared);actual.Transaction.Commit();Exception? observed=null;
        try{prepared.Commit();}catch(Exception error){observed=error;}
        Check.True(observed is not null&&observed is not LocalEntryPersistenceException);prepared.Dispose();
        var saved=await f.Store.ReadSharedRaidCompletionAsync(runtime.RaidId,0,default);
        Check.Equal(prepared.Completion.Manifest,saved!.Manifest);
        using var replay=await f.Store.PrepareSharedRaidCompletionAsync(new(runtime,0),default);
        Check.True(replay.Replay);Check.Equal(saved.Manifest,replay.Completion.Manifest);replay.Commit();
        Check.Equal(2L,f.Scalar("SELECT COUNT(*) FROM local_raid_reward_entitlements"));
    }
}
