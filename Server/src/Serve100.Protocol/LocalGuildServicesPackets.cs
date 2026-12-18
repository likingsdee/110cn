using System.Text;

namespace Serve100.Protocol;

public static class LocalGuildServicesPackets
{
    private static readonly Encoding TextEncoding=CreateEncoding();
    private static Encoding CreateEncoding()
    {Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}
    public static string Read(ushort opcode,ReadOnlySpan<byte> body)
    {
        if(opcode is not (154 or 224))throw new ProtocolException("Unsupported native guild service command");
        var r=new PacketReader(body);string text;
        try{text=TextEncoding.GetString(r.Block(opcode==154?255:20));}catch(DecoderFallbackException){throw new ProtocolException("Invalid guild service text encoding");}
        r.End();Validate(text,opcode==154?256:21,opcode==154);return text;
    }
    public static (uint Mask,string Promotion,bool Webpage,uint Tags,byte Mode) ReadRecruitment(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);
        uint mask=reader.U32();
        string promotion;
        try{promotion=TextEncoding.GetString(reader.Block(255));}catch(DecoderFallbackException){throw new ProtocolException("Invalid recruitment text encoding");}
        Validate(promotion,256,true);
        byte webpage=reader.U8();uint tags=reader.U32();byte mode=reader.U8();reader.End();
        if(webpage>1)throw new ProtocolException("Invalid guild webpage flag");
        return(mask,promotion,webpage==1,tags,mode);
    }
    private static byte[] Validate(string text,int capacity,bool lines)
    {
        if(text.Any(c=>c=='\uFFFD'||char.IsControl(c)&&!(lines&&c is '\r' or '\n')))throw new ProtocolException("Invalid guild service text characters");
        try
        {var bytes=TextEncoding.GetBytes(text);if(bytes.Length>=capacity)throw new ProtocolException("Guild service text exceeds its native reader");return bytes;}
        catch(EncoderFallbackException){throw new ProtocolException("Guild service text cannot be encoded");}
    }
    public static byte[] Notice(string text)=>new PacketWriter().Block(Validate(text,256,true)).Bytes();
    public static byte[] Memo(string name,string memo)=>new PacketWriter().Block(Validate(name,31,false)).Block(Validate(memo,21,false)).Bytes();
}
