using System.Text;

namespace Serve100.Protocol;

public static class LocalPetRenamePackets
{
    private static readonly Encoding TextEncoding=CreateEncoding();
    private static Encoding CreateEncoding(){Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}
    // AF044: sender04A7AC20, UI04C44130. The fixed7 identifies the pet inventory.
    public static (ushort Slot,byte Kind,string Name) Read(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);ushort slot=reader.U16();byte kind=reader.U8();var raw=reader.Block(19);reader.End();
        try{return(slot,kind,TextEncoding.GetString(raw));}
        catch(DecoderFallbackException){throw new ProtocolException("Pet rename text encoding is invalid");}
    }
    // 033B6EE0 consumes one card from the explicitly returned source list/slot.
    public static byte[] Accepted(ushort source)=>new PacketWriter().U8(1).U16(source).U8(7).Bytes();
    public static byte[] Rejected()=>[0,0,0];
    // 0342F750: actor reference, bounded encoded name; not a pet serial.
    public static byte[] Renamed(ushort actor,string name)
    {
        byte[] raw;
        try{raw=TextEncoding.GetBytes(name);}catch(EncoderFallbackException){throw new ProtocolException("Pet name is not encodable");}
        if(raw.Length is <1 or >19)throw new ProtocolException("Pet name exceeds N101 capacity");
        return new PacketWriter().U16(actor).Block(raw).Bytes();
    }
}
