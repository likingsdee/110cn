using System.Globalization;
using System.Text;

namespace Serve100.Protocol;

public static class LocalDungeonSpecialRewardPackets
{
    // Matching100 class0 registration: AFE60D/AFE612 -> AFE7C0 via 3A40B60 -> 3A459B0.
    // AFE808/AFE82E/AFE83D read U8 rows, then U32 dungeon and U8 current remaining.
    // Selector 272F707..272F758 displays the value directly and marks zero exhausted.
    // This is separate from the class1/1734 equipment acknowledgement.
    public const ushort CountNotification=1734;
    public const ushort MessageNotification=12;
    private static readonly Encoding TextEncoding=CreateTextEncoding();
    private static Encoding CreateTextEncoding()
    {Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}
    // Native12: 0342CCC1 U8, 0342CCE5 U16, 0342CCF6 U8, then two
    // length-prefixed GBK strings at 0342CD46/0342CD79. Empty sender/extra fields.
    public static byte[] RemainingMessage(uint dungeon,byte remaining)
    {
        string name=dungeon switch {100000002=>"根特皇宫",100000176=>"无底坑道",100000177=>"记忆之地",100000178=>"痛苦地下室",
            100000179 or 100000180 or 100000181=>"暗黑神殿",
            100000007=>"复活圣殿",400000389=>"复活圣殿（引导）",100002669=>"复活圣殿（单人）",
            _=>throw new ProtocolException("Special reward message has no supported dungeon")};
        if(remaining>32)throw new ProtocolException("Special reward message exceeds its supported count");
        byte[] text=TextEncoding.GetBytes(name+"地下城奖励还剩"+remaining.ToString(CultureInfo.InvariantCulture)+"次。");
        return new PacketWriter(267).U8(0).U16(0).U8(0).Block(text).U32(0).Bytes();
    }
    public static byte[] GhentRemaining(byte remaining)
        =>Remaining([(100000002U,remaining)]);
    public static byte[] Remaining(IReadOnlyList<(uint Dungeon,byte Remaining)> rows)
    {
        if(rows.Count is 0 or >9||rows.Select(row=>row.Dungeon).Distinct().Count()!=rows.Count
            ||rows.Any(row=>row.Dungeon is not (100000002 or 100000176 or 100000177 or 100000178 or 100000179
                or 100000007 or 400000389 or 100002669 or 100000381 or 100000386 or 100002668
                or 100000522 or 100000523 or 100000524 or 100000525 or 100000521 or 100000526 or 100000527 or 100002663)||row.Remaining>32))
            throw new ProtocolException("Special reward remaining snapshot exceeds its supported limits");
        var writer=new PacketWriter(1+5*rows.Count).U8((byte)rows.Count);
        foreach(var row in rows)writer.U32(row.Dungeon).U8(row.Remaining);
        return writer.Bytes();
    }
}
