using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class TownCommerceTests
{
    private static Task ActualRaidLobbyShops()
    {
        const string tabs="[type]\n`[weapon shop]`\n[sell info]\n[tab]\n`main`\n[item list]\n10\n[/item list]\n[/tab]\n[/sell info]\n"
            +"[sell info]\n[tab]\n`hidden`\n[item list]\n11\n[/item list]\n[/tab]\n[/sell info]\n[hide tab list]\n1\n[/hide tab list]\n";
        Check.True(LocalPvfNpcShopCatalog.ParseProducts(tabs,0).SetEquals([10L]));
        Check.Throws<InvalidDataException>(()=>LocalPvfNpcShopCatalog.ParseProducts(tabs.Replace("`main`","`main`\n[use category]\n`basic job`"),0));

        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        var now=new DateTimeOffset(2026,11,14,12,0,0,TimeSpan.Zero);
        var townBuyer=TownRouteCatalogTests.Character(100) with {Area=1};
        var townAccount=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[townBuyer],townBuyer);
        foreach(var (npc,shop,ids) in new (uint,uint,uint[])[]{
            (619,274,[10306761,490014487,10309055,490014489]),
            (20478,400000052,[10308561,490014488,10309343,490014490]),
            (100000558,100000334,[490018324,10316037,10316917]),
            (100000767,100000372,[490021189,490021191])})
        {
            foreach(uint id in ids)
            {
                var offer=catalog.ResolveNpc(townBuyer,npc,shop,id);
                Check.True(catalog.NpcPurchaseOffers(townBuyer,npc).Any(row=>row.TemplateId==id));
                var payment=offer.Purchase!.Payments.Single();
                if(id is 490014488 or 490014490)
                {
                    Check.Equal(10312876u,payment.Template.TemplateId);
                    Check.Equal(id==490014488?30u:20u,payment.Count);
                    Check.Equal(id==490014488?50000u:10000u,offer.UnitPrice);
                }
                var empty=new LocalAssetsSnapshot(townAccount.OwnerGuid,townAccount.Epoch,townBuyer.Id,townBuyer.Revision,[]){Gold=offer.UnitPrice};
                var seed=LocalGiftBoxRules.Grant(payment.Template,payment.Count,now);
                byte location=payment.Template.AccountCommonInventory?(byte)45:(byte)0;
                ushort slot=location==45?(ushort)0:LocalSharedMaterialRules.TrySlot(payment.Template.TemplateId,out var fixedSlot)?fixedSlot:payment.Template.FirstBagSlot;
                var material=new LocalItemAsset(Guid.NewGuid(),payment.Template,payment.Count,location,slot,seed.Attributes,seed.Raw119,[]);
                var proof=new LocalNpcPurchaseProof(new(1,id,1,npc,shop),now,0);
                Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(townAccount,empty,proof,catalog));
                var plan=LocalNpcPurchaseRules.Plan(townAccount,empty with {Items=[material]},proof,catalog);
                Check.Equal(0L,plan.Assets.Gold);Check.Equal(id,plan.Assets.Items.Single().Template.TemplateId);
                var owned=plan.Assets.Items.Single() with {InstanceId=Guid.NewGuid()};
                var inventory=plan.Assets;
                if(id==490014490)
                {
                    owned=owned with {Slot=118};
                    inventory=inventory with {BagExpansion=24};
                }
                inventory=LocalItemRules.WithItems(inventory,[owned]);
                var definition=catalog.EnsureGiftBox(id)
                    ??throw new InvalidDataException($"Raid ticket box {id}: {catalog.GiftBoxUnavailableReasons.GetValueOrDefault(id)}");
                Check.Equal((ushort)160,definition.RequestOpcode);
                var opened=LocalGiftBoxRules.Open(townAccount,inventory,owned.Slot,[],definition,now);
                uint ticket=id switch
                {
                    490014487=>10306760,490014489=>10309054,490014488=>10308560,490014490=>10309342,
                    _=>id-1
                };
                Check.Equal(ticket,opened.Items.Single().Template.TemplateId);
                Check.Equal(1u,opened.Items.Single().Count);
                Check.Equal(0L,opened.Gold);
            }
        }
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(townBuyer,20478,400000052));
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(townBuyer,20478,274,490014487));
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(townBuyer,20478,400000052,490014487));
        CheckAllRaidMenuPurchases(provider,catalog,townAccount,now);
        foreach(var (channel,kind,npc,shop) in new (ushort,LocalChannelKind,uint,uint)[]{
            (50,LocalChannelKind.Prey,100000269,100000072),(67,LocalChannelKind.Siroco,100000558,400000137),
            (76,LocalChannelKind.Ozma,100000817,400000191)})
        {
            var lobby=LocalSpecialChannelRules.Find(channel)!;
            var actor=TownRouteCatalogTests.Character(100,lobby.RequiredQuest);
            actor=actor with {Gameplay=actor.Gameplay with {Initialized=true,Progression=actor.Gameplay.Progression with {Hp=100}}};
            var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[actor],actor);
            var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,actor.Id,actor.Revision,[]);
            var scene=new LocalChannelTownScene(account.OwnerGuid,account.Epoch,actor.Id,new(lobby.Town,1,500,330,5))
                {Kind=kind,ChannelId=channel,SelectionGeneration=1};
            foreach(uint item in new uint[]{10309021,10309050})
            {
                var offer=catalog.ResolveNpc(scene.TownCharacter(account),npc,shop,item);
                var payment=offer.Purchase!.Payments.Single();
                Check.Equal(10158124u,payment.Template.TemplateId);Check.Equal(1u,payment.Count);
                Check.True(LocalSharedMaterialRules.TrySlot(payment.Template.TemplateId,out ushort slot));
                var soul=new LocalItemAsset(Guid.NewGuid(),payment.Template,1,0,slot,new(0,0),new byte[119].ToImmutableArray(),[]);
                var proof=new LocalNpcPurchaseProof(new(1,item,1,npc,shop),now,0){TownScene=scene};
                var plan=LocalNpcPurchaseRules.Plan(account,assets with {Items=[soul]},proof,catalog);
                Check.Equal(item,plan.Assets.Items.Single().Template.TemplateId);
                Check.Equal(actor.Town,plan.Character.Town);
                Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(account,assets,proof,catalog));
            }
            var (seller,waitingShop,potionId,price)=kind switch
            {
                LocalChannelKind.Prey=>(20479u,400000053u,10312388u,5000u),
                LocalChannelKind.Siroco=>(100000557u,100000332u,10316274u,5000u),
                _=>(100000768u,400000183u,490021209u,15000u)
            };
            var wait=scene with {Position=scene.Position with {Area=2}};
            var potion=new LocalNpcPurchaseProof(new(2,potionId,1,seller,waitingShop),now,0){TownScene=wait};
            var bought=LocalNpcPurchaseRules.Plan(account,assets with {Gold=price},potion,catalog);
            Check.Equal(0L,bought.Assets.Gold);
            var grant=bought.Assets.Items.Single();
            Check.Equal(potionId,grant.Template.TemplateId);Check.Equal(1u,grant.Count);
            Check.Equal(new DateTimeOffset(2026,11,21,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds(),grant.Attributes.ExpiresAt!.Value);
            Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(account,assets with {Gold=price-1},potion,catalog));
        }
        var luke=LocalSpecialChannelRules.Find(32)!;
        var leader=TownRouteCatalogTests.Character(100,luke.RequiredQuest);
        leader=leader with {Gameplay=leader.Gameplay with {Initialized=true,Progression=leader.Gameplay.Progression with {Hp=100}}};
        var waiting=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.Selected,[leader],leader);
        var erika=new LocalChannelTownScene(waiting.OwnerGuid,waiting.Epoch,leader.Id,new(luke.Town,luke.LobbyArea,587,237,5))
            {Kind=LocalChannelKind.SpecialLobby,ChannelId=luke.Id,SelectionGeneration=1};
        foreach(var (recipe,jar) in new (uint,uint)[]{(10304471,10307069),(10304472,10307070),(10304473,10307071)})
        {
            var offer=catalog.ResolveNpc(erika.TownCharacter(waiting),460,246,jar);
            var payment=offer.Purchase!.Payments.Single();
            Check.Equal(recipe,payment.Template.TemplateId);Check.Equal(1u,payment.Count);Check.Equal(0u,offer.UnitPrice);
            var empty=new LocalAssetsSnapshot(waiting.OwnerGuid,waiting.Epoch,leader.Id,leader.Revision,[]);
            var source=LocalGiftBoxRules.Grant(payment.Template,1,now);
            var row=new LocalItemAsset(Guid.NewGuid(),payment.Template,1,0,payment.Template.FirstBagSlot,source.Attributes,source.Raw119,[]);
            var proof=new LocalNpcPurchaseProof(new(1,jar,1,460,246),now,0){TownScene=erika};
            var bought=LocalNpcPurchaseRules.Plan(waiting,empty with {Items=[row]},proof,catalog);
            Check.Equal(jar,bought.Assets.Items.Single().Template.TemplateId);
            Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(waiting,empty,proof,catalog));
        }
        return Task.CompletedTask;
    }
    private static void CheckAllRaidMenuPurchases(PvfResourceProvider provider,LocalCommerceCatalog catalog,
        LocalAccountSnapshot account,DateTimeOffset now)
    {
        var source=new CommerceResourceTexts(provider);
        var buyer=account.Selected!;
        buyer=buyer with {Gameplay=buyer.Gameplay with {Initialized=true,Progression=buyer.Gameplay.Progression with {Hp=100}}};
        account=account with {Selected=buyer,Characters=[buyer]};
        var items=new LocalPvfItemTemplates(provider);
        items.RegisterGiftTemplates(catalog.NpcPurchaseTemplates);
        var expert=new LocalExpertJobCatalog(provider);expert.PrepareTemplates();items.RegisterGiftTemplates(expert.PreparedTemplates);
        var craft=new LocalEquipmentCraftCatalog(provider,catalog);
        var quality=new LocalQualityBoxCatalog(provider);
        var skins=new LocalDamageFontCatalog(provider);skins.Prepare();
        var siroco=LocalSirocoConverterCatalog.Read(source);
        Check.Equal(490021300u,siroco.Device);Check.Equal(35,siroco.InputIds.Count);Check.Equal(5,siroco.Outcomes.Count);
        Check.True(siroco.InputIds.Contains(100110796));
        Check.True(siroco.Outcomes[1].SequenceEqual(new uint[]{100100843,100322826,100345352}));
        Check.True(siroco.Outcomes[5].SequenceEqual(new uint[]{100140559,100322830,100345356}));
        var ozma=LocalOzmaPatternConverterCatalog.Read(provider);
        Check.Equal(490021213u,ozma.Device);Check.Equal(3,ozma.Count);
        Check.True(ozma.Patterns.SequenceEqual(new uint[]{490021205,490021206,490021207}));
        int total=0,refunds=0;
        foreach(var (shop,npc,count) in new (uint,uint,int)[]
            {(259,328,0),(276,328,5),(274,619,18),(400000052,20478,14),(100000334,100000558,29),(100000372,100000767,20)})
        {
            string shopText=source.Text(source.Resolve("itemshop",shop));
            var products=CommerceResourceTexts.Blocks(shopText,"item list")
                .SelectMany(row=>GiftResourceScript.Integers(row.Trim(),allowEmpty:true)).ToArray();
            Check.Equal(count,products.Length);
            catalog.PrepareGiftBoxes(products,items);items.Prepare(products);
            catalog.PrepareLottery(products,items);
            quality.Prepare(products,items);items.RegisterGiftTemplates(quality.Templates);
            var list=catalog.NpcPurchaseOffers(buyer,npc);
            foreach(uint id in products)
            {
                try
                {
                    var offer=catalog.ResolveNpc(buyer,npc,shop,id);
                    var rule=offer.Purchase!;
                    Check.True(list.Any(o=>o.TemplateId==id));
                    string item=source.Text(source.Resolve("stackable",id));
                    var materials=GiftResourceScript.Integers(CommerceResourceTexts.Section(item,"need material").Trim());
                    Check.True(materials.SequenceEqual(rule.Payments.SelectMany(p=>new[]{p.Template.TemplateId,p.Count})));
                    string price=CommerceResourceTexts.Section(item,"price").Trim();
                    Check.Equal(price.Length==0?0u:uint.Parse(price),offer.UnitPrice);
                    var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,buyer.Id,buyer.Revision,[]){Gold=offer.UnitPrice};
                    var proof=new LocalNpcPurchaseProof(new(1,id,1,npc,shop),now,0);
                    Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(account,empty,proof,catalog));
                    var funded=LocalAssetMutations.PlanChange(account,empty,[],rule.Payments
                        .Select(p=>LocalGiftBoxRules.Grant(p.Template,p.Count,now)).ToImmutableArray(),new());
                    funded=LocalItemRules.WithItems(funded,LocalItemRules.All(funded).Select(row=>row with {InstanceId=Guid.NewGuid()}));
                    var purchaseAccount=account;
                    uint refund=rule.RefundProduct;
                    string marker=CommerceResourceTexts.Section(item,"refund purchase item").Trim();
                    Check.Equal(marker.Length==0?0u:uint.Parse(marker),refund);
                    if(refund!=0)
                    {
                        refunds++;
                        var original=catalog.ResolveNpc(buyer,npc,shop,refund).Purchase!;
                        var limit=LocalNpcPurchaseRules.Limits(original).Single();
                        var previous=new LocalCashPurchaseCount(LocalCashPurchaseLimits.PeriodStart(limit.Period,now),1);
                        if(limit.Account)funded=funded with {CashPurchases=funded.CashPurchases.SetItem(LocalNpcPurchaseRules.Counter(refund),previous)};
                        else purchaseAccount=account with {Selected=buyer with {Gameplay=buyer.Gameplay with {NpcPurchases=buyer.Gameplay.NpcPurchases.SetItem(refund,previous)}}};
                    }
                    var plan=LocalNpcPurchaseRules.Plan(purchaseAccount,funded,proof,catalog);
                    Check.Equal(0L,plan.Assets.Gold);
                    var granted=LocalItemRules.All(plan.Assets).Single();Check.Equal(id,granted.Template.TemplateId);Check.Equal(1u,granted.Count);
                    var counts=LocalNpcPurchaseRules.Counts(plan.Character,plan.Assets,list,now);
                    if(refund!=0)Check.Equal(0,counts.Single(row=>row.Product==refund).Purchased);
                    foreach(var limit in LocalNpcPurchaseRules.Limits(rule))
                        Check.Equal(1,counts.Single(r=>r.Product==id&&r.Group==(limit.Account?2:0)).Purchased);
                    var owned=granted with {InstanceId=Guid.NewGuid()};
                    var after=LocalItemRules.WithItems(plan.Assets,[owned]);
                    Check.True(LocalItemRules.SameBoxSourceTemplate(owned.Template,items.Get(id)!));
                    string type=new GiftResourceScript(item).Section("stackable type");
                    if(type is "`[booster]` 0" or "`[booster selection]` 0")
                    {
                        var gift=catalog.EnsureGiftBox(id)!;
                        if(gift.RandomUse)LocalGiftBoxRules.Plan(account,after,owned.Slot,[],gift,now,random:_=>0);
                        else
                        {
                            var category=gift.Categories.First(c=>!c.Rewards.IsEmpty);
                            LocalGiftBoxRules.Plan(account,after,owned.Slot,[new(category.Rewards[0].TemplateId,0)],gift,now,category.Index,category.SubIndex);
                        }
                    }
                    else if(type=="`[upgradable legacy]` 1")
                    {
                        var pot=catalog.FindLottery(id)!;
                        items.Prepare(pot.Gift.Materials.Select(m=>m.TemplateId));
                        var opening=pot.Gift.Materials.Select(m=>LocalGiftBoxRules.Grant(items.Get(m.TemplateId)!,m.Count,now)).ToImmutableArray();
                        if(!opening.IsEmpty)
                        {
                            Check.Throws<InvalidDataException>(()=>LocalLotteryRules.Plan(account,after with {Gold=pot.GoldCost},new(1,owned.Slot),catalog,now));
                            after=LocalAssetMutations.PlanChange(account,after,[],opening,new());
                            after=LocalItemRules.WithItems(after,LocalItemRules.All(after).Select(r=>r.InstanceId==Guid.Empty?r with {InstanceId=Guid.NewGuid()}:r));
                        }
                        LocalLotteryRules.Plan(account,after with {Gold=pot.GoldCost},new(1,owned.Slot),catalog,now,_=>0);
                    }
                    else if(id is 10306750 or 10308559 or 10316031 or 490021192)
                    {
                        uint target=id switch {10306750=>10309042,10308559=>10308697,10316031=>10316038,_=>490021201};
                        var priceRow=catalog.ResolveNpc(buyer,npc,shop,target).Purchase!.Payments.Single();
                        Check.Equal(id,priceRow.Template.TemplateId);
                        var balance=LocalAssetMutations.PlanChange(account,empty,[],rule.Payments
                            .Select(m=>LocalGiftBoxRules.Grant(m.Template,m.Count*priceRow.Count,now)).ToImmutableArray(),new());
                        balance=LocalItemRules.WithItems(balance,LocalItemRules.All(balance).Select(r=>r with {InstanceId=Guid.NewGuid()}));
                        var batch=LocalNpcPurchaseRules.Plan(account,balance,proof with {Request=proof.Request with {Count=priceRow.Count}},catalog);
                        var wallet=LocalItemRules.WithItems(batch.Assets,LocalItemRules.All(batch.Assets).Select(r=>r with {InstanceId=Guid.NewGuid()}));
                        var redeemed=LocalNpcPurchaseRules.Plan(account,wallet,proof with {Request=proof.Request with {Template=target}},catalog);
                        Check.Equal(target,LocalItemRules.All(redeemed.Assets).Single().Template.TemplateId);
                    }
                    else if(id is 490018228 or 490020090)
                        Check.True(LocalItemRules.SameBoxSourceTemplate(owned.Template,skins.Get(id)!.Template));
                    else if(id==490017880)Check.True(LocalItemRules.SameBoxSourceTemplate(owned.Template,quality.MythologySource(id)!));
                    else if(id is 490021213 or 490021300)Check.Equal(owned.Template.ResourceHash,craft.FindRaidConverter(id)!.SourceHash);
                    else if(id==490018254)Check.Equal(owned.Template.ResourceHash,craft.FindEquipmentTicket(id)!.ResourceHash);
                    else if(id==490018253)Check.Equal(owned.Template.ResourceHash,craft.FindPortableDevice(id)!.ResourceHash);
                    else if(id==490012565)Check.Equal(owned.Template.ResourceHash,craft.FindEnchant(id)!.ResourceHash);
                    else if(id is 10306818 or 10309743)
                    {
                        Check.True(expert.FindCard(id) is not null);
                        Check.True(LocalItemRules.SameBoxSourceTemplate(owned.Template,expert.PreparedTemplates.Single(t=>t.TemplateId==id)));
                    }
                    else Check.Equal(490018229u,id); // Town visual effect, no item debit.
                    total++;
                }
                catch(Exception ex){throw new InvalidDataException($"Raid shop {shop} item {id} purchase failed",ex);}
            }
        }
        Check.Equal(86,total);Check.Equal(9,refunds);
    }

}
