using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class WeiyangMailTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Weiyang system mail retains complete odd instances and claims into separate native bag ranges",Rules);
        yield return ("Weiyang system mail rejects incomplete odd compass opaque and player mail grants",Rejected);
        yield return ("Weiyang mailbox previews include native odd type value tail without altering ordinary mail",Projection);
        yield return ("Weiyang mail transfer receipts cannot equip jade or alter unrelated native inventory",TransferGuards);
        yield return ("110CN same-account Weiyang mail (odd and compass) validates restore and recipient claim",SameAccountWeiyangPlayerMailAndClaim);
        yield return ("110CN auction non-zero-slot Weiyang odd and compass deliver valid escrow mail and 16B display",AuctionWeiyangNonZeroSlotAndDisplay110);
    }

    private static LocalItemAsset Odd(bool jade=false)=>new(Guid.Empty,
        new(jade?102U:101U,LocalItemKind.WeiyangOdd,jade?(ushort)100:(ushort)0,jade?(ushort)199:(ushort)99,
            ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64))
        {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(jade?1:0,2,"[sealing]",MountingMask:jade?(byte)2:(byte)1)},
        1,47,jade?(ushort)100:(ushort)0,new(1,0,Binding:1)
        {WeiyangOdd=new(new(6,jade?250:-30,jade?(byte)1:(byte)0),null,null,null)},ImmutableArray.Create(new byte[119]).SetItem(13,1),[]);
    private static LocalAssetGrant Grant(LocalItemAsset row)=>new(row.Template,row.Count,row.Attributes,row.Raw119,row.Detail);
    private static LocalSystemMailDraft Draft(params LocalItemAsset[] rows)=>new("system","odd","odd",17,rows.Select(Grant).ToImmutableArray());
    internal static LocalSystemMailDraft TwoOddDraft()=>Draft(Odd(),Odd(true));
    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) State(LocalMailboxState mailbox)
    {
        var owner=Guid.NewGuid();var character=new LocalCharacter(1,0,"WeiyangMail",0,100,0,0,
            new(ImmutableDictionary<string,long>.Empty),125,0,500,330,0,0,new('C',64))
            {Gameplay=LocalGameplayProfile.Empty with {Mailbox=mailbox}};
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        return(account,new(owner,1,1,0,[]));
    }
    private static Task Rules()
    {
        var delivered=LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"two-odd",Draft(Odd(),Odd(true)),1);
        Check.True(delivered.Created);Check.Equal(2,delivered.Next.Mails.Single().Attachments.Length);
        var mail=delivered.Next.Mails.Single();
        var committed=delivered.Next with {Mails=[mail with {Attachments=mail.Attachments.Select(a=>a with
            {Asset=a.Asset with {InstanceId=Guid.NewGuid()}}).ToImmutableArray()}]};
        var state=State(committed);var ids=committed.Mails.Single().Attachments.Select(a=>a.ClaimId).ToImmutableArray();
        var claimed=LocalMailboxRules.ClaimIntoInventory(state.Account,state.Assets,ids);
        Check.Equal(17U,claimed.Assets.Gold);Check.Equal(2,claimed.Assets.Items.Length);
        foreach(var source in committed.Mails.Single().Attachments)
        {
            var row=claimed.Assets.Items.Single(a=>a.InstanceId==source.Asset.InstanceId);
            Check.True(LocalItemRules.Same(source.Asset,row));Check.Equal((byte)47,row.Location);
            Check.Equal(row.Template.Weiyang!.NativeSubType==0?(ushort)0:(ushort)100,row.Slot);
        }
        var next=state.Account.Selected! with {Gameplay=state.Account.Selected.Gameplay with {Mailbox=claimed.Claim.Mailbox}};
        LocalAssetsRules.ValidateGameplayPlan(state.Account,state.Assets,next,claimed.Assets);
        Check.True(claimed.Claim.Mailbox.Mails.Single().FullyClaimed);
        Check.Equal(2,claimed.Claim.Mailbox.ClaimTransfers.Count);
        var roundTrip=JsonSerializer.Deserialize<LocalMailboxState>(JsonSerializer.Serialize(claimed.Claim.Mailbox))!;
        LocalMailboxRules.Validate(roundTrip);
        Check.True(!LocalMailboxRules.Deliver(1,roundTrip,"two-odd",Draft(Odd(),Odd(true)),1).Created);
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ClaimIntoInventory(state.Account with {Selected=next},claimed.Assets,ids));
        var full=state.Assets with {Items=Enumerable.Range(0,100).Select(n=>Odd() with {InstanceId=Guid.NewGuid(),Slot=(ushort)n}).ToImmutableArray()};
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ClaimIntoInventory(state.Account,full,[ids[0]]));
        Check.True(!state.Account.Selected.Gameplay.Mailbox.Mails.Single().Attachments[0].Claimed);
        return Task.CompletedTask;
    }
    private static Task Rejected()
    {
        var odd=Odd();var compass=odd with {Template=odd.Template with {Kind=LocalItemKind.WeiyangCompass,Weiyang=new(0,2,"",1,201)},
            Attributes=new(0,0){WeiyangCompass=new(0,0,0,0,0,0,0,0,0,0,0,0)},Location=48};
        foreach(var row in new[]{compass,odd with {Attributes=odd.Attributes with {WeiyangOdd=null}},
            odd with {Raw119=odd.Raw119.SetItem(80,1)},odd with {Count=2},odd with {Attributes=odd.Attributes with {Locked=true}},
            odd with {Template=odd.Template with {Weiyang=null}},odd with {Attributes=odd.Attributes with {TitleEnchant=new(1,1,new('B',64))}}})
            Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"invalid",Draft(row),1));
        var result=LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"valid",Draft(odd),1);
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Deliver(1,result.Next,"valid",Draft(Odd(true)),1));
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"default-raw",Draft(odd) with
            {Attachments=[Grant(odd) with {Raw119=default}]},1));
        var state=State(LocalMailboxState.Empty);var sender=state.Account.Selected!;
        var recipient=sender with {Id=2,Name="Receiver"};var account=state.Account with {Characters=[sender,recipient]};
        var assets=state.Assets with {Gold=10000,Items=[odd with {InstanceId=Guid.NewGuid()}]};
        foreach(byte space in new byte[]{0,47})
            Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,assets,
                new(1,recipient.Name,0,[new(space,0,odd.Template.TemplateId,1)],"mail"),new MailPolicy(),1,Guid.NewGuid()));
        return Task.CompletedTask;
    }
    private sealed class MailPolicy:ILocalPlayerMailPolicy
    {
        public long GoldCarryLimit(byte level)=>10000000;
        public long ItemWeight(uint id)=>0;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id)=>new(id,new('A',64),LocalMailAttachmentRule.Free);
    }
    private static Task Projection()
    {
        var delivery=LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"projection",Draft(Odd(),Odd(true)),1);
        var mailbox=delivery.Next with {Mails=delivery.Next.Mails.Select(m=>m with
            {Attachments=m.Attachments.Select(a=>a with {Asset=a.Asset with {InstanceId=Guid.NewGuid()}}).ToImmutableArray()}).ToImmutableArray()};
        var state=State(mailbox);
        var packet=Serve100.Host.LocalCommerceModule.MailboxProjection(state.Account,false).Single();
        Check.Equal((ushort)97,packet.Opcode);var reader=new Serve100.Protocol.PacketReader(packet.Body);
        Check.Equal((byte)2,reader.U8());Check.Equal((byte)0,reader.U8());
        foreach(byte value in new byte[]{unchecked((byte)-30),250})
        {
            reader.I64();reader.I32();reader.Block(30);reader.U32();reader.U32();reader.U8();reader.U32();reader.U16();reader.U8();
            reader.U32();reader.U8();reader.U8();reader.U16();var core=reader.Raw(153);
            Check.Equal((byte)6,core[128]);Check.Equal(value,core[132]);Check.Equal((byte)1,core[13]);
            Check.True(core[129..132].ToArray().All(v=>v==0));Check.True(core[133..].ToArray().All(v=>v==0));
            reader.U32();reader.I64();reader.U8();
        }
        return Task.CompletedTask;
    }
    private static Task TransferGuards()
    {
        var delivered=LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"guards",Draft(Odd()),1);
        var mail=delivered.Next.Mails.Single();var source=mail.Attachments.Single() with {Asset=mail.Attachments.Single().Asset with {InstanceId=Guid.NewGuid()}};
        var state=State(delivered.Next with {Mails=[mail with {Attachments=[source]}]});
        var claim=LocalMailboxRules.ClaimIntoInventory(state.Account,state.Assets,[source.ClaimId]);
        var transfer=claim.Claim.Mailbox.ClaimTransfers[source.ClaimId];
        var forged=claim.Claim.Mailbox with {ClaimTransfers=claim.Claim.Mailbox.ClaimTransfers.SetItem(source.ClaimId,transfer with
            {Targets=[new(source.Asset.InstanceId,200,1)]})};
        var character=state.Account.Selected! with {Gameplay=state.Account.Selected.Gameplay with {Mailbox=forged}};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(state.Account,state.Assets,character,
            claim.Assets with {Items=[claim.Assets.Items.Single() with {Slot=200}]}));
        return Task.CompletedTask;
    }

    private sealed class Client110WeiyangMailAuctionPolicy(params LocalItemAsset[] items) : ILocalAuctionPolicy
    {
        public bool AllowClient110ExtendedMail => true;
        public LocalItemTemplate? WeiyangTradeTemplate(uint templateId) => items.Select(i => i.Template).FirstOrDefault(t => t.TemplateId == templateId);
        public LocalPlayerMailAttachmentPolicy? Attachment(uint templateId) => null;
        public LocalAuctionItemPermission? AuctionAttachment(uint templateId) => null;
        public long GoldAmount(uint templateId) => 0;
        public long GoldCarryLimit(byte level) => int.MaxValue;
        public long ItemWeight(uint templateId) => 0;
    }

    private static Task SameAccountWeiyangPlayerMailAndClaim()
    {
        var odd = LocalPlayerTradeTests.WeiyangItem(kind: 0, slot: 5);
        var virtualOdd = LocalPlayerTradeTests.WeiyangItem(kind: 1, slot: 6);
        var compass = LocalPlayerTradeTests.WeiyangItem(kind: 2, slot: 3);
        var policy = new Client110WeiyangMailAuctionPolicy(odd, virtualOdd, compass);

        var owner = Guid.NewGuid();
        var sender = new LocalCharacter(1, 0, "WeiyangSender", 0, 100, 0, 0,
            new(ImmutableDictionary<string, long>.Empty), 125, 0, 500, 330, 0, 0, new('C', 64));
        var recipient = sender with { Id = 2, Name = "WeiyangReceiver" };
        var account = new LocalAccountSnapshot("cloud:1", owner, 1, LocalEntryPhase.TownReady, [sender, recipient], sender);
        var before = new LocalAssetsSnapshot(owner, 1, 1, 0, []) { Gold = 100_000, Items = [odd, virtualOdd, compass] };

        var send = new LocalPlayerMailSendCommand(1, recipient.Name, 0, [
            new(47, odd.Slot, odd.Template.TemplateId, 1),
            new(47, virtualOdd.Slot, virtualOdd.Template.TemplateId, 1),
            new(48, compass.Slot, compass.Template.TemplateId, 1)
        ], "same-account-weiyang");

        var plan = LocalPlayerMailRules.Plan(account, before, send, policy, 1_770_000_000, Guid.NewGuid());
        Check.Equal(3, plan.Recipient.Gameplay.Mailbox.Mails.Single().Attachments.Length);
        Check.True(plan.Assets.Items.IsEmpty);

        // Mirrors MySqlStateStore.LocalAssets.cs PrepareGameplayChangeCore: restore Weiyang assets for generic ValidateGameplayPlan,
        // while LocalPlayerMailValidation.ValidatePlan enforces the exact Weiyang attachment debit & escrow proof.
        var restoredForGeneric = LocalWeiyangAssetRules.Restore(before, plan.Assets);
        LocalAssetsRules.ValidateGameplayPlan(account, before, plan.Sender, restoredForGeneric);
        LocalPlayerMailValidation.ValidatePlan(account, before, plan);

        // Unsealed odd must still be rejected even on same-account 110CN mail.
        var unsealedOdd = odd with { Attributes = odd.Attributes with { Binding = 0 }, Raw119 = odd.Raw119.SetItem(13, 0) };
        var unsealedAssets = new LocalAssetsSnapshot(owner, 1, 1, 0, []) { Gold = 100_000, Items = [unsealedOdd] };
        Check.Throws<LocalPlayerMailRejectedException>(() => LocalPlayerMailRules.Plan(account, unsealedAssets,
            new(2, recipient.Name, 0, [new(47, unsealedOdd.Slot, unsealedOdd.Template.TemplateId, 1)], "unsealed"),
            policy, 1_770_000_000, Guid.NewGuid()));

        // Recipient claims all 3 Weiyang attachments (real odd, virtual odd, compass) into 47/48.
        var recipientAccount = new LocalAccountSnapshot("cloud:1", owner, 1, LocalEntryPhase.TownReady, [sender, plan.Recipient], plan.Recipient);
        var recipientBefore = new LocalAssetsSnapshot(owner, 1, recipient.Id, 0, []);
        var claimIds = plan.Recipient.Gameplay.Mailbox.Mails.Single().Attachments.Select(a => a.ClaimId).ToImmutableArray();
        var claimed = LocalMailboxRules.ClaimIntoInventory(recipientAccount, recipientBefore, claimIds);
        Check.Equal(3, claimed.Assets.Items.Length);
        Check.Equal((byte)47, claimed.Assets.Items.Single(r => r.InstanceId == odd.InstanceId).Location);
        Check.Equal((byte)47, claimed.Assets.Items.Single(r => r.InstanceId == virtualOdd.InstanceId).Location);
        Check.Equal((byte)48, claimed.Assets.Items.Single(r => r.InstanceId == compass.InstanceId).Location);
        var recipientAfter = plan.Recipient with { Gameplay = plan.Recipient.Gameplay with { Mailbox = claimed.Claim.Mailbox } };
        LocalAssetsRules.ValidateGameplayPlan(recipientAccount, recipientBefore, recipientAfter, claimed.Assets);
        return Task.CompletedTask;
    }

    private static Task AuctionWeiyangNonZeroSlotAndDisplay110()
    {
        var odd = LocalPlayerTradeTests.WeiyangItem(kind: 0, slot: 5);
        var compass = LocalPlayerTradeTests.WeiyangItem(kind: 2, slot: 3);
        var policy = new Client110WeiyangMailAuctionPolicy(odd, compass);
        long now = 1_770_000_000;

        foreach (var item in new[] { odd, compass })
        {
            var seller = LocalPlayerTradeTests.Participant(1, "cloud:1", 100_000, item);
            var buyer = LocalPlayerTradeTests.Participant(2, "cloud:2", 500_000);

            var listed = LocalAuctionRules.List(seller.Account, seller.Assets!,
                new(0, item.Location, item.Slot, item.Template.TemplateId, 1, 200_000), policy, now);
            Check.True(listed.Assets.Items.IsEmpty);
            var listing = listed.Character.Gameplay.Auction.Listings.Single();

            // 1) Seller cancellation must deliver a valid auction return mail even when source slot != 0 and for compass.
            var listedAccount = seller.Account with { Selected = listed.Character, Characters = [listed.Character] };
            var closed = LocalAuctionRules.Close(listedAccount, listed.Assets, listing.Id, expired: false, policy, now + 10);
            var returnMail = closed.Character.Gameplay.Mailbox.Mails.Single();
            LocalMailboxRules.Validate(closed.Character.Gameplay.Mailbox);
            var returnClaim = LocalMailboxRules.ClaimIntoInventory(
                listedAccount with { Selected = closed.Character, Characters = [closed.Character] },
                closed.Assets, [returnMail.Attachments.Single().ClaimId]);
            var returnedRow = returnClaim.Assets.Items.Single();
            Check.Equal(item.InstanceId, returnedRow.InstanceId);
            Check.Equal(item.Location, returnedRow.Location);

            // 2) Cross-account buyer purchase must deliver a valid auction buy mail and allow claiming into 47/48.
            var sellerWithListing = new LocalSocialParticipant(listedAccount, listed.Assets);
            var purchase = LocalAuctionRules.Purchase(buyer, sellerWithListing, listed.Character.Id, listing.Id, 1, 200_000,
                item.Template.TemplateId, 0, policy, now + 20);
            var buyMail = purchase.SenderNext.Character.Gameplay.Mailbox.Mails.Single();
            LocalMailboxRules.Validate(purchase.SenderNext.Character.Gameplay.Mailbox);
            var buyerWithMail = buyer.Account with { Selected = purchase.SenderNext.Character, Characters = [purchase.SenderNext.Character] };
            var buyClaim = LocalMailboxRules.ClaimIntoInventory(buyerWithMail, purchase.SenderNext.Assets!, [buyMail.Attachments.Single().ClaimId]);
            var boughtRow = buyClaim.Assets.Items.Single();
            Check.Equal(item.InstanceId, boughtRow.InstanceId);
            Check.Equal(item.Location, boughtRow.Location);
            if (item.Template.Kind == LocalItemKind.WeiyangCompass)
                Check.Equal(1, boughtRow.Attributes.TradeState!.Completed);
            var buyerAfterClaim = purchase.SenderNext.Character with { Gameplay = purchase.SenderNext.Character.Gameplay with { Mailbox = buyClaim.Claim.Mailbox } };
            LocalAssetsRules.ValidateGameplayPlan(buyerWithMail, purchase.SenderNext.Assets!, buyerAfterClaim, buyClaim.Assets);
        }

        // 3) Auction 110CN display embeds the 16B Weiyang attribute block at display[0x5C..0x6B] (DNF.exe 0x144478dc7).
        var oddRow153 = Serve100.Host.LocalWeiyangProjection.OddRow(odd).Raw.AsSpan();
        var oddView = Serve100.Host.LocalAssetsModule.ItemView(odd) with { WeiyangAttributes16 = oddRow153.Slice(128, 16).ToArray() };
        var oddDisplay110 = Serve100.Protocol.LocalAuctionPackets.ItemDisplay110(oddView);
        Check.Bytes(new byte[] { 6, 32, 6, 32, 30, 252, 30, 252 }, oddDisplay110.AsSpan(0x5C, 8).ToArray());
        var searchRow = Serve100.Protocol.LocalAuctionPackets.SearchRow110(1, 200_000, 24, oddView);
        Check.Bytes(new byte[] { 6, 32, 6, 32, 30, 252, 30, 252 }, searchRow.AsSpan(25 + 0x5C, 8).ToArray());
        var mineRow = Serve100.Protocol.LocalAuctionPackets.MineRow110(1, 200_000, "Seller", 24, oddView);
        Check.Bytes(new byte[] { 6, 32, 6, 32, 30, 252, 30, 252 }, mineRow.AsSpan(30 + 0x5C, 8).ToArray());

        var compassRow153 = Serve100.Host.LocalWeiyangProjection.CompassRow(compass).Raw.AsSpan();
        var compassView = Serve100.Host.LocalAssetsModule.ItemView(compass) with { WeiyangAttributes16 = compassRow153.Slice(128, 16).ToArray() };
        var compassDisplay110 = Serve100.Protocol.LocalAuctionPackets.ItemDisplay110(compassView);
        Check.Bytes(new byte[] { 146, 173, 175, 0, 0, 0, 0, 0, 0, 22, 10, 0, 0, 0, 0, 0 }, compassDisplay110.AsSpan(0x5C, 16).ToArray());
        return Task.CompletedTask;
    }
}
