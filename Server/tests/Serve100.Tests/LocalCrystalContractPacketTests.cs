using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalCrystalContractPacketTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Crystal contract native C527 exact two-byte origin and selection boundaries",Requests);
        yield return("Crystal contract ACK527 and N889 independent complete byte vectors",Responses);
        yield return("Crystal contract ACK527 shared U16 error envelope preserves caller code",Failures);
    }

    private static Task Requests()
    {
        // Handwritten synthetic bodies from the AF044 sender widths and setter
        // callers. N889 can cause origin=1 echoes; these are not payment flags.
        foreach(var (hex,origin,selection) in new (string,byte,byte)[]
        {
            ("0000",0,0),("0001",0,1),("0002",0,2),("0003",0,3),
            ("0004",0,4),("0005",0,5),("00FF",0,255),
            ("0100",1,0),("0101",1,1),("0102",1,2),("0103",1,3),
            ("0104",1,4),("0105",1,5),("01FF",1,255)
        })
            Check.Equal(new LocalCrystalContractSelectionDto(origin,selection),
                LocalCrystalContractPackets.ReadSelection(Convert.FromHexString(hex)));

        foreach(byte[] bad in new byte[][]
        {
            [],[0],[1],[0,0,0],[1,5,0],[0,255,0,0],
            [2,0],[255,0],[0,6],[1,6],[0,254],[1,254]
        })Check.Throws<ProtocolException>(()=>LocalCrystalContractPackets.ReadSelection(bad));
        return Task.CompletedTask;
    }

    private static Task Responses()
    {
        // Complete parser-derived synthetic bodies, not captured original-server replies.
        // ACK echo and N889 ignored zero are explicitly compatible server choices.
        foreach(var (origin,selection,hex) in new (byte,byte,string)[]
        {
            (0,0,"010000"),(0,1,"010001"),(0,2,"010002"),(0,3,"010003"),
            (0,4,"010004"),(0,5,"010005"),(0,255,"0100FF"),
            (1,0,"010100"),(1,5,"010105"),(1,255,"0101FF")
        })Check.Bytes(Convert.FromHexString(hex),LocalCrystalContractPackets.Accepted(origin,selection));

        foreach(var (selection,hex) in new (byte,string)[]
        {
            (0,"0000"),(1,"0001"),(2,"0002"),(3,"0003"),
            (4,"0004"),(5,"0005"),(255,"00FF")
        })Check.Bytes(Convert.FromHexString(hex),LocalCrystalContractPackets.Selection(selection));

        foreach(byte origin in new byte[]{2,255})
            Check.Throws<ProtocolException>(()=>LocalCrystalContractPackets.Accepted(origin,0));
        foreach(byte selection in new byte[]{6,254})
        {
            Check.Throws<ProtocolException>(()=>LocalCrystalContractPackets.Accepted(0,selection));
            Check.Throws<ProtocolException>(()=>LocalCrystalContractPackets.Selection(selection));
        }
        return Task.CompletedTask;
    }

    private static Task Failures()
    {
        // Arbitrary caller-supplied U16 values test only framing and endianness.
        // These numbers make no claim about native C527 business-error meanings.
        Check.Bytes(Convert.FromHexString("000000"),LocalCrystalContractPackets.Rejected(0));
        Check.Bytes(Convert.FromHexString("003412"),LocalCrystalContractPackets.Rejected(0x1234));
        Check.Bytes(Convert.FromHexString("00FFFF"),LocalCrystalContractPackets.Rejected(ushort.MaxValue));
        return Task.CompletedTask;
    }
}
