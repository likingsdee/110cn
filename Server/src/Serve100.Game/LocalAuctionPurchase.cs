using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAuctionPurchaseProof(ushort SellerCharacterId,long ListingId,uint Quantity,long ExpectedPrice,
    uint ExpectedItem,byte Subtype,long PlannedAt,LocalChannelTownScene? BuyerTownScene=null) : LocalSocialTransferProof
{
    public override void Validate(LocalSocialTransferPlan plan,ILocalPlayerMailPolicy policy)
    {
        var verified=LocalAuctionRules.Purchase(plan.Sender,plan.Recipient,SellerCharacterId,ListingId,Quantity,ExpectedPrice,
            ExpectedItem,Subtype,policy as ILocalAuctionPolicy??throw new InvalidDataException("Auction resource policy is absent"),PlannedAt,BuyerTownScene);
        if(!Same(verified.SenderNext,plan.SenderNext)||!Same(verified.RecipientNext,plan.RecipientNext))
            throw new InvalidDataException("Auction purchase differs from its complete bilateral frozen proof");
    }
    public override void ValidateMaterialized(LocalSocialTransferPlan plan,IPreparedLocalSocialTransferWrite prepared)
    {
        var originals=plan.Sender.Account.Characters.Concat(plan.Recipient.Account.Characters)
            .SelectMany(c=>c.Gameplay.ReservedAssets()).Select(r=>r.InstanceId)
            .Concat(plan.Sender.Assets is {} s?LocalItemRules.All(s).Select(r=>r.InstanceId):[])
            .Concat(plan.Recipient.Assets is {} r?LocalItemRules.All(r).Select(r=>r.InstanceId):[]).ToHashSet();
        Check(plan.Sender,plan.SenderNext,prepared.ProposedSender,prepared.ProposedSenderCharacter);
        Check(plan.Recipient,plan.RecipientNext,prepared.ProposedRecipient,prepared.ProposedRecipientCharacter);
        void Check(LocalSocialParticipant before,LocalSocialCharacterChange change,LocalSocialParticipant actual,LocalCharacter character)
        {
            if(character.Revision!=checked(change.Character.Revision+1))throw new InvalidDataException("Auction did not advance the participant revision");
            var profile=LocalAuctionRules.MaterializedProfile(change.Character.Gameplay,character.Gameplay);
            var expectedCharacter=change.Character with {Gameplay=profile,Revision=character.Revision};
            long cera=change.AccountCera??before.Account.Cera;
            long revision=checked(before.Account.AssetRevision+(cera==before.Account.Cera?0:1));
            var expectedAccount=before.Account with {Cera=cera,AssetRevision=revision,
                Characters=before.Account.Characters.Select(c=>c.Id==character.Id?expectedCharacter:c).ToImmutableArray(),
                Selected=before.Account.Selected?.Id==character.Id?expectedCharacter:before.Account.Selected};
            if(!LocalAssetsRules.SameAccountFacts(expectedAccount,actual.Account))throw new InvalidDataException("Auction changed unrelated account facts");
            if(change.Assets is {} assets)
            {
                var normalized=assets with {Cera=cera,AccountRevision=revision,
                    Revision=assets.CharacterId==character.Id?character.Revision:assets.Revision};
                if(actual.Assets is null||!LocalItemRules.SameAssets(normalized,actual.Assets))
                    throw new InvalidDataException("Auction changed the frozen inventory or wallet projection");
                LocalAssetsRules.Validate(actual.Assets,actual.Account);
            }
            else if(actual.Assets is not null)throw new InvalidDataException("Auction fabricated an offline inventory owner");
            foreach(var pending in change.Character.Gameplay.ReservedAssets().Where(r=>r.InstanceId==Guid.Empty))
            {
                var created=profile.ReservedAssets().Where(r=>!originals.Contains(r.InstanceId)).ToArray();
                if(!created.Any(r=>r.InstanceId!=Guid.Empty&&LocalItemRules.Same(pending with {InstanceId=r.InstanceId},r)))
                    throw new InvalidDataException("Auction split did not allocate a fresh full instance identity");
            }
        }
    }
    private static bool Same(LocalSocialCharacterChange first,LocalSocialCharacterChange second)
        =>first.AccountCera==second.AccountCera&&LocalAuctionRules.SameCharacter(first.Character,second.Character)
            &&(first.Assets is null?second.Assets is null:second.Assets is not null&&LocalItemRules.SameAssets(first.Assets,second.Assets));
}

