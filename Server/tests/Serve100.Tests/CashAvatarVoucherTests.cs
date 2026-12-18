using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class CashAvatarVoucherTests
{
    internal const uint AdvancedSku=780301,RareSku=216991,AdvancedItem=830301,RareItem=830302;
    internal static LocalCashBuySelection Line(uint sku=RareSku)=>new(sku,1,2,3);
    private static readonly DateTimeOffset Now=DateTimeOffset.UtcNow;

    private static (string Definition,string Hash) Resource(string text)=>(text,CashAvatarTradeTests.Hash(text));
    private static string VoucherText(uint id)=>"[name]\n`Synthetic exchange voucher`\n[grade]\n1\n[usable job]\n`[all]`\n[/usable job]\n"
        +"[minimum level]\n1\n[attach type]\n`[account]`\n[stack limit]\n1000\n[stackable type]\n`[avatar gift]` 0\n"
        +"[avatar gift type]\n"+(id is >=2681588 and <=2681593?(id-2681587).ToString()+"\n":"9\n");

    internal static LocalItemTemplate Voucher(uint id)
    {
        var source=Resource(VoucherText(id));
        return LocalPvfGiftItemTemplates.Parse(id,false,source.Definition,source.Hash);
    }

    private static string EventVoucherText()=>VoucherText(490708554)+"[expiration date]\n`2030-06-03 06:00:00`\n";

    internal static LocalCashAvatarCatalog Catalog(string? advanced=null,string? rare=null,string? rareVoucher=null,string? eventVoucher=null,string? ordinary=null)
        =>LocalCashAvatarCatalog.Parse("[avatar]\n780299 830301 1 0 0 -1\n780300 830301 2 0 0 -1\n780301 830301 3 0 0 -1\n780399 830303 1 0 0 -1\n780400 830303 2 0 0 -1\n780401 830303 3 0 0 -1\n216991 830302 3 1 0 -1\n[/avatar]\n",
            new Dictionary<uint,(string,string)>
            {
                [830303]=Resource(ordinary??CashAvatarTradeTests.Definition()+"[grade]\n1\n"),
                [AdvancedItem]=Resource(advanced??CashAvatarTradeTests.Definition()+"[grade]\n2\n"),
                [RareItem]=Resource(rare??CashAvatarTradeTests.Definition("trade")+"[grade]\n3\n[rarity]\n2\n")
            },"",vouchers:new Dictionary<uint,(string,string)>
            {
                [2681588]=Resource(VoucherText(2681588)),
                [2681589]=Resource(VoucherText(2681589)),
                [2681590]=Resource(VoucherText(2681590)),
                [2681591]=Resource(VoucherText(2681591)),
                [2681592]=Resource(VoucherText(2681592)),
                [LocalCashAvatarRules.AdvancedVoucher]=Resource(VoucherText(LocalCashAvatarRules.AdvancedVoucher)),
                [LocalCashAvatarRules.RareVoucher]=Resource(rareVoucher??VoucherText(LocalCashAvatarRules.RareVoucher)),
                [490708554]=Resource(eventVoucher??EventVoucherText()),
                [490708102]=Resource(VoucherText(490708102).Replace("[attach type]\n`[account]`\n", "[usable period]\n30\n[trade limit]\n1 `[account]`\n").Replace("[stack limit]\n1000", "[stack limit]\n1"))
            });

    private static LocalItemAsset Stack(LocalItemTemplate template,uint count,ushort slot,byte location=0)
    {
        var grant=LocalGiftBoxRules.Grant(template,count,Now);byte[] raw=grant.Raw119.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(raw,slot);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2),template.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6),count);
        return new(Guid.NewGuid(),template,count,location,slot,grant.Attributes,raw.ToImmutableArray(),[]);
    }

    internal static Task Rules()
    {
        var buyer=new LocalCharacter(1,0,"CASHVOUCHER",0,1,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,1,1,0,0,new string('C',64));
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[buyer],buyer,50);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,buyer.Id,buyer.Revision,[]){Items=[],Cera=50,BagExpansion=0};
        var catalog=Catalog();var prices=CommerceTests.FixtureCatalog();
        var advanced=Stack(Voucher(LocalCashAvatarRules.AdvancedVoucher),2,65);
        var rare=Stack(Voucher(LocalCashAvatarRules.RareVoucher),1,66);
        var extraRare=Stack(rare.Template,2,67);
        LocalCashCartPlan Plan(LocalAssetsSnapshot snapshot,params LocalCashBuySelection[] lines)
            =>LocalCashCartRules.Plan(account,snapshot,lines.ToImmutableArray(),Now,prices,new CommerceIntegrationTests.Items(),catalog);

        Check.Throws<InvalidDataException>(()=>Plan(empty,Line()));
        Check.Throws<InvalidDataException>(()=>Plan(empty with {Items=[advanced]},Line()));
        Check.Throws<InvalidDataException>(()=>Plan(empty with {Items=[rare]},Line(),Line()));
        Check.Throws<InvalidDataException>(()=>Plan(empty with {Items=[advanced,rare]},Line() with {CouponTemplate=rare.Template.TemplateId,CouponSlot=66}));
        foreach(var unusable in new[]{
            Stack(rare.Template,1,0,2),Stack(rare.Template,1,97),Stack(rare.Template with {ResourceHash=new string('D',64)},1,66),
            rare with {Attributes=rare.Attributes with {Locked=true}},rare with {Attributes=rare.Attributes with {ExpiresAt=Now.ToUnixTimeSeconds()-1}}})
            Check.Throws<InvalidDataException>(()=>Plan(empty with {Items=[unusable]},Line()));

        var bought=Plan(empty with {Items=[extraRare,advanced,rare]},Line(),Line(AdvancedSku),Line());
        Check.Equal(50L,bought.Assets.Cera);Check.Equal(empty.Mileage,bought.Assets.Mileage);
        Check.True(LocalItemRules.All(bought.Assets).OrderBy(row=>row.Slot).Select(row=>(row.InstanceId,row.Count))
            .SequenceEqual(new[]{(advanced.InstanceId,1u),(extraRare.InstanceId,1u)}));
        var outputs=bought.Character.Gameplay.SpecialAssets.Items;
        Check.True(outputs.Select(row=>row.Template.TemplateId).Order().SequenceEqual(new[]{AdvancedItem,RareItem,RareItem}));
        foreach(var item in outputs)
        {
            Check.Equal((byte)1,item.Location);Check.Equal((byte)0,item.Attributes.Binding);
            Check.True(item.Attributes.ExpiresAt is null);Check.Equal((ushort)2,item.Attributes.Durability);
            Check.Equal(153,item.Core153.Length);Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(item.Core153.AsSpan(11,2)));
            Check.True(item.Avatar is {Option:0}&&item.Avatar.Sockets.IsEmpty&&item.Avatar.Colors.IsEmpty);
        }
        var eventTemplate=LocalPvfGiftItemTemplates.Parse(490708554,false,EventVoucherText(),CashAvatarTradeTests.Hash(EventVoucherText()));
        var eventStack=Stack(eventTemplate,3,85);
        var eventBefore=empty with {Items=[eventStack]};
        var eventPlan=Plan(eventBefore,Line());
        Check.Equal(2u,LocalItemRules.All(eventPlan.Assets).Single().Count);
        Check.Equal(eventStack.InstanceId,LocalItemRules.All(eventPlan.Assets).Single().InstanceId);
        Check.Equal(eventStack.Attributes.ExpiresAt,LocalItemRules.All(eventPlan.Assets).Single().Attributes.ExpiresAt);
        Check.Equal(50L,eventPlan.Assets.Cera);
        Check.True(LocalItemRules.All(Plan(eventBefore,Line(),Line(),Line()).Assets).IsEmpty);
        Check.Throws<InvalidDataException>(()=>Plan(eventBefore,Line(),Line(),Line(),Line()));
        Check.Throws<InvalidDataException>(()=>Plan(eventBefore,Line(AdvancedSku)));
        foreach(var invalid in new[]{eventStack with {Attributes=eventStack.Attributes with {Locked=true}},
            eventStack with {Attributes=eventStack.Attributes with {ExpiresAt=Now.ToUnixTimeSeconds()-1}},
            eventStack with {Template=eventStack.Template with {ResourceHash=new string('D',64)}}})
            Check.Throws<InvalidDataException>(()=>Plan(empty with {Items=[invalid]},Line()));
        foreach(var invalidSource in new[]{EventVoucherText().Replace("\n9\n","\n6\n"),
            EventVoucherText().Replace("[account]","[trade]"),VoucherText(490708554)})
        {
            var invalidCatalog=Catalog(eventVoucher:invalidSource);
            Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(account,eventBefore,[Line()],Now,prices,new CommerceIntegrationTests.Items(),invalidCatalog));
        }
        var timedSource=VoucherText(490708102).Replace("[attach type]\n`[account]`\n", "[usable period]\n30\n[trade limit]\n1 `[account]`\n").Replace("[stack limit]\n1000", "[stack limit]\n1");
        var timedTemplate=LocalPvfGiftItemTemplates.Parse(490708102,false,timedSource,CashAvatarTradeTests.Hash(timedSource));
        var timed=Stack(timedTemplate,1,68);
        var exchanged=Plan(empty with {Items=[timed]},Line());
        Check.True(LocalItemRules.All(exchanged.Assets).IsEmpty);
        Check.Equal(50L,exchanged.Assets.Cera);
        var traded=timed with {Attributes=timed.Attributes with {TradeState=timed.Attributes.TradeState! with {Completed=1}}};
        Check.True(LocalItemRules.All(Plan(empty with {Items=[traded]},Line()).Assets).IsEmpty);
        Check.Throws<InvalidDataException>(()=>Plan(empty with {Items=[traded with {Attributes=traded.Attributes with {TradeState=traded.Attributes.TradeState! with {Completed=2}}}]},Line()));
        Check.Equal(RareItem,exchanged.Character.Gameplay.SpecialAssets.Items.Single().Template.TemplateId);
        Check.Throws<InvalidDataException>(()=>Plan(empty with {Items=[timed with {Attributes=timed.Attributes with {ExpiresAt=Now.ToUnixTimeSeconds()-1}}]},Line()));
        foreach(var row in new (uint Source,uint Sku,byte Model)[]{(2681588,780399,1),(2681589,780400,2),(2681590,780401,3),
            (2681591,780299,1),(2681592,780300,2),(2681593,780301,3)})
        {
            var source=Stack(Voucher(row.Source),1,65);
            var line=Line(row.Sku) with {PurchaseModel=row.Model};
            var planned=Plan(empty with {Items=[source]},line);
            Check.True(LocalItemRules.All(planned.Assets).IsEmpty);Check.Equal(50L,planned.Assets.Cera);
            var outfit=planned.Character.Gameplay.SpecialAssets.Items.Single();
            Check.Equal(row.Model==3?(long?)null:Now.ToUnixTimeSeconds()+LocalCashAvatarRules.LifetimeSeconds(row.Model),outfit.Attributes.ExpiresAt);
            Check.Throws<InvalidDataException>(()=>Plan(empty with {Items=[source]},line with {PurchaseModel=(byte)(row.Model%3+1)}));
            Check.Throws<InvalidDataException>(()=>Plan(empty with {Items=[source]},Line()));
        }
        Check.Equal(43L,Plan(empty,Line(AdvancedSku) with {AvatarFlag=0}).Assets.Cera);
        Check.Equal(43L,Plan(empty,Line() with {AvatarFlag=0}).Assets.Cera);
        var mixed=Plan(empty with {Items=[rare]},Line(),new(99,0,255,0));
        Check.Equal(43L,mixed.Assets.Cera);
        Check.True(LocalItemRules.All(mixed.Assets).All(row=>row.InstanceId!=rare.InstanceId));
        Check.Equal(RareItem,mixed.Character.Gameplay.SpecialAssets.Items.Single().Template.TemplateId);
        foreach(var invalid in new[]{Catalog(rare:CashAvatarTradeTests.Definition()+"[grade]\n2\n"),
            Catalog(rare:CashAvatarTradeTests.Definition()+"[grade]\n3\n[rarity]\n1\n"),
            Catalog(rareVoucher:VoucherText(LocalCashAvatarRules.RareVoucher).Replace("\n9\n","\n6\n")),
            Catalog(rareVoucher:VoucherText(LocalCashAvatarRules.RareVoucher).Replace("[account]","[trade]"))})
            Check.Throws<InvalidDataException>(()=>invalid.Resolve(buyer,RareSku,1,2,3));
        foreach(var invalid in new[]{CashAvatarTradeTests.Definition()+"[grade]\n4\n",
            CashAvatarTradeTests.Definition()+"[grade]\n2\n[grade]\n2\n",
            CashAvatarTradeTests.Definition().Replace("hat avatar","weapon avatar")+"[grade]\n2\n"})
            Check.Throws<InvalidDataException>(()=>Catalog(advanced:invalid).Resolve(buyer,AdvancedSku,1,2,3));
        Check.Throws<InvalidDataException>(()=>catalog.Resolve(buyer with {Job=1},RareSku,1,2,3));
        Check.Throws<InvalidDataException>(()=>catalog.Resolve(buyer,RareSku,1,1,3));
        Check.Throws<InvalidDataException>(()=>catalog.Resolve(buyer,RareSku,1,2,2));
        Check.Throws<InvalidDataException>(()=>Catalog(advanced:CashAvatarTradeTests.Definition().Replace("level]\n1","level]\n2")+"[grade]\n2\n")
            .Resolve(buyer,AdvancedSku,1,2,3));
        return Task.CompletedTask;
    }

    internal static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var resources=new CommerceResourceTexts(provider);var catalog=new LocalCashAvatarCatalog(provider);
        Check.True(catalog.Prepare()>38000);
        var character=new LocalCharacter(1,0,"ACTUALVOUCHER",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        foreach(var row in new (uint Sku,uint Target,byte Job,byte Ability,uint Voucher)[]
        {
            (125752,401560061,0,2,LocalCashAvatarRules.AdvancedVoucher),
            (895000,401550130,0,2,LocalCashAvatarRules.AdvancedVoucher),
            (216096,402550096,1,2,LocalCashAvatarRules.RareVoucher)
        })
        {
            var buyer=character with {Job=row.Job};
            var result=catalog.Resolve(buyer,row.Sku,1,row.Ability,3);
            Check.Equal(row.Target,result.Template.TemplateId);Check.Equal(0u,result.Cera);Check.Equal(0u,result.Template.RelativeLifetimeSeconds);
            string path=resources.Resolve("stackable",row.Voucher);
            Check.Equal(LocalPvfGiftItemTemplates.Parse(row.Voucher,false,resources.Text(path),resources.Hash(path)),result.RequiredVoucher);
            var grant=LocalCashAvatarRules.Grant(result,Now,1234567);Check.Equal((byte)0,grant.Attributes.Binding);
            Check.True(grant.Attributes.ExpiresAt is null);
            Check.Equal((ushort)row.Ability,BinaryPrimitives.ReadUInt16LittleEndian(grant.Core153.AsSpan(11,2)));
        }
        var shopRows=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/(r)cerashop.etc"),"avatar"));
        foreach(var kind in new[]{(Item:39000u,Ability:(byte)0,Base:2681587u),(Item:401560061u,Ability:(byte)2,Base:2681590u)})
        foreach(byte model in new byte[]{1,2,3})
        {
            uint sku=Enumerable.Range(0,shopRows.Length/6).Where(i=>shopRows[i*6+1]==kind.Item&&shopRows[i*6+2]==model)
                .Select(i=>(uint)shopRows[i*6]).First();
            var result=catalog.Resolve(character,sku,1,kind.Ability,model);
            uint id=kind.Base+model;
            Check.Equal(id,result.RequiredVoucher!.TemplateId);LocalCashAvatarRules.RequireOffer(result);
            string sourcePath=resources.Resolve("stackable",id);
            Check.Equal(LocalPvfGiftItemTemplates.Parse(id,false,resources.Text(sourcePath),resources.Hash(sourcePath)),result.RequiredVoucher);
            var source=Stack(result.RequiredVoucher,1,65);
            var snapshot=new LocalAssetsSnapshot(Guid.NewGuid(),1,character.Id,character.Revision,[]){Items=[source]};
            Check.Equal(source.InstanceId,LocalCashCouponRules.AvatarVoucherDebits(character,snapshot,[result],Now).Single().InstanceId);
            var outfit=LocalCashAvatarRules.Grant(result,Now,1234567);
            Check.Equal(model==3?(long?)null:Now.ToUnixTimeSeconds()+LocalCashAvatarRules.LifetimeSeconds(model),outfit.Attributes.ExpiresAt);
        }
        var logged=catalog.Resolve(character with {Job=11},614057,1,4,3);
        var timed=logged.AlternateVouchers.Single(v=>v.TemplateId==490708102);
        Check.Equal(490708102u,timed.TemplateId);Check.Equal(30*86400u,timed.RelativeLifetimeSeconds);
        Check.True(timed.AccountAfterFirstTrade&&timed.StackLimit==1);
        var voucher=Stack(timed,1,65);
        var account=new LocalAccountSnapshot("actual",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character,0);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Items=[voucher]};
        Check.Equal(voucher.InstanceId,LocalCashCouponRules.AvatarVoucherDebits(character with {Job=11},before,[logged],Now).Single().InstanceId);
        var eventSource=logged.AlternateVouchers.Single(v=>v.TemplateId==490708554);
        string eventPath=resources.Resolve("stackable",490708554);
        Check.Equal(LocalPvfGiftItemTemplates.Parse(490708554,false,resources.Text(eventPath),resources.Hash(eventPath)),eventSource);
        Check.Equal(1906668000L,eventSource.ResourceExpiration!.Value);
        Check.Equal(1000u,eventSource.StackLimit);Check.True(!eventSource.AccountAfterFirstTrade);
        var eventStack=Stack(eventSource,3,107);
        var eventBefore=before with {Items=[eventStack],BagExpansion=24};
        var eventDebits=LocalCashCouponRules.AvatarVoucherDebits(character with {Job=11},eventBefore,[logged,logged,logged],Now);
        Check.Equal(eventStack.InstanceId,eventDebits.Single().InstanceId);Check.Equal(3u,eventDebits.Single().Count);
        foreach(var family in new[]{(Sku:125752u,Source:2681593u,Ids:new uint[]{2681593,490706917,490707387,490707392,490707554,490708255,490708825,490709346}),
            (Sku:216096u,Source:2681594u,Ids:new uint[]{2681594,490706018,490706686,490707388,490707419,490707553,490708102,490708256,490708337,490708554,490708837})})
        {
            var buyer=character with {Job=(byte)(family.Source==2681593?0:1)};
            var offer=catalog.Resolve(buyer,family.Sku,1,2,3);
            var allowed=offer.AlternateVouchers.Prepend(offer.RequiredVoucher!).ToDictionary(v=>v.TemplateId);
            Check.True(allowed.Keys.Order().SequenceEqual(family.Ids.Order()));
            foreach(uint id in family.Ids)
            {
                string sourcePath=resources.Resolve("stackable",id);
                Check.Equal(LocalPvfGiftItemTemplates.Parse(id,false,resources.Text(sourcePath),resources.Hash(sourcePath)),allowed[id]);
                var source=Stack(allowed[id],1,65);
                var sourceBefore=before with {Items=[source]};
                Check.Equal(source.InstanceId,LocalCashCouponRules.AvatarVoucherDebits(buyer,sourceBefore,[offer],Now).Single().InstanceId);
                Check.Throws<InvalidDataException>(()=>LocalCashCouponRules.AvatarVoucherDebits(buyer,sourceBefore with {Items=[source with {Attributes=source.Attributes with {Locked=true}}]},[offer],Now));
            }
        }
        Check.Throws<InvalidDataException>(()=>catalog.Resolve(character,619004,1,0,3));
        Check.Throws<InvalidDataException>(()=>catalog.Resolve(character,125750,1,0,2));
        return Task.CompletedTask;
    }
}

