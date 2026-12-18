using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAuctionQuote(long ListingId,long Revision,uint ItemId,byte Subtype,uint Quantity,long UnitPrice,long ExpiresAt,
    bool Consumed=false,uint PurchasedQuantity=0,long PurchasedPrice=0)
{
    public ImmutableArray<LocalAuctionQuoteReceipt> Receipts {get;init;}=[];
}
public sealed record LocalAuctionQuoteReceipt(ushort Sequence,uint RequestedQuantity,uint Quantity,long Price,long ListingRevision)
{
    public long? NativeRequestPosition {get;init;}
}
public sealed record LocalAuctionQuotes(Guid Owner,long Epoch,ushort CharacterId,Guid QuoteId,ImmutableDictionary<long,LocalAuctionQuote> Entries):IModuleState
{
    public ushort? SearchSequence {get;init;}
    public long? SearchPosition {get;init;}
}
public sealed record LocalAuctionQuoteDecision(bool Replayed,uint Quantity,LocalAuctionQuotes Quotes);
public static class LocalAuctionQuoteRules
{
    public static LocalAuctionQuotes Issue(LocalAccountSnapshot account,IEnumerable<LocalAuctionListing> listings,ushort? searchSequence=null,long? searchPosition=null,
        LocalChannelTownScene? townScene=null)
    {
        if(account.OwnerGuid==Guid.Empty||account.Selected is null||!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene))
            throw new InvalidDataException("Auction quotes require the current selected town owner");
        var rows=listings.ToArray();
        if(rows.Length>60||rows.Any(l=>l is null||l.Status!=LocalAuctionStatus.Active||l.Quantity==0||l.UnitPrice<=0||l.Subtype>1)
            ||rows.Select(l=>l.Id).Distinct().Count()!=rows.Length)
            throw new InvalidDataException("Auction quote page is invalid");
        return new(account.OwnerGuid,account.Epoch,account.Selected.Id,Guid.NewGuid(),rows.ToImmutableDictionary(l=>l.Id,
            l=>new LocalAuctionQuote(l.Id,l.Revision,l.ItemId,l.Subtype,l.Quantity,l.UnitPrice,l.ExpiresAt))){SearchSequence=searchSequence,SearchPosition=searchPosition};
    }
    public static LocalAuctionQuoteDecision Resolve(LocalAuctionQuotes quotes,LocalAccountSnapshot account,LocalAuctionListing listing,
        uint requestedQuantity,long price,uint itemId,byte subtype,long now,ushort requestSequence=0,long? requestPosition=null,bool? isNew=null,
        LocalChannelTownScene? townScene=null)
    {
        if(requestPosition is {} native&&(native<0||unchecked((ushort)native)!=requestSequence)
            ||quotes?.SearchPosition is not null&&requestPosition is null)
            throw new InvalidDataException("Auction native purchase position is absent or differs from its header");
        if(quotes is null||quotes.Owner!=account.OwnerGuid||quotes.Epoch!=account.Epoch||quotes.CharacterId!=account.Selected?.Id
            ||quotes.QuoteId==Guid.Empty||!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene)||quotes.Entries is null||quotes.Entries.Count>60
            ||!quotes.Entries.TryGetValue(listing.Id,out var quote)||quote.ItemId!=itemId||quote.Subtype!=subtype||now<=0)
            throw new InvalidDataException("Auction purchase has no current owner-bound search quote");
        if(quote.Receipts.IsDefault||quote.Receipts.Length>64)throw new InvalidDataException("Auction quote replay window is invalid");
        var receipt=quote.Receipts.SingleOrDefault(r=>r.Sequence==requestSequence&&r.NativeRequestPosition==requestPosition);
        if(receipt is not null)
        {
            if(receipt.RequestedQuantity!=requestedQuantity||receipt.Price!=price)
                throw new InvalidDataException("Auction request sequence already identifies a different purchase");
            return new(true,receipt.Quantity,quotes);
        }
        if(isNew==false)throw new InvalidDataException("Auction cannot execute an unknown old transport purchase");
        if(requestPosition is {} position&&quotes.SearchPosition is {} searchedPosition?position<=searchedPosition
            :quotes.SearchSequence is {} searched&&(ushort)(requestSequence-searched) is 0 or >=32768)
            throw new InvalidDataException("Auction purchase frame predates the current search; search again");
        if(quote.Receipts.Length>0&&(requestPosition is {} current&&quote.Receipts[^1].NativeRequestPosition is {} previous?current<=previous
            :(ushort)(requestSequence-quote.Receipts[^1].Sequence)>=32768))
            throw new InvalidDataException("Auction request is outside this connection's current replay window; search again");
        if(quote.Consumed)
        {
            // ACK334 updates the native row locally. A later native send carries
            // a new U16 sequence and may buy the remaining stock without a search.
            if(listing.Revision!=quote.Revision+1||listing.Quantity!=quote.Quantity-quote.PurchasedQuantity)
                throw new InvalidDataException("Auction stock changed after the last quoted purchase; search again");
            quote=quote with {Revision=listing.Revision,Quantity=listing.Quantity,Consumed=false,PurchasedQuantity=0,PurchasedPrice=0};
        }
        uint quantity=requestedQuantity==0?quote.Quantity:requestedQuantity;
        if(listing.Status!=LocalAuctionStatus.Active||listing.ExpiresAt<=now)
            throw new InvalidDataException("Auction listing is absent");
        if(quantity>quote.Quantity)throw new InvalidDataException("Auction purchase quantity exceeds the quoted stock");
        if(quantity==0||quote.UnitPrice<=0||quote.UnitPrice>int.MaxValue/quantity||price!=quote.UnitPrice*quantity)
            throw new InvalidDataException("Auction purchase differs from the shown quote");
        if(quote.ExpiresAt<=now||listing.Revision!=quote.Revision
            ||listing.Quantity!=quote.Quantity||listing.UnitPrice!=quote.UnitPrice||listing.ItemId!=itemId||listing.Subtype!=subtype)
            throw new InvalidDataException("Auction stock changed after its quoted search; search again");
        var recent=quote.Receipts.Add(new(requestSequence,requestedQuantity,quantity,price,quote.Revision){NativeRequestPosition=requestPosition});
        if(recent.Length>64)recent=recent.RemoveAt(0);
        var consumed=quote with {Consumed=true,PurchasedQuantity=quantity,PurchasedPrice=price,Receipts=recent};
        return new(false,quantity,quotes with {Entries=quotes.Entries.SetItem(listing.Id,consumed)});
    }
}
