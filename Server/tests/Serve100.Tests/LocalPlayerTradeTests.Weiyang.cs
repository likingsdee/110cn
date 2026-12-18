using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalPlayerTradeTests
{
    internal static LocalItemAsset WeiyangItem(int kind=0,ushort slot=0)
    {
        var template=new LocalItemTemplate((uint)(400410174+kind),kind==2?LocalItemKind.WeiyangCompass:LocalItemKind.WeiyangOdd,
            (ushort)(kind==1?100:0),(ushort)(kind==1?199:99),ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64))
        {WeaponQualification=LocalWeaponQualification.None,Weiyang=kind switch
        {0=>new(0,4,"[sealing]"),1=>new(1,2,"[trade]",MountingMask:2),_=>new(0,2,"",1,201,true)}};
        var attrs=kind==2?new LocalItemAttributes(0,0){WeiyangCompass=new(146,173,175,NormalMonsterCount:22,Native10:10)}
            :new LocalItemAttributes(1,0,Binding:kind==0?(byte)1:(byte)0){WeiyangOdd=kind==0
                ?new(new(6,30,0),new(32,-4,0),new(6,30,0),new(32,-4,0)):new(new(6,50,1),null,null,null)};
        return new(Guid.NewGuid(),template,1,(byte)(kind==2?48:47),(ushort)(kind==1?slot+100:slot),attrs,
            ImmutableArray.Create(new byte[119]).SetItem(13,attrs.Binding),[]);
    }
    internal sealed class WeiyangPolicy(params LocalItemAsset[] items):ILocalPlayerMailPolicy
    {
        public LocalItemTemplate? WeiyangTradeTemplate(uint id)=>items.Select(i=>i.Template).FirstOrDefault(t=>t.TemplateId==id);
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id)=>id==110?new(id,new('A',64),LocalMailAttachmentRule.Free):null;
        public long GoldCarryLimit(byte level)=>10000000;
        public long ItemWeight(uint id)=>1;
    }
    private static void WeiyangTransfer()
    {
        foreach(int kind in new[]{0,1,2})
        {
            var row=WeiyangItem(kind);var policy=new WeiyangPolicy(row);
            var source=Participant(1,"cloud:1",10000,row);var target=Participant(2,"cloud:2",0,WeiyangItem(kind,1));
            LocalPlayerTradeRules.RequireOffer(row,1,policy,1770000000);
            var proof=new LocalPlayerTradeProof(Guid.NewGuid(),[new(3,row,1)],[],0,0,1770000000);
            var plan=LocalPlayerTradeRules.Plan(source,target,proof,policy);proof.Validate(plan,policy);
            var received=plan.RecipientNext.Assets!.Items.Single(r=>r.InstanceId==row.InstanceId);
            Check.Equal(row.Location,received.Location);Check.Equal(row.Slot,received.Slot);
            Check.Equal(row.Attributes.WeiyangOdd,received.Attributes.WeiyangOdd);
            Check.Equal(row.Attributes.WeiyangCompass,received.Attributes.WeiyangCompass);
            Check.True(plan.SenderNext.Assets!.Items.IsEmpty);
            if(kind==2)Check.True(LocalPlayerTradeRules.OfferRejection(received,1,policy,1770000000) is not null);
            else Check.True(LocalItemRules.Same(row,received));
            var restored=LocalPlayerTradeRules.MaterializeReceipts(target.Account.Selected!,plan.RecipientNext.Character,plan.RecipientNext.Assets);
            Check.Equal(row.InstanceId,restored.Gameplay.PlayerTradeReceipts.Single().Value.Destinations.Single().InstanceId);
            foreach(var denied in new[]{row with {Attributes=row.Attributes with {Locked=true}},row with {Count=2},
                row with {Template=row.Template with {ResourceHash=new('B',64)}}})
                Check.True(LocalPlayerTradeRules.OfferRejection(denied,1,policy,1770000000) is not null);
            var full=Enumerable.Range(0,100).Select(n=>WeiyangItem(kind,(ushort)n)).ToArray();
            Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.Plan(source,Participant(2,"cloud:2",0,full),proof,policy));
        }
        var sealedJade=WeiyangItem();
        Check.True(LocalPlayerTradeRules.OfferRejection(sealedJade with {Attributes=sealedJade.Attributes with {Binding=0},Raw119=sealedJade.Raw119.SetItem(13,0)},1,new WeiyangPolicy(sealedJade),1770000000) is not null);
        Check.True(LocalPlayerTradeRules.OfferRejection(sealedJade with {Slot=200},1,new WeiyangPolicy(sealedJade),1770000000) is not null);
    }
    private static void ActualWeiyangTrade()
    {
        string pvf=Environment.GetEnvironmentVariable("SERVE100_SELECTION_PVF_PATH")??Path.Combine(Program.Root,"Data","Pvf","Script.pvf");
        using var resources=new PvfResourceProvider(pvf,Path.Combine(Path.GetDirectoryName(pvf)!,"Client100Profile.json"));
        var odd=new LocalWeiyangOddCatalog(resources);var dungeons=new LocalWeiyangDungeonCatalog(resources);
        var templates=new LocalWeiyangAssetCatalog(resources,odd,dungeons);templates.Prepare();
        var policy=new LocalPlayerMailPolicy(resources,new LocalPvfItemTemplates(resources),templates);
        policy.Prepare([]);
        var actual=templates.Get(400410174)!;Check.Equal("623219503BD2C000C5F0BE78E2089F6C4532DDF7153CC05E3B4EA3B96952F720",actual.ResourceHash);
        var row=WeiyangItem() with {Template=actual};LocalPlayerTradeRules.RequireOffer(row,1,policy,1770000000);
        var compass=dungeons.Compasses.Select(c=>templates.Get(c.ItemId)!).First(t=>t.Weiyang is {AttachType:"",AccountAfterFirstTrade:true});
        var ticket=WeiyangItem(2) with {Template=compass};LocalPlayerTradeRules.RequireOffer(ticket,1,policy,1770000000);
        var plan=LocalPlayerTradeRules.Plan(Participant(1,"cloud:1",0,ticket),Participant(2,"cloud:2",0),new(Guid.NewGuid(),[new(3,ticket,1)],[],0,0,1770000000),policy);
        var received=plan.RecipientNext.Assets!.Items.Single();Check.Equal(1,received.Attributes.TradeState!.Completed);
        Check.True(LocalPlayerTradeRules.OfferRejection(received,1,policy,1770000000) is not null);
        var bound=templates.Get(dungeons.Compasses.First(c=>templates.Get(c.ItemId)!.Weiyang!.AttachType=="[account]").ItemId)!;
        Check.True(LocalPlayerTradeRules.OfferRejection(ticket with {Template=bound},1,policy,1770000000) is not null);
    }
}
