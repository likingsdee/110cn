using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static Task PrivateWardrobe()
    {
        using var provider=new PvfResourceProvider(Environment.GetEnvironmentVariable("PRIVATE110_WARDROBE_PVF")!,
            Path.GetFullPath("Server/Data/Client110Profile.json"),budgetPolicy:ResourceBudgetPolicy.Client110);
        var script=provider.ReadCommerceText("etc/(r)cerashop.etc");
        var rows=Regex.Matches(script,@"(\d+)\s+(499920\d{3})\s+0\s+0\s+(\d+)\s+\x60\x60\s+[12]\s+0\s+-1\s+-1\s+(\d+)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(4)).Select(m=>(
                sku:uint.Parse(m.Groups[1].Value),id:uint.Parse(m.Groups[2].Value),
                price:uint.Parse(m.Groups[3].Value),job:byte.Parse(m.Groups[4].Value))).ToArray();
        Check.True(rows.Length==953 && rows.Select(r=>r.sku).Distinct().Count()==rows.Length
            && rows.Select(r=>r.id).Distinct().Count()==rows.Length,$"Wardrobe rows: {rows.Length}");
        var commerce=new LocalCommerceCatalog(provider);
        commerce.Prepare();
        var items=new LocalPvfItemTemplates(provider);
        var ids=rows.Select(r=>r.id).ToHashSet();
        Check.True(ids.IsSubsetOf(commerce.TemplateIds));
        items.Prepare(ids);
        items.RegisterGiftTemplates(commerce.Client110CashTemplates.Where(t=>items.Get(t.TemplateId) is null));
        const uint newYear = 499920835;
        Check.True(commerce.EnsureGiftBox(rows[0].id) is not null);
        commerce.PrepareGiftBoxes(commerce.TemplateIds,items);
        Check.True(commerce.EnsureGiftBox(newYear) is not null, commerce.GiftBoxUnavailableReasons.GetValueOrDefault(newYear) ?? "Warm wardrobe open did not resolve a definition");
        var (account,assets)=GiftState();
        var errors=new List<string>();
        int opened=0;
        foreach(var (sku,id,price,job) in rows)
        {
            try
            {
                var box=commerce.FindGiftBox(id)??throw new InvalidDataException("Missing box");
                Check.True(box.SelectionCount==0&&!box.Categories.IsEmpty);
                var offer=commerce.ResolveCash(account.Selected!,sku);
                Check.True(offer.TemplateId==id && offer.Count==1 && offer.Cera==price && price>0
                    && offer.FestivalBonus is null && offer.BonusItems.IsEmpty);
                var source=items.Get(id)!;
                Check.True(LocalItemRules.SameBoxSourceTemplate(source,box.Template),"Inconsistent cash and gift sources");
                byte buyerJob=job==255?Enumerable.Range(0,17).Select(k=>(byte)k).First(k=>LocalItemRules.PermitsJob(source,k)):job;
                var actor=account.Selected! with {Job=buyerJob,Level=110};
                var buyer=account with {Selected=actor,Characters=[actor],Cera=price};
                var wallet=assets with {Items=[],Cera=price};
                LocalCashBuySelection request=new(sku,0,255,0);
                var paid=LocalCashCartRules.Plan(buyer,wallet,[request],GiftNow,commerce,items,null);
                Check.Equal(0L,paid.Assets.Cera);
                var acquired=paid.Assets.Items.Single() with {InstanceId=Guid.NewGuid()};
                Check.True(acquired.Template.TemplateId==id && acquired.Count==1 && acquired.Template.ResourceExpiration is null);
                var next=buyer with {Selected=paid.Character,Characters=[paid.Character],Cera=0};
                foreach(var c in box.Categories)
                {
                    if(c.UnavailableReason is {} reason)throw new InvalidDataException(reason);
                    var bad=c.Rewards.FirstOrDefault(r=>r.Count!=1 || r.SpecialProduct is not
                        {Template.Kind:LocalSpecialItemKind.Avatar,ResourcePeriod:0} || r.UnavailableReason is not null);
                    if(bad is not null)throw new InvalidDataException($"{bad.TemplateId}: {bad.UnavailableReason??"Not permanent clothing"}");
                    var attrs=c.Rewards.Select(r=>new LocalGiftBoxAttributeSelection(r.TemplateId,
                        r.SpecialProduct!.Abilities.First(x=>(x.Value&r.SpecialProduct.Template.UsableJobs)!=0).Key)).ToImmutableArray();
                    var openedBox=LocalGiftBoxRules.Plan(next,paid.Assets with {Items=[acquired]},acquired.Slot,
                        c.Rewards.Select(r=>new LocalGiftBoxSelection(r.TemplateId,0)).ToImmutableArray(),
                        box,GiftNow,c.Index,c.SubIndex,attrs);
                    var granted=openedBox.Character.Gameplay.SpecialAssets.Items;
                    Check.True(openedBox.Assets.Items.IsEmpty && !c.Rewards.IsEmpty && granted.All(x=>x.Avatar is not null)
                        && granted.Select(x=>x.Template.TemplateId).Order().SequenceEqual(c.Rewards.Select(r=>r.TemplateId).Order()));
                    opened++;
                }
                if(sku==110117)
                {
                    Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(buyer with {Cera=price-1},wallet with {Cera=price-1},
                        [request],GiftNow,commerce,items,null));
                    var wrongJob=actor with {Job=1};
                    Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(
                        buyer with {Selected=wrongJob,Characters=[wrongJob]},wallet,[request],GiftNow,commerce,items,null));
                    Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(next,paid.Assets with {Items=[acquired]},
                        acquired.Slot,[new(42,0)],box,GiftNow));
                }
            }
            catch(Exception e) {errors.Add($"{id} / {sku}: {(errors.Count==0?e.ToString():e.Message)}");}
        }
        Console.WriteLine($"Wardrobe {rows.Length} offers, {opened} selections, {errors.Count} failures");
        Check.True(errors.Count==0,string.Join(" | ",errors.Take(10)));
        Check.Equal(3143,opened);
        return Task.CompletedTask;
    }
}
