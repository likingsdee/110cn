using System.Buffers.Binary;

namespace Serve100.Protocol;

public readonly record struct LocalPartyTcpRelayHeader(bool Registration,ushort Length,uint Source,uint Destination,bool Ping=false);

public static class LocalPartyTcpRelayPackets
{
    // Matching 100 builders 052094C5 and 05209B68, plus 110CN keepalive ping
    // (0x145BD5050: type=5, length=17, source=destination=key, flag=0, tick U32)
    // and pong consumer (0x1452150F5: type=4, echoing the same 17-byte frame).
    // The final header byte is the native compression flag. The relay preserves it and the entire payload.
    public const int HeaderLength=13;
    public const int PingLength=HeaderLength+4;
    public const int MaximumLength=8192; // Native send buffer at 05209B85, including header.
    public const ushort RegistrationType=0;
    public const ushort ForwardType=1;
    public const ushort PongType=4;
    public const ushort PingType=5;

    public static bool TryReadHeader(ReadOnlySpan<byte> bytes,out LocalPartyTcpRelayHeader header)
    {
        header=default;
        if(bytes.Length!=HeaderLength)return false;
        ushort type=BinaryPrimitives.ReadUInt16LittleEndian(bytes);
        ushort length=BinaryPrimitives.ReadUInt16LittleEndian(bytes[2..]);
        uint source=BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
        uint destination=BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]);
        if(source==0||destination==0)return false;
        bool valid=type switch
        {
            RegistrationType=>length==HeaderLength&&source==destination&&bytes[12]==0,
            ForwardType=>length is >HeaderLength and <=MaximumLength&&source!=destination&&bytes[12]<=1,
            PingType=>length==PingLength&&source==destination&&bytes[12]==0,
            _=>false
        };
        if(valid)header=new(type==RegistrationType,length,source,destination,type==PingType);
        return valid;
    }

    public static void WritePongType(Span<byte> frame)
    {
        if(frame.Length!=PingLength)throw new ArgumentException("Native TCP relay pong frame must be 17 bytes",nameof(frame));
        BinaryPrimitives.WriteUInt16LittleEndian(frame,PongType);
    }
}