internal static partial class CommerceIntegrationTests
{
    internal static async Task CashAvatarVoucherStorage(uint rareId=LocalCashAvatarRules.RareVoucher)
    {
        string folder=Path.Combine(Program.Work,"cash-avatar-voucher");
        Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();
        await Seed(path);
        var catalog=CashAvatarVoucherTests.Catalog();
        var store=await path.OpenStoreAsync();
        GameSession Owner()=>new(8,new LocalCommerceExecutor(store,CommerceTests.FixtureCatalog(),new Items(),new LocalEntryExecutor(store,new Characters()),catalog));
        var rareTemplate=rareId>2681594?catalog.Resolve(new LocalCharacter(1,0,"VOUCHER",0,1,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,1,1,0,0,new string('C',64)),CashAvatarVoucherTests.RareSku,1,2,3).AlternateVouchers.Single(v=>v.TemplateId==rareId):CashAvatarVoucherTests.Voucher(rareId);
        var rare=rareId switch
        {
            2681588=>CashAvatarVoucherTests.Line(780399) with {PurchaseModel=1},
            2681592=>CashAvatarVoucherTests.Line(780300) with {PurchaseModel=2},
            _=>CashAvatarVoucherTests.Line()
        };
        uint targetItem=rareId==2681588?830303:rareId==2681592?CashAvatarVoucherTests.AdvancedItem:CashAvatarVoucherTests.RareItem;
        var advanced=CashAvatarVoucherTests.Line(CashAvatarVoucherTests.AdvancedSku);
        var command=CashCouponPurchaseTests.Command(2960,rare,advanced);
        Guid originalRare;
        await using(var owner=Owner())
        {
            await Enter(owner);
            var account=Account(owner);
            var before=await store.ReadAssetsAsync(account,default);
            var now=DateTimeOffset.UtcNow;
            var funded=LocalAssetMutations.PlanChange(account,before,[],
                [LocalGiftBoxRules.Grant(rareTemplate,2,now),
                 LocalGiftBoxRules.Grant(CashAvatarVoucherTests.Voucher(LocalCashAvatarRules.AdvancedVoucher),1,now)],
                new(Cera:-50),preferQuickSlots:false);
            using(var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,funded,default))
            {
                write.Commit();
                originalRare=LocalItemRules.All(write.ProposedAssets).Where(row=>row.Template.TemplateId==rareId).OrderBy(row=>row.Slot).Last().InstanceId;
            }
            await using var replacement=Owner();
            await Enter(replacement);
            string facts=CashCartFacts(path);
            Check.Equal(LocalCommerceStatus.LeaseLost,(await Run(owner,command)).Result);
            Check.Equal(facts,CashCartFacts(path));
            await replacement.SubmitAsync(new LocalExitCommand(0));
        }
        LocalSpecialAssetsState committed;
        byte[] body=CashCouponPurchaseTests.Body(rare,advanced);
        await using(var fixture=await Fixture.Create(folder,path,avatars:catalog))
        {
            using var socket=await fixture.Open();
            await Enter(socket);
            var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            string facts=CashCartFacts(path);
            Sql(path,"CREATE TRIGGER reject_avatar_voucher BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='avatar voucher rollback'");
            await Send(socket,64,body,2960);
            Check.Bytes(CashCartFailure(rare.Commodity,20),(await Expected(socket,1,64,2960)).Body);
            await CashCartBarrier(socket,3960);
            Check.Equal(facts,CashCartFacts(path));
            Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            Check.True(fixture.Account.Selected!.Gameplay.SpecialAssets.Items.IsEmpty);
            Sql(path,"DROP TRIGGER reject_avatar_voucher");

            async Task ReadSuccess()
            {
                await Send(socket,64,body,2960);
                foreach(var (row,index) in new[]{(rare,0u),(advanced,1u)})
                {
                    byte[] ack=CashCartAck(row.Commodity,index,1);ack.AsSpan(2,4).Clear();
                    Check.Bytes(ack,(await Expected(socket,1,64,2960)).Body);
                }
                byte[] wallet=new byte[13];wallet[0]=1;
                Check.Bytes(wallet,(await Expected(socket,0,53,2960)).Body);
                AssertMileageSnapshot((await Expected(socket,0,413,2960)).Body);
                var bag=(await Expected(socket,0,13,2960)).Body;
                var remainingSlot=LocalItemRules.All(before).Where(row=>row.Template.TemplateId==rareId).OrderBy(row=>row.Slot).Last().Slot;
                AssertVoucherBag(bag,(remainingSlot,rareId,1));
                var avatarBag=(await Expected(socket,0,13,2960)).Body;Check.Equal((byte)1,avatarBag[0]);
                await CashCartBarrier(socket,3961);
            }
            await ReadSuccess();
            var after=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(0L,after.Cera);Check.Equal(before.Gold,after.Gold);Check.Equal(before.Mileage,after.Mileage);
            var source=LocalItemRules.All(after).Single();
            Check.Equal(originalRare,source.InstanceId);Check.Equal(rareId,source.Template.TemplateId);Check.Equal(1u,source.Count);

            committed=fixture.Account.Selected!.Gameplay.SpecialAssets;
            Check.True(committed.Items.Select(row=>row.Template.TemplateId).Order()
                .SequenceEqual(new[]{CashAvatarVoucherTests.AdvancedItem,targetItem}.Order()));
            foreach(var item in committed.Items)
                Check.True(item.InstanceId!=Guid.Empty&&item.Avatar!.DetailId!=Guid.Empty&&item.InstanceId!=item.Avatar.DetailId
                    && item.Attributes.Binding==0);
            var periodItems=committed.Items.Where(item=>item.Attributes.ExpiresAt is not null).ToArray();
            Check.Equal(rare.PurchaseModel==3?0:1,periodItems.Length);
            if(periodItems.Length!=0)
            {
                var expiry=periodItems.Single().Attributes.ExpiresAt!.Value;
                Check.True(Math.Abs(expiry-DateTimeOffset.UtcNow.ToUnixTimeSeconds()-LocalCashAvatarRules.LifetimeSeconds(rare.PurchaseModel))<60);
            }
            facts=CashCartFacts(path);
            await ReadSuccess();
            Check.Equal(facts,CashCartFacts(path));
            Check.True(LocalSpecialAssetsRules.SameState(committed,fixture.Account.Selected!.Gameplay.SpecialAssets));
        }
        await using(var cold=await Fixture.Create(folder,path,avatars:catalog))
        {
            using var socket=await cold.Open();await Enter(socket);
            var saved=await cold.Store.ReadAssetsAsync(cold.Account,default);
            Check.Equal(0L,saved.Cera);Check.Equal(originalRare,LocalItemRules.All(saved).Single().InstanceId);
            Check.Equal(1u,LocalItemRules.All(saved).Single().Count);
            Check.True(LocalSpecialAssetsRules.SameState(committed,cold.Account.Selected!.Gameplay.SpecialAssets));
            string facts=CashCartFacts(path);
            await Send(socket,64,body,2960);
            Check.Bytes(CashCartFailure(rare.Commodity,20),(await Expected(socket,1,64,2960)).Body);
            await CashCartBarrier(socket,3962);Check.Equal(facts,CashCartFacts(path));
            // Consume the final unit under a new request, then replay it. The
            // complete N13 must omit every coupon slot, not retain a zero stack.
            byte[] finalBody=CashCouponPurchaseTests.Body(rare);
            async Task ReadFinalVoucher()
            {
                await Send(socket,64,finalBody,2961);
                byte[] ack=CashCartAck(rare.Commodity,0,0);ack.AsSpan(2,4).Clear();
                Check.Bytes(ack,(await Expected(socket,1,64,2961)).Body);
                await Expected(socket,0,53,2961);
                AssertMileageSnapshot((await Expected(socket,0,413,2961)).Body);
                AssertVoucherBag((await Expected(socket,0,13,2961)).Body);
                Check.Equal((byte)1,(await Expected(socket,0,13,2961)).Body[0]);
                await CashCartBarrier(socket,3963);
            }
            await ReadFinalVoucher();
            Check.True(LocalItemRules.All(await cold.Store.ReadAssetsAsync(cold.Account,default)).IsEmpty);
            Check.Equal(committed.Items.Length+1,cold.Account.Selected!.Gameplay.SpecialAssets.Items.Length);
            facts=CashCartFacts(path);
            await ReadFinalVoucher();Check.Equal(facts,CashCartFacts(path));
        }
        // Independent decoder: N13/list0, expansion U16, count U16, native
        // 153-byte rows. The two wallet rows are followed only by live coupons.
        static void AssertVoucherBag(byte[] body,params (ushort Slot,uint Template,uint Count)[] expected)
        {
            Check.Equal((byte)0,body[0]);
            Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1)));
            Check.Equal((ushort)(expected.Length+2),BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3)));
            Check.Equal(5+(expected.Length+2)*153,body.Length);
            for(int i=0;i<2;i++)
            {
                var wallet=body.AsSpan(5+i*153,153);
                Check.Equal((ushort)i,BinaryPrimitives.ReadUInt16LittleEndian(wallet));
                Check.Equal((uint)i,BinaryPrimitives.ReadUInt32LittleEndian(wallet[2..]));
            }
            for(int i=0;i<expected.Length;i++)
            {
                var row=body.AsSpan(5+(i+2)*153,153);
                Check.Equal(expected[i].Slot,BinaryPrimitives.ReadUInt16LittleEndian(row));
                Check.Equal(expected[i].Template,BinaryPrimitives.ReadUInt32LittleEndian(row[2..]));
                Check.Equal(expected[i].Count,BinaryPrimitives.ReadUInt32LittleEndian(row[6..]));
            }
        }
    }
}
