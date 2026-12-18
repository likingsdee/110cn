using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Protocol;

public static class LocalGameOptionPackets
{
    public const ushort SaveOpcode=197, NotificationOpcode=173;
    public const int DataLength=372;
    public static ImmutableArray<byte> ReadSave(ReadOnlySpan<byte> body)
    {
        if(body.Length!=DataLength+4 || BinaryPrimitives.ReadUInt32LittleEndian(body)!=DataLength)
            throw new ProtocolException("Invalid native game option snapshot length");
        return ImmutableArray.CreateRange(body[4..].ToArray());
    }
    public static byte[] Restore(ReadOnlySpan<byte> options)
        =>Restore(options,[],[]);
    public static byte[] Restore(ReadOnlySpan<byte> options,ReadOnlySpan<byte> quickChatFirst,ReadOnlySpan<byte> quickChatSecond)
    {
        if(options.Length!=DataLength)throw new ArgumentException("Expected native game option snapshot",nameof(options));
        if(!quickChatFirst.IsEmpty&&!LocalQuickChatPackets.ValidBlock(quickChatFirst)
            ||!quickChatSecond.IsEmpty&&!LocalQuickChatPackets.ValidBlock(quickChatSecond))
            throw new ArgumentException("Expected absent or complete native quick chat blocks");
        // The native config buffer survives account changes. Once this account
        // owns saved chat, clear an absent half instead of retaining old client bytes.
        // Both halves absent retain the historical no-chat restore behavior.
        int blockLength=quickChatFirst.IsEmpty&&quickChatSecond.IsEmpty?0:LocalQuickChatPackets.BlockLength;
        var body=new byte[4+DataLength+8+2*blockLength];
        BinaryPrimitives.WriteUInt32LittleEndian(body,DataLength);options.CopyTo(body.AsSpan(4));
        int at=4+DataLength;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at),checked((uint)blockLength));at+=4;
        quickChatFirst.CopyTo(body.AsSpan(at));at+=blockLength;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at),checked((uint)blockLength));at+=4;
        quickChatSecond.CopyTo(body.AsSpan(at));
        return body;
    }
}
