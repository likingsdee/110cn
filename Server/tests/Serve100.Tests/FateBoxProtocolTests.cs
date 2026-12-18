using System.Buffers.Binary;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class FateBoxProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Fate box native6/8 exact inputs and independent account material ACK160 vector",Box);
        yield return("Common45 native full replacement153 rows retain signed slot count absolute quantity and opaque bytes",Common);
        yield return("Fate reward booster independent ACK160 vectors preserve trade1 account5 and default flag0",RewardBoxes);
    }
    private static Task Box()
    {
        foreach(string hex in new[]{"410002000000","4100020000000000"})
        {
            var bytes=Convert.FromHexString(hex);var request=LocalFateBoxPackets.Read(bytes);
            Check.Equal((ushort)65,request.Slot);Check.Equal(2U,request.Count);Check.Bytes(bytes,request.CompleteBody.ToArray());
        }
        foreach(string bad in new[]{"4100020000","41000200000000","4100020000000100","4100020000000001","410002000000000000"})
            Check.Throws<ProtocolException>(()=>LocalFateBoxPackets.Read(Convert.FromHexString(bad)));
        Check.Bytes(Convert.FromHexString("0100F3010000410002000000000000000100F2010000140000000005"),
            LocalFateBoxPackets.OpenedAccountMaterial(499,65,2,498,20));
        Check.Bytes([0,0,0],LocalFateBoxPackets.Rejected());
        Check.Throws<ProtocolException>(()=>LocalFateBoxPackets.OpenedAccountMaterial(499,64,2,498,20));
        Check.Throws<ProtocolException>(()=>LocalFateBoxPackets.OpenedAccountMaterial(499,65,2,498,0x80000000));
        return Task.CompletedTask;
    }
    private static Task Common()
    {
        Check.Bytes([45,0,0],LocalCommonInventoryPackets.Full45([]));
        byte[] raw=Enumerable.Range(0,119).Select(value=>(byte)value).ToArray();
        var row=new LocalBagItemView(49,498,int.MaxValue,0,raw);
        byte[] expected=new byte[156];expected[0]=45;expected[1]=1;raw.CopyTo(expected,3);
        BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(3),49);
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(5),498);
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(9),int.MaxValue);
        Check.Bytes(expected,LocalCommonInventoryPackets.Full45([row]));Check.Equal((byte)0,raw[0]);
        var sorted=LocalCommonInventoryPackets.Full45([row,row with {Slot=0,CountOrQuality=1}]);
        Check.Equal(309,sorted.Length);Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(sorted.AsSpan(3)));
        Check.Equal((ushort)49,BinaryPrimitives.ReadUInt16LittleEndian(sorted.AsSpan(156)));
        foreach(var invalid in new[]{row with {Slot=50},row with {Equipment=true},row with {CountOrQuality=0},row with {CountOrQuality=0x80000000}})
            Check.Throws<ProtocolException>(()=>LocalCommonInventoryPackets.Full45([invalid]));
        Check.Throws<ProtocolException>(()=>LocalCommonInventoryPackets.Full45([row,row]));
        Check.Throws<ProtocolException>(()=>LocalCommonInventoryPackets.Full45([row with {Raw119=new byte[153]}]));
        return Task.CompletedTask;
    }
    private static Task RewardBoxes()
    {
        // Frozen native18+10 contract: default attachment argument0, template
        // attachment type5 for account and1 for trade. Expected literals do
        // not call another production builder or encode the expected result.
        foreach(var row in new (uint Source,uint Reward,uint Count,byte Attach,string Hex)[]{
            (490023504,490023505,1,5,"0100502A351D410001000000000000000100512A351D010000000005"),
            (490023506,10319615,50,1,"0100522A351D410001000000000000000100FF769D00320000000001"),
            (490023507,490023508,1,1,"0100532A351D410001000000000000000100542A351D010000000001")})
            Check.Bytes(Convert.FromHexString(row.Hex),LocalFateBoxPackets.OpenedStackable(row.Source,65,1,row.Reward,row.Count,row.Attach));
        foreach(byte attach in new byte[]{0,2,3,7,8,255})
            Check.Throws<ProtocolException>(()=>LocalFateBoxPackets.OpenedStackable(490023506,65,1,10319615,50,attach));
        Check.Throws<ProtocolException>(()=>LocalFateBoxPackets.OpenedStackable(490023506,65,1,10319615,0,1));
        return Task.CompletedTask;
    }
}
