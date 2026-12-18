using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAuctionAction(ushort Opcode,ushort Sequence,string BodyHex)
{
    public long? NativeRequestPosition {get;init;}
}
public sealed record LocalAuctionActions(Guid Owner,long Epoch,ushort Character,ushort LatestSequence,
    ImmutableArray<LocalAuctionAction> Receipts):IModuleState
{
    public long? LatestPosition {get;init;}
}
public static class LocalAuctionReplayRules
{
    public static LocalAuctionActions? Current(LocalAuctionActions? history,LocalAccountSnapshot account)
        =>history is not null&&history.Owner==account.OwnerGuid&&history.Epoch==account.Epoch&&history.Character==account.Selected?.Id?history:null;
    public static bool Applied(LocalAuctionActions? history,LocalAccountSnapshot account,LocalAuctionAction request,bool? isNew=null)
    {
        if(request.NativeRequestPosition is {} native&&(native<0||unchecked((ushort)native)!=request.Sequence))
            throw new InvalidDataException("Auction native request position differs from its header");
        history=Current(history,account);
        if(history is null)
        {
            if(isNew==false)throw new InvalidDataException("Auction cannot execute an unknown old transport request");
            return false;
        }
        if(history.LatestPosition is not null&&request.NativeRequestPosition is null)
            throw new InvalidDataException("Auction native request position was omitted");
        if(history.Receipts.IsDefault||history.Receipts.Length>64)throw new InvalidDataException("Auction request receipt window is invalid");
        var receipt=history.Receipts.SingleOrDefault(r=>r.Sequence==request.Sequence&&r.NativeRequestPosition==request.NativeRequestPosition);
        if(receipt is not null)
        {
            if(receipt!=request)throw new InvalidDataException("Auction request sequence identifies different committed content");
            return true;
        }
        if(isNew==false)throw new InvalidDataException("Auction cannot execute an unknown old transport request");
        if(request.NativeRequestPosition is {} position&&history.LatestPosition is {} latest?position<=latest
            :(ushort)(request.Sequence-history.LatestSequence) is 0 or >=32768)
            throw new InvalidDataException("Auction request predates the current connection window; refresh the auction");
        return false;
    }
    public static LocalAuctionActions Record(LocalAuctionActions? history,LocalAccountSnapshot account,LocalAuctionAction request,bool? isNew=null)
    {
        history=Current(history,account);
        if(Applied(history,account,request,isNew))return history!;
        var rows=(history?.Receipts??[]).Add(request);if(rows.Length>64)rows=rows.RemoveAt(0);
        return new(account.OwnerGuid,account.Epoch,account.Selected!.Id,request.Sequence,rows){LatestPosition=request.NativeRequestPosition};
    }
    public static LocalAuctionActions Observe(LocalAuctionActions? history,LocalAccountSnapshot account,ushort sequence,long? position=null)
    {
        history=Current(history,account);
        if(history is null)return new(account.OwnerGuid,account.Epoch,account.Selected!.Id,sequence,[]){LatestPosition=position};
        if(position is {} current)return history.LatestPosition is not {} prior||current>prior?history with{LatestSequence=sequence,LatestPosition=current}:history;
        return (ushort)(sequence-history.LatestSequence) is >0 and <32768?history with{LatestSequence=sequence}:history;
    }
}
