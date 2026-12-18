using System.Buffers.Binary;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalRandomBoxProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Random box1122 native keyed batch request and first reward list",Vectors);
    }

    private static Task Vectors()
    {
        // Source490708133 / key490708134 / two opens. Native038370F8..371AB.
        byte[] body=[0,65,0,0xA5,0x9C,0x3F,0x1D,121,0,0xA6,0x9C,0x3F,0x1D,2,0];
        var request=LocalRandomBoxPackets.Read(body);
        Check.Equal((ushort)65,request.SourceSlot);Check.Equal(490708133u,request.SourceTemplateId);
        Check.Equal((ushort)121,request.KeySlot);Check.Equal(490708134u,request.KeyTemplateId);Check.Equal((ushort)2,request.Count);
        foreach(var broken in new[]{body[..14],body.Concat(new byte[1]).ToArray(),Changed(0,4),Changed(13,0),Changed(13,101),Changed(7,65)})
            Check.Throws<ProtocolException>(()=>LocalRandomBoxPackets.Read(broken));
        byte[] Changed(int offset,byte value){var clone=(byte[])body.Clone();clone[offset]=value;return clone;}

        byte[] raw=Enumerable.Range(0,119).Select(i=>(byte)i).ToArray();
        byte[] preserved=(byte[])raw.Clone();var reward=new LocalCommerceItemView(66,490708135,2,0,raw);
        byte[] reply=LocalRandomBoxPackets.Opened(65,121,2,[reward]);
        Check.Equal(168,reply.Length);
        Check.Bytes([1,0,0,2,0,65,0,121,0,1,0],reply[..11]);
        Check.Equal((ushort)66,BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(11)));
        Check.Equal(490708135u,BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(13)));
        Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(17)));
        Check.Bytes(raw.AsSpan(13).ToArray(),reply.AsSpan(24,106).ToArray());
        Check.Bytes(new byte[38],reply.AsSpan(130).ToArray());Check.Bytes(preserved,raw);
        var multi=LocalRandomBoxPackets.Opened(65,121,2,[reward with {CountOrQuality=1},reward with {Slot=67,CountOrQuality=1}]);
        Check.Equal(321,multi.Length);Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(multi.AsSpan(9)));
        Check.Equal((ushort)67,BinaryPrimitives.ReadUInt16LittleEndian(multi.AsSpan(164)));
        Check.Throws<ProtocolException>(()=>LocalRandomBoxPackets.Opened(65,65,1,[reward]));
        Check.Throws<ProtocolException>(()=>LocalRandomBoxPackets.Opened(65,121,0,[reward]));
        Check.Throws<ProtocolException>(()=>LocalRandomBoxPackets.Opened(65,121,1,[]));
        Check.Throws<ProtocolException>(()=>LocalRandomBoxPackets.Opened(65,121,1,[reward with {Raw119=new byte[118]}]));
        Check.Bytes([0,0,0],LocalRandomBoxPackets.Rejected());Check.Bytes([0,4,0],LocalRandomBoxPackets.Rejected(4));
        return Task.CompletedTask;
    }
}
