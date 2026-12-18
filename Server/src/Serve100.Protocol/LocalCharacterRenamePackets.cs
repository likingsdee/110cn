using System.Text;

namespace Serve100.Protocol;

public sealed record LocalCharacterRenameRequest(byte Index,string OldName,string NewName,byte Reason);
public static class LocalCharacterRenamePackets
{
    public const ushort RenameOpcode=135,ActivateOpcode=501;
    private static readonly Encoding Encoding=CreateEncoding();
    private static Encoding CreateEncoding()
    {System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return System.Text.Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}
    public static ushort ReadActivate(ReadOnlySpan<byte> body)
    {var reader=new PacketReader(body);ushort slot=reader.U16();reader.End();return slot;}
    public static LocalCharacterRenameRequest ReadRename(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);byte index=reader.U8();string oldName=Read(ref reader,30),newName=Read(ref reader,12);
        byte reason=reader.U8();reader.End();
        if(reason is not (1 or 2))throw new ProtocolException("Character rename reason is outside the matched producer");
        return new(index,oldName,newName,reason);
    }
    private static string Read(ref PacketReader reader,int maximum)
    {
        uint size=reader.U32();if(size==0||size>maximum)throw new ProtocolException("Character rename name byte length is invalid");
        var bytes=reader.Raw((int)size);if(bytes.IndexOf((byte)0)>=0)throw new ProtocolException("Character rename name contains NUL");
        try{return Encoding.GetString(bytes);}catch(DecoderFallbackException){throw new ProtocolException("Character rename name encoding is invalid");}
    }
    public static byte[] Accepted()=>[1];
    // AF044 ACK135/501 use their common failure decoder: success U8, error U16.
    public static byte[] Rejected(ushort error=19)=>new PacketWriter(3).U8(0).U16(error).Bytes();
}
