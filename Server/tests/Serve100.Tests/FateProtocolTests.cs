using System.Buffers.Binary;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class FateProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Fate178 state and fifteen-byte authorization match frozen independent vectors",StateAndAuthorization);
        yield return("Fate node/result requests retain opaque bytes and reject incorrect finalized widths",NodeAndResult);
        yield return("Fate rank/shop/equipment requests preserve reported operands without granting authority",Selectors);
        yield return("Fate native faction12 is distinct from rank16 and preserves exact operands",Faction);
        yield return("Fate native node19 preserves opaque prefix and differs from finalized24",NativeNode);
        yield return("Fate ability report12 preserves selection operands without an invented reply",AbilityReport);
        yield return("Fate native result8 preserves caller bytes and has a proved failure envelope",NativeResult);
        yield return("Fate native rank12 reset8 and shop24 have distinct exact shapes",NativeCampRequests);
        yield return("Fate native pickup20 retains coordinates and differs from finalized24",NativePickup);
        yield return("Fate result exit3 retains selectors and success/failure conditional tails",ResultExit);
        yield return("Fate pickup24 retains native telemetry and rejects nonzero finalized fields",Pickup);
        yield return("Fate result/rank/equipment/buff replies match independent byte layouts",Replies);
        yield return("Fate list44 and ground40 carry complete native153 rows",EquipmentRows);
        yield return("Fate layered scene retains actor21 and object21 rows with native mode11",LayeredScene);
        yield return("Fate native NPC town21/24 preserve destination identity and previous area width",NpcTown);
        yield return("Fate event108 preserves rows and one extras tail for BattlePass visibility",EventVisibility);
        yield return("Fate event108 Host initializes Weiyang NPC visibility before town with independent BattlePass filtering",HostEventVisibility);
        yield return("Fate shared dungeon TCP refuses empty C18 and event requests on the same connection",()=>FateHostTests.SharedDungeonRefusals(false));
        yield return("Fate shared dungeon TCP refuses activity box C160 without consuming the source",()=>FateHostTests.SharedDungeonRefusals(true));
        yield return("Fate native9/reference16 empty reports preserve bodies and emit complete ACK18 success/failure",EmptyConsumption);
    }
    private static Task StateAndAuthorization()
    {
        var state=new LocalFateWireState(0x12345678,[0x11,0x22,0x33,0x44,0x55,0x66,0x77],
            [0x81,0x82,0x83,0x84,0x85,0x86,0x87],0x1234,[0x11223344,0x55667788,0x12345678],true,3,9);
        // Fixed independent fields, no production reader or projection used as oracle.
        byte[] expected=Convert.FromHexString(
            "0078563412000000000000000000000000"+
            "0100000011000000020000002200000003000000330000000400000044000000"+
            "05000000550000000600000066000000070000007700000034120000"+
            "0100000081000000020000008200000003000000830000000400000084000000"+
            "05000000850000000600000086000000070000008700000000"+
            "44332211887766557856341200000000000103000000010101000000"+
            "00000000000000000900000000000000");
        Check.Equal(178,expected.Length);Check.Bytes(expected,LocalFatePackets.State178(state));
        Check.Bytes(Convert.FromHexString("010000000000010203040506070809"),LocalFatePackets.Authorize15([0,1,2,3,4,5,6,7,8,9]));
        Check.Bytes(Convert.FromHexString("00010203040506070809"),LocalFatePackets.Presets10([0,1,2,3,4,5,6,7,8,9]));
        Check.Bytes([0,0,0],LocalFatePackets.AuthorizeRejected());LocalFatePackets.ReadAuthorize([]);
        Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadAuthorize([0]));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.Presets10([0]));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.Presets10([0,1,2,3,4,5,6,7,8,256]));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.Presets10([0,1,2,3,4,5,6,7,8,-1]));
        foreach(var invalid in new[]{state with {Points=-1},state with {SinSpent=-1},state with {Blessings=[0]},
            state with {Sins=[0]},state with {Equipped=[0]},state with {StoryCount=7},state with {FullClears=-1},
            state with {Blessings=[-1,0,0,0,0,0,0]},state with {Sins=[0,0,0,0,0,0,-1]},state with {Equipped=[0,-1,0]}})
            Check.Throws<ProtocolException>(()=>LocalFatePackets.State178(invalid));
        return Task.CompletedTask;
    }
    private static Task NativeNode()
    {
        byte[] body=Convert.FromHexString("A0A1A2A3A4A5A6A7A8A9AAABAC04AB78563412");
        var request=LocalFatePackets.ReadNode19(body);
        Check.Equal((byte)4,request.Phase);Check.Equal((byte)0xAB,request.Node);Check.Equal(0x12345678U,request.ReportedShopPoints);
        Check.Bytes(body[..13],request.Unknown0To12.ToArray());Check.Bytes(body,request.CompleteBody.ToArray());
        RejectWidths(body,b=>LocalFatePackets.ReadNode19(b));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadNode24(body));
        var finalized=body.Concat(new byte[5]).ToArray();
        var reference=LocalFatePackets.ReadNode24(finalized);
        Check.Equal(request.Phase,reference.Phase);Check.Equal(request.Node,reference.Node);
        Check.Equal(request.ReportedShopPoints,reference.ReportedShopPoints);
        var bad=body.ToArray();bad[13]=5;Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadNode19(bad));
        body[0]=0;Check.Equal((byte)0xA0,request.Unknown0To12[0]);Check.Equal((byte)0xA0,request.CompleteBody[0]);
        return Task.CompletedTask;
    }
    private static Task AbilityReport()
    {
        byte[] body=Convert.FromHexString("000000000200000078563412");
        var request=LocalFatePackets.ReadAbilityReport12(body);
        Check.Equal(2U,request.Kind);Check.Equal(0x12345678U,request.ReportedId);Check.Bytes(body,request.CompleteBody.ToArray());
        RejectWidths(body,b=>LocalFatePackets.ReadAbilityReport12(b));
        for(int offset=0;offset<4;offset++)
        {var bad=body.ToArray();bad[offset]=1;Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadAbilityReport12(bad));}
        // Invalid kind is preserved for the scoped Game refusal, not turned into a successful ACK.
        var unknown=body.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(unknown.AsSpan(4),uint.MaxValue);
        Check.Equal(uint.MaxValue,LocalFatePackets.ReadAbilityReport12(unknown).Kind);
        body[8]=0;Check.Equal((byte)0x78,request.CompleteBody[8]);
        return Task.CompletedTask;
    }
    private static Task ResultExit()
    {
        byte[] body=Convert.FromHexString("010201");var request=LocalFatePackets.ReadResultExit3(body);
        Check.Equal((byte)1,request.Action);Check.Equal((byte)2,request.Option);Check.Bytes(body,request.CompleteBody.ToArray());
        RejectWidths(body,b=>LocalFatePackets.ReadResultExit3(b));
        foreach(var invalid in new[]{new byte[]{0,2,1},new byte[]{3,2,1},new byte[]{1,4,1},new byte[]{1,2,0}})
            Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadResultExit3(invalid));
        Check.Bytes([1,1,2],LocalFatePackets.ResultExitAccepted(1,2));Check.Bytes([1,2,2],LocalFatePackets.ResultExitAccepted(2,2));
        Check.Bytes([0,0,0,2],LocalFatePackets.ResultExitRejected(2));
        body[1]=0;Check.Equal((byte)2,request.CompleteBody[1]);return Task.CompletedTask;
    }
    private static Task NativeResult()
    {
        byte[] body=Convert.FromHexString("EFBEADDE00000000");
        var request=LocalFatePackets.ReadResult8(body);
        Check.Bytes(Convert.FromHexString("EFBEADDE"),request.Unknown0To3.ToArray());Check.Bytes(body,request.CompleteBody.ToArray());
        RejectWidths(body,b=>LocalFatePackets.ReadResult8(b));Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadResult16(body));
        foreach(int offset in Enumerable.Range(4,4))
        {var bad=body.ToArray();bad[offset]=1;Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadResult8(bad));}
        var finalized=body.Concat(new byte[8]).ToArray();Check.Bytes(finalized,LocalFatePackets.ReadResult16(finalized).CompleteBody.ToArray());
        Check.Bytes([0,0,0],LocalFatePackets.ResultRejected());
        body[0]=0;Check.Equal((byte)0xEF,request.Unknown0To3[0]);Check.Equal((byte)0xEF,request.CompleteBody[0]);
        return Task.CompletedTask;
    }
    private static Task NativeCampRequests()
    {
        byte[] rank=Convert.FromHexString("4B1000000100000003000000");
        foreach(int action in new[]{1,2,4,5})
        {BinaryPrimitives.WriteInt32LittleEndian(rank.AsSpan(4),action);var read=LocalFatePackets.ReadRank12(rank);
            Check.Equal(action,read.Action);Check.Equal(3,read.Id);Check.Bytes(rank,read.CompleteBody.ToArray());}
        RejectWidths(rank,b=>LocalFatePackets.ReadRank12(b));
        byte[] reset=Convert.FromHexString("4B10000006000000");
        foreach(int action in new[]{3,6})
        {
            BinaryPrimitives.WriteInt32LittleEndian(reset.AsSpan(4),action);var request=LocalFatePackets.ReadReset8(reset);
            Check.Equal(action,request.Action);Check.Equal(0,request.Id);Check.Bytes(reset,request.CompleteBody.ToArray());
            Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadRank12([..reset,0,0,0,0]));
        }
        RejectWidths(reset,b=>LocalFatePackets.ReadReset8(b));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadRank12([..reset,0,0,0,0]));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadReset8(rank[..8]));
        var wrong=reset.ToArray();wrong[0]=0;Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadReset8(wrong));
        byte[] shop=Convert.FromHexString("4B10000008000000000000004100000005000000FA000000");
        var purchase=LocalFatePackets.ReadShop24(shop);Check.Equal(0,purchase.Kind);Check.Equal(65,purchase.ProductId);
        Check.Equal(5,purchase.ReportedPrice);Check.Equal(250,purchase.ReportedRemaining);Check.Bytes(shop,purchase.CompleteBody.ToArray());
        RejectWidths(shop,b=>LocalFatePackets.ReadShop24(b));Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadShop32(shop));
        var legacy=LocalFatePackets.ReadShop32([..shop,..new byte[8]]);Check.Equal(purchase.ProductId,legacy.ProductId);
        wrong=shop.ToArray();wrong[4]=9;Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadShop24(wrong));
        BinaryPrimitives.WriteInt32LittleEndian(shop.AsSpan(16),-1);Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadShop24(shop));
        return Task.CompletedTask;
    }
    private static Task NodeAndResult()
    {
        byte[] node=Convert.FromHexString("000102030405060708090A0B0C04ABFFFFFFFF0000000000");
        var request=LocalFatePackets.ReadNode24(node);Check.Equal((byte)4,request.Phase);Check.Equal((byte)0xAB,request.Node);
        Check.Equal(uint.MaxValue,request.ReportedShopPoints);Check.Bytes(node[..13],request.Unknown0To12.ToArray());
        Check.Bytes(node,request.CompleteBody.ToArray());RejectWidths(node,b=>LocalFatePackets.ReadNode24(b));
        var invalid=node.ToArray();invalid[13]=5;Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadNode24(invalid));
        foreach(int offset in Enumerable.Range(19,5))
        {var tail=node.ToArray();tail[offset]=1;Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadNode24(tail));}
        node[0]=255;Check.Equal((byte)0,request.Unknown0To12[0]);Check.Equal((byte)0,request.CompleteBody[0]);
        byte[] result=Convert.FromHexString("EFBEADDE000000000000000000000000");
        var query=LocalFatePackets.ReadResult16(result);Check.Bytes(Convert.FromHexString("EFBEADDE"),query.Unknown0To3.ToArray());
        Check.Bytes(result,query.CompleteBody.ToArray());RejectWidths(result,b=>LocalFatePackets.ReadResult16(b));
        foreach(int offset in Enumerable.Range(4,12))
        {var tail=result.ToArray();tail[offset]=1;Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadResult16(tail));}
        result[0]=0;Check.Equal((byte)0xEF,query.Unknown0To3[0]);
        return Task.CompletedTask;
    }
    private static Task Selectors()
    {
        byte[] rank=Convert.FromHexString("4B100000FEFFFFFF0100008000000000");
        var request=LocalFatePackets.ReadRank16(rank);Check.Equal(-2,request.Action);Check.Equal(int.MinValue+1,request.Id);
        Check.Bytes(rank,request.CompleteBody.ToArray());RejectWidths(rank,b=>LocalFatePackets.ReadRank16(b));
        var bad=rank.ToArray();bad[0]=0;Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadRank16(bad));
        bad=rank.ToArray();bad[12]=1;Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadRank16(bad));
        byte[] shop=Convert.FromHexString("4B1000000800000002000000DDCCBB0078560000341200000000000000000000");
        Check.True(LocalFatePackets.IsShop(shop));Check.True(!LocalFatePackets.IsShop(rank));Check.True(!LocalFatePackets.IsShop([1]));
        var purchase=LocalFatePackets.ReadShop32(shop);Check.Equal(2,purchase.Kind);Check.Equal(0x00BBCCDD,purchase.ProductId);
        Check.Equal(0x5678,purchase.ReportedPrice);Check.Equal(0x1234,purchase.ReportedRemaining);Check.Bytes(shop,purchase.CompleteBody.ToArray());
        RejectWidths(shop,b=>LocalFatePackets.ReadShop32(b));
        foreach(int offset in new[]{0,4,24,31})
        {var tail=shop.ToArray();tail[offset]=1;Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadShop32(tail));}
        foreach((int offset,int value) in new[]{(8,3),(8,-1),(12,-1),(16,-1),(20,-1),(16,int.MaxValue)})
        {var operand=shop.ToArray();BinaryPrimitives.WriteInt32LittleEndian(operand.AsSpan(offset),value);Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadShop32(operand));}
        byte[] equip=Convert.FromHexString("4433221102000000");var equipment=LocalFatePackets.ReadEquipment8(equip);
        Check.Equal(0x11223344,equipment.EquipmentId);Check.Equal(2,equipment.Slot);Check.Bytes(equip,equipment.CompleteBody.ToArray());
        RejectWidths(equip,b=>LocalFatePackets.ReadEquipment8(b));
        Check.Equal(0,LocalFatePackets.ReadEquipment8(new byte[8]).EquipmentId);
        foreach((int offset,int value) in new[]{(0,-1),(4,-1),(4,3)})
        {var operand=equip.ToArray();BinaryPrimitives.WriteInt32LittleEndian(operand.AsSpan(offset),value);Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadEquipment8(operand));}
        return Task.CompletedTask;
    }
    private static Task Faction()
    {
        // Same-version C681 sender has exactly three I32 writes. This
        // independent vector also matches the observed failed native input.
        byte[] body=Convert.FromHexString("4B1000000900000000000000");
        Check.True(LocalFatePackets.IsFaction(body));Check.True(!LocalFatePackets.IsShop(body));
        var request=LocalFatePackets.ReadFaction12(body);Check.Equal(0,request.Faction);
        Check.Bytes(body,request.CompleteBody.ToArray());RejectWidths(body,b=>LocalFatePackets.ReadFaction12(b));
        foreach(string hex in new[]{"4B1000000900000001000000","4B1000000900000002000000","4B10000009000000FFFFFFFF"})
        {var bytes=Convert.FromHexString(hex);Check.Bytes(bytes,LocalFatePackets.ReadFaction12(bytes).CompleteBody.ToArray());}
        foreach(int offset in new[]{0,4})
        {var wrong=body.ToArray();wrong[offset]=0;Check.True(!LocalFatePackets.IsFaction(wrong));Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadFaction12(wrong));}
        Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadFaction12([..body,0,0,0,0]));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadRank16(body));
        for(int length=0;length<8;length++)Check.True(!LocalFatePackets.IsFaction(body[..length]));
        body[8]=1;Check.Equal(0,request.Faction);Check.Equal((byte)0,request.CompleteBody[8]);
        return Task.CompletedTask;
    }
    private static Task NativePickup()
    {
        byte[] body=Convert.FromHexString("78563412007FA001B0021C00C003D00423000200");
        var request=LocalFatePackets.ReadPickup20(body);
        Check.Equal(0x12345678U,request.Scene);Check.Equal((byte)0x7F,request.Field5);
        Check.Equal((ushort)0x1A0,request.ReportedPlayerX);Check.Equal((ushort)0x2B0,request.ReportedPlayerY);
        Check.Equal((ushort)0x3C0,request.ReportedGroundX);Check.Equal((ushort)0x4D0,request.ReportedGroundY);
        Check.Equal((ushort)28,request.Field10);Check.Equal((ushort)35,request.Field16);Check.Equal((ushort)2,request.Field18);
        Check.Bytes(body,request.CompleteBody.ToArray());RejectWidths(body,b=>LocalFatePackets.ReadPickup20(b));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadPickup24(body));
        var reference=LocalFatePackets.ReadPickup24([..body,0,0,0,0]);Check.Equal(request.Scene,reference.Scene);
        body[4]=1;Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadPickup20(body));
        return Task.CompletedTask;
    }
    private static Task Pickup()
    {
        byte[] body=Convert.FromHexString("78563412007FA2A1B2B1C2C1D2D1E2E1F2F1020100000000");
        var request=LocalFatePackets.ReadPickup24(body);Check.Equal(0x12345678U,request.Scene);Check.Equal((byte)0x7F,request.Field5);
        Check.Equal((ushort)0xA1A2,request.ReportedPlayerX);Check.Equal((ushort)0xB1B2,request.ReportedPlayerY);
        Check.Equal((ushort)0xC1C2,request.Field10);Check.Equal((ushort)0xD1D2,request.ReportedGroundX);
        Check.Equal((ushort)0xE1E2,request.ReportedGroundY);Check.Equal((ushort)0xF1F2,request.Field16);Check.Equal((ushort)0x0102,request.Field18);
        Check.Bytes(body,request.CompleteBody.ToArray());RejectWidths(body,b=>LocalFatePackets.ReadPickup24(b));
        foreach(int offset in new[]{4,20,21,22,23})
        {var tail=body.ToArray();tail[offset]=1;Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadPickup24(tail));}
        body[0]=0;Check.Equal((byte)0x78,request.CompleteBody[0]);
        return Task.CompletedTask;
    }
    private static Task Replies()
    {
        // Same-version native N27 reads: 20 fields, all variable counts and
        // optional flags0. Independent frozen47-byte minimal vector.
        Check.Bytes(Convert.FromHexString("0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000"),
            LocalDungeonPackets.SelectorPreparation47());
        Check.Bytes([1],LocalFatePackets.EntryAccepted());Check.Bytes([0,0],LocalFatePackets.Grade());
        Check.Bytes([1],LocalFatePackets.NodeAck());Check.Bytes([0,0,0],LocalFatePackets.NodeRejected());
        Check.Bytes([0,0,0],LocalFatePackets.SceneReportRejected());
        Check.Bytes([1],LocalFatePackets.EquipmentAck(true));Check.Bytes([0,21,0],LocalFatePackets.EquipmentAck(false));
        byte[] success=[..Convert.FromHexString("014B100000"),..new byte[40]];
        Check.Bytes(success,LocalFatePackets.RankAck(true));Check.Bytes(success,LocalFatePackets.ShopAck(true));
        Check.Bytes(success,LocalFatePackets.FactionAck(true));
        Check.Bytes([..Convert.FromHexString("0000004B100000"),..new byte[40]],LocalFatePackets.RankAck(false));
        Check.Bytes([..Convert.FromHexString("0000004B100000"),..new byte[40]],LocalFatePackets.FactionAck(false));
        Check.Bytes([..Convert.FromHexString("000A004B100000"),..new byte[40]],LocalFatePackets.ShopAck(false));
        byte[] result=Convert.FromHexString("0102000000040302014433221105000000"+
            "FFFFFFFF00000000FFFFFFFF00000000FFFFFFFF00000000FFFFFFFF00000000"+"0000000000000000");
        Check.Equal(57,result.Length);Check.Bytes(result,LocalFatePackets.Result57(2,0x01020304,[new(0x11223344,5)]));
        Check.Bytes(Convert.FromHexString("010000000000000000"+
            "FFFFFFFF00000000FFFFFFFF00000000FFFFFFFF00000000FFFFFFFF00000000FFFFFFFF00000000"+
            "0000000000000000"),LocalFatePackets.Result57(0,0,[]));
        var all=LocalFatePackets.Result57(5,0,[new(1,1),new(2,3),new(3,5),new(4,7),new(5,9)]);
        Check.Bytes(Convert.FromHexString("01050000000000000001000000010000000200000003000000"+
            "0300000005000000040000000700000005000000090000000000000000000000"),all);
        Check.Throws<ProtocolException>(()=>LocalFatePackets.Result57(6,0,[]));Check.Throws<ProtocolException>(()=>LocalFatePackets.Result57(0,-1,[]));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.Result57(0,0,[new(0,1)]));Check.Throws<ProtocolException>(()=>LocalFatePackets.Result57(0,0,[new(1,0)]));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.Result57(0,0,Enumerable.Repeat(new LocalFateWireReward(1,1),6).ToArray()));
        Check.Bytes(Convert.FromHexString("017D040000000000000000000000000000"),LocalFatePackets.BuffAdd17(1149));
        Check.Bytes(Convert.FromHexString("01007D040000"),LocalFatePackets.BuffActivate6(1149));
        Check.Bytes(Convert.FromHexString("017D040000"),LocalFatePackets.BuffRemove5(1149));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.BuffAdd17(0));Check.Throws<ProtocolException>(()=>LocalFatePackets.BuffActivate6(-1));
        return Task.CompletedTask;
    }
    private static Task EquipmentRows()
    {
        // Widths independently verified in matchedAF044 native bytes and launcher hook list.
        byte[] core153=Enumerable.Range(0,153).Select(v=>(byte)v).ToArray();
        byte[] core119=Enumerable.Range(0,119).Select(v=>(byte)v).ToArray();
        Check.Bytes([..Convert.FromHexString("2C0100"),..core153],LocalFatePackets.Collection44([core153]));
        Check.Bytes(Convert.FromHexString("2C0000"),LocalFatePackets.Collection44([]));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.Collection44([new byte[119]]));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.Collection44([new byte[118]]));
        int maximum=(WireRules.MaximumFrameBytes-16-3)/153;
        Check.Throws<ProtocolException>(()=>LocalFatePackets.Collection44(Enumerable.Repeat(core153,maximum+1).ToArray()));
        Check.Bytes([..Convert.FromHexString("3412A2A1B2B156340000"),..core153,..Convert.FromHexString("003412")],
            LocalFatePackets.Ground40(0x1234,0xA1A2,0xB1B2,0x3456,core153));
        Check.Equal(166,LocalFatePackets.Ground40(0x1234,0,0,0x3456,core153).Length);
        Check.Throws<ProtocolException>(()=>LocalFatePackets.Ground40(0x1234,0,0,0x3456,core119));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.Ground40(0,0,0,1,core153));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.Ground40(1,0,0,ushort.MaxValue,core153));
        Check.Bytes([..Convert.FromHexString("00004433221105000000"),..new byte[143]],LocalFatePackets.GroundCore153(0x11223344,5));
        Check.Bytes([..Convert.FromHexString("00000100000001000000"),..new byte[143]],LocalFatePackets.GroundCore153(1));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.GroundCore153(0));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.GroundCore153(uint.MaxValue));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.GroundCore153(1,0));
        Check.Bytes(Convert.FromHexString("563400003412000000000000000034127F0000"),LocalFatePackets.CollectionPickup39(0x3456,0x1234,0x7F));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.CollectionPickup39(0,1,0));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.CollectionPickup39(1,0,0));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.CollectionPickup39(1,1,ushort.MaxValue));
        return Task.CompletedTask;
    }
    private static Task LayeredScene()
    {
        var run=new LocalDungeonWireRun(0x11223344,2,3,4,5,6,0x22334455,0x12345678,[new(0x55667788,10,11),new(0x11223344,100,0)]);
        Check.Bytes(Convert.FromHexString("4433221100000002030400000000000000000B00FFFFFFFF000000000000000000000000"),LocalFatePackets.Info36(run));
        LocalFateWireActor[] actors=[new(0x1234,0x01020304,402,0x55667788,10,11,12,13,0x12345678,14),new(0,1,403,0x11223344,100,0,0,0,0,0)];
        byte[] prefix=Convert.FromHexString("05060178563412000000000000015544332202");
        byte[] actorRows=Convert.FromHexString("3412040302019201887766550A0B0C0D785634120E"+"000001000000930144332211640000000000000000");
        // A map passiveobject is loaded by the client map; absent DropInfo means
        // an explicit object count0. A real wire drop object uses a full21-byte row.
        Check.Bytes([..prefix,..actorRows,0,0,0,255],LocalFatePackets.StartLayered(run,actors,[]));
        LocalFateWireObject obj=new(0x7F,0x3456,0x11223344,5,0x1234,0x7E,0xA1A2,0xB1B2,0x7D);
        Check.Bytes([..prefix,..actorRows,1,..Convert.FromHexString("7F56340000443322110500000034127EA2A1B2B17D"),0,0,255],
            LocalFatePackets.StartLayered(run,actors,[obj]));
        Check.Equal(65,LocalFatePackets.StartLayered(run,actors,[]).Length);
        Check.Equal(86,LocalFatePackets.StartLayered(run,actors,[obj]).Length);
        Check.Throws<ProtocolException>(()=>LocalFatePackets.StartLayered(run with {CreateRoom=false},actors,[]));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.StartLayered(run, [actors[0],actors[0]],[]));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.StartLayered(run,actors,[obj with {SceneSlot=0}]));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.StartLayered(run,actors,[obj,obj]));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.StartLayered(run with {ActorBase=ushort.MaxValue},[]));
        byte[] simple=LocalFatePackets.StartLayered(run,[]);Check.Equal(65,simple.Length);
        Check.Equal((byte)1,simple[2]);Check.Equal((byte)1,simple[13]);Check.Equal((byte)2,simple[18]);Check.Equal((byte)0,simple[61]);
        // The start MAP has no [monster team] block. The reference source
        // parser defaults each MON to enemy team100; explicit rows above keep
        // their supplied teams, including zero and the independent sentinel.
        Check.Equal(100U,BinaryPrimitives.ReadUInt32LittleEndian(simple.AsSpan(35)));
        Check.Equal(100U,BinaryPrimitives.ReadUInt32LittleEndian(simple.AsSpan(56)));
        return Task.CompletedTask;
    }
    private static Task NpcTown()
    {
        byte[] body=Convert.FromHexString("8700000000C601CF00052600000001004433221100000000");
        var request=LocalFatePackets.ReadNpcTown24(body);Check.Equal(135U,request.Town);Check.Equal((byte)0,request.Area);
        Check.Equal((ushort)454,request.X);Check.Equal((ushort)207,request.Y);Check.Equal((byte)5,request.Direction);
        Check.Equal(38U,request.PreviousTown);Check.Equal((byte)1,request.PreviousArea);Check.Equal(0x11223344U,request.DestinationNpc);
        Check.Equal((byte)0,request.Mode);Check.Bytes(body,request.CompleteBody.ToArray());RejectWidths(body,b=>LocalFatePackets.ReadNpcTown24(b));
        byte[] native=Convert.FromHexString("8700000000C601CF00052600000001004433221100");
        var nativeRequest=LocalFatePackets.ReadNpcTown21(native);Check.Equal(135U,nativeRequest.Town);Check.Equal((byte)0,nativeRequest.Area);
        Check.Equal((ushort)454,nativeRequest.X);Check.Equal((ushort)207,nativeRequest.Y);Check.Equal((byte)5,nativeRequest.Direction);
        Check.Equal(38U,nativeRequest.PreviousTown);Check.Equal((byte)1,nativeRequest.PreviousArea);Check.Equal(0x11223344U,nativeRequest.DestinationNpc);
        Check.Equal((byte)0,nativeRequest.Mode);Check.Bytes(native,nativeRequest.CompleteBody.ToArray());RejectWidths(native,b=>LocalFatePackets.ReadNpcTown21(b));
        byte[] returned=Convert.FromHexString("2600000001C201EA00058700000000000000000000");
        var returnedRequest=LocalFatePackets.ReadNpcTown21(returned);Check.Equal(38U,returnedRequest.Town);Check.Equal((byte)1,returnedRequest.Area);
        Check.Equal((ushort)450,returnedRequest.X);Check.Equal((ushort)234,returnedRequest.Y);Check.Equal(135U,returnedRequest.PreviousTown);
        Check.Equal((byte)0,returnedRequest.PreviousArea);Check.Equal(0U,returnedRequest.DestinationNpc);Check.Equal((byte)0,returnedRequest.Mode);
        Check.Equal(0U,LocalFatePackets.ReadNpcTown24([..returned,0,0,0]).DestinationNpc);
        byte[] returnMarker=Convert.FromHexString("FFFFFFFFFF00000000058700000000000000000000");
        var sentinel=LocalFatePackets.ReadNpcTown21(returnMarker);
        Check.Equal(uint.MaxValue,sentinel.Town);Check.Equal(byte.MaxValue,sentinel.Area);
        Check.True(LocalFatePackets.IsNpcReturnSentinel(sentinel));
        Check.True(LocalFatePackets.IsNpcReturnSentinel(LocalFatePackets.ReadNpcTown24([..returnMarker,0,0,0])));
        Check.True(!LocalFatePackets.IsNpcReturnSentinel(returnedRequest));
        foreach(int offset in new[]{0,4,5,7,9,16})
        {
            var invalid=returnMarker.ToArray();invalid[offset]^=1;
            Check.True(!LocalFatePackets.IsNpcReturnSentinel(LocalFatePackets.ReadNpcTown21(invalid)));
        }
        Check.Bytes(returnMarker,sentinel.CompleteBody.ToArray());
        Check.Equal(true,LocalFatePackets.IsNpcActivityTownRequest(body,135,400001286));
        Check.Equal(true,LocalFatePackets.IsNpcActivityTownRequest(native,135,400001286));
        Check.Equal(true,LocalFatePackets.IsNpcActivityTownRequest(returned,135,400001286));
        byte[] npcOnly=Convert.FromHexString("2600000001C201EA00052600000001000689D71700");
        Check.Equal(true,LocalFatePackets.IsNpcActivityTownRequest(npcOnly,135,400001286));
        Check.Equal(400001286U,LocalFatePackets.ReadNpcTown21(npcOnly).DestinationNpc);
        byte[] ordinary=Convert.FromHexString("2600000001C201EA00052600000001000000000000");
        Check.Equal(false,LocalFatePackets.IsNpcActivityTownRequest(ordinary,135,400001286));
        for(int length=0;length<27;length++)
        {
            if(length is 21 or 24)continue;
            byte[] width=new byte[length];body.AsSpan(0,Math.Min(length,body.Length)).CopyTo(width);
            Check.Equal(false,LocalFatePackets.IsNpcActivityTownRequest(width,135,400001286));
        }
        var hintInvalid=body.ToArray();hintInvalid[20]=1;
        Check.Equal(true,LocalFatePackets.IsNpcActivityTownRequest(hintInvalid,135,400001286));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadNpcTown24(hintInvalid));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadNpcTown21(body));
        foreach(int offset in new[]{15,20})
        {var invalid=native.ToArray();invalid[offset]=1;Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadNpcTown21(invalid));}
        var largestArea=native.ToArray();largestArea[14]=255;Check.Equal((byte)255,LocalFatePackets.ReadNpcTown21(largestArea).PreviousArea);
        native[0]=0;Check.Equal((byte)135,nativeRequest.CompleteBody[0]);
        var exit=body.ToArray();exit.AsSpan(16,4).Clear();Check.Equal(0U,LocalFatePackets.ReadNpcTown24(exit).DestinationNpc);
        foreach(int offset in new[]{15,20,21,22,23})
        {var invalid=body.ToArray();invalid[offset]=1;Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadNpcTown24(invalid));}
        body[0]=0;Check.Equal((byte)135,request.CompleteBody[0]);
        return Task.CompletedTask;
    }
    private static Task EventVisibility()
    {
        // Independent same-hash consumer fields: count/event/U32/two
        // zero-length DSTRs/detail flag/extras count. No optional detail tail.
        byte[] expected=Convert.FromHexString("01004B10"+"00000000"+"00000000"+"00000000"+"00"+"00");
        Check.Equal(18,expected.Length);Check.Bytes(expected,LocalFatePackets.EventVisibility108());
        byte[] both=Convert.FromHexString("0200"+"4B1000000000000000000000000000"+"D80900000000000000000000000000"+"00");
        Check.Equal(33,both.Length);
        Check.Bytes(both,LocalFatePackets.EventVisibility108(new ushort[]{4171,2520}));
        byte[] withRelic=Convert.FromHexString("0300"+"4B1000000000000000000000000000"+"D80900000000000000000000000000"+"FA0900000000000000000000000000"+"00");
        Check.Equal(48,withRelic.Length);
        Check.Bytes(withRelic,LocalFatePackets.EventVisibility108(new ushort[]{4171,2520,2554}));
        byte[] annual=Convert.FromHexString("0500"+"4B1000000000000000000000000000"+"D80900000000000000000000000000"
            +"FA0900000000000000000000000000"+"6C0800000000000000000000000000"+"0A0100000000000000000000000000"+"00");
        Check.Equal(78,annual.Length);Check.Bytes(annual,LocalFatePackets.EventVisibility108(new ushort[]{4171,2520,2554,2156,266}));
        // Native NPC open-visible-event2535 uses the same detail-free row.
        // Keep the existing five identities and append it before the extras tail.
        byte[] weiyang=Convert.FromHexString("0600"+"4B1000000000000000000000000000"+"D80900000000000000000000000000"
            +"FA0900000000000000000000000000"+"6C0800000000000000000000000000"+"0A0100000000000000000000000000"
            +"E70900000000000000000000000000"+"00");
        Check.Equal(93,weiyang.Length);Check.Bytes(weiyang,LocalFatePackets.EventVisibility108(new ushort[]{4171,2520,2554,2156,266,2535}));
        Check.Bytes(Convert.FromHexString("0100"+"E70900000000000000000000000000"+"00"),
            LocalFatePackets.EventVisibility108(new ushort[]{2535}));
        // The native Prey selector checks event414 after quest8935 (024DFF96..024DFFD7).
        byte[] raidEvents=Convert.FromHexString("0B00"+Convert.ToHexString(weiyang.AsSpan(2,weiyang.Length-3))
            +"9E0100000000000000000000000000"+"EC0800000000000000000000000000"
            +"CE0100000000000000000000000000"+"E20100000000000000000000000000"+"910900000000000000000000000000"+"00");
        Check.Equal(168,raidEvents.Length);Check.Bytes(raidEvents,LocalFatePackets.EventVisibility108(Serve100.Game.LocalServerActivities.ClientVisibility));
        Check.Bytes(Convert.FromHexString("01009E010000000000000000000000000000"),LocalFatePackets.EventVisibility108(new ushort[]{414}));
        Check.Bytes(Convert.FromHexString("0100"+"EC08"+"00000000"+"00000000"+"00000000"+"00"+"00"),
            LocalFatePackets.EventVisibility108(new ushort[]{2284}));
        // The unrelated BattlePass expiry extra remains after all eleven rows.
        var timed=LocalFatePackets.EventVisibility108(Serve100.Game.LocalServerActivities.ClientVisibility,1900000000);
        Check.Bytes(raidEvents[..^1],timed[..167]);Check.Equal((byte)1,timed[167]);
        Check.Bytes(Convert.FromHexString("D80900B33F71"),timed[168..174]);Check.Equal(218,timed.Length);
        Check.Throws<ProtocolException>(()=>LocalFatePackets.EventVisibility108(new ushort[]{4171,4171}));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.EventVisibility108(new ushort[]{4171,59999}));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.EventVisibility108(Array.Empty<ushort>()));
        return Task.CompletedTask;
    }
    private static Task EmptyConsumption()
    {
        byte[] native=Convert.FromHexString("040000001000200001");
        var nativeRead=LocalFatePackets.ReadEmptyConsumption9(native);Check.Equal((byte)1,nativeRead.StateFlag);
        Check.Bytes(native,nativeRead.CompleteBody.ToArray());RejectWidths(native,b=>LocalFatePackets.ReadEmptyConsumption9(b));
        foreach(int offset in Enumerable.Range(0,8))
        {byte[] invalid=native.ToArray();invalid[offset]^=1;Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadEmptyConsumption9(invalid));}
        foreach(string hex in new[]{"040000002000100000","040000001000100000","040000001000200002",
            "0400000010001A0000","0000000001","02000000100001"})
            Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadEmptyConsumption9(Convert.FromHexString(hex)));
        native[8]=0;Check.Equal((byte)0,LocalFatePackets.ReadEmptyConsumption9(native).StateFlag);
        Check.Equal((byte)1,nativeRead.CompleteBody[8]);
        byte[] empty=Convert.FromHexString("00000000010000000000000000000000");
        var read=LocalFatePackets.ReadEmptyConsumption16(empty);Check.Equal((byte)1,read.StateFlag);
        Check.Bytes(empty,read.CompleteBody.ToArray());RejectWidths(empty,b=>LocalFatePackets.ReadEmptyConsumption16(b));
        // Optional zero-valued protobuf tags can be absent, alone, reordered,
        // or use the reference reader's noncanonical but valid varint form.
        foreach(string hex in new[]{"00000000000000000000000000000000","02000000100001000000000000000000",
            "02000000200000000000000000000000","04000000100020000100000000000000",
            "04000000200010000000000000000000","04000000900080000000000000000000"})
        {byte[] body=Convert.FromHexString(hex);Check.Bytes(body,LocalFatePackets.ReadEmptyConsumption16(body).CompleteBody.ToArray());}
        foreach(string hex in new[]{"05000000100020000000000000000000","00000000020000000000000000000000",
            "00000000000100000000000000000000","02000000100100000000000000000000",
            "02000000200100000000000000000000","04000000100010000000000000000000",
            "04000000200020000000000000000000","020000001A0000000000000000000000",
            "01000000100000000000000000000000","01000000900000000000000000000000",
            "04000000808080800000000000000000"})
        {byte[] invalid=Convert.FromHexString(hex);Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadEmptyConsumption16(invalid));}
        // Real inventory delete: itemspace0 + entry{operation0,slot1,
        // template2,count1} + context0. It must never receive the empty ACK.
        byte[] entry=Convert.FromHexString("0E00000010001A0808001001180220012000000000000000000000000000000000");
        Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadEmptyConsumption16(entry));
        Check.Bytes(Convert.FromHexString("010400000008001800"),LocalFatePackets.EmptyConsumptionAccepted9());
        Check.Bytes(Convert.FromHexString("0000000400000008001800"),LocalFatePackets.EmptyConsumptionRejected11());
        empty[4]=0;Check.Equal((byte)1,read.CompleteBody[4]);
        return Task.CompletedTask;
    }
    private static void RejectWidths(byte[] body,Action<byte[]> read)
    {
        for(int length=0;length<body.Length;length++)
        {byte[] truncated=body[..length];Check.Throws<ProtocolException>(()=>read(truncated));}
        Check.Throws<ProtocolException>(()=>read([..body,0]));
    }
}
