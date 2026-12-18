using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalAuctionItemTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Auction134 preserves enchant upgrade and native title pairs without hiding unknown bytes",()=>Run(EnchantDisplay));
        yield return("Auction134 preserves sockets and complete magic option triples",()=>Run(OptionDisplay));
        yield return("Equipment details preserve opened sockets and ordinary or platinum emblems",EquipmentEmblemDetailTests.Detail);
        yield return("Auction134 displays the old single platinum socket without a phantom second socket",EquipmentEmblemDetailTests.AuctionLegacyPlatinum);
        yield return("Auction accepts sealed equipment only while its actual seal is intact",()=>Run(SealedPermission));
        yield return("Auction finite trade opt-in starts only on new grants and advances on transfer",()=>Run(FiniteTrade));
        yield return("Auction finite timed items preserve deadline and spend counts only on purchase",()=>Run(FiniteTimedLifecycle));
        yield return("Auction native packed attribute preserves proven high bits instead of hiding reseal state",()=>Run(PackedAttribute));
        yield return("Auction rejects hidden core deadlines and conflicting visible amplification facts",()=>Run(CoreQualification));
        yield return("Auction selected sealed equipment cannot enter permissions or persisted escrow",()=>Run(SelectedEscrow));
        yield return("Auction daily tickets keep one reset across escrow sale return claim and retirement",()=>Run(DailyTicketLifecycle));
        yield return("Auction shared materials must be claimable and bound souls cannot be sold",()=>Run(SharedMaterials));
    }
    private static Task Run(Action action){action();return Task.CompletedTask;}
    private sealed class Templates(LocalItemTemplate template):ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==template.TemplateId?template:null;
    }
    private static void DailyTicketLifecycle()
    {
        var now=DateTimeOffset.UtcNow.AddDays(1);
        var template=LocalPlayerTradeTests.Stack with {TemplateId=10157012,PvfGiftItem=true,DailyDeletion=true};
        var grant=LocalGiftBoxRules.Grant(template,2,now);
        var row=LocalPlayerTradeTests.Item(2) with {Template=template,Attributes=grant.Attributes,Raw119=grant.Raw119};
        var policy=new Policy{Permission=new(template.TemplateId,template.ResourceHash,LocalMailAttachmentRule.Free,true,DailyDeletion:true)};
        long at=now.ToUnixTimeSeconds(),end=grant.Attributes.ExpiresAt!.Value;
        var seller=LocalPlayerTradeTests.Participant(1,"seller",25000,row);
        var buyer=LocalPlayerTradeTests.Participant(2,"buyer",10000);
        var list=LocalAuctionRules.List(seller.Account,seller.Assets!,new(0,0,row.Slot,template.TemplateId,2,100),policy,at);
        var listing=list.Character.Gameplay.Auction.Listings.Single();
        Check.Equal(end,listing.ExpiresAt);
        LocalAuctionRules.Validate(list.Character.Gameplay.Auction,1);
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.ValidatePlan(seller.Account,seller.Assets!,list,policy,end));
        seller=new(seller.Account with {Characters=[list.Character],Selected=list.Character},list.Assets);
        var plan=LocalAuctionRules.Purchase(buyer,seller,1,listing.Id,1,100,template.TemplateId,0,policy,at);
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.Purchase(buyer,seller,1,listing.Id,1,100,template.TemplateId,0,policy,end));
        var bought=plan.SenderNext.Character with {Gameplay=plan.SenderNext.Character.Gameplay.MaterializePendingAssets(Guid.NewGuid)};
        var account=buyer.Account with {Selected=bought,Characters=[bought]};
        var attachment=bought.Gameplay.Mailbox.Mails.Single().Attachments.Single();
        Check.True(LocalItemRules.Same(row with {Count=1,InstanceId=attachment.Asset.InstanceId},attachment.Asset));
        // Use the mailbox clock explicitly when testing the deadline boundary.
        var live=LocalMailboxRules.Claim(bought.Gameplay.Mailbox,[attachment.ClaimId],checked((uint)at));
        Check.Equal(end,live.Grants.Single().Attributes.ExpiresAt!.Value);
        var claim=LocalMailboxRules.ClaimIntoInventory(account,plan.SenderNext.Assets!,[attachment.ClaimId]);
        var claimed=bought with {Gameplay=bought.Gameplay with {Mailbox=claim.Claim.Mailbox}};
        var expired=LocalInventoryExpiryRules.Plan(account with {Selected=claimed,Characters=[claimed]},claim.Assets,new Templates(template),DateTimeOffset.FromUnixTimeSeconds(end));
        Check.True(expired.Items.IsEmpty&&expired.Receipts.Count==1);
        foreach(bool expiry in new[]{false,true})
        {
            var closed=LocalAuctionRules.CloseCharacter(plan.RecipientNext.Character,listing.Id,expiry,policy,expiry?end:at);
            var returned=closed.Gameplay.Mailbox.Mails.Last().Attachments.Single();
            Check.True(LocalItemRules.Same(row with {Count=1},returned.Asset));
            var discarded=LocalMailboxRules.Claim(closed.Gameplay.Mailbox,[returned.ClaimId],checked((uint)end));
            Check.True(discarded.Grants.IsEmpty&&LocalItemRules.Same(returned.Asset,discarded.Mailbox.ExpiredDiscards[returned.ClaimId].Source));
            Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Claim(discarded.Mailbox,[returned.ClaimId],checked((uint)end)));
        }
        var raw=row.Raw119.ToArray();BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)end-1));
        foreach(var bad in new[]{row with {Raw119=raw.ToImmutableArray()},row with {Attributes=row.Attributes with {ExpiresAt=null}},
            row with {Template=template with {RelativeLifetimeSeconds=86400}},row with {Template=template with {DailyDeletion=false}}})
            Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireTradable(bad,policy,at));
        policy.Permission=policy.Permission! with {DailyDeletion=false};
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireTradable(row,policy,at));
    }
    private static void SharedMaterials()
    {
        var crystal=LocalPlayerTradeTests.Item(10,367) with {Template=LocalPlayerTradeTests.Stack with {TemplateId=3037}};
        var seller=LocalPlayerTradeTests.Participant(1,"seller",100000,crystal);
        var policy=new Policy{Rule=LocalMailAttachmentRule.Free};
        var request=new LocalAuctionListRequest(0,0,367,3037,5,100);
        LocalAuctionRules.List(seller.Account,seller.Assets!,request,policy,100);
        foreach(var bad in new[]{request with {SourceList=36},request with {SourceSlot=358},request with {ItemId=3036}})
            Check.Throws<InvalidDataException>(()=>LocalAuctionRules.List(seller.Account,seller.Assets!,bad,policy,100));
        var opaque=crystal with {Attributes=crystal.Attributes with {QualitySeed=1}};
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireTradable(opaque,policy,100));
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireTradable(opaque with {Slot=121},policy,100));
        policy.Rule=LocalMailAttachmentRule.Account;
        var soul=crystal with {Template=crystal.Template with {TemplateId=10100115},Slot=369};
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireTradable(soul,policy,100));
    }
    private static LocalBagItemView View(byte[] raw,byte binding=0)=>new(9,110,1234,80,raw,true,Binding:binding);
    private static void EnchantDisplay()
    {
        var raw=new byte[119];BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14),234567);raw[18]=3;
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(97),12);BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(99),34);
        var display=LocalAuctionPackets.ItemDisplay(View(raw));
        Check.Equal(234567U,BinaryPrimitives.ReadUInt32LittleEndian(display.AsSpan(13)));Check.Equal((byte)3,display[65]);
        Check.Bytes(raw[97..101],display[70..74]);Check.Equal(134,display.Length);
        raw[23]=1;Check.Throws<ProtocolException>(()=>LocalAuctionPackets.ItemDisplay(View(raw)));
    }
    private static void OptionDisplay()
    {
        var raw=new byte[119];raw[60]=2;
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(61),123);BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(65),456);
        raw[71]=2;raw[72]=5;raw[73]=8;raw[75]=20;raw[76]=30;raw[78]=40;raw[79]=50;raw[81]=42;raw[82]=255;
        var display=LocalAuctionPackets.ItemDisplay(View(raw));
        Check.Bytes(raw[61..69],display[37..45]);Check.Bytes([5,20,40,8,30,50,0,0,0],display[45..54]);Check.Equal((byte)42,display[54]);
        raw[60]=3;Check.Throws<ProtocolException>(()=>LocalAuctionPackets.ItemDisplay(View(raw)));
    }
    private sealed class Policy:ILocalAuctionPolicy
    {
        public LocalMailAttachmentRule Rule=LocalMailAttachmentRule.Sealed;
        public LocalAuctionItemPermission? Permission;
        public LocalItemTemplate? Prepared;
        public LocalItemTemplate? TradeTemplate(uint id)=>Prepared?.TemplateId==id?Prepared:null;
        public long GoldAmount(uint id)=>0;
        public long GoldCarryLimit(byte level)=>int.MaxValue;
        public long ItemWeight(uint id)=>1;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id)=>new(id,new string('A',64),Rule);
        public LocalAuctionItemPermission? AuctionAttachment(uint id)=>Permission??new(id,new string('A',64),Rule);
    }
    private static void SealedPermission()
    {
        var template=new LocalItemTemplate(110,LocalItemKind.Equipment,9,64,14,1,100,1,ushort.MaxValue,new string('A',64))
            {WornSlotIsNative=true,InitialSealed=true,PvfGiftItem=true};
        var raw=new byte[119];raw[13]=1;
        var row=new LocalItemAsset(Guid.NewGuid(),template,1,0,9,new(1234,80,Binding:1),raw.ToImmutableArray(),[]);
        var policy=new Policy();LocalAuctionRules.RequireTradable(row,policy,100);
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireTradable(row with {Attributes=row.Attributes with {Binding=0},Raw119=raw.ToImmutableArray().SetItem(13,0)},policy,100));
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireTradable(row with {Attributes=row.Attributes with {Locked=true}},policy,100));
        policy.Rule=LocalMailAttachmentRule.Account;Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireTradable(row,policy,100));
    }
    private static void FiniteTrade()
    {
        string hash=new('A',64);
        var template=new LocalItemTemplate(110,LocalItemKind.Stackable,121,176,ushort.MaxValue,999,0,1,ushort.MaxValue,hash)
            {PvfGiftItem=true,AccountAfterFirstTrade=true,TradePolicy=new(1,true,hash),WeaponQualification=LocalWeaponQualification.None};
        var grant=LocalGiftBoxRules.Grant(template,2,DateTimeOffset.FromUnixTimeSeconds(100));
        Check.Equal(new LocalItemTradeState(0,1,true,hash),grant.Attributes.TradeState);
        var source=new LocalItemAsset(Guid.NewGuid(),template,2,0,121,grant.Attributes,grant.Raw119,[]);
        var policy=new Policy{Permission=new(110,hash,LocalMailAttachmentRule.Free,TradeLimit:1,AccountAfterTrade:true)};
        LocalAuctionRules.RequireTradable(source,policy,100);
        var moved=LocalAuctionItemRules.Transfer(source,policy,100);
        Check.Equal(1,moved.Attributes.TradeState!.Completed);Check.Equal(source.InstanceId,moved.InstanceId);
        Check.True(LocalItemRules.Bytes(source.Raw119,moved.Raw119));Check.Equal(source.Template,moved.Template);
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireTradable(moved,policy,100));
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireTradable(source with{Attributes=source.Attributes with{TradeState=null}},policy,100));
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireTradable(source with{Attributes=source.Attributes with{TradeState=source.Attributes.TradeState! with{ResourceHash=new string('B',64)}}},policy,100));
        policy.Permission=new(110,hash,LocalMailAttachmentRule.TradeLimit);
        var legacy=source with {Template=template with{TradePolicy=null,AccountAfterFirstTrade=false},Attributes=source.Attributes with{TradeState=null}};
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireTradable(legacy,policy,100));
        Check.True(LocalItemRules.SameBoxSourceTemplate(template with{TradePolicy=null},template),"Read-only source comparison retains old finite-trade items without granting them a new trade state");
    }
    private static void FiniteTimedLifecycle()
    {
        const long now=1770000000;string hash=new('A',64);
        foreach(bool relative in new[]{false,true})
        {
            var template=LocalPlayerTradeTests.Stack with {PvfGiftItem=true,AccountAfterFirstTrade=true,
                TradePolicy=new(1,true,hash),ResourceExpiration=relative?null:now+3600,RelativeLifetimeSeconds=relative?7200u:0};
            var grant=LocalGiftBoxRules.Grant(template,2,DateTimeOffset.FromUnixTimeSeconds(now));
            var source=LocalPlayerTradeTests.Item(2) with {Template=template,Attributes=grant.Attributes,Raw119=grant.Raw119};
            var policy=new Policy{Prepared=template,Permission=new(template.TemplateId,hash,LocalMailAttachmentRule.Free,true,1,true)};
            var seller=LocalPlayerTradeTests.Participant(1,"seller",25000,source);
            var buyer=LocalPlayerTradeTests.Participant(2,"buyer",10000);
            var plan=LocalAuctionRules.List(seller.Account,seller.Assets!,new(0,0,source.Slot,template.TemplateId,2,100),policy,now);
            var listing=plan.Character.Gameplay.Auction.Listings.Single();
            Check.Equal(grant.Attributes.ExpiresAt!.Value,listing.ExpiresAt);
            Check.Equal(0,listing.Item!.Attributes.TradeState!.Completed);LocalAuctionRules.Validate(plan.Character.Gameplay.Auction,1);
            seller=new(seller.Account with {Selected=plan.Character,Characters=[plan.Character]},plan.Assets);
            var cancelled=LocalAuctionRules.CloseCharacter(plan.Character,listing.Id,false,policy,now);
            Check.Equal(0,cancelled.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.Attributes.TradeState!.Completed);
            var purchase=LocalAuctionRules.Purchase(buyer,seller,1,listing.Id,1,100,template.TemplateId,0,policy,now);
            var received=purchase.SenderNext.Character.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset;
            Check.Equal(1,received.Attributes.TradeState!.Completed);Check.Equal(grant.Attributes.ExpiresAt,received.Attributes.ExpiresAt);
            Check.Equal(0,purchase.RecipientNext.Character.Gameplay.Auction.Listings.Single().Item!.Attributes.TradeState!.Completed);
            Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireTradable(received,policy,now));
            Check.Throws<InvalidDataException>(()=>LocalAuctionRules.Purchase(buyer,seller,1,listing.Id,1,100,template.TemplateId,0,policy,listing.ExpiresAt));
            var expired=LocalAuctionRules.CloseCharacter(plan.Character,listing.Id,true,policy,listing.ExpiresAt);
            Check.Equal(0,expired.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.Attributes.TradeState!.Completed);
            policy.Prepared=null;
            Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireTradable(source,policy,now));
        }
    }
    private static void PackedAttribute()
    {
        var raw=new byte[119];raw[10]=0xA7;raw[13]=1;
        var view=View(raw,1) with {Reinforcement=7};
        Check.Equal((byte)0xA7,LocalAuctionPackets.ItemDisplay(view)[6]);Check.Equal((byte)0xA7,raw[10]);
        var template=new LocalItemTemplate(110,LocalItemKind.Equipment,9,64,14,1,100,1,ushort.MaxValue,new string('A',64))
            {WornSlotIsNative=true,InitialSealed=true,PvfGiftItem=true};
        var row=new LocalItemAsset(Guid.NewGuid(),template,1,0,9,new(1234,80,Reinforcement:7,Binding:1),raw.ToImmutableArray(),[]);
        LocalAuctionRules.RequireTradable(row,new Policy(),100);
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireTradable(row with{Attributes=row.Attributes with{Reinforcement=8}},new Policy(),100));
    }
    private static void CoreQualification()
    {
        var template=new LocalItemTemplate(110,LocalItemKind.Equipment,9,64,14,1,100,1,ushort.MaxValue,new string('A',64))
            {WornSlotIsNative=true,InitialSealed=true,PvfGiftItem=true};
        var raw=new byte[119];raw[13]=1;BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),50);
        var row=new LocalItemAsset(Guid.NewGuid(),template,1,0,9,new(1234,80,Binding:1),raw.ToImmutableArray(),[]);
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireTradable(row,new Policy(),100));
        raw[56]=0;raw[19]=2;raw[20]=9;row=row with {Raw119=raw.ToImmutableArray()};
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireTradable(row,new Policy(),100));
        row=row with {Attributes=row.Attributes with {AmplificationType=2,AmplificationValue=9}};
        LocalAuctionRules.RequireTradable(row,new Policy(),100);
    }
    private static void SelectedEscrow()
    {
        string hash=new('A',64);
        var template=new LocalItemTemplate(110,LocalItemKind.Equipment,9,64,14,1,100,100,ushort.MaxValue,hash)
            {WornSlotIsNative=true,InitialSealed=true,PvfGiftItem=true};
        var raw=new byte[119];raw[13]=1;
        var row=new LocalItemAsset(Guid.NewGuid(),template,1,0,9,new(1234,80,Binding:1),raw.ToImmutableArray(),[]);
        var policy=new Policy();
        Check.True(LocalItemRules.OrdinaryNew(row));
        LocalAuctionRules.RequireTradable(row,policy,100);
        var listing=new LocalAuctionListing((1L<<32)|1,0,row,110,1,10,0,100,200);
        var state=new LocalAuctionState(2,[listing]);
        LocalAuctionRules.Validate(state,1);
        var selected=LocalEquipmentSelectionCore.WithState(row,new(1,42,105,0,hash));
        LocalItemRules.Validate(selected,new(Guid.Empty,0,1,0,[]),pending:true);
        Check.True(!LocalItemRules.OrdinaryNew(selected));
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireTradable(selected,policy,100));
        Check.Throws<InvalidDataException>(()=>LocalAuctionItemRules.Transfer(selected,policy,100));
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.Validate(state with {Listings=[listing with {Item=selected}]},1));
        Check.Equal(row.InstanceId,selected.InstanceId);Check.True(LocalItemRules.Bytes(row.Raw119,selected.Raw119));
    }
}
