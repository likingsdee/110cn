using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RuneGiftTests
{
    internal static IEnumerable<(string,Func<Task>)> PacketCases()
    {
        yield return("Talisman gift160 native conditional selection byte vectors",RuneSelectionVectors);
        yield return("Gift160 ordinary attribute and maximum count vectors remain compatible",RuneSelectionCompatibility);
        yield return("Talisman gift160 conditional rows reject invalid identities values and truncation",RuneSelectionMalformed);
        yield return("Talisman gift160 result shares native ordinary reward rows",RuneSelectionResult);
    }

    private static Task RuneSelectionVectors()
    {
        // Native038B9490: resource supplies N, followed by M U8 / 5-byte rows,
        // then E U8 / 16-byte rows. No final zero follows the rune rows.
        byte[] native=[65,0,1,0,0,0,0,0,130,251,251,5,0,1,
            130,251,251,5,1,0,0,0,2,0,0,0,3,0,0,0];
        Check.Equal(30,native.Length);
        var request=LocalCommercePackets.ReadGiftBoxUse(native);
        Check.Equal((ushort)65,request.Slot);Check.Equal(1u,request.OpenCount);Check.True(!request.Random);
        var one=request.Candidates.Single(row=>row.Items.SequenceEqual(new uint[]{100400002}));
        Check.Equal(0,one.Attributes.Length);Check.Equal(new LocalGiftBoxRuneSelection(100400002,1,2,3),one.Runes.Single());

        byte[] two=RuneSelectionBody([100400002,100400003],[],[(100400003,0u,255u,6u),(100400002,5u,4u,3u)]);
        Check.Equal(50,two.Length);
        var chosen=LocalCommercePackets.ReadGiftBoxUse(two).Candidates.Single(row=>row.Items.Length==2);
        Check.Equal(new LocalGiftBoxRuneSelection(100400003,0,255,6),chosen.Runes[0]);
        Check.Equal(new LocalGiftBoxRuneSelection(100400002,5,4,3),chosen.Runes[1]);
        Check.Equal((byte)0,chosen.Runes[0].First);Check.Equal((byte)255,chosen.Runes[0].Second);
        // The protocol admits the native byte domain; game/resource rules own narrower domains.
        var both=RuneSelectionBody([100400002],[(100400002,(byte)2)],[(100400002,1u,2u,3u)]);
        var combined=LocalCommercePackets.ReadGiftBoxUse(both).Candidates.Single(row=>row.Items.Length==1);
        Check.Equal(new LocalGiftBoxAttribute(100400002,2),combined.Attributes.Single());
        Check.Equal(1,combined.Runes.Length);
        return Task.CompletedTask;
    }

    private static Task RuneSelectionCompatibility()
    {
        // Independent nine-piece vector: FF remains a resource-validated weapon no-selection value.
        var supreme=LocalCommercePackets.ReadGiftBoxUse(Convert.FromHexString("4100010000000000701101007111010072110100731101007411010075110100761101007711010078110100097011010000711101000072110100007311010000741101000075110100007611010000771101000078110100FF00"));
        var supremeChoices=supreme.Candidates.Single(row=>row.Items.Length==9);
        Check.Equal((ushort)65,supreme.Slot);Check.Equal((byte)255,supremeChoices.Attributes.Single(row=>row.TemplateId==70008).Ability);

        Check.True(LocalCommercePackets.ReadGiftBoxUse([65,0,1,0,0,0]).Random);
        var batch=LocalCommercePackets.ReadGiftBoxUse([65,0,3,0,0,0,0,0]);
        Check.True(batch.Random);Check.Equal(3u,batch.OpenCount);Check.Equal(0,batch.Candidates.Length);
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadGiftBoxUse([65,0,3,0,0,0]));
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadGiftBoxUse([65,0,3,0,0,0,0,1]));
        var ordinary=LocalCommercePackets.ReadGiftBoxUse(RuneSelectionBody([100400002],[],[])).Candidates.Single();
        Check.Equal(0,ordinary.Attributes.Length);Check.Equal(0,ordinary.Runes.Length);
        var attribute=LocalCommercePackets.ReadGiftBoxUse(RuneSelectionBody([100400002],[(100400002,(byte)254)],[])).Candidates.Single();
        Check.Equal((byte)254,attribute.Attributes.Single().Ability);Check.Equal(0,attribute.Runes.Length);
        var ids=Enumerable.Range(1,255).Select(value=>(uint)value).ToArray();
        var attrs=ids.Select(id=>(id,(byte)1)).ToArray();
        var oldMaximum=RuneSelectionBody(ids,attrs,[]);Check.Equal(2305,oldMaximum.Length);
        Check.Equal(255,LocalCommercePackets.ReadGiftBoxUse(oldMaximum).Candidates.Single(row=>row.Items.Length==255).Attributes.Length);
        var extras=ids.Select(id=>(id,255u,0u,1u)).ToArray();
        var maximum=RuneSelectionBody(ids,attrs,extras);Check.Equal(6385,maximum.Length);
        Check.Equal(255,LocalCommercePackets.ReadGiftBoxUse(maximum).Candidates.Single(row=>row.Items.Length==255).Runes.Length);
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadGiftBoxUse(maximum.Concat(new byte[1]).ToArray()));
        return Task.CompletedTask;
    }

    private static Task RuneSelectionResult()
    {
        // Native033C8360..033C838D reads U32 ID / U32 quantity-or-seed /
        // U8 flag / U8 attach for every reward; colors arrive in inventory153.
        byte[] single=[1,0,100,0,0,0,65,0,1,0,0,0,0,0,0,0,1,0,
            130,251,251,5,7,0,0,0,0,2];
        Check.Bytes(single,LocalCommercePackets.SelectionBoxOpened(100,65,[new(100400002,7,2)]));
        var batch=(byte[])single.Clone();batch[8]=3;
        Check.Bytes(batch,LocalCommercePackets.SelectionBoxOpened(100,65,[new(100400002,7,2)],3));
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.SelectionBoxOpened(100,65,[new(100400002,7,2)],0));
        return Task.CompletedTask;
    }

    private static Task RuneSelectionMalformed()
    {
        // Unknown N can admit another structural interpretation. Invalid rune
        // rows must never survive at the resource's exact selection count.
        foreach(var body in new[]{
            RuneSelectionBody([100400002,100400003],[],[(100400002,1u,2u,3u),(100400002,1u,2u,3u)]),
            RuneSelectionBody([100400002],[],[(100400003,1u,2u,3u)]),
            RuneSelectionBody([100400002],[],[(100400002,256u,2u,3u)]),
            RuneSelectionBody([100400002],[],[(100400002,1u,256u,3u)]),
            RuneSelectionBody([100400002],[],[(100400002,1u,2u,256u)])})
        {
            int selected=body.Length==50?2:1;
            try{Check.True(LocalCommercePackets.ReadGiftBoxUse(body).Candidates.All(row=>row.Items.Length!=selected));}
            catch(ProtocolException){Check.True(true);}
        }
        var valid=RuneSelectionBody([100400002],[],[(100400002,1u,2u,3u)]);
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadGiftBoxUse(valid[..^1]));
        var invalidLast=RuneSelectionBody([100400002],[],[(100400002,1u,2u,uint.MaxValue)]);
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadGiftBoxUse(invalidLast));
        var duplicate=RuneSelectionBody([100400002,100400002],[],[]);
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadGiftBoxUse(duplicate));
        var badCount=(byte[])valid.Clone();badCount[13]=2;
        Check.True(LocalCommercePackets.ReadGiftBoxUse(badCount).Candidates.All(row=>row.Items.Length!=1));
        return Task.CompletedTask;
    }

    private static byte[] RuneSelectionBody(uint[] ids,(uint Id,byte Ability)[] attributes,
        (uint Id,uint First,uint Second,uint Third)[] runes)
    {
        var writer=new PacketWriter().U16(65).U32(1).U8(0).U8(0);
        foreach(uint id in ids)writer.U32(id);
        writer.U8(checked((byte)attributes.Length));foreach(var row in attributes)writer.U32(row.Id).U8(row.Ability);
        writer.U8(checked((byte)runes.Length));foreach(var row in runes)writer.U32(row.Id).U32(row.First).U32(row.Second).U32(row.Third);
        return writer.Bytes();
    }
}
