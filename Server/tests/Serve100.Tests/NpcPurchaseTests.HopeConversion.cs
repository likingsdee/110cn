using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class NpcPurchaseTests
{
    private static Task HopeConversionExchange()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);
        catalog.Prepare();
        const uint npc=611,shop=100000000,book=10308623,pot=10308813,fragment=10308622;
        var buyer=TownRouteCatalogTests.Character(100,5936,5962,6045) with {Town=54,Area=1};
        var bookOffer=catalog.ResolveNpc(buyer,npc,shop,book).Purchase!;
        var potOffer=catalog.ResolveNpc(buyer,npc,shop,pot).Purchase!;
        var payment=bookOffer.Payments.Single();
        Check.Equal(fragment,payment.Template.TemplateId);
        Check.Equal(8u,payment.Count);
        Check.Equal(bookOffer.Product,potOffer.Payments.Single().Template);
        Check.Equal(1u,potOffer.Payments.Single().Count);
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[buyer],buyer);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,buyer.Id,0,[]);
        var material=new LocalItemAsset(Guid.NewGuid(),payment.Template,8,0,payment.Template.FirstBagSlot,
            new(0,0),new byte[119].ToImmutableArray(),[]);
        LocalAssetsSnapshot Buy(LocalAssetsSnapshot assets,uint item)
            =>LocalNpcPurchaseRules.Plan(account,assets,new(new(1,item,1,npc,shop),Now,0),catalog).Assets;
        Check.Throws<InvalidDataException>(()=>Buy(before with {Items=[material with {Count=7}]},book));
        Check.Throws<InvalidDataException>(()=>Buy(before with {Items=[material]},pot));
        var withBook=Buy(before with {Items=[material]},book);
        var purchased=withBook.Items.Single();
        Check.Equal(book,purchased.Template.TemplateId);
        Check.Equal(1u,purchased.Count);
        var withPot=Buy(withBook with {Items=[purchased with {InstanceId=Guid.NewGuid()}]},pot);
        var unopened=withPot.Items.Single();
        Check.Equal(pot,unopened.Template.TemplateId);
        catalog.PrepareGiftBoxes([pot]);
        var definition=catalog.FindGiftBox(pot)??throw new InvalidOperationException("Missing Operation Hope return pot");
        var opened=LocalGiftBoxRules.Open(account,withPot with {Items=[unopened with {InstanceId=Guid.NewGuid()}]},
            unopened.Slot,[],definition,Now);
        var returned=opened.Items.Single();
        Check.Equal(payment.Template,returned.Template);
        Check.Equal(8u,returned.Count);
        return Task.CompletedTask;
    }
}
