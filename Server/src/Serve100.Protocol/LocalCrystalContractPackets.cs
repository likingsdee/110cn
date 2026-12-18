namespace Serve100.Protocol;

public sealed record LocalCrystalContractSelectionDto(byte Origin,byte Selection);

public static class LocalCrystalContractPackets
{
    // AF044 sender RVA0354B79D..0354B7DA writes two U8s, without a check tail.
    // UI+3D0 is 0 for local updates and 1 after the N889 UI restore caller.
    public static LocalCrystalContractSelectionDto ReadSelection(ReadOnlySpan<byte> body)
    {
        if(body.Length!=2)throw new ProtocolException("Crystal contract selection requires exactly two bytes");
        ValidateOrigin(body[0]);ValidateSelection(body[1]);
        return new(body[0],body[1]);
    }

    // ACK527 RVA035488B0: after the shared result U8, read and ignore one U8,
    // then cache the selection U8. Echoing origin is a compatibility value;
    // the original server's first tail byte has not been established.
    public static byte[] Accepted(byte origin,byte selection)
    {
        ValidateOrigin(origin);ValidateSelection(selection);
        return [1,origin,selection];
    }

    // N889 RVA03548A50 reads and ignores the first U8, then restores selection.
    // Zero is our compatible ignored value, not a proved original-server value.
    // FF means no selection; native UI translates it to signed DWORD -1.
    public static byte[] Selection(byte selection)
    {
        ValidateSelection(selection);
        return [0,selection];
    }

    // Shared 00 + error U16LE framing. This layer supplies no business code.
    public static byte[] Rejected(ushort nativeError)=>LocalCommercePackets.Rejected(nativeError);

    private static void ValidateOrigin(byte origin)
    {if(origin>1)throw new ProtocolException("Crystal contract selection origin must be zero or one");}
    private static void ValidateSelection(byte selection)
    {if(selection>5&&selection!=byte.MaxValue)throw new ProtocolException("Invalid crystal contract selection");}
}
