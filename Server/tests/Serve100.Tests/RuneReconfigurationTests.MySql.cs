using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class RuneReconfigurationTests
{
    private static async Task ChannelTownMySql()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var c=f.Account.Selected!;byte grow=c.Job is 9 or 10?(byte)0:(byte)1;
        await f.Save(c with {Level=100,Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {GrowType=grow}}});
        c=f.Account.Selected!;
        var template=new LocalSpecialTemplate(400400019,LocalSpecialItemKind.RuneTotem,34,0,1,(ushort)(1<<c.Job),Hash)
            {Rune=new(c.Job,grow,3,2,9)};
        var grant=LocalGiftSpecialRewards.Create(new(template,ImmutableDictionary<byte,ushort>.Empty,0,0,0),0,
            DateTimeOffset.UtcNow,123456,new(template.TemplateId,1,3,5));
        var profile=LocalSpecialAssetsRules.PlanGrant(c.Gameplay,[grant]);
        var source=LocalRuneReconfigurationCatalog.ParseSource(10317421,Resource,Hash);
        var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(source,2,DateTimeOffset.UtcNow));
        using(var seed=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,c with {Gameplay=profile},next,default))
        {seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;}
        await f.ExecuteMySqlAsync("UPDATE local_entry_accounts SET phase=2 WHERE account='local'");
        f.Account=f.Account with {Phase=LocalEntryPhase.Selected};
        var channel=new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(67,1,500,330,5))
            {SpecialChannelId=54,SelectionGeneration=7};
        var saved=LocalTownRules.Point(f.Account.Selected!);
        var scene=LocalChannelTownScene.CaptureTown(ChannelTownFeatureTestStore.Context(f.Account,f.Assets,channel),f.Account)
            ??throw new InvalidDataException("The seeded MySQL channel did not admit its character");
        var target=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
        var request=new LocalTalismanRerollCommand(1818,f.Assets.Items.Single().Slot,target.Slot,target.Template.TemplateId);
        var plan=LocalRuneReconfigurationRules.Plan(f.Account,f.Assets,request,new Catalog(source),
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(),new LocalTalismanCamps(2,4,5),scene);
        string facts=await f.ReadFactsAsync();
        using(await f.AssetsStore.PrepareRuneReconfigurationAsync(f.Account,f.Assets,plan,default)){}
        Check.Equal(facts,await f.ReadFactsAsync());
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await f.AssetsStore.PrepareRuneReconfigurationAsync(f.Account,f.Assets,
            plan with {TownScene=scene with {Owner=Guid.NewGuid()}},default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await f.AssetsStore.PrepareRuneReconfigurationAsync(f.Account,f.Assets,
            plan with {Character=plan.Character with {Town=67}},default);});
        using(var write=await f.AssetsStore.PrepareRuneReconfigurationAsync(f.Account,f.Assets,plan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(LocalEntryPhase.Selected,f.Account.Phase);Check.Equal(saved,LocalTownRules.Point(f.Account.Selected!));
        Check.Equal(1u,f.Assets.Items.Single().Count);
        var result=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
        Check.Bytes([2,4,5],result.Core153.AsSpan(114,3).ToArray());
        Check.Equal(target.InstanceId,result.InstanceId);Check.Equal(target.Rune!.DetailId,result.Rune!.DetailId);
        var cold=await f.ColdMySqlStoreAsync();var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(LocalEntryPhase.Selected,restored.Phase);Check.Equal(saved,LocalTownRules.Point(restored.Selected!));
        Check.True(LocalSpecialAssetsRules.Same(result,restored.Selected!.Gameplay.SpecialAssets.Items.Single()));
        var old=f.Account;var before=f.Assets;
        var stale=LocalRuneReconfigurationRules.Plan(old,before,request,new Catalog(source),plan.UsedAt,new LocalTalismanCamps(1,3,5),scene);
        await f.Reconnect(Guid.NewGuid());
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var rejected=await f.AssetsStore.PrepareRuneReconfigurationAsync(old,before,stale,default);});
    }
    private static async Task NativeMySqlStorage()
    {
        await using var fixture = await QuestCinematicTests.Fixture.CreateMySql();
        var character = fixture.Account.Selected!;
        byte grow = character.Job is 9 or 10 ? (byte)0 : (byte)1;
        var template = new LocalSpecialTemplate(400400019, LocalSpecialItemKind.RuneTotem, 34, 0, 1,
            (ushort)(1 << character.Job), Hash) { Rune = new(character.Job, grow, 3, 2, 9) };
        var product = new LocalGiftSpecialProduct(template, ImmutableDictionary<byte, ushort>.Empty, 0, 0, 0);
        var grant = LocalGiftSpecialRewards.Create(product, 0, DateTimeOffset.UtcNow, 123456,
            new(template.TemplateId, 2, 1, 3));
        var gameplay = LocalSpecialAssetsRules.PlanGrant(character.Gameplay, [grant]);
        var source = LocalRuneReconfigurationCatalog.ParseSource(10317421, Resource, Hash);
        var inventory = LocalAssetsRules.PlanGrant(fixture.Account, fixture.Assets,
            LocalGiftBoxRules.Grant(source, 2, DateTimeOffset.UtcNow));
        using (var seed = await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account, fixture.Assets,
            character with { Gameplay = gameplay with { Progression = gameplay.Progression with { GrowType = grow } } },
            inventory, default))
        {
            seed.Commit();
            fixture.Account = seed.ProposedAccount;
            fixture.Assets = seed.ProposedAssets;
        }

        var original = fixture.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
        var originalSource = fixture.Assets.Items.Single();
        var use = new LocalTalismanRerollCommand(1, originalSource.Slot, original.Slot, original.Template.TemplateId);
        var plan = LocalRuneReconfigurationRules.Plan(fixture.Account, fixture.Assets, use, new Catalog(source),
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(), new LocalTalismanCamps(3, 4, 5));
        using (await fixture.AssetsStore.PrepareRuneReconfigurationAsync(fixture.Account, fixture.Assets, plan, default)) { }
        await VerifyStored(original, 2);

        using (var write = await fixture.AssetsStore.PrepareRuneReconfigurationAsync(fixture.Account, fixture.Assets, plan, default))
        {
            write.Commit();
            fixture.Account = write.ProposedAccount;
            fixture.Assets = write.ProposedAssets;
        }
        var expected = original with
        {
            Rune = original.Rune! with { First = 3, Second = 4, Third = 5 },
            Core153 = original.Core153.SetItem(114, 3).SetItem(115, 4).SetItem(116, 5)
        };
        await VerifyStored(expected, 1);

        async Task VerifyStored(LocalSpecialAsset expectedItem, uint count)
        {
            var store = await fixture.ColdMySqlStoreAsync();
            var account = await store.ReadLocalEntryAsync(fixture.Account.OwnerGuid, fixture.Account.Epoch, default);
            var assets = await store.ReadAssetsAsync(account, default);
            Check.True(LocalSpecialAssetsRules.Same(expectedItem, account.Selected!.Gameplay.SpecialAssets.Items.Single()));
            Check.True(LocalItemRules.Same(originalSource with { Count = count }, assets.Items.Single()));
        }
    }
}
