using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    public static IEnumerable<(string,Func<Task>)> FullAuraGiftCases()
    {
        yield return("Gift aura actual three boxes every candidate TCP rollback replay sockets and cold restore",ActualAuraGifts);
        yield return("Gift aura timed model rows and dragon nested boxes actual PVF preserve all choices and expiry",ActualTimedAuraGifts);
    }
    private const string BaseGiftAura="[equipment type]\n`[aurora avatar]` 0\n[usable job]\n`[all]`\n[attach type]\n`[trade]`\n";
    private static Task GiftAuraModels()
    {
        foreach(bool sockets in new[]{false,true})
        {
            string text=BaseGiftAura+(sockets?"[emblem socket default]\n`[M socket]` `[M socket]`\n[/emblem socket default]\n":"");
            var product=LocalPvfGiftSpecialResources.Parse(990123,text,Hash,3);
            var grant=LocalGiftSpecialRewards.Create(product,0,GiftNow,123);
            Check.Equal((ushort)9,grant.Template.WornSlot);Check.True(grant.Attributes.ExpiresAt is null);
            Check.Equal(sockets?30:0,grant.Avatar!.Sockets.Length);
            if(sockets){Check.Equal((ushort)0xFFEF,BinaryPrimitives.ReadUInt16LittleEndian(grant.Avatar.Sockets.AsSpan()));Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(grant.Avatar.Sockets.AsSpan()[2..]));}
            var timed=LocalPvfGiftSpecialResources.Parse(990123,text+"[usable period]\n15\n",Hash,3,verifiedLifetimeSeconds:15*86400);
            Check.Equal(GiftNow.ToUnixTimeSeconds()+15*86400,LocalGiftSpecialRewards.Create(timed,0,GiftNow).Attributes.ExpiresAt!.Value);
            foreach(uint supportedModel in new uint[]{1,2,3})
            {
                var unpriced=LocalPvfGiftSpecialResources.Parse(990123,text,Hash,supportedModel);
                Check.True(unpriced.AllowsUnselectedAbility);
                Check.Equal((byte)0,LocalGiftSpecialRewards.Create(unpriced,0xFF,GiftNow).Avatar!.Option);
            }
            foreach(uint unsupportedModel in new uint[]{0,5})
                Check.Throws<InvalidDataException>(()=>LocalPvfGiftSpecialResources.Parse(990123,text,Hash,unsupportedModel));
        }
        foreach(string text in new[]{BaseGiftAura.Replace("aurora avatar","hat avatar"),BaseGiftAura.Replace("aurora avatar","weapon avatar"),
            BaseGiftAura+"[avatar type select]\n[/avatar type select]\n",BaseGiftAura+"[avatar type select]\nbad\n[/avatar type select]\n",
            BaseGiftAura+"[avatar emblem socket num]\n2\n",BaseGiftAura+"[emblem socket default]\n`[unknown socket]`\n[/emblem socket default]\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftSpecialResources.Parse(990123,text,Hash,3));
        return Task.CompletedTask;
    }
    private sealed class AuraGiftItems(LocalGiftBoxDefinition definition):ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==definition.Template.TemplateId?definition.Template:
            definition.Categories.SelectMany(c=>c.Rewards).Concat(definition.RandomPools.SelectMany(p=>p.Entries.Select(e=>e.Reward)))
                .FirstOrDefault(r=>r.TemplateId==id)?.Template??new Items().Get(id);
    }
    private static async Task ActualAuraGifts()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF evidence is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalPvfGiftBoxCatalog(provider);catalog.Prepare([490709340,490705182,490705183]);
        foreach(uint box in new uint[]{490709340,490705182,490705183})
        {
            var definition=catalog.Get(box)??throw new InvalidDataException(catalog.UnavailableReasons.GetValueOrDefault(box));
            var rewards=definition.RandomUse?definition.RandomPools.Single().Entries.Select(x=>x.Reward).ToArray():definition.Categories.Single().Rewards.ToArray();
            Check.Equal(box==490709340?1:box==490705182?4:3,rewards.Length);
            foreach(var reward in rewards)
            {
                Check.True(reward.UnavailableReason is null,reward.UnavailableReason??"");
                var product=reward.SpecialProduct??throw new InvalidDataException("Aura reward has no complete special factory");
                var grant=LocalGiftSpecialRewards.Create(product,0,GiftNow,123);
                Check.Equal((ushort)9,product.Template.WornSlot);Check.True(grant.Attributes.ExpiresAt is null);
                Check.Equal(box==490709340?0:30,grant.Avatar!.Sockets.Length);
                var (account,assets)=GiftState(definition.Template);
                var obtained=LocalGiftBoxRules.Grant(definition.Template,1,GiftNow);
                assets=assets with {Items=[assets.Items.Single() with {Attributes=obtained.Attributes,Raw119=obtained.Raw119}]};
                var plan=LocalGiftBoxRules.Plan(account,assets,65,definition.RandomUse?[]:[new(reward.TemplateId,0)],definition,GiftNow,random:_=>0);
                Check.Equal(1,plan.Character.Gameplay.SpecialAssets.Items.Length);Check.Equal(reward.TemplateId,plan.Character.Gameplay.SpecialAssets.Items.Single().Template.TemplateId);
            }
            await VerifyAuraGiftTcp(definition,rewards[0]);
        }
        foreach(uint auraBox in new uint[]{490705182,490705183})
        {
            var definition=catalog.Get(auraBox)!;
            foreach(var reward in definition.Categories.Single().Rewards.Where(r=>r.SpecialProduct is {AllowsUnselectedAbility:true}))
            {
                var (account,assets)=GiftState(definition.Template);
                var obtained=LocalGiftBoxRules.Grant(definition.Template,1,GiftNow);
                assets=assets with {Items=[assets.Items.Single() with {Attributes=obtained.Attributes,Raw119=obtained.Raw119}]};
                var plan=LocalGiftBoxRules.Plan(account,assets,65,[new(reward.TemplateId,0)],definition,GiftNow,
                    attributes:[new(reward.TemplateId,0xFF)]);
                Check.Equal((byte)0,plan.Character.Gameplay.SpecialAssets.Items.Single().Avatar!.Option);
            }
        }
        catalog.Prepare([10008261]);
        var nationalBox=catalog.Get(10008261)??throw new InvalidDataException(catalog.UnavailableReasons.GetValueOrDefault(10008261u));
        Check.Equal(-1,nationalBox.SelectionCount);
        var nationalRewards=nationalBox.Categories.Single().Rewards;
        var avatarAttrs=nationalRewards.Where(r=>r.SpecialProduct?.Template.Kind==LocalSpecialItemKind.Avatar)
            .Select(r=>new LocalGiftBoxAttributeSelection(r.TemplateId,
                r.SpecialProduct!.AllowsUnselectedAbility?(byte)0:r.SpecialProduct.Abilities.Keys.Max())).ToImmutableArray();
        var nationalNow=DateTimeOffset.FromUnixTimeSeconds(1443000000);
        var (natAccount,natAssets)=GiftState(nationalBox.Template);
        var natObtained=LocalGiftBoxRules.Grant(nationalBox.Template,1,nationalNow);
        natAssets=natAssets with {Items=[natAssets.Items.Single() with {Attributes=natObtained.Attributes,Raw119=natObtained.Raw119}]};
        var natPlan=LocalGiftBoxRules.Plan(natAccount,natAssets,65,[],nationalBox,nationalNow,attributes:avatarAttrs);
        foreach(var selectedChoice in avatarAttrs.Where(c=>c.Ability!=0))
        {
            var grantedAvatar=natPlan.Character.Gameplay.SpecialAssets.Items.Single(x=>x.Template.TemplateId==selectedChoice.TemplateId);
            Check.Equal((ushort)selectedChoice.Ability,grantedAvatar.Attributes.Durability);
            Check.Equal((ushort)selectedChoice.Ability,BinaryPrimitives.ReadUInt16LittleEndian(grantedAvatar.Core153.AsSpan(11,2)));
        }
    }

    private static async Task VerifyAuraGiftTcp(LocalGiftBoxDefinition definition,LocalGiftBoxReward reward,long? expectedSeconds=null)
    {
            string folder=Path.Combine(Program.Work,"aura-gift-"+definition.Template.TemplateId);Directory.CreateDirectory(folder);await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
            var store=(await path.OpenStoreAsync());LocalAccountSnapshot seeded;
            using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();seeded=login.Proposed;}
            using(var select=await store.PrepareSaveAsync(seeded,seeded with {Phase=LocalEntryPhase.TownReady,Selected=seeded.Characters.Single()},false,default))
            {select.Commit();seeded=select.Proposed;}
            var before=await store.ReadAssetsAsync(seeded,default);
            var source=LocalGiftBoxRules.Grant(definition.Template,1,DateTimeOffset.UtcNow);
            var added=LocalAssetMutations.PlanChange(seeded,before,[],[source],new());
            using(var write=await store.PrepareGameplayChangeAsync(seeded,before,seeded.Selected!,added,default)){write.Commit();seeded=write.ProposedAccount;}
            using(var exit=await store.PrepareSaveAsync(seeded,seeded with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
            LocalSpecialAssetsState committed;
            bool avatar=reward.SpecialProduct is not null;
            await using(var fixture=await Fixture.Create(folder,path,commerce:new GiftCatalog(definition),items:new AuraGiftItems(definition)))
            {
                using var socket=await fixture.Open();await Enter(socket);
                var initial=await fixture.Store.ReadAssetsAsync(fixture.Account,default);ushort slot=initial.Items.Single(x=>x.Template.TemplateId==definition.Template.TemplateId).Slot;
                byte[] body=definition.RandomUse?new PacketWriter().U16(slot).U32(1).Bytes():new PacketWriter().U16(slot).U32(1).U8(0).U8(0).U32(reward.TemplateId).U8(0).U8(0).Bytes();
                if(!definition.RandomUse&&reward.SpecialProduct?.Abilities.Count>1)
                    body=new PacketWriter().U16(slot).U32(1).U8(0).U8(0).U32(reward.TemplateId).U8(1).U32(reward.TemplateId).U8(0).U8(0).Bytes();
                Sql(path,"CREATE TRIGGER aura_gift_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='aura gift rollback'");
                await Send(socket,160,body,91);await GiftRefused(socket,160,91,"礼盒开启结果保存失败，请稍后重试。");
                Check.True(LocalItemRules.SameAssets(initial,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
                Sql(path,"DROP TRIGGER aura_gift_failure");
                async Task Opened(ushort sequence)
                {
                    await Send(socket,160,body,sequence);Check.Equal((byte)1,(await Expected(socket,1,160,sequence)).Body[0]);
                    await Expected(socket,0,13,sequence);if(avatar)Check.Equal((byte)1,(await Expected(socket,0,13,sequence)).Body[0]);
                }
                await Opened(92);long revision=fixture.Account.Selected!.Revision;await Opened(92);Check.Equal(revision,fixture.Account.Selected.Revision);
                committed=fixture.Account.Selected.Gameplay.SpecialAssets;Check.Equal(avatar?1:0,committed.Items.Length);
                if(!avatar)Check.Equal(reward.Count,(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Items.Single().Count);
                if(expectedSeconds is {} seconds){var item=committed.Items.Single();Check.True(item.Attributes.ExpiresAt is {} expiry&&Math.Abs(expiry-DateTimeOffset.UtcNow.ToUnixTimeSeconds()-seconds)<30);Check.Equal(item.Attributes.ExpiresAt!.Value,(long)BinaryPrimitives.ReadInt32LittleEndian(item.Core153.AsSpan()[56..]));}
                Check.True((await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Items.All(x=>x.Template.TemplateId!=definition.Template.TemplateId));
            }
            var cold=(await path.RestartStoreAsync());using(var login=await cold.PrepareLoginAsync(Guid.NewGuid(),default))
            {Check.True(LocalSpecialAssetsRules.SameState(committed,login.Proposed.Characters.Single().Gameplay.SpecialAssets));}
    }
}
