using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

/// <summary>Explicit local GM bridge v1. The matched client bridge writes an ASCII
/// command through native packet APIs; this is not a claim about every original GMDEBUG layout.</summary>
public static class LocalGmPackets
{
    public const ushort Opcode=176;
    // Explicit local launcher extensions, not original game notification numbers.
    public const ushort ApcOpcode=0x7F42,FeedbackOpcode=0x7F43;
    public static byte[] Apc(ushort actor,uint code,byte level,byte faction,byte x,byte y)
    {
        if(actor is <402 or ushort.MaxValue||code is 0 or >80000||level is <1 or >100||faction>2)
            throw new ProtocolException("Invalid local APC spawn");
        return new PacketWriter(14).U32(0x31435041).U16(actor).U32(code).U8(level).U8(faction).U8(x).U8(y).Bytes();
    }
    public static byte[] Feedback(string text)
    {
        if(text.Length>256)text=text[..256];
        return Encoding.Unicode.GetBytes(text.Replace('\0',' ')+'\0');
    }
    public const int MaximumTextBytes=256;
    public static string Read(ReadOnlySpan<byte> body)
    {
        if(body.Length<5||body.Length>4+MaximumTextBytes||BinaryPrimitives.ReadUInt32LittleEndian(body)!=body.Length-4)
            throw new ProtocolException("Local GM text bridge length is invalid");
        foreach(byte value in body[4..])if(value is <32 or >126)throw new ProtocolException("Local GM text bridge requires printable ASCII");
        return Encoding.ASCII.GetString(body[4..]);
    }
    public static byte[] Text(string text)
    {
        if(text.Length is <1 or >MaximumTextBytes||text.Any(c=>c is <' ' or >'~'))throw new ProtocolException("Invalid local GM bridge text");
        byte[] bytes=new byte[4+text.Length];BinaryPrimitives.WriteUInt32LittleEndian(bytes,checked((uint)text.Length));
        Encoding.ASCII.GetBytes(text,bytes.AsSpan(4));return bytes;
    }
}
