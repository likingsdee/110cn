using System.Buffers.Binary;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EquipmentSelectionBridgeProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Selection native request and ACK independent bytes",Requests);
        yield return ("Selection inventory and actor updates preserve every native field",Projection);
        yield return ("Selection native153 reward and trade rows retain native offsets without compact marker",NativeProjection);
        yield return ("Amalgamation weapon scent and armor survive storage and original inventory and actor rows",Amalgamation);
        yield return ("Selection Actor block preserves bounded maximum avatar payload",ActorBudget);
        yield return ("Selection Actor refresh clears native scratch between unrelated equipment rows",ActorIsolation);
    }
    private static Task Requests()
    {
        Check.Equal(new LocalEquipmentSelectionRandomRequest(3,12,0x12345678,2),
            LocalEquipmentSelectionPackets.ReadRandom(Convert.FromHexString("030C007856341202000000")));
        Check.Equal(new LocalEquipmentSelectionApplyRequest(12,0x12345678),
            LocalEquipmentSelectionPackets.ReadApply(Convert.FromHexString("0C00785634120000")));
        Check.Equal(new LocalEquipmentSelectionSelectRequest(0,9,65,105),
            LocalEquipmentSelectionPackets.ReadSelect(Convert.FromHexString("000900410069")));
        Check.Equal(new LocalEquipmentSelectionTransferRequest(0,9,3,12),
            LocalEquipmentSelectionPackets.ReadTransfer(Convert.FromHexString("000900030C00")));
        Check.Bytes(Convert.FromHexString("01012A690002000000"),LocalEquipmentSelectionPackets.RandomSucceeded([1,42,105,0],2));
        Check.Bytes([1],LocalEquipmentSelectionPackets.ApplySucceeded());
        Check.Bytes([1,0,0,0,0],LocalEquipmentSelectionPackets.MutationSucceeded());
        Check.Bytes([0,0,0],LocalEquipmentSelectionPackets.Rejected());
        foreach(string raw in new[]{"030C0078563412020000","030C00785634120200000001","030C007856341203000000"})
            Check.Throws<ProtocolException>(()=>LocalEquipmentSelectionPackets.ReadRandom(Convert.FromHexString(raw)));
        Check.Throws<ProtocolException>(()=>LocalEquipmentSelectionPackets.ReadApply(Convert.FromHexString("0C007856341201")));
        Check.Throws<ProtocolException>(()=>LocalEquipmentSelectionPackets.RandomSucceeded([1,2,3],0));
        var random=Convert.FromHexString("030C007856341202000000");
        Check.Equal(new LocalEquipmentSelectionRandomRequest(3,12,0x12345678,2),LocalEquipmentSelectionPackets.ReadRandom([..random,0]));
        foreach(int padding in new[]{2,3,4,8,1000})
            Check.Throws<ProtocolException>(()=>LocalEquipmentSelectionPackets.ReadRandom([..random,..new byte[padding]]));
        foreach(var read in new Action<byte[]>[]{body=>LocalEquipmentSelectionPackets.ReadApply(body),
            body=>LocalEquipmentSelectionPackets.ReadSelect(body),body=>LocalEquipmentSelectionPackets.ReadTransfer(body)})
        {
            byte[] body=Convert.FromHexString("000900030C00");read(body);read([..body,0,0]);
            foreach(int padding in new[]{1,3,4,8,1000})Check.Throws<ProtocolException>(()=>read([..body,..new byte[padding]]));
            Check.Throws<ProtocolException>(()=>read([..body,0,1]));
        }
        return Task.CompletedTask;
    }
    private static Task Projection()
    {
        var raw=Enumerable.Range(0,119).Select(i=>(byte)i).ToArray();
        var item=new LocalBagItemView(9,0x12345678,12345,45,raw,true){SelectionAbilities=[1,42,105,0]};
        var ordinary=LocalAssetsPackets.ItemRow(item with {SelectionAbilities=null});
        var selected=LocalAssetsPackets.ItemRow(item);var expected=new byte[153];ordinary.CopyTo(expected,0);
        BinaryPrimitives.WriteUInt16LittleEndian(expected,9);new byte[]{1,42,105,0}.CopyTo(expected,144);
        Check.Bytes(expected,selected);Check.Bytes(raw,item.Raw119);Check.Equal(119,item.Raw119.Length);
        Check.Bytes(ordinary,LocalAssetsPackets.ItemRow(item with {SelectionAbilities=[0,0,0,0]}));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.ItemRow(item with {Equipment=false}));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.ItemRow(item with {SelectionAbilities=[1,2]}));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.ItemRow(item with {Slot=0x8009}));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.ItemRow(item with {Slot=0x8009,SelectionAbilities=null}));
        Check.Equal(5+3*153,LocalAssetsPackets.OrdinaryBag(0,0,[item]).Length);
        Check.Equal(3+153,LocalAssetsPackets.OrdinaryBagUpdate(null,[item]).Length);
        Check.Equal(6+153,LocalAssetsPackets.Cargo(2,8,[item with {Slot=1}]).Length);
        Check.Equal(9+153,LocalAssetsPackets.Cargo(12,8,[item with {Slot=1}]).Length);
        var worn=item with {Slot=12};Check.Equal(3+153,LocalAssetsPackets.OrdinaryWorn(worn).Length);
        Check.Equal(3+153,LocalAssetsPackets.OrdinaryWornUpdate(12,worn).Length);
        Check.Equal(3+15*153,LocalAssetsPackets.OrdinaryWornSet([worn]).Length);
        var weapon=new LocalBagWeaponView(12,item.TemplateId,item.CountOrQuality,item.Durability,item.Raw119){SelectionAbilities=item.SelectionAbilities};
        Check.Equal(3+153,LocalAssetsPackets.Worn(weapon).Length);Check.Equal(5+153,LocalAssetsPackets.Bag([weapon]).Length);
        var actor=new LocalEquipmentView(12,0x12345678,12345,45,new byte[119]){SelectionAbilities=[1,42,105,0]};
        var actorBytes=LocalEquipmentPackets.ActorRow(actor);
        Check.Equal(76,actorBytes.Length);Check.Bytes(Convert.FromHexString("04000000012A6900"),actorBytes[^8..]);
        var empty=LocalEquipmentPackets.ActorRow(actor with {SelectionAbilities=null});Check.Equal(76,empty.Length);
        Check.Bytes(Convert.FromHexString("0400000000000000"),empty[^8..]);
        Check.Throws<ProtocolException>(()=>LocalEquipmentPackets.ActorRow(actor with {SelectionAbilities=[1,2]}));
        // A selected row followed by ordinary rows and clear rows stays bounded.
        var delta=LocalAssetsPackets.OrdinaryBagDelta(null,[item],[65]);Check.Equal(3+2*153,delta.Length);
        Check.Bytes(expected,delta.AsSpan(3,153).ToArray());Check.Equal((ushort)65,BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(156)));
        return Task.CompletedTask;
    }
    private static Task NativeProjection()
    {
        var raw=Enumerable.Range(0,119).Select(i=>(byte)(i+1)).ToArray();var saved=raw.ToArray();
        var item=new LocalBagItemView(9,0x12345678,12345,45,raw,true){SelectionAbilities=[1,42,105,0]};
        var expected=new byte[153];LocalAssetsPackets.ItemRow(item with {SelectionAbilities=null}).CopyTo(expected,0);
        new byte[]{1,42,105,0}.CopyTo(expected,144);
        var native=LocalEquipmentSelectionPackets.NativeRow(item);Check.Bytes(expected,native);
        Check.Equal((ushort)9,BinaryPrimitives.ReadUInt16LittleEndian(native));Check.Bytes(saved,raw);
        Check.Bytes(saved.AsSpan(101,8).ToArray(),native.AsSpan(101,8).ToArray());
        native[0]^=1;native[144]^=1;Check.Bytes(saved,raw);Check.Bytes([1,42,105,0],item.SelectionAbilities!);
        var commerce=LocalEquipmentSelectionPackets.CommerceView(item);Check.Equal(119,commerce.Raw119.Length);
        Check.Equal((ushort)9,BinaryPrimitives.ReadUInt16LittleEndian(commerce.Raw119));
        Check.Bytes(expected,LocalEquipmentSelectionPackets.NativeRow(commerce));
        Check.Bytes(expected,LocalCommercePackets.Bought(0,0,0,commerce).AsSpan(17,153).ToArray());
        Check.Bytes(expected,LocalLotteryPackets.Opened(65,commerce).AsSpan(3,153).ToArray());
        Check.Bytes(expected,LocalRandomBoxPackets.Opened(65,66,1,[commerce]).AsSpan(11,153).ToArray());
        var mail=new LocalMailView(1,"A","B",0,1,[new(2,commerce,false)],false,false,false,false);
        var body=LocalMailPackets.Mailbox([mail]);Check.True(body.AsSpan().IndexOf(expected)>=0,"Mail carries native153 selection core");
        Check.Throws<ProtocolException>(()=>LocalEquipmentSelectionPackets.NativeRow(item with {Equipment=false}));
        Check.Throws<ProtocolException>(()=>LocalAuctionPackets.ItemDisplay(item));
        return Task.CompletedTask;
    }
    private static Task ActorIsolation()
    {
        byte[] selected=[11,42,0,0],other=[17,0,0,0];
        LocalEquipmentView Row(byte slot,byte[]? abilities=null)=>new(slot,1000u+slot,1,1,new byte[119]){SelectionAbilities=abilities};
        var rows=new[]{Row(14),Row(12,selected),Row(16),Row(21,other),Row(22,new byte[4]),Row(23)};
        byte[][] expected=[new byte[4],selected,new byte[4],other,new byte[4],new byte[4]];
        var reader=new PacketReader(rows.SelectMany(LocalEquipmentPackets.ActorRow).ToArray());
        Span<byte> scratch=stackalloc byte[4];scratch.Fill(0xA5);
        foreach(var active in expected)
        {
            // Native033EE1FD reuses the same four-byte local for every row.
            // 04FB40B0 copies the received length; zero bytes leave it intact.
            // The fusion length blocks and source follow the 56-byte fixed prefix.
            reader.Raw(56);Check.Equal(0u,reader.U32());Check.Equal(0u,reader.U32());Check.Equal(0u,reader.U32());
            uint length=reader.U32();Check.True(length<=4);
            reader.Raw(checked((int)length)).CopyTo(scratch);
            Check.Bytes(active,scratch.ToArray());
        }
        Check.Equal(0,reader.Remaining);
        return Task.CompletedTask;
    }
    private static Task ActorBudget()
    {
        byte[] raw=new byte[119];raw[0x27]=2;raw[0x3c]=2;raw[0x61]=1;
        var row=new LocalEquipmentView(9,1,1,1,raw){LinkedTemplateId=1,LinkedRaw=new byte[30],AvatarSockets=new byte[30],AvatarColors=new byte[4]};
        // Avatar payload including the restored native late fields.
        Check.Equal(180,LocalEquipmentPackets.ActorRow(row).Length);
        raw[0x47]=3;raw[0x65]=1;raw[0x72]=1;
        // All variable native fields are at their existing bounded maxima:
        // linked34 + avatar42 + common/conditional132 =208B.
        Check.Equal(208,LocalEquipmentPackets.ActorRow(row).Length);
        Check.Throws<ProtocolException>(()=>LocalEquipmentPackets.ActorRow(row with {SelectionAbilities=[1,0,0,0]}));
        Check.Throws<ProtocolException>(()=>LocalEquipmentPackets.ActorRow(row with {LinkedRaw=new byte[31]}));
        return Task.CompletedTask;
    }
    private static Task Amalgamation()
    {
        var pants=EquipmentSelectionTests.Asset(EquipmentSelectionTests.Pants,0,9);
        var film=EquipmentSelectionTests.Asset(EquipmentSelectionTests.TransferPants,0,10);
        var donorCore=film.Raw119.ToArray();
        new byte[]{2,7,3,9,1}.CopyTo(donorCore,114);
        film=film with {Raw119=[..donorCore]};
        var weapon=EquipmentSelectionTests.Asset(EquipmentSelectionTests.Weapon,0,11);
        var material=EquipmentSelectionTests.Asset(EquipmentSelectionTests.Material,0,121);
        material=material with {Template=material.Template with {TemplateId=10316033}};
        foreach(var item in new[]{Serve100.Game.LocalAmalgamationCore.Apply(pants,film),
            Serve100.Game.LocalAmalgamationCore.Apply(weapon,material,16,3)})
        {
            bool scent=item.InstanceId==weapon.InstanceId;
            Check.Equal(scent?weapon.InstanceId:pants.InstanceId,item.InstanceId);
            uint donor=scent?10316033:film.Template.TemplateId;
            var stored=System.Text.Json.JsonSerializer.Deserialize<Serve100.Game.LocalItemAsset>(System.Text.Json.JsonSerializer.Serialize(item))!;
            Check.True(Serve100.Game.LocalItemRules.Same(stored,item));
            var view=Serve100.Host.LocalAssetsModule.ItemView(stored) with {SelectionAbilities=[2,4,6,8]};
            var wire=LocalAssetsPackets.ItemRow(view);
            Check.Equal(153,wire.Length);Check.Equal((byte)4,wire[123]);
            Check.Equal(donor,BinaryPrimitives.ReadUInt32LittleEndian(wire.AsSpan(124)));
            Check.Bytes(scent?[16,3,0,0,0]:[2,7,3,9,1],wire[114..119]);
            Check.Bytes([2,4,6,8],wire[144..148]);
            Check.Bytes(wire,LocalEquipmentSelectionPackets.NativeRow(LocalEquipmentSelectionPackets.CommerceView(view)));
            var worn=Serve100.Host.LocalAssetsModule.EquipmentView(item with {Slot=item.Template.WornSlot});
            var actor=LocalEquipmentPackets.ActorRow(worn);
            Check.Bytes([0,0,0,0,1,0,0,0,4],actor[^21..^12]);
            Check.Equal(donor,BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(actor.Length-12)));
            Check.Throws<InvalidDataException>(()=>Serve100.Game.LocalAmalgamationCore.Apply(item,scent?material:film,1,1));
        }
        return Task.CompletedTask;
    }
}
