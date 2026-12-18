using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Protocol;

public sealed record LocalQuickChatSaveDto(byte Block,ImmutableArray<byte> Data);
public static class LocalQuickChatPackets
{
    public const ushort SaveOpcode=368;
    public const int BlockLength=300;
    // 036CD510 emits two independent C368 requests: U8 block, U32 size,
    // five fixed 60-byte NUL-terminated string slots. Preserve bytes verbatim.
    public static LocalQuickChatSaveDto ReadSave(ReadOnlySpan<byte> body)
    {
        if(body.Length!=305||body[0]>1||BinaryPrimitives.ReadUInt32LittleEndian(body[1..])!=BlockLength||!ValidBlock(body[5..]))
            throw new ProtocolException("Invalid native quick chat block index length or slot termination");
        return new(body[0],ImmutableArray.CreateRange(body[5..].ToArray()));
    }
    internal static bool ValidBlock(ReadOnlySpan<byte> block)
    {
        if(block.Length!=BlockLength)return false;
        for(int at=0;at<BlockLength;at+=60)if(!block.Slice(at,60).Contains((byte)0))return false;
        return true;
    }
}
