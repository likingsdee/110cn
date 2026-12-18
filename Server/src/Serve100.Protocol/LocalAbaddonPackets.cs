using System.Text;

namespace Serve100.Protocol;

public sealed record LocalAbaddonWireCharacter(uint Character,string Name,byte Floors,bool Registered,bool Charged,bool Rewarded);
public static class LocalAbaddonPackets
{
    private static readonly Encoding TextEncoding=CreateEncoding();
    private static Encoding CreateEncoding(){Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}
    // Native 00CF7880: U8 count, then U32 identity / bounded name / U8 floor / bool.
    public static byte[] First(IReadOnlyList<LocalAbaddonWireCharacter> rows)
    {
        Validate(rows);var w=new PacketWriter().U8(checked((byte)rows.Count));
        foreach(var row in rows)w.U32(row.Character).Block(Name(row.Name)).U8(row.Floors).U8(row.Registered?(byte)1:(byte)0);
        return w.Bytes();
    }
    // Native 00CF7A50: signed16 count, U8 identity / bounded name / bool / bool.
    public static byte[] Second(IReadOnlyList<LocalAbaddonWireCharacter> rows)
    {
        Validate(rows);if(rows.Any(row=>row.Character>byte.MaxValue))throw new ProtocolException("Abaddon second identity exceeds native byte");
        var w=new PacketWriter().U16(checked((ushort)rows.Count));
        foreach(var row in rows)w.U8((byte)row.Character).Block(Name(row.Name)).U8(row.Charged?(byte)1:(byte)0).U8(row.Rewarded?(byte)1:(byte)0);
        return w.Bytes();
    }
    private static void Validate(IReadOnlyList<LocalAbaddonWireCharacter> rows)
    {
        if(rows.Count>byte.MaxValue||rows.Select(row=>row.Character).Distinct().Count()!=rows.Count
            ||rows.Any(row=>row.Floors>10||string.IsNullOrEmpty(row.Name)||TextEncoding.GetByteCount(row.Name)>30))
            throw new ProtocolException("Abaddon character list exceeds native bounds");
    }
    private static byte[] Name(string value)
    {
        var result=new List<byte>(29);
        foreach(var rune in value.EnumerateRunes())
        {var bytes=TextEncoding.GetBytes(rune.ToString());if(result.Count+bytes.Length>=30)break;result.AddRange(bytes);}
        return result.ToArray();
    }
}
