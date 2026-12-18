namespace Serve100.Protocol;

public sealed record LocalTournamentWireOpponent(ushort Actor,uint Code,byte Level,byte Type);
public sealed record LocalTournamentWireDisplay(uint Code,ushort Value);

public static class LocalTournamentPackets
{
    public static void ReadCards(ReadOnlySpan<byte> body)
    {if(!body.IsEmpty)throw new ProtocolException("Tournament449 has no decoded body");}
    public static (byte Group,byte Card) ReadClaim(ReadOnlySpan<byte> body)
    {if(body.Length!=2)throw new ProtocolException("Tournament450 requires group and card bytes");return(body[0],body[1]);}

    // Native033E4B40: four display rounds followed by four actual spawn rounds.
    // The local single-player policy supplies one opponent per round (P=1).
    public static byte[] Info(uint dungeon,byte difficulty,IReadOnlyList<IReadOnlyList<LocalTournamentWireDisplay>> display,
        IReadOnlyList<LocalTournamentWireOpponent> opponents)
    {
        bool validDungeon=dungeon switch
        {
            123 or 124 or 120 => difficulty==2,
            100003298 or 100003299 or 121 => difficulty<=3,
            _ => false
        };
        if(!validDungeon||display.Count!=4||opponents.Count!=4
            ||display.Where((round,index)=>round.Count!=(16>>index)||round[0].Code!=0).Any()||opponents.Any(row=>row.Actor is <402 or ushort.MaxValue
                ||row.Code==0||row.Level==0||row.Type>3)||opponents.Select(row=>row.Actor).Distinct().Count()!=4)
            throw new ProtocolException("Invalid frozen single-player tournament plan");
        var writer=new PacketWriter().U32(dungeon).U8(difficulty).U8(1);
        foreach(var round in display)
        {
            writer.U8(0).U8(checked((byte)round.Count));
            foreach(var row in round)writer.U8(0).U32(row.Code).U16(row.Value);
        }
        foreach(var row in opponents)writer.U8(0).U16(row.Actor).U32(row.Code).U8(row.Level).U8(row.Type);
        return writer.Bytes();
    }
    // Native033E5080: create-kind1, no initial actors.372 owns all opponents.
    public static byte[] Map(uint map,uint seed)
    {
        if(map is not (95265 or 95266 or 100008699 or 100008700 or 17100 or 17101))throw new ProtocolException("Unknown tournament arena");
        return new PacketWriter().U8(0).U8(0).U32(seed).U8(0).U8(1).U32(map).U8(0).U8(0).U8(0).Bytes();
    }
    // Native033E48F0/03902CC0: two identical fixed-material free cards,
    // no discarded first-list entries and no additional card group.
    public static byte[] ClearReward(uint item)
    {
        if(item is not (3329 or 3323))throw new ProtocolException("Unknown tournament reward");
        return new PacketWriter().U8(0).U32(0).U8(0).U8(2)
            .U32(item).U32(1).U16(0).U32(item).U32(1).U16(0).U8(0).Bytes();
    }
    public static byte[] CardsAccepted()=>[1,0,0,0,0,0,0,0,0];
    // Handler0337E0B0 reads eight bytes even when common dispatcher DL is false.
    public static byte[] CardsRejected(ushort error)=>new PacketWriter(11).U8(0).U16(error).Raw(new byte[8]).Bytes();
    public static byte[] ClaimAccepted(byte card)
    {
        if(card>1)throw new ProtocolException("Tournament card is outside the native two-card window");
        // Each byte is the selecting party index; FF denotes an unselected card.
        return [1,2,card==0?(byte)0:(byte)255,card==1?(byte)0:(byte)255,0];
    }
}
