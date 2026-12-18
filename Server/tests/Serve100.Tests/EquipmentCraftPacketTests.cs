using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EquipmentCraftPacketTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Equipment amalgamation C1740 validates bag slots material mode and exact length",AttributeChange);
        yield return ("Equipment amalgamation C1738 validates both item references and native ACKs", Amalgamation);
        foreach(var test in EquipmentSelectionProtocolTests.Cases())yield return test;
        foreach(var test in EquipmentSelectionBridgeProtocolTests.Cases())yield return test;
        yield return("Equipment texture change native1538 has a service route",TextureRoute);
        foreach(var test in LocalTitleEnchantPacketTests.Cases())yield return test;
        yield return("Equipment craft native80 430 272 593 1734 complete request boundaries",Requests);
        yield return("Equipment craft independent success rejection and destruction tails",Responses);
        yield return("Equipment craft inventory delta independent rows and clear boundaries",InventoryDelta);
        yield return("Equipment craft worn delta single slot and clear boundaries",WornDelta);
    }
    private static Task AttributeChange()
    {
        Check.Equal(new LocalEquipmentAttributeChangeRequest(12,1,83),
            LocalEquipmentAttributeChangePackets.Read(Convert.FromHexString("0C00015300")));
        foreach(string hex in new[]{"0C000053","0C0000530000","0C00025300","0C00000C00","FFFF005300","0C0001FFFF"})
            Check.Throws<ProtocolException>(()=>LocalEquipmentAttributeChangePackets.Read(Convert.FromHexString(hex)));
        return Task.CompletedTask;
    }
    private static Task Amalgamation()
    {
        // Both tabs send this layout. The consumed item follows the retained target.
        byte[] request=Convert.FromHexString("0700785634128B00616A9D00");
        Check.Equal((ushort)1738,LocalEquipmentAmalgamationPackets.Opcode);
        Check.Equal(new LocalEquipmentAmalgamationRequest(7,0x12345678,139,0x9d6a61),
            LocalEquipmentAmalgamationPackets.Read(request));
        foreach(var invalid in new byte[][] { request[..11], [..request,0], new byte[12],
            Convert.FromHexString("0700785634120700616A9D00"),
            Convert.FromHexString("FFFF785634128B00616A9D00"),
            Convert.FromHexString("0700785634128B00FFFFFFFF") })
            Check.Throws<ProtocolException>(()=>LocalEquipmentAmalgamationPackets.Read(invalid));
        Check.Bytes(Convert.FromHexString("01070078563412"),LocalEquipmentAmalgamationPackets.Succeeded(7,0x12345678));
        Check.Bytes(Convert.FromHexString("000300"),LocalEquipmentAmalgamationPackets.Rejected(3));
        return Task.CompletedTask;
    }
    private static Task TextureRoute()
    {
        Check.True(Serve100.Host.LocalEquipmentCraftModule.Routes().Any(route=>route.Key.Opcode==1538),
            "Native1538 equipment texture change has no handler");
        Check.Equal(new LocalEquipmentTextureRequest(9,4,-1),LocalEquipmentCraftPackets.ReadTexture(Convert.FromHexString("090004FFFFFFFF")));
        Check.Equal(new LocalEquipmentTextureRequest(9,4,-1),LocalEquipmentCraftPackets.ReadTexture(Convert.FromHexString("090004FFFFFFFF00")));
        foreach(string hex in new[]{"090005FFFFFFFF","090004FFFFFFFF01","090004FFFFFF","090004FFFFFFFF0000"})
            Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ReadTexture(Convert.FromHexString(hex)));
        // Real decoded C1538 body: bag slot10, leather1, voucher template490709546.
        Check.Equal(new LocalEquipmentTextureRequest(10,1,490709546),LocalEquipmentCraftPackets.ReadTexture(Convert.FromHexString("0A00012AA23F1D")));
        var legacy=System.Text.Json.JsonSerializer.Deserialize<Serve100.Game.LocalEquipmentCraftCommand>("{\"Sequence\":1538,\"Method\":6,\"List\":0,\"Slot\":10,\"TemplateId\":0,\"PortableSlot\":490709546}")!;
        Check.Equal(490709546,legacy.PortableTemplateId);
        Check.True(System.Text.Json.JsonSerializer.Serialize(legacy).Contains("\"PortableSlot\":490709546",StringComparison.Ordinal));
        Check.Bytes(new byte[]{1},LocalEquipmentCraftPackets.TextureSucceeded());
        return Task.CompletedTask;
    }
    private static Task Requests()
    {
        // Independent synthetic bytes, grounded in native sender widths; not a captured game operation.
        const string upgrade="01030900785634120B00FFFF02000000B2E20100FFFF";
        Check.Equal(new LocalEquipmentUpgradeRequest(1,3,9,0x12345678,11,-1,"测",1,-1),
            LocalEquipmentCraftPackets.ReadUpgrade(Convert.FromHexString(upgrade)));
        Check.Equal(new LocalEquipmentForgeRequest(3,12,0x12345678,11,"测",0),
            LocalEquipmentCraftPackets.ReadForge(Convert.FromHexString("030C00785634120B0002000000B2E200")));
        Check.Equal(new LocalEquipmentBeadRequest(0,65,3,12,259),LocalEquipmentCraftPackets.ReadBead(Convert.FromHexString("004100030C0003010000")));
        Check.Equal(new LocalEquipmentBeadRequest(0,65,0,9,-1),LocalEquipmentCraftPackets.ReadBead(Convert.FromHexString("004100000900FFFFFFFF")));
        Check.Equal(new LocalEquipmentExpertEnchantRequest(17,10015129,2,0,9,0,233),
            LocalEquipmentCraftPackets.ReadExpertEnchant(Convert.FromHexString("110099D198000200090000E900")));
        // Native1734 pads the nine application bytes to the cipher block.
        Check.Equal(new LocalEquipmentRemodelRequest(0,12,0x12345678,11),
            LocalEquipmentCraftPackets.ReadRemodel(Convert.FromHexString("000C00785634120B00")));
        Check.Equal(new LocalEquipmentRemodelRequest(3,12,0x12345678,11),
            LocalEquipmentCraftPackets.ReadRemodel(Convert.FromHexString("030C00785634120B00000000")));
        // Invest and twist books carry no display name; only the random upgrade adds it.
        Check.Equal(new LocalEquipmentAmplifyBookRequest(0,26,100390336,73,1286,3,""),
            LocalEquipmentCraftPackets.ReadAmplifyBook(Convert.FromHexString("001A00C0D5FB0549000605000003")));
        Check.Equal(new LocalEquipmentAmplifyBookRequest(1,25,100050903,74,1284,2,""),
            LocalEquipmentCraftPackets.ReadAmplifyBook(Convert.FromHexString("011900D7A7F6054A000405000002")));
        Check.Equal(new LocalEquipmentAmplifyBookRequest(2,26,100390336,73,1286,5,"测"),
            LocalEquipmentCraftPackets.ReadAmplifyBook(Convert.FromHexString("021A00C0D5FB054900060500000502000000B2E2")));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ReadAmplifyBook(Convert.FromHexString("001A00C0D5FB05490006050000")));
        foreach(var parser in new Func<byte[],object>[]
        {
            b=>LocalEquipmentCraftPackets.ReadUpgrade(b),b=>LocalEquipmentCraftPackets.ReadForge(b),
            b=>LocalEquipmentCraftPackets.ReadBead(b),b=>LocalEquipmentCraftPackets.ReadExpertEnchant(b),
            b=>LocalEquipmentCraftPackets.ReadRemodel(b)
        })Check.Throws<ProtocolException>(()=>parser([]));
        foreach(string hex in new[]{upgrade[..^2],upgrade+"00",upgrade[..24]+"FFFFFFFF"+upgrade[32..],
            upgrade[..32]+"0000"+upgrade[36..],upgrade[..32]+"81FF"+upgrade[36..]})
            Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ReadUpgrade(Convert.FromHexString(hex)));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ReadForge(Convert.FromHexString("030C00785634120B00000000000000")));
        foreach(string hex in new[]{"010C00785634120B00","000C00000000000B00","000C00785634120B00010000","000C0078563412"})
            Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ReadRemodel(Convert.FromHexString(hex)));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ReadBead(new byte[16]));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ReadExpertEnchant(new byte[16]));
        return Task.CompletedTask;
    }
    private static Task Responses()
    {
        var result=new LocalEquipmentUpgradeView(1,3,12,11,500,-1,0,7,0,8);
        Check.Bytes(Convert.FromHexString("01010B00F4010000FFFF00070008030C00FFFFFFFF000000000000"),LocalEquipmentCraftPackets.Upgraded(result));
        Check.Bytes(Convert.FromHexString("01010B00F4010000FFFF00070300030C00FFFF010A007856341202000000FFFF000000000000"),
            LocalEquipmentCraftPackets.Upgraded(result with {ResultCode=3,NewLevel=0,Rewards=[new(10,0x12345678,2)]}));
        Check.Bytes(Convert.FromHexString("010B00F4010000070008030C00"),LocalEquipmentCraftPackets.Forged(3,12,11,500,7,true,8));
        Check.Bytes(Convert.FromHexString("010B00F4010000070107030C00"),LocalEquipmentCraftPackets.Forged(3,12,11,500,7,false,7));
        Check.Bytes(Convert.FromHexString("01030C00"),LocalEquipmentCraftPackets.BeadSucceeded(3,12));
        Check.Bytes(Convert.FromHexString("01012B03000000F90000000900000003000000"),LocalEquipmentCraftPackets.ExpertEnchanted(true,811,0,249,9,3));
        Check.Bytes(Convert.FromHexString("01002B03000000F90000000900000003000000"),LocalEquipmentCraftPackets.ExpertEnchanted(false,811,0,249,9,3));
        Check.Bytes(Convert.FromHexString("001300"),LocalEquipmentCraftPackets.Rejected());
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.Upgraded(result with {Rewards=[new(10,1,1)]}));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.Upgraded(result with {ResultCode=3,Rewards=[new(-1,1,1)]}));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.Forged(3,12,11,500,7,false,8));
        return Task.CompletedTask;
    }
    private static Task InventoryDelta()
    {
        // Independent synthetic153 rows: wallet, surviving weapon, two cleared material slots.
        var item=new LocalBagItemView(9,0x12345678,0x23456789,0x3456,new byte[119],true,7);
        var expected=new byte[615];expected[1]=4;
        Convert.FromHexString("78563412").CopyTo(expected,9);
        Convert.FromHexString("09007856341289674523075634").CopyTo(expected,156);
        Convert.FromHexString("4100FFFFFFFF").CopyTo(expected,309);
        Convert.FromHexString("6E01FFFFFFFF").CopyTo(expected,462);
        Check.Bytes(expected,LocalAssetsPackets.OrdinaryBagDelta(0x12345678,[item],[366,65]));
        var empty=new byte[309];empty[1]=2;
        Convert.FromHexString("0300FFFFFFFF").CopyTo(empty,3);
        Convert.FromHexString("7601FFFFFFFF").CopyTo(empty,156);
        Check.Bytes(empty,LocalAssetsPackets.OrdinaryBagDelta(null,[],[374,3]));
        Check.Bytes([0,0,0],LocalAssetsPackets.OrdinaryBagDelta(null,[],[]));
        foreach(ushort slot in new ushort[]{3,360,363,374})
        {
            var row=LocalAssetsPackets.OrdinaryBagDelta(null,[],[slot]);
            Check.Equal(156,row.Length);Check.Equal((byte)1,row[1]);
        }
        foreach(ushort slot in new ushort[]{0,1,2,361,362,375,ushort.MaxValue})
            Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBagDelta(null,[],[slot]));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBagDelta(null,[],[65,65]));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBagDelta(null,[item],[9]));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBagDelta(null,[item,item],[]));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBagDelta(null,[item with {Slot=2}],[]));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBagDelta(null,[],Enumerable.Repeat((ushort)65,371).ToArray()));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBagDelta(null,Enumerable.Repeat(item,370).ToArray(),[65]));
        return Task.CompletedTask;
    }
    private static Task WornDelta()
    {
        var item=new LocalBagItemView(12,0x12345678,0x23456789,0x3456,new byte[119],true,7);
        var expected=new byte[156];expected[0]=3;expected[1]=1;
        Convert.FromHexString("0C007856341289674523075634").CopyTo(expected,3);
        Check.Bytes(expected,LocalAssetsPackets.OrdinaryWornUpdate(12,item));
        var empty=new byte[156];empty[0]=3;empty[1]=1;
        Convert.FromHexString("1900FFFFFFFF").CopyTo(empty,3);
        Check.Bytes(empty,LocalAssetsPackets.OrdinaryWornUpdate(25,null));
        foreach(ushort slot in new ushort[]{12,13,14,15,16,17,18,19,20,21,22,23,24,25,32})
            Check.Equal(156,LocalAssetsPackets.OrdinaryWornUpdate(slot,null).Length);
        foreach(ushort slot in new ushort[]{0,11,26,31,33,ushort.MaxValue})
            Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryWornUpdate(slot,null));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryWornUpdate(13,item));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryWornUpdate(12,item with {Equipment=false}));
        return Task.CompletedTask;
    }
}
