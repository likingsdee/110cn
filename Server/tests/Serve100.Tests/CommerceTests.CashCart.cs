using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceTests
{
    private static void CashCartWire()
    {
        Check.Bytes(Convert.FromHexString("0100000036010000609D9E7200000000"),LocalCommercePackets.CashPurchaseLimits([(310,1922997600,0)]));
        // Synthetic vectors from native4CFB700/339BFC0, cash-purchase-20261014/FINDINGS.md;
        // these are independent plaintext, not captured client traffic or observed UI.
        byte[] two=Convert.FromHexString("0000020000FF00C3860100000000000000000000FF00C48601000000000000000000");
        Check.Equal(34,two.Length);
        Check.True(LocalCommercePackets.ReadCashCart(two).SequenceEqual(new uint[]{100035,100036}));
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCash(two));
        Check.Bytes(Convert.FromHexString("0100FFFFFFFFC38601000000000001000000000000000000"),LocalCommercePackets.CashBought(100035,0,1));
        Check.Bytes(Convert.FromHexString("0100FFFFFFFFC48601000100000001000000000000000000"),LocalCommercePackets.CashBought(100036,1,1));
        byte[] one=Convert.FromHexString("0000010000FF00329E01000000000000000000");
        Check.Equal(106034u,LocalCommercePackets.ReadCash(one));
        Check.True(LocalCommercePackets.ReadCashCart(one).SequenceEqual(new uint[]{106034}));
        Check.Bytes(Convert.FromHexString("0100FFFFFFFF329E01000000000000000000000000000000"),LocalCommercePackets.CashBought(106034));
        two[6]=255;two[21]=255;
        Check.True(LocalCommercePackets.ReadCashCart(two).SequenceEqual(new uint[]{100035,100036}));
        Check.True(LocalCommercePackets.ReadCashCart(CashCartBody(99,100,99)).SequenceEqual(new uint[]{99,100,99}));
        uint[] maximum=Enumerable.Range(1,255).Select(i=>(uint)i).ToArray();
        Check.True(LocalCommercePackets.ReadCashCart(CashCartBody(maximum)).SequenceEqual(maximum));
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCashCart(new byte[]{0,0,0,0}));
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCashCart(two[..^1]));
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCashCart(two.Concat(new byte[1]).ToArray()));
        foreach(int index in new[]{0,1,2,3,4,5,6,19,20,21}.Concat(Enumerable.Range(11,8)).Concat(Enumerable.Range(26,8)))
        {
            byte[] bad=(byte[])two.Clone();bad[index]=1;
            Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCashCart(bad));
        }
        foreach(uint id in new uint[]{0,uint.MaxValue})
        {
            byte[] bad=(byte[])two.Clone();BinaryPrimitives.WriteUInt32LittleEndian(bad.AsSpan(22),id);
            Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCashCart(bad));
        }
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.CashBought(99,2,1));
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.CashBought(99,0,255));
        var compatibility=new LocalCashBuyCommand(7,99);Check.Equal(99u,compatibility.Commodity);
        Check.True(compatibility.Commodities.SequenceEqual(new uint[]{99}));
        var ordered=new LocalCashBuyCommand(7,[99,100,99]);Check.Equal(99u,ordered.Commodity);
        Check.True(ordered.Commodities.SequenceEqual(new uint[]{99,100,99}));
    }

    // Encodes only the independently documented ordinary request grammar; no production builder.
    internal static byte[] CashCartBody(params uint[] commodities)
    {
        byte[] body=new byte[4+15*commodities.Length];body[2]=checked((byte)commodities.Length);
        for(int i=0;i<commodities.Length;i++)
        {
            int at=4+15*i;body[at+1]=255;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at+3),commodities[i]);
        }
        return body;
    }
}
