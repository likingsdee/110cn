using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static Task PrivateFeedingShop()
    {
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
            uint[] products=[490714114,..Enumerable.Range(1,25).Select(i=>499921000u+(uint)i)];
            items.Prepare(products);
            items.RegisterGiftTemplates(commerce.Client110CashTemplates.Where(t=>items.Get(t.TemplateId) is null));
            commerce.PrepareGiftBoxes(products,items);
            var (account,wallet)=GiftState();
            wallet=wallet with {Items=[]};
            foreach(var (sku,count) in new (uint,int)[]{(1000383,1),(1000384,10)})
            {
                int cost=count*200;
                var line=new LocalCashBuySelection(sku,0,255,255){MileagePage=true};
                LocalMileageWallet points=new(cost);
                var paid=LocalCashCartRules.Plan(account with {Mileage=points},wallet with {Mileage=points},
                    [line],GiftNow,commerce,items,null);
                Check.True(paid.Assets.Mileage.Balance==0 && paid.Assets.Cera==wallet.Cera
                    && paid.Assets.Items.All(i=>i.Template.TemplateId==490714114) && paid.Assets.Items.Sum(i=>(long)i.Count)==count);
                Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(account with {Mileage=new(cost-1)},
                    wallet with {Mileage=new(cost-1)},[line],GiftNow,commerce,items,null));
                Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(account,wallet,
                    [line with {MileagePage=false}],GiftNow,commerce,items,null));
            }
            var growth=new Client110GrowthCatalog(provider);
            byte[] jobs=[0,11,7,1,2,5,8,3,4,14,6,12,13,15,9,10,16];
            int selections=0;
            for(uint index=1;index<=25;index++)
            {
                uint sku=961000+index,id=499921000+index;
                bool skin=index==25, clone=index==1 || skin;
                int price=clone?2980:980, width=clone?6:1;
                int jobCount=index<=6 || skin?17:16;
                var box=commerce.FindGiftBox(id)??throw new InvalidDataException($"Missing avatar box {id}");
                Check.Equal(jobCount*width,box.Categories.Length);
                Check.Equal(index is 4 or 7 or 8 or 17 or 20?1:0,box.SelectionCount);
                foreach(var category in box.Categories)
                {
                    Check.True(category.Index<jobCount && category.SubIndex<width);
                    byte job=jobs[category.Index];
                    var character=account.Selected! with {Job=job,Level=110};
                    var buyer=account with {Selected=character,Characters=[character],Cera=price};
                    var paid=LocalCashCartRules.Plan(buyer,wallet with {Cera=price},[new(sku,0,255,0)],GiftNow,commerce,items,null);
                    var source=paid.Assets.Items.Single() with {InstanceId=Guid.NewGuid()};
                    Check.True(paid.Assets.Cera==0 && source.Template.TemplateId==id && source.Count==1 && category.SubIndex<width);
                    if(category.UnavailableReason is {} reason)throw new InvalidDataException(reason);
                    var next=buyer with {Cera=0,Mileage=paid.Assets.Mileage,Selected=paid.Character,Characters=[paid.Character]};
                    var bag=paid.Assets with {Items=[source]};
                    Check.True(!category.Rewards.IsEmpty && (box.SelectionCount==1 || category.Rewards.Length==1));
                    foreach(var reward in category.Rewards)
                    {
                        Check.True(reward.SpecialProduct is {Template.Kind:LocalSpecialItemKind.Avatar,ResourcePeriod:0} productSlot
                            && productSlot.Template.WornSlot==(skin?8:10)
                            && reward.Count==1,reward.UnavailableReason??$"Not a permanent avatar {reward.TemplateId}");
                        if(skin)
                            Check.Equal(reward.TemplateId,growth.ResolveSkinCloneTarget(job,reward.TemplateId,0,0,category.SubIndex)!.TemplateId);
                        else if(clone)
                            Check.Equal(reward.TemplateId,growth.ResolveWeaponCloneTarget(job,reward.TemplateId,0,0,category.SubIndex)!.TemplateId);
                        var product=reward.SpecialProduct!;
                        var ability=product.Abilities.First(x=>(x.Value&product.Template.UsableJobs)!=0).Key;
                        var opened=LocalGiftBoxRules.Plan(next,bag,source.Slot,[new(reward.TemplateId,0)],box,GiftNow,
                            category.Index,category.SubIndex,[new(reward.TemplateId,ability)]);
                        Check.True(opened.Assets.Items.IsEmpty &&
                            opened.Character.Gameplay.SpecialAssets.Items.Single().Template.TemplateId==reward.TemplateId);
                        selections++;
                    }
                    if(category.Rewards.Length>1)
                        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(next,bag,source.Slot,
                            [new(category.Rewards[0].TemplateId,0),new(category.Rewards[1].TemplateId,0)],
                            box,GiftNow,category.Index,category.SubIndex));
                    if(skin && category.Index==0 && category.SubIndex==0)
                        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(buyer with {Cera=price-1},
                            wallet with {Cera=price-1},[new(sku,0,255,0)],GiftNow,commerce,items,null));
                    if(category.Index==0 && category.SubIndex==0)
                        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(next,bag,source.Slot,
                            [new(box.Categories[1].Rewards[0].TemplateId,0)],box,GiftNow,0,0));
                }
            }
            Check.Equal(658+17*6,selections);
            return Task.CompletedTask;
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableAllItemExpirations=allExpiry;
            LocalFixedExpirationPolicy.DisableFixedExpirations=fixedExpiry;
        }
    }
}
