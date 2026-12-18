using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class GiftOrdinaryAcquisitionTests
{
    private const string Hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static readonly DateTimeOffset Now=DateTimeOffset.Parse("2026-10-26T23:00:00+08:00");
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Gift intact ordinary families preserve containers expiry and shared-material rejection",Rules);
        yield return("Gift fresh monster cards preserve ordinary state and reject ambiguous classifications",Cards);
        yield return("Gift selection acquires intact lottery sources before their separate C27 registration",LotterySources);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual gift intact disguise quality cube and material rewards retain complete acquisition",Actual);
        yield return("Actual gift fresh monster cards retain resource identity and ordinary professional slots",ActualCards);
        yield return("Actual revival coin sources credit the coin wallet while non-target gift rewards keep identity",ActualRevivalCoinGift);
        yield return("Actual gift lottery selection preserves all eleven sources and canonical C27 registration",ActualLotterySources);
    }
    private static Task LotterySources()
    {
        const uint boxId=900101,lotteryId=900102;
        const string common="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n";
        const string lottery=common+"[stackable type]\n`[upgradable legacy]` 1\n[stack limit]\n7\n[expiration date]\n`2030-01-13 06:00:00`\n[fix upgrade]\n0\n[int data]\n20 1000 1\n[/int data]\n";
        LocalCommerceCatalog Catalog(string reward)
        {
            var catalog=CommerceTests.FixtureCatalog(equipment:true,prepare:false,change:(texts,indices)=>
            {
                texts["stackable/lottery-selection.stk"]=common+"[stackable type]\n`[booster selection]` 0\n[booster selection num]\n1\n[booster select category]\n0 0\n[etc]\n900102 3\n[/etc]\n[/booster select category]\n";
                texts["stackable/lottery-reward.stk"]=reward;
                var stackable=(Dictionary<long,string>)indices["stackable"];
                stackable[boxId]="stackable/lottery-selection.stk";stackable[lotteryId]="stackable/lottery-reward.stk";
            });
            catalog.PrepareGiftBoxes([boxId]);return catalog;
        }
        var catalog=Catalog(lottery);var box=catalog.FindGiftBox(boxId)!;
        var reward=box.Categories.Single().Rewards.Single();
        Check.True(reward.Template is not null,reward.UnavailableReason??"Lottery gift source is unavailable");
        Check.Equal((byte)5,reward.AttachType);Check.Equal(3u,reward.Count);
        var expected=LocalPvfGiftItemTemplates.ParseLotteryUseSource(lotteryId,lottery,reward.Template!.ResourceHash);
        Check.Equal(expected,reward.Template);Check.Equal(7u,reward.Template.StackLimit);
        VerifyLotteryGift(box,reward);
        Check.True(catalog.GiftTemplateIds.Contains(lotteryId));Check.True(catalog.FindGiftBox(lotteryId) is null);
        Check.True(catalog.FindLottery(lotteryId) is null);
        catalog.PrepareLottery(catalog.GiftTemplateIds);
        var opened=catalog.FindLottery(lotteryId)??throw new Exception(catalog.LotteryUnavailable.GetValueOrDefault(lotteryId));
        Check.Equal(expected,opened.Gift.Template);Check.Equal(20u,opened.Gift.RandomPools.Single().Entries.Single().Reward.TemplateId);
        foreach(string unsupported in new[]{lottery.Replace("`[upgradable legacy]` 1","`[upgradable legacy]` 2"),
            lottery.Replace("`[upgradable legacy]` 1","`[compass]` 1"),lottery+"[create date]\n1\n"})
            Check.True(Catalog(unsupported).FindGiftBox(boxId)!.Categories.Single().Rewards.Single().Template is null);
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(lotteryId,false,lottery,Hash));
        return Task.CompletedTask;
    }
    private static void VerifyLotteryGift(LocalGiftBoxDefinition box,LocalGiftBoxReward reward)
    {
        var character=new LocalCharacter(1,0,"GIFT",0,100,0,0,new CommerceIntegrationTests.Characters().Get(0)!.Stats,38,0,0,0,0,0,box.Template.ResourceHash);
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character,0);
        var grant=LocalGiftBoxRules.Grant(box.Template,1,Now);
        var source=new LocalItemAsset(Guid.NewGuid(),box.Template,1,0,65,grant.Attributes,grant.Raw119,[]);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Items=[source]};
        var category=box.Categories.Single(c=>c.Rewards.Contains(reward));
        var plan=LocalGiftBoxRules.Plan(account,before,65,[new(reward.TemplateId,0)],box,Now,category.Index,category.SubIndex);
        var acquired=LocalItemRules.All(plan.Assets).Single();
        Check.Equal(reward.Template,acquired.Template);Check.Equal(reward.Count,acquired.Count);
        Check.Equal(reward.Template!.ResourceExpiration,acquired.Attributes.ExpiresAt);
        Check.Equal(119,acquired.Raw119.Length);Check.True(acquired.Detail.IsDefaultOrEmpty);
        Check.True(LocalItemRules.OrdinaryNew(acquired));
        LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets);
    }
    private static Task ActualLotterySources()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(resources);var items=new LocalPvfItemTemplates(resources);
        catalog.PrepareGiftBoxes([490709477],items);
        var box=catalog.FindGiftBox(490709477)??throw new Exception(catalog.GiftBoxUnavailableReasons.GetValueOrDefault(490709477u));
        Check.Equal(3,box.Categories.Length);
        var rewards=box.Categories.SelectMany(category=>category.Rewards).ToArray();Check.Equal(11,rewards.Length);
        foreach(var reward in rewards)
        {
            Check.True(reward.Template is not null,reward.UnavailableReason??$"Lottery gift {reward.TemplateId}");
            Check.Equal((byte)5,reward.AttachType);Check.Equal(items.Get(reward.TemplateId),reward.Template);
            Check.Equal((ushort)65,reward.Template!.FirstBagSlot);Check.Equal((ushort)120,reward.Template.LastBagSlot);
            Check.Equal(DateTimeOffset.Parse("2030-01-13T06:00:00+08:00").ToUnixTimeSeconds(),reward.Template.ResourceExpiration!.Value);
            Check.True(catalog.GiftTemplateIds.Contains(reward.TemplateId));Check.True(catalog.FindGiftBox(reward.TemplateId) is null);
            VerifyLotteryGift(box,reward);
        }
        // Mirror Host ordering: gift acquisition publishes every source ID before C27 prepares its own complete pools.
        catalog.PrepareLottery(catalog.GiftTemplateIds,items);
        foreach(var reward in rewards)
        {
            var lottery=catalog.FindLottery(reward.TemplateId)??throw new Exception(catalog.LotteryUnavailable.GetValueOrDefault(reward.TemplateId));
            Check.Equal(reward.Template,lottery.Gift.Template);Check.Equal(reward.Template,items.Get(reward.TemplateId));
            var entries=lottery.Gift.RandomPools.Single().Entries;
            Check.True(entries.Length>0&&entries.All(entry=>entry.Reward.Template is not null&&entry.Reward.UnavailableReason is null));
        }
        return Task.CompletedTask;
    }
    private static string Definition(string type)=>"[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stackable type]\n"+type+"\n[stack limit]\n1000\n[trade limit]\n1 `[account]`\n[usable period]\n30\n";
    private static Task Rules()
    {
        foreach(string type in new[]{"`[disguise]` 0","`[gold kaleido]` 0","`[upgrade limit cube]` 0","`[material]` 4"})
        {
            string text=Definition(type);var template=LocalPvfGiftItemTemplates.Parse(900101,false,text,Hash);
            Check.Equal(type=="`[material]` 4"?(ushort)121:(ushort)65,template.FirstBagSlot);
            Check.True(template.AccountAfterFirstTrade);Check.Equal(1000u,template.StackLimit);
            var grant=LocalGiftBoxRules.Grant(template,7,Now);Check.Equal(7u,grant.Count);
            Check.Equal(Now.AddDays(30).ToUnixTimeSeconds(),grant.Attributes.ExpiresAt!.Value);
            var item=new LocalItemAsset(Guid.NewGuid(),template,7,0,template.FirstBagSlot,grant.Attributes,grant.Raw119,[]);
            Check.True(LocalItemRules.OrdinaryNew(item));
            foreach(string altered in new[]{text.Replace("[minimum level]\n1","[minimum level]\n2"),text.Replace("`[all]`","`[swordman]`"),
                text+"[stack in account common item inventory]\n",text+"[packagable]\n1\n",text+"[create date]\n1\n",text+"[avatar type select]\n1\n",text+"[weekly delete item]\n9\n"})
                Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(900101,false,altered,Hash));
        }
        foreach(string type in new[]{"`[compass]` 0","`[random disguise]` 0","`[disguise]` 1","`[material]` 8"})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(900101,false,Definition(type),Hash));
        foreach(uint id in new uint[]{3033,3034,3035,3036})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(id,false,Definition("`[material]` 4"),Hash));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        uint[] ids=[7494,7495,2683895,2683898,10012062,10013071,201,2681762,2681917,10007893];
        var catalog=new LocalPvfGiftBoxCatalog(resources);catalog.Prepare(ids);
        foreach(uint id in ids)
        {
            Check.True(catalog.Templates.TryGetValue(id,out var template),$"Intact source {id}: {catalog.UnavailableReasons.GetValueOrDefault(id)}");
            Check.Equal(id is 201 or 2681762 or 2681917?(ushort)121:(ushort)65,template!.FirstBagSlot);
            if(template.ResourceExpiration is {} expiry&&expiry<=Now.ToUnixTimeSeconds())
                Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Grant(template,1,Now));
            else {
                var grant=LocalGiftBoxRules.Grant(template,1,Now);
                Check.True(LocalItemRules.OrdinaryNew(new(Guid.NewGuid(),template,1,0,template.FirstBagSlot,grant.Attributes,grant.Raw119,[])));
            }
        }
        return Task.CompletedTask;
    }
    private static Task ActualRevivalCoinGift()
    {
        // Template 42 is the native 复活币 consumable; gift reward rows name item
        // templates, so every source that grants it hands out the same unusable
        // stackable while generic C2S30 item use is not implemented. A full
        // stackable scan found only 复活币 rewards referencing 42, so the
        // identity-based wallet credit (same policy as native template id1) is
        // narrower than a per-box list and covers every real source.
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var stackable=resources.ReadIndex("stackable",1<<20);
        string revivalText=resources.ReadText(stackable.Entries[42],1<<20);
        Check.True(Regex.IsMatch(revivalText,@"\[name\]\s*\r?\n\s*`复活币`"),"Template 42 must remain the revival coin item");
        Check.True(Regex.IsMatch(revivalText,@"\[stackable type\]\s*\r?\n\s*`\[waste\]`"),"Template 42 must remain a consumable stackable");
        uint[] ids=[490708568,490006988,490021775,490013880,763,7268];
        var catalog=new LocalPvfGiftBoxCatalog(resources);catalog.Prepare(ids);
        LocalGiftBoxDefinition Definition(uint id)
        {
            var definition=catalog.Get(id);
            Check.True(definition is not null,catalog.UnavailableReasons.GetValueOrDefault(id)??"available");
            return definition!;
        }
        LocalGiftBoxReward[] Rewards(uint id)=>Definition(id).RandomPools.SelectMany(pool=>pool.Entries).Select(entry=>entry.Reward).ToArray();
        // Pure revival coin sources: every entry is the native coin wallet, counts preserved.
        foreach(var (id,counts) in new (uint,uint[])[]{(490708568u,[2u,3u,4u,5u,6u]),(490006988u,[10u]),(490021775u,[1u,2u,3u,4u,5u])})
        {
            var rewards=Rewards(id);
            Check.True(rewards.All(reward=>reward.TemplateId==1&&reward.Template is null&&reward.Wallet is {} wallet&&wallet.Coin==reward.Count&&wallet.Gold==0));
            Check.True(rewards.Select(reward=>reward.Count).OrderBy(count=>count).SequenceEqual(counts));
        }
        // Mixed source: only the template42 rows become the coin wallet; every other
        // ordinary reward keeps its own template identity and no wallet credit.
        var mixed=Rewards(490013880);
        var coinRows=mixed.Where(reward=>reward.TemplateId==1).ToArray();
        Check.Equal(5,coinRows.Length);
        Check.True(coinRows.All(reward=>reward.Template is null&&reward.Wallet is {} wallet&&wallet.Coin==reward.Count));
        var ordinaryRows=mixed.Where(reward=>reward.TemplateId!=1).ToArray();
        Check.True(ordinaryRows.Length>0);
        Check.True(ordinaryRows.All(reward=>reward.Wallet is null));
        Check.True(ordinaryRows.Select(reward=>reward.TemplateId).ToHashSet().SetEquals(new uint[]{24,490013846,10158964}));
        // Non-target gift boxes never credit the wallet and retain the exact PVF rows.
        var plain763=Rewards(763);
        Check.True(plain763.All(reward=>reward.Wallet is null&&reward.TemplateId!=1));
        Check.True(plain763.Any(reward=>reward.TemplateId==24&&reward.Count==500));
        Check.True(plain763.Any(reward=>reward.TemplateId==15&&reward.Count==10));
        var galantis=Rewards(7268);
        Check.True(galantis.All(reward=>reward.Wallet is null&&reward.TemplateId!=1));
        Check.True(galantis.Any(reward=>reward.TemplateId==36&&reward.Count==2));
        return Task.CompletedTask;
    }    private static Task Cards()
    {
        string text=Definition("`[material expert job]` 1")+"[sub type]\n1\n[item category]\n`monster card`\n[/item category]\n[int data]\n0 61128\n[/int data]\n";
        var template=LocalPvfGiftItemTemplates.Parse(900102,false,text,Hash);
        VerifyCard(template);
        var grant=LocalGiftBoxRules.Grant(template,2,Now);
        Check.Equal(Now.AddDays(30).ToUnixTimeSeconds(),grant.Attributes.ExpiresAt!.Value);
        Check.True(template.AccountAfterFirstTrade);
        foreach(string altered in new[]{text.Replace("[sub type]\n1","[sub type]\n2"),text.Replace("[sub type]\n1\n",""),
            text.Replace("`monster card`","`monster card cannot bind`"),text.Replace("`monster card`","`monster card only upgrade material`"),
            text.Replace("`monster card`","`monster card` `extra`"),text.Replace("[minimum level]\n1","[minimum level]\n2"),
            text.Replace("`[all]`","`[swordman]`"),text.Replace("0 61128",""),text.Replace("0 61128","-1"),
            text.Replace("0 61128","2147483648"),text.Replace("0 61128","1 2 3"),text+"[int data]\n1\n[/int data]\n",
            text+"[action type]\n`[test]`\n",text+"[monster card id]\n1\n",text+"[card upgrade]\n1\n",
            text+"[attach type]\n`[trade limit]` 1\n",text+"[packagable]\n1\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(900102,false,altered,Hash));
        // Pinned cards must still use their exact existing resource contract.
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(10312955,false,text,Hash));
        return Task.CompletedTask;
    }
    private static void VerifyCard(LocalItemTemplate template)
    {
        Check.Equal((ushort)233,template.FirstBagSlot);Check.Equal((ushort)288,template.LastBagSlot);
        var grant=LocalGiftBoxRules.Grant(template,1,Now);
        Check.Equal((byte)0,grant.Attributes.EnchantUpgradeCount);
        Check.True(LocalItemRules.OrdinaryNew(new(Guid.NewGuid(),template,1,0,233,grant.Attributes,grant.Raw119,[])));
    }
    private static Task ActualCards()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalPvfGiftBoxCatalog(resources);
        uint[] ids=[3633,3634,3687,10159145,10159146];catalog.Prepare(ids);
        foreach(uint id in ids)
        {
            Check.True(catalog.Templates.TryGetValue(id,out var template),$"Card {id}: {catalog.UnavailableReasons.GetValueOrDefault(id)}");
            VerifyCard(template!);
        }
        catalog.Prepare([10313460,10313461]);
        foreach(uint id in new uint[]{10313460,10313461})
        {
            var box=catalog.Get(id)??throw new Exception($"Card book {id}: {catalog.UnavailableReasons.GetValueOrDefault(id)}");
            Check.True(box.RandomUse);Check.Equal(1,box.RandomPools.Length);
            var character=new LocalCharacter(1,0,"CARD",0,100,0,0,new CommerceIntegrationTests.Characters().Get(0)!.Stats,38,0,0,0,0,0,box.Template.ResourceHash);
            var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character,0);
            var grant=LocalGiftBoxRules.Grant(box.Template,1,Now);
            var source=new LocalItemAsset(Guid.NewGuid(),box.Template,1,0,65,grant.Attributes,grant.Raw119,[]);
            var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Items=[source]};
            ulong pick=0;
            foreach(var entry in box.RandomPools[0].Entries.Where(entry=>entry.Weight>0))
            {
                var plan=LocalGiftBoxRules.Plan(account,before,65,[],box,Now,random:_=>pick);
                LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets);
                var card=plan.Assets.Items.Single();Check.Equal(entry.Reward.TemplateId,card.Template.TemplateId);
                Check.Equal((ushort)233,card.Slot);Check.True(LocalItemRules.OrdinaryNew(card));
                Check.Equal((byte)0,card.Attributes.EnchantUpgradeCount);Check.True(card.Detail.IsEmpty);
                pick+=entry.Weight;
            }
        }
        return Task.CompletedTask;
    }
}
