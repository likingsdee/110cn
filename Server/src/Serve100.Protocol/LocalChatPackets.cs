using System.Text;

namespace Serve100.Protocol;

public sealed record LocalChatRequest(byte Kind,ushort Target,uint Slot,string Text,string? TargetName=null,byte? Server=null,byte[]? Links=null);

/// <summary>Matched100 C17, N12, N65 and N118; native strings include byte lengths, not terminators.</summary>
public static class LocalChatPackets
{
    public const ushort Opcode=17,LinkedOpcode=416,AreaOpcode=12,PrivateOpcode=65,MegaphoneOpcode=118,LinkedMegaphoneOpcode=358;
    public const int ItemLinkBytes=206;
    private static readonly Encoding TextEncoding=CreateEncoding();
    private static Encoding CreateEncoding()
    {Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}
    public static bool NamesTarget(byte kind)=>kind is 1 or 38 or 42 or 43 or 68;
    public static LocalChatRequest Read(ReadOnlySpan<byte> body,bool linked=false)
    {
        var reader=new PacketReader(body);byte kind=reader.U8();ushort target=reader.U16();uint slot=reader.U32();
        string text=Decode(reader.Block(4096));string? name=null;byte? server=null;byte[]? links=null;
        if(NamesTarget(kind)) {name=Decode(reader.Block(124));server=reader.U8();}
        if(linked)
        {
            byte count=reader.U8();
            if(count==0)throw new ProtocolException("Item-link chat needs at least one link");
            links=new byte[1+count*ItemLinkBytes];links[0]=count;
            reader.Raw(count*ItemLinkBytes).CopyTo(links.AsSpan(1));
        }
        reader.End();return new(kind,target,slot,text,name,server,links);
    }
    private static string Decode(ReadOnlySpan<byte> bytes)
    {try{return TextEncoding.GetString(bytes);}catch(DecoderFallbackException){throw new ProtocolException("Invalid native chat text encoding");}}
    private static PacketWriter Text(PacketWriter writer,string text,int capacity,bool itemLabels=false)
    {
        if(text.Length>=capacity||text.Any(c=>char.IsControl(c)&&!(itemLabels&&c=='\u007f')))throw new ProtocolException("Native chat string exceeds its consumer capacity");
        try{return writer.Block(TextEncoding.GetBytes(text));}
        catch(EncoderFallbackException){throw new ProtocolException("Invalid native chat string");}
    }
    public static byte[] Area(byte kind,ushort sender,string message)
    {
        // The final 17-wide-character field is the optional guild label.
        var writer=Text(new PacketWriter().U8(kind).U16(sender).U8(1),message,256);
        return Text(writer,"",17).Bytes();
    }
    public static byte[] Private(byte kind,byte result,string speaker,string message,string? peer=null)
    {
        var writer=Text(new PacketWriter().U8(kind).U8(result),speaker,31).U8(1);
        Text(writer,message,256);Text(writer,"",17);
        if(kind==38)Text(writer,peer??throw new ProtocolException("A conversation needs its peer"),31);
        return writer.Bytes();
    }
    public static byte[] Guild(string speaker,string message)
    {
        // Native100034041AD..034041CD consumes two additional U8 fields
        // only for kind6, before the speaker DSTR. No special styling or
        // privileged sender flag is asserted by the ordinary zero values.
        var writer=Text(new PacketWriter().U8(6).U8(0).U8(0).U8(0),speaker,31).U8(1);
        Text(writer,message,256);return Text(writer,"",17).Bytes();
    }
    public static byte[] Megaphone(byte kind,byte channel,ushort sender,string name,string message,byte[]? links=null)
    {
        var writer=Text(new PacketWriter().U8(kind).U8(1).U8(0).U8(channel).U16(sender),name,30);
        Text(writer,message,512,itemLabels:links is not null);
        if(links is not null)
        {
            if(links.Length<1||links[0]==0||links.Length!=1+links[0]*ItemLinkBytes)
                throw new ProtocolException("Invalid native item-link tail");
            writer.Raw(links);
        }
        return Text(writer,"",17).Bytes();
    }
    public static byte[] Reply(bool success)=>success?[1]:[0,0,0];
}
