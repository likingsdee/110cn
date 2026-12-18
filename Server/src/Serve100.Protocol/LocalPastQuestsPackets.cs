using System.Buffers.Binary;

namespace Serve100.Protocol;

public static class LocalPastQuestsPackets
{
    public static uint ReadPreview(ReadOnlySpan<byte> body)
    {
        if(body.Length!=4)throw new ProtocolException("Past quest preview requires one native U32 target");
        return BinaryPrimitives.ReadUInt32LittleEndian(body);
    }
    public static void ReadComplete(ReadOnlySpan<byte> body)
    {
        if(!body.IsEmpty)throw new ProtocolException("Past quest completion requires an empty body");
    }
    // Native033A1940 consumes the common result bit; it reads no success tail.
    public static byte[] PreviewResult(bool success)=>success?[1]:[0,7,0];
}
