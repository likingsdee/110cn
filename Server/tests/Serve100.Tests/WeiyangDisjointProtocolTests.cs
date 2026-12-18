using Serve100.Protocol;

namespace Serve100.Tests;

internal static class WeiyangDisjointProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Weiyang C26 preserves the native NPC disjoint vector and shared dynamic-list ACK",Vector);
        yield return ("Weiyang C26 limits47 to bag slots while preserving ordinary list0 and native batch bounds",Bounds);
    }
    private static Task Vector()
    {
        var row=LocalCommercePackets.ReadDisassembly(Convert.FromHexString("2FFFFF07000000020000C700"));
        Check.Equal((byte)47,row.List);Check.Equal(ushort.MaxValue,row.ToolSlot);Check.Equal(7u,row.Npc);Check.True(row.Slots.SequenceEqual(new ushort[]{0,199}));
        Check.Bytes(Convert.FromHexString("01020000C7002FFFFF0279000B000000030000007A000C00000006000000"),
            LocalCommercePackets.Disassembled(47,ushort.MaxValue,[0,199],[(121,11,3),(122,12,6)]));
        return Task.CompletedTask;
    }
    private static byte[] Body(byte list,params ushort[] slots)
    {
        var writer=new PacketWriter().U8(list).U16(ushort.MaxValue).U32(7).U8((byte)slots.Length);
        foreach(ushort slot in slots)writer.U16(slot);return writer.Bytes();
    }
    private static Task Bounds()
    {
        foreach(ushort slot in new ushort[]{0,99,100,199})Check.Equal(slot,LocalCommercePackets.ReadDisassembly(Body(47,slot)).Slots.Single());
        foreach(ushort slot in new ushort[]{9,64})Check.Equal(slot,LocalCommercePackets.ReadDisassembly(Body(0,slot)).Slots.Single());
        foreach(byte list in new byte[]{1,3,46,48,255})Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadDisassembly(Body(list,9)));
        foreach(ushort slot in new ushort[]{200,208,209,ushort.MaxValue})Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadDisassembly(Body(47,slot)));
        foreach(ushort slot in new ushort[]{0,8,65,199,200})Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadDisassembly(Body(0,slot)));
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadDisassembly(Body(47,0,0)));
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadDisassembly(Body(47)));
        Check.Equal(56,LocalCommercePackets.ReadDisassembly(Body(47,Enumerable.Range(0,56).Select(i=>(ushort)i).ToArray())).Slots.Length);
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadDisassembly(Body(47,Enumerable.Range(0,57).Select(i=>(ushort)i).ToArray())));
        var full=Body(47,0,199);Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadDisassembly(full[..^1]));
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadDisassembly(full.Concat(new byte[]{0}).ToArray()));return Task.CompletedTask;
    }
}