public static partial class LocalAuctionRules
{
    public static LocalSocialTransferPlan Purchase(LocalSocialParticipant buyer,LocalSocialParticipant seller,ushort sellerCharacterId,
        long listingId,uint quantity,long expectedPrice,uint expectedItem,byte subtype,ILocalAuctionPolicy policy,long now,
        LocalChannelTownScene? buyerTownScene=null)
    {
        if(buyer.Account.Account==seller.Account.Account||!LocalChannelTownScene.ReadyTownOrClient110Lobby(buyer.Account,buyerTownScene)||buyer.Account.Selected is null||buyer.Assets is null||now<=0)
            throw new InvalidDataException("Auction purchase requires distinct account owners and the selected buyer");
        LocalAssetsRules.Validate(buyer.Assets,buyer.Account);
        if(seller.Assets is not null)LocalAssetsRules.Validate(seller.Assets,seller.Account);
        var sellerCharacter=seller.Account.Characters.SingleOrDefault(c=>c.Id==sellerCharacterId)
            ??throw new InvalidDataException("Auction seller character no longer exists");
        Validate(sellerCharacter.Gameplay.Auction,sellerCharacterId);
        var listing=sellerCharacter.Gameplay.Auction.Listings.SingleOrDefault(l=>l.Id==listingId);
        if(listing is null||listing.Status!=LocalAuctionStatus.Active||listing.ExpiresAt<=now||listing.Subtype!=subtype
            ||listing.ItemId!=expectedItem||quantity==0||quantity>listing.Quantity||expectedPrice!=checked(listing.UnitPrice*quantity)
            ||subtype==1&&quantity!=listing.Quantity)
            throw new InvalidDataException("Auction listing quantity price or lifetime changed");
        var buyerCharacter=buyer.Account.Selected;var buyerAssets=buyer.Assets;var sellerAssets=seller.Assets;
        long net=expectedPrice-expectedPrice*5/100;
        var buyerMailbox=buyerCharacter.Gameplay.Mailbox;var sellerMailbox=sellerCharacter.Gameplay.Mailbox;
        long? buyerCera=null,sellerCera=null;
        string key=$"auction:{listing.Id}:{listing.Revision}";
        if(subtype==1)
        {
            if(policy.GoldAmount(listing.ItemId)<=0||policy.GoldAmount(listing.ItemId)>int.MaxValue/listing.Quantity
                ||policy.GoldAmount(listing.ItemId)*listing.Quantity!=listing.GoldAmount)
                throw new InvalidDataException("Auction gold resource changed");
            if(buyer.Account.Cera<expectedPrice)throw new InvalidDataException("Auction buyer CERA is insufficient");
            if(seller.Account.Cera>int.MaxValue-net)throw new InvalidDataException("Auction seller CERA limit reached");
            buyerCera=buyer.Account.Cera-expectedPrice;sellerCera=seller.Account.Cera+net;
            buyerAssets=buyerAssets with {Cera=buyerCera.Value};
            if(sellerAssets is not null)sellerAssets=sellerAssets with {Cera=sellerCera.Value};
            buyerMailbox=Deliver(buyerCharacter.Id,buyerMailbox,key+":buy","金币寄售购买成功","购买的金币已随邮件发放，请领取。",listing.GoldAmount,null,now);
            sellerMailbox=Deliver(sellerCharacter.Id,sellerMailbox,key+":sell","金币寄售出售成功",
                $"成交{expectedPrice}点券，手续费{expectedPrice-net}点券，实收{net}点券。点券已直接存入账号，无需领取。",0,null,now);
        }
        else
        {
            var escrow=listing.Item!;RequireTradable(escrow,policy,now);
            if(buyerAssets.Gold<expectedPrice)throw new InvalidDataException("Auction buyer gold is insufficient");
            buyerAssets=buyerAssets with {Gold=buyerAssets.Gold-expectedPrice,LastMove=null};
            var delivered=LocalAuctionItemRules.Transfer(escrow,policy,now) with {Count=quantity,InstanceId=quantity==listing.Quantity?escrow.InstanceId:Guid.Empty};
            buyerMailbox=Deliver(buyerCharacter.Id,buyerMailbox,key+":buy","拍卖行购买成功","购买的物品已随邮件发放，请领取。",0,delivered,now);
            sellerMailbox=Deliver(sellerCharacter.Id,sellerMailbox,key+":sell","拍卖行出售成功",
                $"成交金币{expectedPrice}，手续费{expectedPrice-net}，净收益已随邮件发放。",net,null,now);
        }
        var updated=quantity==listing.Quantity?listing with {Status=LocalAuctionStatus.Sold,Revision=checked(listing.Revision+1)}
            :listing with {Quantity=listing.Quantity-quantity,Item=listing.Item! with {Count=listing.Quantity-quantity},Revision=checked(listing.Revision+1)};
        buyerCharacter=buyerCharacter with {Gameplay=buyerCharacter.Gameplay with {Mailbox=buyerMailbox}};
        sellerCharacter=sellerCharacter with {Gameplay=sellerCharacter.Gameplay with {Mailbox=sellerMailbox,Auction=sellerCharacter.Gameplay.Auction with
            {Listings=sellerCharacter.Gameplay.Auction.Listings.Select(l=>l.Id==listing.Id?updated:l).ToImmutableArray(),
                Market=LocalAuctionMarketRules.Append(sellerCharacter.Gameplay.Auction.Market,new(listing.Id,listing.Revision,buyerCharacter.Id,
                    listing.ItemId,listing.Subtype,quantity,listing.UnitPrice,expectedPrice-net,now,listing.Item?.Attributes??new(0,0)))}}};
        var proof=new LocalAuctionPurchaseProof(sellerCharacterId,listingId,quantity,expectedPrice,expectedItem,subtype,now,buyerTownScene);
        return new(buyer,seller,new(buyerCharacter,buyerAssets){AccountCera=buyerCera},new(sellerCharacter,sellerAssets){AccountCera=sellerCera},proof);
    }
}
