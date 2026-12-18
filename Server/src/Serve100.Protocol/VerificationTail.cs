using System.Security.Cryptography;

namespace Serve100.Protocol;

public static class VerificationTail
{
    private static readonly HashSet<ushort> Gated = [28,29,38,39,46,142,260,280,283,293,294,333,337,366];
    // Evidence enumerates 0..4095 only. Callers supply the confirmed business length;
    // do not guess where a variable body ends or remove padding globally.
    public static bool IsKnownGated(byte @class, ushort opcode) => @class == 1 && Gated.Contains(opcode);
    public static byte[] Compute(ReadOnlySpan<byte> business)
    {
        if (business.Length is < 1 or > 400) throw new ProtocolException("Verification business length must be 1..400");
        byte[] d = MD5.HashData(business);
        return [(byte)(d[13]^d[8]^d[10]^d[0]^0x81), (byte)(d[12]^d[5]^d[9]^d[1]^0x78),
            (byte)(d[14]^d[4]^d[6]^d[2]^0x1A), (byte)(d[15]^d[7]^d[11]^d[3]^0xBF)];
    }
    public static void Validate(byte @class, ushort opcode, ReadOnlySpan<byte> body, int businessLength)
    {
        if (!IsKnownGated(@class, opcode) || body.Length != businessLength + 4)
            throw new ProtocolException("Verification shape is not confirmed");
        if (!CryptographicOperations.FixedTimeEquals(Compute(body[..businessLength]), body[businessLength..]))
            throw new ProtocolException("Verification trailer mismatch");
    }
}
