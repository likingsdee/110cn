using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlRaidTests
{
    private static async Task OzmaFilmLegacyClaims()
    {
        var actual=EquipmentAmalgamationTests.FrozenOzmaResources();using var provider=actual.Provider;
        await using var f=await Fixture.Create(1,p=>new FrozenOzmaRewardCatalog(p,actual.Catalog,actual.Film,legacy:true));
        var runtime=await CommittedRewardRuntime(f);var request=new LocalRaidRewardCompletionRequest(runtime,0);string manifest;
        using(var completed=await f.Store.PrepareSharedRaidCompletionAsync(request,default))
        {
            manifest=completed.Completion.Manifest;
            Check.True(!manifest.Contains("OzmaFilmVariants",StringComparison.Ordinal));completed.Commit();
        }
        var upgradedCatalog=new FrozenOzmaRewardCatalog(f.Request.Program,actual.Catalog,actual.Film,legacy:false);
        var upgraded=new MySqlStateStore(f.Lease);upgraded.BindRaidRewardCatalog(upgradedCatalog);
        using(var replay=await upgraded.PrepareSharedRaidCompletionAsync(request,default))
        {Check.True(replay.Replay);Check.Equal(manifest,replay.Completion.Manifest);replay.Commit();}
        var identity=f.Request.Members[0].Identity;
        var account=await upgraded.ReadLocalEntryAsync(identity.OwnerGuid,identity.Epoch,default);
        var before=await upgraded.ReadAssetsAsync(account,default);
        var entitlement=(await upgraded.ReadSharedRaidRewardsAsync(account,default)).Single();
        var saved=entitlement.Completions.Single().Members.Single().Reward.Grants.Single();
        Check.True(saved.Template.OzmaFilmVariants is null);Check.Equal((byte)0,saved.Raw119[114]);
        var claim=LocalRaidRewardRules.Claim(account,before,entitlement,0,upgradedCatalog);
        using(var write=await upgraded.PrepareSharedRaidRewardClaimAsync(claim,default))
        {write.Commit();account=write.ProposedAccount;}
        var cold=await upgraded.ReadAssetsAsync(account,default);
        var item=LocalItemRules.All(cold).Single(row=>row.Template.TemplateId==400170163);
        Check.Equal(new LocalOzmaFilmVariants(1,2,3),item.Template.OzmaFilmVariants);
        Check.Equal(new LocalOzmaFilmVariants(1,2,3).Option(saved.Attributes.QualitySeed),item.Raw119[114]);
        Check.Equal(saved.Attributes,item.Attributes);Check.Equal(manifest,(await upgraded.ReadSharedRaidCompletionAsync(runtime.RaidId,0,default))!.Manifest);
        var repeated=LocalRaidRewardRules.Claim(account,cold,entitlement with {ClaimedPhases=[0]},0,upgradedCatalog);
        using(var write=await upgraded.PrepareSharedRaidRewardClaimAsync(repeated,default))
        {Check.True(LocalItemRules.SameAssets(cold,write.ProposedAssets));write.Commit();}
        Check.Equal(1,LocalItemRules.All(await upgraded.ReadAssetsAsync(account,default)).Count(row=>row.Template.TemplateId==400170163));
        Check.Equal(manifest,entitlement.Completions.Single().Manifest);
    }
}
