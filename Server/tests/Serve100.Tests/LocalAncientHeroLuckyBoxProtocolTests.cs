using System.Buffers.Binary;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalAncientHeroLuckyBoxProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Ancient hero lucky box1829 actual single and ten-open requests",Requests);
        yield return("Ancient hero lucky box1829 fixed193-byte result and1830 finish",Results);
    }

    private static Task Requests()
    {
        // Live single and ten-open C1829 from the same native client. Prefix is opaque.
        byte[] single=Convert.FromHexString("8819D1840000000060C9DC6900006600A79C3F1D00000000");
        byte[] multi=Convert.FromHexString("00000000000000000000000000016600A79C3F1D09000000");
        var a=LocalAncientHeroLuckyBoxPackets.ReadOpen(single);
        Check.Equal((byte)0,a.Mode);Check.Equal((ushort)102,a.SourceSlot);
        Check.Equal(490708135u,a.SourceTemplateId);Check.Equal(0,a.SelectedBoxIndex);
        Check.Bytes(single[..13],a.NativePrefix.ToArray());
        var b=LocalAncientHeroLuckyBoxPackets.ReadOpen(multi);
        Check.Equal((byte)1,b.Mode);Check.Equal(9,b.SelectedBoxIndex);
        single[0]=0;Check.Equal((byte)0x88,a.NativePrefix.Span[0]);
        byte[] arbitrary=Enumerable.Range(1,13).Select(x=>(byte)x).ToArray();
        Check.Bytes(arbitrary,LocalAncientHeroLuckyBoxPackets.ReadFinish(arbitrary).ToArray());
        foreach(var body in new[]{multi[..23],multi.Concat(new byte[1]).ToArray(),Changed(13,2),Changed(20,10),Changed(13,0),Changed(14,0),Changed(19,255)})
            Check.Throws<ProtocolException>(()=>LocalAncientHeroLuckyBoxPackets.ReadOpen(body));
        byte[] Changed(int offset,byte value){var copy=(byte[])multi.Clone();copy[offset]=value;return copy;}
        Check.Throws<ProtocolException>(()=>LocalAncientHeroLuckyBoxPackets.ReadFinish(arbitrary[..12]));
        Check.Throws<ProtocolException>(()=>LocalAncientHeroLuckyBoxPackets.ReadFinish(new byte[14]));
        return Task.CompletedTask;
    }

    private static Task Results()
    {
        var row=new LocalAncientHeroLuckyBoxReward(1,2,490709560,40,490709684,1);
        byte[] single=LocalAncientHeroLuckyBoxPackets.Opened(0,0,990,[row]);
        Check.Equal(194,single.Length);
        // Independent fixed vector through the first row; native requires the full zero tail.
        Check.Bytes(Convert.FromHexString("01000000000000000000DE030000010238A23F1D28000000B4A23F1D01000000"),single[..32]);
        Check.Bytes(new byte[162],single[32..]);
        var rows=Enumerable.Range(0,10).Select(i=>row with {BoxType=(byte)(i%4+1),Count=(uint)(i+1),LimitedTemplateId=0,LimitedCount=0}).ToArray();
        byte[] multi=LocalAncientHeroLuckyBoxPackets.Opened(1,9,1000,rows);
        Check.Equal(194,multi.Length);Check.Bytes(Convert.FromHexString("01010000000009000000E8030000"),multi[..14]);
        for(int i=0;i<10;i++)
        {
            int offset=14+18*i;
            Check.Equal(rows[i].BoxType,multi[offset]);Check.Equal((byte)2,multi[offset+1]);
            Check.Equal(490709560u,BinaryPrimitives.ReadUInt32LittleEndian(multi.AsSpan(offset+2)));
            Check.Equal((uint)(i+1),BinaryPrimitives.ReadUInt32LittleEndian(multi.AsSpan(offset+6)));
            Check.Bytes(new byte[8],multi.AsSpan(offset+10,8).ToArray());
        }
        Check.Bytes([0,210,0],LocalAncientHeroLuckyBoxPackets.Rejected(210));
        Check.Bytes([0,0,0],LocalAncientHeroLuckyBoxPackets.Rejected());
        Check.Bytes([1],LocalAncientHeroLuckyBoxPackets.Finished());
        Check.Bytes([0xE8,3,0,0],LocalAncientHeroLuckyBoxPackets.TreasureGauge(1000));
        Check.Throws<ProtocolException>(()=>LocalAncientHeroLuckyBoxPackets.Opened(1,9,0,[row]));
        Check.Throws<ProtocolException>(()=>LocalAncientHeroLuckyBoxPackets.Opened(0,1,0,[row]));
        Check.Throws<ProtocolException>(()=>LocalAncientHeroLuckyBoxPackets.Opened(0,0,-1,[row]));
        Check.Throws<ProtocolException>(()=>LocalAncientHeroLuckyBoxPackets.Opened(0,0,0,[row with {ResultGrade=0}]));
        Check.Throws<ProtocolException>(()=>LocalAncientHeroLuckyBoxPackets.Opened(0,0,0,[row with {LimitedCount=0}]));
        Check.Throws<ProtocolException>(()=>LocalAncientHeroLuckyBoxPackets.TreasureGauge(-1));
        return Task.CompletedTask;
    }
}
