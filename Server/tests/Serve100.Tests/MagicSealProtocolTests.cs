using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class MagicSealProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Magic seal independent command393 and inventory119 vectors preserve unrelated bytes",Vectors);
        yield return("Magic seal typed inventory cargo and actor projection survive movement",Projection);
    }
    private static Task Vectors()
    {
        var request=LocalMagicSealPackets.ReadUnseal(Convert.FromHexString("2000FFFF"));
        Check.Equal((ushort)32,request.EquipmentSlot);Check.Equal(ushort.MaxValue,request.ScrollSlot);
        Check.Throws<ProtocolException>(()=>LocalMagicSealPackets.ReadUnseal([32,0,255]));
        Check.Throws<ProtocolException>(()=>LocalMagicSealPackets.ReadUnseal([32,0,255,255,0]));
        var source=Enumerable.Range(0,119).Select(i=>(byte)i).ToArray();Array.Clear(source,0x47,16);
        var result=LocalMagicSealPackets.UnsealedCore(source,[new(15,20,25),new(41,30,35)],77);
        Check.Bytes(Convert.FromHexString("020F2900141E001923004DFF00000000"),result.AsSpan(0x47,16).ToArray());
        Check.Bytes(source.AsSpan(0,0x47).ToArray(),result.AsSpan(0,0x47).ToArray());Check.Bytes(source.AsSpan(0x57).ToArray(),result.AsSpan(0x57).ToArray());
        Check.Bytes(new byte[16],source.AsSpan(0x47,16).ToArray());
        Check.Throws<ProtocolException>(()=>LocalMagicSealPackets.UnsealedCore(result,[new(15,0,0)],0));
        Check.Throws<ProtocolException>(()=>LocalMagicSealPackets.UnsealedCore(source,[new(15,0,0),new(15,1,1)],0));
        Check.Throws<ProtocolException>(()=>LocalMagicSealPackets.UnsealedCore(source,[new(15,101,0)],0));
        return Task.CompletedTask;
    }
    private static Task Projection()
    {
        string hash=new('A',64);
        var row=new LocalItemAsset(Guid.NewGuid(),new(20,LocalItemKind.Weapon,9,64,12,1,45,1,ushort.MaxValue,hash),1,0,32,
            new LocalItemAttributes(123,45){MagicSeal=new(new(15,20,25),new(41,30,35),null,77,150,hash)},
            new byte[119].ToImmutableArray(),[]);
        var inventory=LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(row));
        Check.Bytes(Convert.FromHexString("020F2900141E001923004DFF00000000"),inventory.AsSpan(0x47,16).ToArray());
        var worn=row with {Location=3,Slot=12};var view=LocalAssetsModule.EquipmentView(worn);
        Check.Bytes(inventory.AsSpan(0x47,16).ToArray(),view.Raw119.AsSpan(0x47,16).ToArray());
        var cargo=LocalAssetsPackets.Cargo(2,152,[LocalAssetsModule.ItemView(row with {Location=2,Slot=0})]);
        // Cargo2 header is five bytes, followed by the independent 153-byte row and a trailing zero.
        Check.Bytes(inventory.AsSpan(0x47,16).ToArray(),cargo.AsSpan(5+0x47,16).ToArray());
        Check.True(!LocalItemRules.OrdinaryNew(row));
        return Task.CompletedTask;
    }
}
