using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class PetConsumableTests
{
    private const string FeedHash="D97E7135ECC340125353D204211E7BEC3E77B7EE2ADA5FAE7F9751F34E477A8F";
    private static LocalItemTemplate Template()=>new(24,LocalItemKind.Stackable,216,271,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,FeedHash)
        {PetConsumable=true,PvfGiftItem=true,WeaponQualification=LocalWeaponQualification.None};
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Pet supplies native full56slots grant split merge debit preserve UID and category boundaries",Container);
    }
    private static async Task Container()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var template=Template();
        using(var w=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(template,10,DateTimeOffset.UtcNow)),default))
        {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        var first=f.Assets.Items.Single();Check.Equal((byte)7,first.Location);Check.Equal((ushort)216,first.Slot);
        Check.Equal((ushort)271,LocalItemRules.BagLastSlot(template,f.Assets with {BagExpansion=0}));
        var split=new LocalAssetMove(1,7,216,24,3,7,271,0,0,uint.MaxValue,0,0);
        Check.True(!LocalSpecialMoveRules.IsSpecialRoute(split));
        using(var w=await f.AssetsStore.PrepareAssetsAsync(f.Account,f.Assets,LocalAssetsRules.Plan(f.Account,f.Assets,split).Next,default))
        {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        Check.Equal(7u,f.Assets.Items.Single(x=>x.Slot==216).Count);
        var second=f.Assets.Items.Single(x=>x.Slot==271);Check.True(second.InstanceId!=first.InstanceId);
        Check.True(LocalItemRules.Bytes(first.Raw119,second.Raw119));
        var cold=await f.ColdMySqlStoreAsync();
        Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(f.Account,default)));
        var before=f.Assets;var merge=split with {Sequence=2,SourceSlot=271,Count=3,DestinationSlot=216,DestinationTemplate=24,DestinationStack=7};
        using(var w=await f.AssetsStore.PrepareAssetsAsync(f.Account,f.Assets,LocalAssetsRules.Plan(f.Account,f.Assets,merge).Next,default))
        {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        Check.Equal(first.InstanceId,f.Assets.Items.Single().InstanceId);Check.Equal(10u,f.Assets.Items.Single().Count);
        foreach(var move in new[]{split with {DestinationSlot=215},split with {DestinationSlot=272},split with {DestinationList=0,DestinationSlot=65},split with {DestinationList=7,DestinationSlot=1}})
            Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(f.Account,f.Assets,move));
        var changed=f.Assets.Items.Single() with {Attributes=first.Attributes with {Locked=true}};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(f.Account,f.Assets with {Items=[changed]},split));
        Check.Throws<LocalEntryLeaseException>(()=>LocalAssetsRules.Plan(f.Account,before,split));
        var consumed=LocalAssetsRules.Consume(f.Account,f.Assets,new LocalAssetDebit(first.InstanceId,1,f.Assets.Items.Single()));
        Check.Equal(9u,consumed.Items.Single().Count);Check.Equal(first.InstanceId,consumed.Items.Single().InstanceId);
        using(var w=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,consumed,default)) { }
        var persisted=await cold.ReadAssetsAsync(f.Account,default);
        Check.True(LocalItemRules.Same(first,persisted.Items.Single()));
        var full=f.Assets with {Items=Enumerable.Range(216,56).Select(slot=>first with {InstanceId=Guid.NewGuid(),Slot=(ushort)slot,Count=uint.MaxValue}).ToImmutableArray()};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanGrant(f.Account,full,LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UtcNow)));
        await f.Reconnect(Guid.NewGuid());cold=await f.ColdMySqlStoreAsync();
        Check.True(LocalItemRules.Same(first,(await cold.ReadAssetsAsync(f.Account,default)).Items.Single()));
    }
}
