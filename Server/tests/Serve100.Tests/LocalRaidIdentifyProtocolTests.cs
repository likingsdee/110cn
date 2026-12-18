using System.Buffers.Binary;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalRaidIdentifyProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid N1 identify fields match native protobuf tags without changing the legacy vector",Information);
        yield return("Raid N1 identify rejects absent ambiguous or nonnumeric listener advertisements",Boundaries);
    }

    private static Task Information()
    {
        byte[] material=new byte[334];
        // Independent literal protobuf tags, lengths and varints. The334B
        // codec field is opaque and is checked byte-for-byte in this vector.
        byte[] prefix=Convert.FromHexString("10011ACE02");
        byte[] middle=Convert.FromHexString("220463682E373800400748005880A4A7DA06");
        byte[] tail=Convert.FromHexString("90D30E00A0D30E8B0FA8D30EC810");
        byte[] legacy=[..prefix,..material,..middle,..tail];
        byte[] actual=LocalChannelInformationPackets.Create(7,1800000000,material);
        Check.Equal(legacy.Length,BinaryPrimitives.ReadInt32LittleEndian(actual));
        Check.Bytes(legacy,actual[4..]);
        byte[] identify=Convert.FromHexString("6207312E322E332E34620831302E302E302E3168C1B80270C2B802");
        byte[] expected=[..prefix,..material,..middle,..identify,..tail];
        actual=LocalChannelInformationPackets.Create(7,1800000000,material,identifyAddresses:["1.2.3.4","10.0.0.1"],identifyPrimaryPort:40001,identifySecondaryPort:40002);
        Check.Equal(expected.Length,BinaryPrimitives.ReadInt32LittleEndian(actual));
        Check.Bytes(expected,actual[4..]);
        return Task.CompletedTask;
    }

    private static Task Boundaries()
    {
        byte[] material=new byte[334];
        foreach(string[] addresses in new string[][]{[],["0.0.0.0"],["1.2.3.4","1.2.3.4"],
            ["localhost"],["::1"],["1"],["1.2.3"],[" 1.2.3.4"],["1.2.3.4 "],["256.2.3.4"],
            ["1.2.3.4","1.2.3.5","1.2.3.6","1.2.3.7","1.2.3.8"]})
            Check.Throws<ProtocolException>(()=>LocalChannelInformationPackets.Create(7,1800000000,material,identifyAddresses:addresses,identifyPrimaryPort:40001,identifySecondaryPort:40002));
        foreach((ushort primary,ushort secondary) in new (ushort,ushort)[]{(0,1),(1,0),(1,1)})
            Check.Throws<ProtocolException>(()=>LocalChannelInformationPackets.Create(7,1800000000,material,identifyAddresses:["1.2.3.4"],identifyPrimaryPort:primary,identifySecondaryPort:secondary));
        Check.Throws<ProtocolException>(()=>LocalChannelInformationPackets.Create(7,1800000000,material,identifyAddresses:null,identifyPrimaryPort:40001,identifySecondaryPort:40002));
        return Task.CompletedTask;
    }
}
