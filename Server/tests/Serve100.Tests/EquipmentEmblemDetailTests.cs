using System.Buffers.Binary;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EquipmentEmblemDetailTests
{
    public static Task Detail()
    {
        foreach(var (slot,ids) in new (byte,int[])[]{(14,[-1,-1]),(14,[2520000,2520001]),(22,[10001269])})
        {
            var raw=new byte[119];raw[60]=(byte)ids.Length;
            for(int i=0;i<ids.Length;i++)BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(61+4*i),ids[i]);
            var item=new LocalBagItemView(9,700001,1234,45,raw,true);
            var bag=LocalAssetsPackets.OrdinaryBag(0,0,[item]);
            AssertInventorySockets(bag.AsSpan(5),item.Slot,item.TemplateId,ids);
            var worn=LocalAssetsPackets.OrdinaryWornSet([item with {Slot=slot}]);
            AssertInventorySockets(worn.AsSpan(3),slot,item.TemplateId,ids);
            var actor=LocalEquipmentPackets.ActorRow(new(slot,item.TemplateId,1234,45,raw));
            AssertSockets(actor,29,ids);
        }
        return Task.CompletedTask;
    }
    private static void AssertInventorySockets(ReadOnlySpan<byte> payload,ushort slot,uint template,int[] ids)
    {
        Span<byte> identity=stackalloc byte[6];
        BinaryPrimitives.WriteUInt16LittleEndian(identity,slot);
        BinaryPrimitives.WriteUInt32LittleEndian(identity[2..],template);
        int start=payload.IndexOf(identity);
        Check.True(start>=0 && start==payload.LastIndexOf(identity),"Expected one matching equipment row");
        AssertSockets(payload,start+60,ids);
    }
    private static void AssertSockets(ReadOnlySpan<byte> packet,int at,int[] ids)
    {
        Check.Equal((byte)ids.Length,packet[at]);
        for(int i=0;i<ids.Length;i++)Check.Equal(ids[i],BinaryPrimitives.ReadInt32LittleEndian(packet.Slice(at+1+4*i)));
    }
    public static Task AuctionLegacyPlatinum()
    {
        var raw=new byte[119];raw[60]=1;
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(61),10001269);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(65),-1);
        var item=new LocalBagItemView(9,700001,1234,45,raw,true);
        var preview=LocalAuctionPackets.ItemDisplay(item);
        Check.Equal(10001269,BinaryPrimitives.ReadInt32LittleEndian(preview.AsSpan(37)));
        Check.Equal(0,BinaryPrimitives.ReadInt32LittleEndian(preview.AsSpan(41)));
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(65)));
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(65),2520000);
        Check.Throws<ProtocolException>(()=>LocalAuctionPackets.ItemDisplay(item));
        return Task.CompletedTask;
    }
}
