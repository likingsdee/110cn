using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalSkillStyleSwitchDto(byte Current,uint Checksum);
public static class LocalSkillStylePackets
{
    // AF044 native sender RVA03D93A40 writes the current style. The verified
    // generic command layer supplies the four-byte verification suffix.
    public static LocalSkillStyleSwitchDto ReadSwitch(ReadOnlySpan<byte> body)
    {
        if(body.Length!=5||body[0]>1)throw new ProtocolException("Skill style switch requires current index and verification tail");
        return new(body[0],BinaryPrimitives.ReadUInt32LittleEndian(body[1..]));
    }
    // ACK260 consumer RVA0339FB60 reads the selected style on success.
    // Failure uses the existing shared U16 ACK error framing.
    public static byte[] Accepted(byte target)
    {if(target>1)throw new ProtocolException("Invalid target skill style");return [1,target];}
}
