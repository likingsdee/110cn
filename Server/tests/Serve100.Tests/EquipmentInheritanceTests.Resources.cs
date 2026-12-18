using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
namespace Serve100.Tests;
internal static partial class EquipmentInheritanceTests
{
    internal static async Task ActualResources()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var items=new LocalPvfItemTemplates(provider);var mythology=new LocalOculusBossEquipmentCatalog(provider,items);mythology.Prepare();
        var commerce=new LocalCommerceCatalog(provider);commerce.Prepare();
        var emblems=new LocalEmblemSocketCatalog(provider);
        const uint coatSource=100050882,coatTarget=100050891;
        var catalog=new LocalEquipmentCraftCatalog(provider,commerce){InheritanceEmblems=emblems};
        catalog.Prepare([100390336,100390337,490709547,coatSource,coatTarget]);items.Prepare(catalog.TemplateIds);
        var sourceDef=catalog.FindEquipment(100390336)!;var targetDef=catalog.FindEquipment(100390337)!;
        var quote=catalog.QuoteInheritance(sourceDef,targetDef);Check.Equal(0L,quote.Gold);Check.Equal(10312876u,quote.MaterialId);Check.Equal(50u,quote.MaterialCount);
        foreach(var invalid in new[]{sourceDef with {MinimumLevel=95},sourceDef with {Rarity=2},sourceDef with {InheritanceCategory=null}})
            Check.Throws<InvalidDataException>(()=>catalog.QuoteInheritance(invalid,targetDef));
        var voucher=catalog.FindPortableDevice(490709547)!;Check.Equal(LocalEquipmentCraftMethod.Inheritance,voucher.Method);
        Check.Equal(100,voucher.MinimumTargetLevel);Check.Equal(100,voucher.MaximumTargetLevel);
        var ticket=items.Get(490709547)!;Check.True(ticket.PvfGiftItem);Check.Equal(voucher.ResourceHash,ticket.ResourceHash);
        Check.True(ticket.ResourceExpiration>DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var airship=TownRouteCatalogTests.Character(100,12173,12196) with {Town=78,Area=0,X=1231,Y=349};
        var command=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Inheritance,0,10,100390337,SourceSlot:9){MaterialTemplateId=100390336,PortableTemplateId=490709547};
        catalog.RequireAccess(airship,command);Check.Throws<InvalidDataException>(()=>catalog.RequireAccess(airship,command with {PortableTemplateId=490709546}));Check.Throws<InvalidDataException>(()=>catalog.RequireAccess(airship,command with {PortableTemplateId=-1}));
        LocalCharacter? npcCharacter=null;
        for(ushort town=0;town<100&&npcCharacter is null;town++)for(byte area=0;area<20;area++)
        {
            var candidate=airship with {Town=town,Area=area};
            try{commerce.RequireCraft(candidate,LocalEquipmentCraftMethod.Inheritance,13);npcCharacter=candidate;break;}catch(InvalidDataException){}
        }
        Check.True(npcCharacter is not null,"Actual Rothon inheritance role must be present in a valid town scene");
        await using var f=await EquipmentCraftTests.Seed("actual-inheritance");
        var source=mythology.WithMythology(items.Get(100390336)!);var target=mythology.WithMythology(items.Get(100390337)!);
        var sourceState=mythology.CreateMythology(source,_=>0)!;var targetState=mythology.CreateMythology(target,b=>b-1)!;
        Check.True(sourceState is not null&&targetState is not null);
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[
            new(source,1,new(123456,source.MaximumDurability){Mythology=sourceState},LocalMythologyRules.Raw(sourceState!)),
            new(target,1,new(765432,target.MaximumDurability){Mythology=targetState},LocalMythologyRules.Raw(targetState!)),
            LocalGiftBoxRules.Grant(ticket,2,DateTimeOffset.UtcNow),LocalGiftBoxRules.Grant(items.Get(10312876)!,100,DateTimeOffset.UtcNow)],new());
        using(var w=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        var before=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(r=>r.Template.TemplateId==100390336
            ?LocalEquipmentCraftRules.WithAttributes(r,r.Attributes with {Reinforcement=12}):r));
        command=command with {SourceSlot=Item(before,100390336).Slot,Slot=Item(before,100390337).Slot};
        foreach(bool portable in new[]{false,true})
        {
            var account=portable?f.Account:f.Account with {Selected=f.Account.Selected! with {Town=npcCharacter!.Town,Area=npcCharacter.Area}};
            var plan=LocalEquipmentCraftRules.Plan(account,before,command with {PortableTemplateId=portable?490709547:-1},catalog,items,0);
            LocalEquipmentCraftRules.ValidateTransition(account,before,account.Selected!,plan.Assets,catalog,items);
            Check.Bytes(sourceState!.Bytes(),Item(plan.Assets,100390336).Attributes.Mythology!.Bytes());
            Check.Bytes(targetState!.Bytes(),Item(plan.Assets,100390337).Attributes.Mythology!.Bytes());
            Check.Equal((byte)0,Item(plan.Assets,100390336).Attributes.Reinforcement);Check.Equal((byte)12,Item(plan.Assets,100390337).Attributes.Reinforcement);
            Check.True(Item(plan.Assets,100390337).Attributes.Inherited);Check.Equal(765432u,Item(plan.Assets,100390337).Attributes.QualitySeed);
            Check.Equal(portable?100u:50u,Item(plan.Assets,10312876).Count);Check.Equal(portable?1u:2u,Item(plan.Assets,490709547).Count);
        }
        var first=items.Get(coatSource)!;var second=items.Get(coatTarget)!;
        const uint emblem=2520000;
        var indices=provider.ReadCommerceIndex("stackable").Entries;
        LocalItemTemplate Material(uint id)=>LocalPvfGiftItemTemplates.Parse(id,false,provider.ReadCommerceText(indices[id]),provider.Probe(indices[id]).Sha256);
        var device=Material(LocalEquipmentSocketRules.MaterialTemplate);var gem=Material(emblem);
        var socketGrants=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[
            new(first,1,new(123456,first.MaximumDurability)),new(second,1,new(765432,second.MaximumDurability)),
            new(device,1,new(0,0)),new(gem,1,new(0,0))],new());
        using(var w=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,socketGrants,default))
        {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        var socketAssets=f.Assets;
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        ushort from=Item(socketAssets,coatSource).Slot;
        var opened=LocalEquipmentSocketRules.Plan(f.Account,socketAssets,new(1,from,0,Item(socketAssets,device.TemplateId).Slot),emblems,now);
        var embedded=LocalEquipmentEmblemRules.Plan(f.Account,opened.Assets,new(2,from,0,[new(Item(socketAssets,emblem).Slot,0,0)]),emblems,now);
        var socketCommand=command with {SourceSlot=from,Slot=Item(socketAssets,coatTarget).Slot,MaterialTemplateId=coatSource,TemplateId=coatTarget};
        var socketPlan=LocalEquipmentCraftRules.Plan(f.Account,embedded.Assets,socketCommand,catalog,items,0);
        Check.Bytes(Convert.FromHexString("02C0732600FFFFFFFF"),SocketBytes(Item(socketPlan.Assets,coatTarget)));
        Check.Bytes(new byte[9],SocketBytes(Item(socketPlan.Assets,coatSource)));
        LocalEquipmentCraftRules.ValidateTransition(f.Account,embedded.Assets,f.Account.Selected!,socketPlan.Assets,catalog,items);
    }
}
