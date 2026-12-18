using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static Task PrivateGoldQualityBox()
    {
        const uint sku=961000,box=490013699,gear=100150949,price=1500;
        var fixedExpiry=LocalFixedExpirationPolicy.DisableFixedExpirations;
        var allExpiry=LocalFixedExpirationPolicy.DisableAllItemExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=true;
            LocalFixedExpirationPolicy.DisableAllItemExpirations=true;
            using var provider=new PvfResourceProvider(Environment.GetEnvironmentVariable("PRIVATE110_PVF")!,
                Path.GetFullPath("Server/Data/Client110Profile.json"),budgetPolicy:ResourceBudgetPolicy.Client110);
            var commerce=new LocalCommerceCatalog(provider);
            commerce.Prepare();
            var items=new LocalPvfItemTemplates(provider);
            items.Prepare([box,gear]);
            items.RegisterGiftTemplates(commerce.Client110CashTemplates.Where(t=>items.Get(t.TemplateId) is null));
            commerce.PrepareQualityBoxes([gear],items);
            var (buyer,wallet)=GiftState();
            var profile=buyer.Selected!.Gameplay;
            var character=buyer.Selected with {Level=110,Gameplay=profile with
                {Initialized=true,Progression=profile.Progression with {Hp=100}}};
            buyer=buyer with {Selected=character,Characters=[character],Cera=price};
            wallet=wallet with {Items=[],Cera=price};
            var offer=commerce.ResolveCash(character,sku);
            Check.True(offer.TemplateId==box && offer.Cera==price && offer.Count==1 && offer.Gold==0);
            Check.Equal(15u,commerce.ResolveCash(character,100018).TemplateId);
            Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(buyer with {Cera=price-1},wallet with {Cera=price-1},
                [new(sku,0,255,0)],GiftNow,commerce,items,null));
            var paid=LocalCashCartRules.Plan(buyer,wallet,[new(sku,0,255,0)],GiftNow,commerce,items,null);
            var source=paid.Assets.Items.Single();
            Check.True(paid.Assets.Cera==0 && source.Template.TemplateId==box && source.Count==1
                && source.Attributes.ExpiresAt is null && source.Template.ResourceExpiration is null);
            var target=LocalGiftBoxRules.Grant(items.Get(gear)!,1,GiftNow,12345);
            var after=buyer with {Cera=paid.Assets.Cera,Mileage=paid.Assets.Mileage,Selected=paid.Character,Characters=[paid.Character]};
            var assets=LocalAssetMutations.PlanChange(after,paid.Assets with {Items=[source with {InstanceId=Guid.NewGuid()}]},
                [],[target],new());
            assets=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(i=>i.InstanceId==Guid.Empty?i with {InstanceId=Guid.NewGuid()}:i));
            var equip=assets.Items.Single(i=>i.Template.TemplateId==gear);
            var used=LocalQualityBoxRules.Plan(after,assets,new(1,equip.Slot,gear,source.Slot,0),commerce.QualityBoxes,
                GiftNow.ToUnixTimeSeconds(),123);
            LocalQualityBoxRules.ValidatePlan(after,assets,used);
            var upgraded=used.Assets.Items.Single();
            Check.True(upgraded.InstanceId==equip.InstanceId && upgraded.Attributes.QualitySeed==LocalQualityBoxRules.TopSeed);
            return Task.CompletedTask;
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableAllItemExpirations=allExpiry;
            LocalFixedExpirationPolicy.DisableFixedExpirations=fixedExpiry;
        }
    }

    private static Task PrivateLottery()
    {
        // 合成的模式 20 请求。一次确认整批，数量为小端 uint，不能截成 byte。
        var request=Protocol.Client110MallGiftPackets.ReadGiftBoxUse110(Convert.FromHexString("4100E80300000000"));
        Check.True(request.Random && request.Slot==65 && request.OpenCount==1000 && request.Candidates.Length==0);
        var ticket=GiftTemplate(GiftBoxId) with {TemplateId=499911001};
        var prize=ticket with {TemplateId=499911003};
        var (account,assets)=GiftState(ticket);
        assets=assets with {Items=[GiftRow(ticket,65,2)]};
        var gift=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,new(prize.TemplateId,1,prize))])) with {Template=ticket};
        var plan=LocalGiftBoxRules.Plan(account,assets,65,[],gift,GiftNow,random:_=>0,openCount:2);
        Check.Equal(40050L,plan.Assets.Cera);
        Check.Equal(0,plan.Assets.Items.Length);
        int draws=0;
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account with {Cera=int.MaxValue},
            assets with {Cera=int.MaxValue},65,[],gift,GiftNow,random:_=>{draws++;return 0;}));
        Check.Equal(0,draws);
        Check.Equal(2u,assets.Items.Single().Count);
        return Task.CompletedTask;
    }

    private sealed class SeriaRoom : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>town==38;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==38;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }

    private static Task PrivateResources()
    {
        using var provider=new PvfResourceProvider(Environment.GetEnvironmentVariable("PRIVATE110_PVF")!,
            Path.GetFullPath("Server/Data/Client110Profile.json"),budgetPolicy:ResourceBudgetPolicy.Client110);
        uint[] shop=[490000031,490031653,490029399,490713714,490713715,490713716,490713712,490713713,490033480,
            499911001,499911004,499911005,499911006,499911007,499911008,499911009,3137,3141,3146,3160,3150,10327281,10093372,2660672];
        var script=provider.ReadText("itemshop/(r)equipmentshop7.shp",1024*1024);
        var book=provider.ReadText("itemshop/100001774_enchant_book.shp",128*1024);
        for(int job=0;job<17;job++)
        {
            var visible=LocalPvfNpcShopCatalog.ParseProducts(script,job,isClient110:true);
            Check.True(shop.All(i=>visible.Contains(i)));
            var shelf=LocalPvfNpcShopCatalog.ParseProducts(book,job,isClient110:true);
            Check.True(!shelf.Contains(10344964) && shelf.Contains(10344965) && shelf.Contains(10344966));
        }
        var boxes=new LocalPvfGiftBoxCatalog(provider);
        boxes.Prepare(shop);
        var problems=new List<string>();
        foreach(uint id in new uint[]{499911001,499911004,499911005,499911006,490714257,490714259,490029275,
            490033768,490033769,490033770,490033783,490033784,490033789})
        {
            if(boxes.Get(id) is not {} box)
            {
                problems.Add($"{id}: {boxes.UnavailableReasons.GetValueOrDefault(id)}");
                continue;
            }
            foreach(var reward in box.RandomPools.SelectMany(p=>p.Entries).Select(e=>e.Reward))
                if(reward.UnavailableReason is {} reason)problems.Add($"{id} -> {reward.TemplateId}: {reason}");
            foreach(var category in box.Categories)
                if(category.UnavailableReason is {} error)
                {
                    // 原版网格为每个职业预留 5/6 个位置，未开放的转职只有坐标。
                    if(id is 490033768 or 490033770 && category.Rewards.IsEmpty
                        && error=="Gift selection category has no supported reward syntax")continue;
                    problems.Add($"{id}: {error}");
                }
            if(id is 490033768 or 490033770)
                Check.Equal(id==490033768?67:70,box.Categories.Count(c=>!c.Rewards.IsEmpty));
        }
        foreach(uint id in shop[2..9])
            if(!boxes.Tickets.ContainsKey(id))problems.Add($"quest ticket {id}: {boxes.UnavailableReasons.GetValueOrDefault(id)}");
        if(boxes.GetLevelCapsule(490031653)==null)problems.Add("level capsule: "+boxes.UnavailableReasons.GetValueOrDefault(490031653u));
        var commerce=new LocalCommerceCatalog(provider);
        commerce.Prepare();
        var items=new LocalPvfItemTemplates(provider);
        items.RegisterGiftTemplates(commerce.NpcPurchaseTemplates);
        items.Prepare(shop);
        foreach(uint id in shop.Append(490017340u))
            if(!commerce.NpcPurchaseTemplates.Any(t=>t.TemplateId==id) && items.Get(id)==null)
                problems.Add($"shop {id}: "+commerce.ProductGaps.FirstOrDefault(g=>g.Item==id)?.Reason);
        Check.True(problems.Count==0,string.Join(" | ",problems.Distinct()));
        var (buyer,wallet)=GiftState();
        var character=buyer.Selected! with {Level=110,Town=38,Area=0};
        buyer=buyer with {Selected=character,Characters=[character]};
        wallet=wallet with {Items=[],Gold=53_000_000};
        var petCare=new LocalPetCareCatalog(provider);
        var pets=new HashSet<uint>();
        int premiumPets=0;
        for(uint sku=960000;sku<960691;sku++)
        {
            var offer=commerce.ResolveCash(character,sku);
            Check.True(offer.PetTemplate is {Kind:LocalSpecialItemKind.Pet,WornSlot:26}
                && offer.Count==1 && offer.Cera is 980 or 2980 && pets.Add(offer.TemplateId)
                && petCare.GetPet(offer.TemplateId)!=null,$"Unusable pet {sku}/{offer.TemplateId}");
            if(offer.Cera==2980)premiumPets++;
            var paid=LocalCashCartRules.Plan(buyer with {Cera=offer.Cera},wallet with {Cera=offer.Cera},
                [new(sku,0,255,0)],GiftNow,commerce,items,null);
            Check.True(paid.Assets.Cera==0 && paid.RefreshPets &&
                paid.Character.Gameplay.SpecialAssets.Items.Single().Pet!=null &&
                paid.Character.Gameplay.SpecialAssets.Items.Single().Template.TemplateId==offer.TemplateId,$"Grant {sku}");
        }
        Check.Equal(75,premiumPets);
        Check.True(!pets.Contains(63023) && !pets.Contains(100330838));
        Check.Equal(63022u,commerce.ResolveCash(character,105016).TemplateId);
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(buyer with {Cera=979},wallet with {Cera=979},
            [new(960000,0,255,0)],GiftNow,commerce,items,null));
        PrivateValorBeads(provider,commerce,items,buyer,wallet);
        PrivateBookRefund(commerce,buyer,wallet);
        foreach(uint id in shop)
        {
            var proof=new LocalNpcPurchaseProof(new(1,id,1,2,15),GiftNow,0);
            var offer=LocalNpcPurchaseRules.Resolve(buyer,proof,commerce);
            uint price=id switch {499911001=>50_000,10093372=>10_000_000,10327281=>2000,3137 or 3141 or 3146 or 3160 or 3150 or 2660672=>1000,_=>1};
            Check.Equal(price,offer.UnitPrice);
            if(offer.Purchase is null)
            {
                // 无兑换材料的普通商品走 LocalCommerceExecutor 普通扣金分支。
                Check.True(id is 3137 or 3141 or 3146 or 3160 or 3150 or 10327281 or 10093372 or 2660672);
                Check.True(offer.Materials.IsEmpty);
                var t=items.Get(id)!;
                var bag=LocalAssetMutations.PlanChange(buyer,wallet,[],[new(t,1,new(0,t.MaximumDurability))],new(Gold:-price));
                Check.Equal(wallet.Gold-price,bag.Gold);
                Check.Equal(id,bag.Items.Single().Template.TemplateId);
                continue;
            }
            var paid=LocalNpcPurchaseRules.Plan(buyer,wallet,proof,commerce);
            Check.Equal(wallet.Gold-price,paid.Assets.Gold);
            if(id==490000031)
            {
                var bottle=items.GetFatigueItem(id)!;
                var premium=paid.Assets.Premium with {Complimentary110Benefits=true};
                // 购买计划中的新物品尚无 UID，模拟提交后再使用。
                var have=paid.Assets with {Premium=premium,Items=[paid.Assets.Items.Single() with {InstanceId=Guid.NewGuid()}]};
                var failure=LocalFatigueItemRules.SourceQualificationFailure(have.Items.Single(),have,bottle,GiftNow.ToUnixTimeMilliseconds());
                Check.True(failure is null,failure??"");
                var selected=paid.Character;
                LocalFatigueItemPlan Use(ushort fatigue)
                {
                    var progress=selected.Gameplay.Progression with
                        {Hp=1,Fatigue=fatigue,FatigueLimit=188,FatigueDay=LocalProgressionRules.DayKey(GiftNow)};
                    var c=selected with {Gameplay=selected.Gameplay with {Initialized=true,Progression=progress}};
                    return LocalFatigueItemRules.Plan(buyer with {Selected=c,Characters=[c]},have,
                        new(2,have.Items.Single().Slot,0),bottle,new SeriaRoom(),GiftNow.ToUnixTimeMilliseconds());
                }
                foreach(ushort left in new ushort[]{0,1,77,156,187})
                {
                    var result=Use(left);
                    Check.Equal((ushort)188,result.Character.Gameplay.Progression.Fatigue);
                    Check.True(result.Assets.Items.IsEmpty);
                }
                Check.Throws<InvalidDataException>(()=>Use(188));
            }
            if(id is >=499911004 and <=499911008)
            {
                Check.True(offer.Purchase!.Limit is {Account:false,Period:LocalCashPurchasePeriod.Lifetime,Count:1});
                var next=buyer with {Selected=paid.Character,Characters=[paid.Character]};
                Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(next,paid.Assets,proof,commerce));
                if(id==499911007)PrivateStarterWeapon(provider,boxes,next,paid.Assets);
                if(id==499911008)
                {
                    var potion=items.GetPotion(id);
                    Check.True(potion is {PreserveStack:true,Client110ClientEffect:true,CooldownMilliseconds:60000});
                    var item=paid.Assets.Items.Single() with {InstanceId=Guid.NewGuid()};
                    Check.True(item.Template.ResourceExpiration is null && item.Template.StackLimit==1);
                    var alive=paid.Character with {Gameplay=paid.Character.Gameplay with
                        {Initialized=true,Progression=paid.Character.Gameplay.Progression with {Hp=1}}};
                    var used=LocalPotionRules.Plan(next with {Selected=alive,Characters=[alive]},paid.Assets with {Items=[item]},new LocalPotionUseCommand(1,item.Slot,0,1,id),
                        potion!,GiftNow.ToUnixTimeMilliseconds());
                    Check.Equal(1u,used.Assets.Items.Single().Count);
                }
            }
            if(id==499911009)
            {
                Check.True(offer.Purchase!.Limit is {Account:false,Period:LocalCashPurchasePeriod.Lifetime,Count:12});
                var bulk=proof with {Request=proof.Request with {Count=12}};
                var twelve=LocalNpcPurchaseRules.Plan(buyer,wallet,bulk,commerce);
                Check.Equal(wallet.Gold-12,twelve.Assets.Gold);
                var next=buyer with {Selected=twelve.Character,Characters=[twelve.Character]};
                Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(next,twelve.Assets,proof,commerce));
                var item=twelve.Assets.Items.Single() with {InstanceId=Guid.NewGuid()};
                Check.Equal(12u,item.Count);
                var box=boxes.Get(id)!;
                var growth=new Client110GrowthCatalog(provider);
                Check.Equal(12,box.Categories.SelectMany(c=>c.Rewards).Select(r=>r.TemplateId).Distinct().Count());
                Check.Equal(101001106u,box.Categories.Single(c=>c.Index==0).Rewards.Single().TemplateId);
                Check.Equal(50,growth.RollOptionLevel(box.OptionLevelRule!.Value,false,m=>0));
                Check.Equal(50,growth.RollOptionLevel(box.OptionLevelRule!.Value,false,m=>m-1));
                var opening=twelve.Assets with {Items=[item]};
                foreach(var category in box.Categories.Where(c=>!c.Rewards.IsEmpty))
                {
                    var reward=category.Rewards.Single();
                    var plan=LocalGiftBoxRules.Plan(next,opening,item.Slot,[new(reward.TemplateId,0)],box,
                        GiftNow,category.Index,category.SubIndex,growth110:growth);
                    var all=LocalItemRules.All(plan.Assets);
                    var equipment=all.Single(t=>t.Template.TemplateId==reward.TemplateId);
                    Check.True(LocalItemRules.SupportedNew(equipment) && equipment.Attributes.Epic110Options?.OptionExp==growth.ExpForLevel(50,false),
                        $"Lv50 selection {reward.TemplateId}");
                    opening=LocalItemRules.WithItems(plan.Assets,all.Select(t=>t.InstanceId==Guid.Empty?t with {InstanceId=Guid.NewGuid()}:t));
                    next=next with {Selected=plan.Character,Characters=[plan.Character]};
                }
                Check.Equal(12,LocalItemRules.All(opening).Length);
                Check.True(!opening.Items.Any(t=>t.Template.TemplateId==id));
                Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(next,opening,proof,commerce));
            }
        }
        Check.True(items.GetPotion(2660672) is {CooldownMilliseconds:10000,NativeAnyStatusRecoveryLevel:999},
            "World toy must grant its normal dungeon effect");
        var protection=new LocalEquipmentCraftCatalog(provider).FindProtectionTicket(10093372);
        Check.True(protection is {Method:LocalEquipmentCraftMethod.Amplify,PreserveLevelOnFailure:false}
            && protection.ResourceHash==items.Get(10093372)!.ResourceHash,"Protection must match acquired ticket");
        Check.Equal(17,boxes.Get(490029275)!.Categories.Length);
        Check.Equal(1_000_000u,commerce.SalePrice(3341));
        Check.Equal(0u,commerce.SalePrice(499911001));
        Check.Equal(20u,commerce.SalePrice(3037));
        foreach(uint id in new uint[]{499911001,499911004,499911005,499911006})
        {
            var box=boxes.Get(id)!;
            var source=commerce.NpcPurchaseTemplates.First(t=>t.TemplateId==id);
            Check.True(LocalItemRules.SameBoxSourceTemplate(source,box.Template),$"Template mismatch {id}");
            var (account,before)=GiftState(source);
            var plan=LocalGiftBoxRules.Plan(account,before,65,[],box,GiftNow,random:_=>0);
            Check.True(!plan.Assets.Items.Any(i=>i.Template.TemplateId==id));
            if(id!=499911001)continue;
            Check.Equal(4,box.RandomPools.Length);
            Check.Equal(6u,plan.Rewards.Single(r=>r.TemplateId==10345005).Count);
            Check.Equal(100u,plan.Rewards.Single(r=>r.TemplateId==3037).Count);
            Check.True(!plan.Rewards.Any(r=>r.TemplateId==10309021));
            Check.Equal(1_000_000L,box.RandomPools.Last().Entries.Sum(e=>(long)e.Weight));
            var bonus=box.RandomPools.Last().Entries;
            var crystals=bonus.Single(e=>e.Reward.TemplateId==3242);
            Check.Equal(1000UL,crystals.Weight);
            Check.Equal(100u,crystals.Reward.Count);
            Check.Equal(931240UL,bonus.Single(e=>e.Reward.TemplateId==10327283).Weight);
            Check.True(bonus.Single(e=>e.Reward.TemplateId==10309021) is {Weight:10000,Reward.Count:1});
            var battery=bonus.Single(e=>e.Reward.TemplateId==10333178);
            Check.Equal(20000UL,battery.Weight);
            Check.Equal(10u,battery.Reward.Count);
            var text=provider.ReadText("stackable/test1_stackable.stk",64*1024);
            Check.True(text.Contains("灵魂之源 1 个  1%") && text.Contains("矛盾的结晶体 100 个  0.1%")&&text.Contains("金绿柱石 1 个  93.124%")
                &&text.Contains("黑暗之眼储能器 10 个  2%") && text.Contains("晶体组合  0.06%")
                &&text.Contains("扭曲的次元晶体 10 个") &&text.Contains("清澈的迷雾晶体 (1锁定) 5 个")
                &&text.Contains("清澈的迷雾晶体 (3锁定) 5 个"));
            // 按商店的 NPC 售价核对保底和所有额外物品的加权平均回收额。点券直接入账。
            uint NpcValue(uint item)
            {
                if(item is 499911002 or 499911003)return 0;
                try{return commerce.SalePrice(item);}
                catch(InvalidDataException ex) when(ex.Message=="Sale product is unavailable or requires unsupported rules"){return 0;}
            }
            decimal resale=box.RandomPools.Sum(pool=>pool.DrawCount*pool.Entries.Sum(e=>
                (decimal)e.Weight*e.Reward.Count*NpcValue(e.Reward.TemplateId))
                /pool.Entries.Sum(e=>(decimal)e.Weight));
            resale+=0.0006m*box.LotteryCrystalExtras.Sum(r=>(decimal)r.Count*NpcValue(r.TemplateId));
            Check.True(resale<50_000m,$"Lottery NPC resale reaches {resale} gold per ticket");
            Check.Equal(0u,NpcValue(10333178));
            foreach(var row in box.RandomPools.Last().Entries)
            {
                var p=LocalGiftBoxRules.Plan(account,before,65,[],box,GiftNow,random:max=>max==1000000
                    ?(ulong)box.RandomPools.Last().Entries.TakeWhile(e=>e!=row).Sum(e=>(long)e.Weight):0);
                Check.Equal(row.Reward.TemplateId,p.Rewards.Last().TemplateId);
                Check.Equal(row.Reward.TemplateId switch {499911003=>20050L,499911002=>100050L,_=>50L},p.Assets.Cera);
            }
            Check.Equal(99999u,source.StackLimit);
            Check.True(bonus.Any(r=>r is {Weight:600,Reward:{TemplateId:10342931,Count:5}}));
            var oldCrystals=source with {ResourceHash="0BC0DC609A359189411C51F9D71E1D8FAE9F9DE9EAAABD131AE197C7F9D8F400"};
            ulong bundleStart=(ulong)bonus.TakeWhile(e=>e.Reward.TemplateId!=10342931).Sum(e=>(long)e.Weight);
            int hits=0;
            var combos=LocalGiftBoxRules.Plan(account,before with {Items=[GiftRow(oldCrystals,65,1000)]},65,[],box,GiftNow,
                random:max=>max==1000000?bundleStart+(ulong)(hits++%600):0,openCount:1000);
            Check.Equal(1000,hits);
            foreach(var (crystal,amount) in new (uint,uint)[]{(10336286,10000),(10342929,5000),(10342931,5000)})
            {
                Check.Equal(amount,combos.Rewards.Single(r=>r.TemplateId==crystal).Count);
                Check.Equal((long)amount,LocalItemRules.All(combos.Assets).Where(x=>x.Template.TemplateId==crystal).Sum(x=>(long)x.Count));
                Check.True(!plan.Rewards.Any(r=>r.TemplateId==crystal));
            }
            Check.True(box.RandomPools.Last().Entries.Any(r=>r.Reward is {TemplateId:3326,Count:100}));
            var bulk=before with {Items=[GiftRow(source,65,1200)]};
            int bonusDraws=0;
            var batch=LocalGiftBoxRules.Plan(account,bulk,65,[],box,GiftNow,
                random:max=>max!=1000000?0:(ulong)(bonusDraws++ * 1000),openCount:1000);
            Check.Equal(1000,bonusDraws);
            Check.Equal(200u,batch.Assets.Items.Single(i=>i.Template.TemplateId==id).Count);
            Check.Equal(6000u,batch.Rewards.Single(i=>i.TemplateId==10345005).Count);
            Check.Equal(10u,batch.Rewards.Single(i=>i.TemplateId==10309021).Count);
            Check.Equal(10L,LocalItemRules.All(batch.Assets).Where(i=>i.Template.TemplateId==10309021).Sum(i=>(long)i.Count));
            Check.Equal(100u,batch.Rewards.Single(i=>i.TemplateId==3242).Count);
            Check.Equal(200u,batch.Rewards.Single(i=>i.TemplateId==10333178).Count);
            Check.Equal(200u,LocalItemRules.All(batch.Assets).Single(i=>i.Template.TemplateId==10333178).Count);
            Check.True(batch.Rewards.Length<=15);
            var previousTicket=source with {ResourceHash="F6CA10AF6AFBE2D5636DE475E274F12D301407C74DF5BA8D4686A3FFD2C0D79D"};
            var owned=before with {Items=[GiftRow(previousTicket,65,3)]};
            var opened=LocalGiftBoxRules.Plan(account,owned,65,[],box,GiftNow,random:max=>max==1000000?931240UL:0,openCount:2);
            Check.Equal(2u,opened.Rewards.Single(i=>i.TemplateId==10309021).Count);
            var unspent=opened.Assets.Items.Single(i=>i.Template.TemplateId==id);
            Check.True(unspent.Template==previousTicket && unspent.Count==1 && unspent.InstanceId==owned.Items.Single().InstanceId);
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,bulk,65,[],box,GiftNow,openCount:1001));
            var prior=source with {ResourceHash="96E780E6265F57AD52FEB4C740B5FA020B5A3A723FF2ACB2ECA31E7000CE34F2"};
            var saved=before with {Items=[GiftRow(prior,65,2)]};
            var draw=LocalGiftBoxRules.Plan(account,saved,65,[],box,GiftNow,random:max=>max==1000000?999000UL:0UL);
            Check.Equal(100u,draw.Rewards.Single(i=>i.TemplateId==3242).Count);
            var remaining=draw.Assets.Items.Single(i=>i.Template.TemplateId==id);
            Check.Equal(1u,remaining.Count);
            Check.Equal(saved.Items.Single().InstanceId,remaining.InstanceId);
            Check.Equal(prior,remaining.Template);
            var previousPool=source with {ResourceHash="068D1986001608826186DF66571694DE1B66149D7CEB8B53F7D05B3CD7CC4ADA"};
            var oldBatch=before with {Items=[GiftRow(previousPool,65,3)]};
            var two=LocalGiftBoxRules.Plan(account,oldBatch,65,[],box,GiftNow,random:max=>max==1000000?941240UL:0UL,openCount:2);
            Check.Equal(20u,LocalItemRules.All(two.Assets).Single(i=>i.Template.TemplateId==10333178).Count);
            var leftover=two.Assets.Items.Single(i=>i.Template.TemplateId==id);
            Check.Equal(1u,leftover.Count);
            Check.Equal(previousPool,leftover.Template);
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,saved with
                {Items=[GiftRow(prior with {ResourceHash=new string('B',64)},65,2)]},65,[],box,GiftNow));
            var previous=source with {StackLimit=1000,ResourceHash="F4E5987B69F1017D30476B5BFDBE40BD90F4AE5CACBB2CC46EBD26A6164DCE81"};
            var old=before with {Items=[GiftRow(previous,65,1000)]};
            var jackpot=LocalGiftBoxRules.Plan(account,old,65,[],box,GiftNow,random:max=>max==1000000?999970UL:0UL,openCount:1000);
            Check.Equal(100000050L,jackpot.Assets.Cera);
            Check.Equal(1000u,jackpot.Rewards.Single(i=>i.TemplateId==499911002).Count);
            Check.True(!jackpot.Assets.Items.Any(i=>i.Template.TemplateId is 499911001 or 499911002));
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,old with
                {Items=[GiftRow(previous with {ResourceHash=new string('A',64)},65,10)]},65,[],box,GiftNow));
        }
        Check.Equal((ushort)1,items.GetFatigueItem(490000031)!.Amount);
        return Task.CompletedTask;
    }

    private static void PrivateStarterWeapon(PvfResourceProvider provider,LocalPvfGiftBoxCatalog boxes,
        LocalAccountSnapshot buyer,LocalAssetsSnapshot paid)
    {
        // 每个选择从同一份不可变购买快照开始，模拟提交时分配的 UID。
        var source=paid.Items.Single() with {InstanceId=Guid.NewGuid()};
        var before=paid with {Items=[source]};
        var outer=boxes.Get(499911007)!;
        Check.True(outer.Categories.Single().Rewards.Select(r=>r.TemplateId)
            .SequenceEqual(new uint[]{499911013,499911014,499911011,499911012}));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(buyer,before,source.Slot,[new(101001027,0)],outer,GiftNow));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(buyer,before,source.Slot,
            [new(499911011,0),new(499911012,0)],outer,GiftNow));
        var growth=new Client110GrowthCatalog(provider);
        ulong exp=growth.ExpForLevel(65,false);
        Check.True(exp>0);
        for(byte stat=1;stat<=4;stat++)
        {
            uint id=499911010u+stat;
            var pick=LocalGiftBoxRules.Plan(buyer,before,source.Slot,[new(id,0)],outer,GiftNow);
            var item=pick.Assets.Items.Single() with {InstanceId=Guid.NewGuid()};
            Check.Equal(id,item.Template.TemplateId);
            var bag=pick.Assets with {Items=[item]};
            var inner=boxes.Get(id)!;
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(buyer,bag,item.Slot,[new(3037,0)],inner,GiftNow));
            var valid=inner.Categories.Where(c=>!c.Rewards.IsEmpty).ToArray();
            Check.Equal(65,valid.Length);
            Check.Equal(17,valid.Select(c=>c.Index).Distinct().Count());
            var seen=new HashSet<uint>();
            foreach(var category in valid)
            {
                Check.True(category.UnavailableReason is null,category.UnavailableReason??"");
                foreach(var reward in category.Rewards)
                {
                    if(!seen.Add(reward.TemplateId))continue;
                    var opened=LocalGiftBoxRules.Plan(buyer,bag,item.Slot,[new(reward.TemplateId,0)],inner,GiftNow,
                        category.Index,category.SubIndex,growth110:growth);
                    var weapon=LocalItemRules.All(opened.Assets).Single();
                    Check.True(weapon.Template.TemplateId==reward.TemplateId && weapon.Count==1 &&
                        weapon.Attributes is {Reinforcement:12,Forge:8,AmplificationValue:8} &&
                        weapon.Attributes.AmplificationType==stat && weapon.Attributes.Epic110Options?.OptionExp==exp &&
                        weapon.Raw119[19]==stat && LocalItemRules.SupportedNew(weapon),$"Starter {id} weapon {reward.TemplateId}: {weapon.Attributes.Epic110Options?.OptionExp} / {exp}");
                }
            }
            Check.Equal(317,seen.Count);
            Check.True(seen.IsSupersetOf([101001027u,101001028u,117000134u,117010005u]));
        }
    }

    private static void PrivateBookRefund(LocalCommerceCatalog commerce,LocalAccountSnapshot buyer,LocalAssetsSnapshot wallet)
    {
        var hero=buyer.Selected!;
        Check.Throws<InvalidDataException>(()=>commerce.ResolveNpc(hero,100001774,100000694,10344964));
        Check.Throws<InvalidDataException>(()=>commerce.ResolveNpc(hero,0,100000694,10344964));
        foreach(var (npc,shop,product) in new (uint,uint,uint)[]{
            (100001774,100000694,10344965),(100002022,100000785,10344964),(100002021,100000786,10344964)})
        {
            var cost=commerce.ResolveNpc(hero,npc,shop,product).Purchase!.Payments.Single();
            Check.True(cost.Template.TemplateId==10344910 && cost.Count==187);
        }
        var proof=new LocalNpcPurchaseProof(new(1,10344966,1,100001774,100000694),GiftNow,0);
        var refund=LocalNpcPurchaseRules.Resolve(buyer,proof,commerce).Purchase!;
        Check.Equal(10344964u,refund.RefundProduct);
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(buyer,wallet,proof,commerce));
        var old=wallet with {Items=[GiftRow(refund.Payments.Single().Template,65)]};
        var prior=hero with {Gameplay=hero.Gameplay with {NpcPurchases=hero.Gameplay.NpcPurchases.SetItem(10344964,new(1,3))}};
        var plan=LocalNpcPurchaseRules.Plan(buyer with {Selected=prior,Characters=[prior]},old,proof,commerce);
        Check.Equal(10344966u,plan.Assets.Items.Single().Template.TemplateId);
        Check.Equal(2u,plan.Character.Gameplay.NpcPurchases[10344964].Count);
        Check.Equal(wallet.Gold,plan.Assets.Gold);
    }

    private static void PrivateValorBeads(PvfResourceProvider provider,LocalCommerceCatalog commerce,
        LocalPvfItemTemplates items,LocalAccountSnapshot buyer,LocalAssetsSnapshot wallet)
    {
        (uint Shop,uint Npc,uint Medal,uint[] Removed)[] shops=[
            (100000704,100001794,10336320,[10348642,10348704,10348635,490028906]),
            (100000714,100001820,10338518,[10348636,10348711,10348633,490028905]),
            (100000826,100002208,10350728,[10350776,10350773,10350775,10350774])];
        uint[] cards=[10341768,10341771,10341770,10341769,10341772,10338317,490712401,490031698,499911209,
            499911210,10337692,10337693,499911213,499911214,499911215,499911216,490705784,499911218];
        uint[] jewelry=[100301489,100313199,100323083];
        uint[][] targets=[jewelry,jewelry,jewelry,jewelry,jewelry,jewelry,
            [100345614],[100345614],[100353754],[100353754],[100390666],[100390666],
            [100051111],[100051111],[100100996],[100100996],[101001027],[101001027]];
        uint[] ids=Enumerable.Range(499911101,18).Select(i=>(uint)i).ToArray();
        var craft=new LocalEquipmentCraftCatalog(provider,commerce);
        Check.Equal(18,craft.PrepareEnchant(ids));
        items.Prepare(targets.SelectMany(t=>t).Distinct().Concat(ids));
        var shopIndex=provider.ReadIndex("itemshop",1024*1024);
        var medals=shops.Select(row=>commerce.NpcPurchaseTemplates.First(t=>t.TemplateId==row.Medal)).ToArray();
        for(int group=0;group<shops.Length;group++)
        {
            var (shop,npc,medal,removed)=shops[group];
            var page=provider.ReadText(shopIndex.Entries[shop],128*1024);
            for(int job=0;job<17;job++)
            {
                var visible=LocalPvfNpcShopCatalog.ParseProducts(page,job,isClient110:true);
                Check.True(visible.Count()==12 && ids.Skip(group*6).Take(6).All(i=>visible.Contains(i))
                    && !removed.Any(i=>visible.Contains(i)));
            }
            var hero=buyer.Selected! with
            {
                Town=group switch {0=>161,1=>160,_=>178},Area=1,
                Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=1000}}
            };
            var account=buyer with {Selected=hero,Characters=[hero]};
            foreach(uint old in removed)
                Check.Throws<InvalidDataException>(()=>commerce.ResolveNpc(hero,npc,shop,old));
            foreach(int n in Enumerable.Range(group*6,6))
            {
                uint id=ids[n];
                var proof=new LocalNpcPurchaseProof(new(1,id,1,npc,shop),GiftNow,0);
                var offer=LocalNpcPurchaseRules.Resolve(account,proof,commerce);
                Check.Equal(0u,offer.UnitPrice);
                var payment=offer.Purchase!.Payments.Single();
                Check.Equal(medal,payment.Template.TemplateId);
                Check.Equal(2u,payment.Count);
                LocalNpcPurchasePlan Buy(int currency,uint count)=>LocalNpcPurchaseRules.Plan(account,wallet with
                    {Items=[GiftRow(medals[currency],121,count)]},proof,commerce);
                Check.Throws<InvalidDataException>(()=>Buy(group,1));
                Check.Throws<InvalidDataException>(()=>Buy((group+1)%3,2));
                Check.Throws<InvalidDataException>(()=>commerce.ResolveNpc(hero,shops[(group+1)%3].Npc,shops[(group+1)%3].Shop,id));
                var paid=Buy(group,2);
                Check.Equal(wallet.Gold,paid.Assets.Gold);
                var bead=paid.Assets.Items.Single() with {InstanceId=Guid.NewGuid()};
                Check.Equal(id,bead.Template.TemplateId);
                Check.Equal(1u,bead.Count);
                var enchant=craft.FindEnchant(id)!;
                Check.Equal(cards[n],enchant.CardTemplateId);
                Check.True(enchant.UpgradeLevels.SequenceEqual(new byte[]{0}));
                Check.Equal(bead.Template.ResourceHash,enchant.ResourceHash);
                Check.Equal(targets[n].Length,enchant.EquipmentTypes.Length);
                LocalItemAsset Apply(uint targetId)
                {
                    var target=items.Get(targetId)??throw new InvalidDataException($"Missing equipment {targetId}");
                    var grant=LocalGiftBoxRules.Grant(target,1,GiftNow,1234);
                    var gear=new LocalItemAsset(Guid.NewGuid(),target,1,0,9,grant.Attributes,grant.Raw119,[]);
                    var before=wallet with {Items=[gear,bead]};
                    var command=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Enchant,0,9,0,SourceSlot:bead.Slot,Selection:0);
                    var plan=LocalEquipmentCraftRules.Plan(account,before,command,craft,items,0);
                    var updated=LocalItemRules.All(plan.Assets).Single();
                    Check.Equal(gear.InstanceId,updated.InstanceId);
                    return updated;
                }
                foreach(uint target in targets[n])
                {
                    var applied=Apply(target);
                    Check.Equal(cards[n],applied.Attributes.Enchantment);
                    Check.Equal((byte)0,applied.Attributes.EnchantUpgradeCount);
                }
                Check.Throws<InvalidDataException>(()=>Apply(group==0?101001027u:jewelry[0]));
            }
        }
    }
}
