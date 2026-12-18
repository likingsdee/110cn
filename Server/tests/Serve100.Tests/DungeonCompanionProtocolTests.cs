using System.Buffers.Binary;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class DungeonCompanionProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Dungeon companion START_MAP has independent native category5 bytes and separate actor keys",CompanionRows);
        yield return("Dungeon companion START_MAP preserves ordinary bytes and restores cached rooms without respawning",OrdinaryAndCached);
        yield return("Dungeon companion START_MAP rejects unsupported fields and native count or actor overflow",InvalidFields);
    }

    private static LocalDungeonWireRun Sky()=>new(11,2,3,0,4,1,57879,0x11223344,
        [new(51,20,0),new(51,20,0),new(51,20,0)])
        {Companions=[new(65006,20,5,0)]};

    private static Task CompanionRows()
    {
        // Synthetic independent patched native21-byte rows. The three ordinary
        // monsters use their own script indexes; AIC65006 selects AIC row0.
        byte[] ordinary0=[0,0,0,0,0,0,0x92,1,51,0,0,0,20,0,0,0,0,0,0,0,0];
        byte[] ordinary1=[0,0,1,0,0,0,0x93,1,51,0,0,0,20,0,0,0,0,0,0,0,0];
        byte[] ordinary2=[0,0,2,0,0,0,0x94,1,51,0,0,0,20,0,0,0,0,0,0,0,0];
        byte[] companion=[0,0,0,0,0,0,0x95,1,0xEE,0xFD,0,0,20,5,0,0,0,0,0,0,0];
        byte[] expected=[..Convert.FromHexString("040100443322110200010000000117E2000004"),
            ..ordinary0,..ordinary1,..ordinary2,..companion,0,0,0,255];
        var run=Sky();byte[] body=LocalDungeonPackets.Start(run);
        Check.Bytes(expected,body);Check.Equal(107,body.Length);Check.Equal((byte)4,body[18]);
        int offset=19+3*21;
        Check.Bytes(companion,body.AsSpan(offset,21).ToArray());
        Check.Equal(0U,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset+2)));
        Check.Equal((ushort)405,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(offset+6)));
        Check.Equal(65006U,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset+8)));
        Check.Equal((byte)5,body[offset+13]);Check.Equal(3,run.Monsters.Count);
        var indexed=run with {Companions=[new(65006,20,5,63)]};
        byte[] boundary=LocalDungeonPackets.Start(indexed);
        Check.Equal(63U,BinaryPrimitives.ReadUInt32LittleEndian(boundary.AsSpan(offset+2)));
        Check.Equal((ushort)405,BinaryPrimitives.ReadUInt16LittleEndian(boundary.AsSpan(offset+6)));
        byte[] second=[0,0,63,0,0,0,0x96,1,0xEE,0xFD,0,0,20,5,0,0,0,0,0,0,0];
        byte[] two=LocalDungeonPackets.Start(run with {Companions=[run.Companions[0],indexed.Companions[0]]});
        Check.Equal((byte)5,two[18]);Check.Bytes(companion,two.AsSpan(offset,21).ToArray());
        Check.Bytes(second,two.AsSpan(offset+21,21).ToArray());
        return Task.CompletedTask;
    }

    private static Task OrdinaryAndCached()
    {
        var ordinary=new LocalDungeonWireRun(3,0,3,0,0,1,58548,0x11223344,[new(1,5,0),new(2,5,3)]);
        byte[] expected=[..Convert.FromHexString("0001004433221102000100000001B4E4000002"),
            0,0,0,0,0,0,0x92,1,1,0,0,0,5,0,0,0,0,0,0,0,0,
            0,0,1,0,0,0,0x93,1,2,0,0,0,5,3,0,0,0,0,0,0,0,
            0,0,0,255];
        Check.Bytes(expected,LocalDungeonPackets.Start(ordinary));
        Check.Equal(0,ordinary.Companions.Count);
        var cached=Sky() with {CreateRoom=false};
        byte[] restore=Convert.FromHexString("040100443322110200010000000000FF");
        Check.Bytes(restore,LocalDungeonPackets.Start(cached));
        Check.Bytes(restore,LocalDungeonPackets.Start(cached));
        Check.Bytes([0,255],restore[14..]);Check.Equal(16,restore.Length);
        return Task.CompletedTask;
    }

    private static Task InvalidFields()
    {
        var run=Sky();var companion=run.Companions[0];
        foreach(var bad in new[]{companion with {ScriptIndex=64},companion with {Type=0},
            companion with {Type=6},companion with {Type=255},companion with {Code=0},companion with {Level=0}})
            Check.Throws<ProtocolException>(()=>LocalDungeonPackets.Start(run with {Companions=[bad]}));
        Check.Throws<ProtocolException>(()=>LocalDungeonPackets.Start(run with {ActorBase=401}));
        Check.Throws<ProtocolException>(()=>LocalDungeonPackets.Start(run with {ActorBase=65532}));
        var last=run with {ActorBase=65531};byte[] lastBody=LocalDungeonPackets.Start(last);
        Check.Equal((ushort)65534,BinaryPrimitives.ReadUInt16LittleEndian(lastBody.AsSpan(19+3*21+6)));
        var full=run with {Monsters=Enumerable.Repeat(new LocalDungeonWireMonster(51,20,0),254).ToArray()};
        Check.Equal((byte)255,LocalDungeonPackets.Start(full)[18]);
        Check.Throws<ProtocolException>(()=>LocalDungeonPackets.Start(full with
            {Monsters=Enumerable.Repeat(new LocalDungeonWireMonster(51,20,0),255).ToArray()}));
        Check.Throws<ProtocolException>(()=>LocalDungeonPackets.Start(run with
            {Monsters=[],Companions=Enumerable.Repeat(companion,256).ToArray()}));
        return Task.CompletedTask;
    }
}
