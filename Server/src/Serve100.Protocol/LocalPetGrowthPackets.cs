using System.Buffers.Binary;

namespace Serve100.Protocol;

public static class LocalPetGrowthPackets
{
    // N102 -> 033FDC20 / 110CN 0x143fd9600. Mode0 has no conditional evolution tail (6B).
    public static byte[] Experience(byte level,byte mode,uint experience,byte maximumLevel=20)
    {
        if(level<1||level>maximumLevel||mode!=0)throw new ProtocolException("Pet growth notification is outside the verified non-evolution mode");
        byte[] body=new byte[6];body[0]=level;body[1]=mode;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),experience);return body;
    }
}
