using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    private static Task ClassReplacementResource()
    {
        const string text="[grow up change lv]\n1 69\n[/grow up change lv]\n[grow up change gold]\n0 100113 133484\n[/grow up change gold]";
        var policy=LocalProgressionCatalog.ParseClassReplacement(text);
        Check.Equal(0U,policy.Cost(1,0));Check.Equal(100113U,policy.Cost(28,1));Check.Equal(133484U,policy.Cost(69,126));
        Check.Throws<InvalidDataException>(()=>policy.Cost(0,0));Check.Throws<InvalidDataException>(()=>policy.Cost(70,0));
        foreach(string bad in new[]{"",text.Replace("1 69","69 1"),text.Replace("1 69","1 101"),text.Replace("0 100113 133484","-1"),text+text})
            Check.Throws<InvalidDataException>(()=>LocalProgressionCatalog.ParseClassReplacement(bad));
        byte[] raw=Convert.FromHexString("00112233445566778899AABBCC0500");
        var request=LocalClassChangePackets.ReadReplacement(raw);
        Check.Equal((byte)5,request.Grow);Check.Equal((byte)0,request.Mode);Check.Bytes(raw[..13],request.Opaque.ToArray());
        foreach(byte[] bad in new[]{raw[..^1],raw.Concat(new byte[]{0}).ToArray(),Array.Empty<byte>()})
            Check.Throws<ProtocolException>(()=>LocalClassChangePackets.ReadReplacement(bad));
        Check.Bytes([1,0,0,0,0,2],LocalClassChangePackets.ReplacementResult(0,2));
        Check.Bytes([1,22,0,0,0,1],LocalClassChangePackets.ReplacementResult(22,1));
        Check.Bytes([2,50,0,0,0,0],LocalClassChangePackets.ReplacementState(2,50));
        Check.Throws<ProtocolException>(()=>LocalClassChangePackets.ReplacementResult(0,128));
        byte[] replacementRaw=Convert.FromHexString("00112233445566778899AABBCC0201");
        var dto=LocalClassChangePackets.ReadReplacement(replacementRaw);
        Check.Equal((byte)2,dto.Grow);Check.Equal((byte)1,dto.Mode);Check.Bytes(replacementRaw[..13],dto.Opaque.ToArray());
        foreach(var bad in new byte[][]{[],replacementRaw[..^1],[..replacementRaw,0]})Check.Throws<ProtocolException>(()=>LocalClassChangePackets.ReadReplacement(bad));
        Check.Bytes([1,0,0,0,0,1],LocalClassChangePackets.ReplacementResult(0,1));
        Check.Bytes([1,22,0,0,0,2],LocalClassChangePackets.ReplacementResult(22,2));
        Check.Throws<ProtocolException>(()=>LocalClassChangePackets.ReplacementResult(0,128));
        return Task.CompletedTask;
    }
}
