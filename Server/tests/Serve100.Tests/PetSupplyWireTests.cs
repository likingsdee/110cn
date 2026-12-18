using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class PetSupplyWireTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {yield return("Pet list7 combined rows preserve pets artifacts and supplies; C44 replies echo source7",Wire);}
    private static Task Wire()
    {
        var pet=SpecialAssetsTests.Asset(LocalSpecialItemKind.Pet) with {Slot=0};
        var artifact=SpecialAssetsTests.Asset(LocalSpecialItemKind.PetArtifact) with {Slot=160};
        var feed=new LocalBagItemView(216,24,100,0,new byte[119],false);
        var card=new LocalBagItemView(271,25,2,0,new byte[119],false);
        var body=LocalSpecialAssetsPackets.PetBag([LocalSpecialAssetsModule.ItemView(pet),LocalSpecialAssetsModule.ItemView(artifact)],[card,feed]);
        Check.Equal(3+4*153,body.Length);Check.Equal((byte)7,body[0]);Check.Equal((ushort)4,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1)));
        ushort[] slots=[0,160,216,271];
        for(int i=0;i<slots.Length;i++)Check.Equal(slots[i],BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3+153*i)));
        Check.Equal(pet.Pet!.NativeSerial,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(9)));
        Check.Equal(100u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(9+2*153)));
        Check.Throws<ProtocolException>(()=>LocalSpecialAssetsPackets.PetBag([],[feed with {Slot=215}]));
        Check.Throws<ProtocolException>(()=>LocalSpecialAssetsPackets.PetBag([],[feed with {Slot=272}]));
        Check.Throws<ProtocolException>(()=>LocalSpecialAssetsPackets.PetBag([],[feed,feed]));
        // Native C44 layout; original misfiled list0 capture is not a successful list7 capture.
        var request=LocalPotionPackets.Read(Convert.FromHexString("D80007723B00001800000000000000"));
        Check.Bytes(Convert.FromHexString("01D80007723B000018000000"),LocalPotionPackets.Accepted(request));
        Check.Bytes(Convert.FromHexString("00000007723B000018000000"),LocalPotionPackets.Rejected(request));
        foreach(ushort slot in new ushort[]{215,272})
            Check.Throws<ProtocolException>(()=>LocalPotionPackets.Read(new PacketWriter().U16(slot).U8(7).U32(1).U32(24).U32(0).Bytes()));
        return Task.CompletedTask;
    }
}
