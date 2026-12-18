using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalExpertJobProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Expert job native crafting request preserves signed target slot and strict bounds",Requests);
        yield return ("Expert job native notifications preserve profession conditional tails",Info);
        yield return ("Expert job native crafting and machine acknowledgements independent bytes",Responses);
        yield return ("Expert job Mode0 preserves existing body and projects native job experience fields",Actor);
        yield return ("Expert self disassembly and give-up use native owner and result tails",Disassembly);
        yield return ("Expert extraction uses single-source C408 and source-aware acknowledgement",Extraction);
        yield return ("Expert shop requests enforce the native numeric level block and exact body length",ShopRequests);
        yield return ("Expert shop open, entry, update and close match independent native body bytes",ShopLifecycle);
        yield return ("Expert shop seller notifications match the native gold and income layouts",ShopSellerNotifications);
    }
    private static Task Requests()
    {
        Check.Equal(new LocalExpertCraftRequest(0x12345678,2,-1),LocalExpertJobPackets.ReadCraft(Convert.FromHexString("785634120200FFFF")));
        Check.Equal(new LocalExpertCraftRequest(7,1,233),LocalExpertJobPackets.ReadCraft(Convert.FromHexString("070000000100E900")));
        foreach(string hex in new[]{"785634120200FF","785634120200FFFF00","000000000200FFFF","785634120000FFFF","785634120200FEFF"})
            Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.ReadCraft(Convert.FromHexString(hex)));
        LocalExpertJobPackets.ReadEmpty([]);
        Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.ReadEmpty([0]));
        // Native593 writes a fixed two-entry list (equipment and card), not two crafting attempts.
        Check.Equal((byte)2,LocalEquipmentCraftPackets.ReadExpertEnchant(Convert.FromHexString("110099D198000200090000E900")).Count);
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ReadExpertEnchant(Convert.FromHexString("110099D198000100090000E900")));
        return Task.CompletedTask;
    }
    private static Task Info()
    {
        Check.Bytes(Convert.FromHexString("0002020700000078563412"),LocalExpertJobPackets.Info(0,2,[7,0x12345678],1,0));
        Check.Bytes(Convert.FromHexString("000400"),LocalExpertJobPackets.Info(0,4,[],1,0));
        Check.Bytes(Convert.FromHexString("0003010000002C010000"),LocalExpertJobPackets.Info(0,3,[],1,300));
        Check.Bytes(Convert.FromHexString("0001010700000002040602000000F4010000"),LocalExpertJobPackets.Info(0,1,[7],2,500,[4,6]));
        Check.Bytes(Convert.FromHexString("0000"),LocalExpertJobPackets.Info(0,0,[],0,0));
        Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.Info(0,5,[],0,0));
        Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.Info(0,2,[1,1],0,0));
        Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.Info(0,3,[1],1,300));
        return Task.CompletedTask;
    }
    private static Task Responses()
    {
        Check.Bytes(Convert.FromHexString("01017856341203000000020000000100000001"),LocalExpertJobPackets.Crafted([new(0x12345678,3)],2,1,1));
        Check.Bytes(Convert.FromHexString("01006400002C010000"),LocalExpertJobPackets.MachineRepaired(25600,300));
        Check.Bytes(Convert.FromHexString("01640000000200000090010000"),LocalExpertJobPackets.MachineUpgraded(100,2,400));
        Check.Bytes([1],LocalExpertJobPackets.StoreRepaired());
        Check.Bytes(Convert.FromHexString("01012B030000002C0100000900000006000000"),LocalEquipmentCraftPackets.ExpertEnchanted(true,811,0,durability:300,level:9,rarity:6));
        Check.Bytes(Convert.FromHexString("01002B03000000BC02000009000000FFFFFFFF"),LocalEquipmentCraftPackets.ExpertEnchanted(false,811,0,durability:700,level:9,rarity:-1));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ExpertEnchanted(true,811,0,durability:-1,level:9,rarity:6));
        Check.Bytes(Convert.FromHexString("001300"),LocalExpertJobPackets.Rejected(19));
        Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.Crafted([new(0,1)],1,0,0));
        Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.MachineUpgraded(1,0,400));
        Check.Bytes(Convert.FromHexString("018E0A00000000000014010000"),LocalExpertJobPackets.QuestCompleted(2702,0,1,[],[]));
        Check.Bytes(Convert.FromHexString("018E0A00000000000014010166BF0001020B12000367BF0001"),
            LocalExpertJobPackets.QuestCompleted(2702,0,1,[new(102,191,1)],[new(103,191,1),new(11,18,3)]));
        return Task.CompletedTask;
    }
    private static Task Actor()
    {
        var actor=new LocalCharacterView(1,"Expert",0,20,0,0,new byte[92],true);
        var baseline=LocalEntryPackets.Mode0(actor);
        var actual=LocalEntryPackets.Mode0(actor with {ExpertJob=2,ExpertExperience=0x12345678});
        // The native profession block precedes the 11-byte disguise block and 32-byte actor tail.
        Check.Equal(baseline.Length,actual.Length);
        int offset=actual.Length-48;
        Check.Bytes(Convert.FromHexString("0278563412"),actual.AsSpan(offset,5).ToArray());
        Array.Clear(actual,offset,5);Check.Bytes(baseline,actual);
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Mode0(actor with {ExpertJob=5}));
        return Task.CompletedTask;
    }
    private static Task Disassembly()
    {
        var request=LocalExpertJobPackets.ReadDisassembly(Convert.FromHexString("3412000209004000"));
        Check.Equal((ushort)0x1234,request.Owner);Check.Equal((byte)0,request.List);
        Check.Equal("9,64",string.Join(',',request.Slots));
        foreach(string hex in new[]{"34120002090040","341200020900400000","3412000209000900","341200010800","341203010900","34120000"})
            Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.ReadDisassembly(Convert.FromHexString(hex)));
        Check.Bytes(Convert.FromHexString("0102090040000034120141007856341203000000640000002C010000"),
            LocalExpertJobPackets.Disassembled(0,0x1234,[9,64],[(65,0x12345678,3)],100,300));
        Check.Bytes(Convert.FromHexString("01010900003412006400000000000000"),
            LocalExpertJobPackets.Disassembled(0,0x1234,[9],[],100,0));
        Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.Disassembled(0,1,[9,9],[],100,0));
        Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.Disassembled(0,1,[9],[],100,-1));
        Check.Bytes(Convert.FromHexString("016400000002"),LocalExpertJobPackets.GivenUp(100,2));
        return Task.CompletedTask;
    }
    private static Task Extraction()
    {
        Check.Equal(new LocalExpertExtractionRequest(2,65,0,9),LocalExpertJobPackets.ReadExtraction(Convert.FromHexString("024100000900")));
        foreach(string hex in new[]{"0241000009","02410000090000","034100000900","024000000900","024100000800","024100030900"})
            Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.ReadExtraction(Convert.FromHexString(hex)));
        Check.Bytes(Convert.FromHexString("010009000141007856341203000000"),LocalExpertJobPackets.Extracted(0,9,[(65,0x12345678,3)]));
        Check.Bytes(Convert.FromHexString("0100090000"),LocalExpertJobPackets.Extracted(0,9,[]));
        Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.Extracted(0,9,[(65,0u,3)]));
        return Task.CompletedTask;
    }

    private static Task ShopRequests()
    {
        Check.Equal(new LocalExpertJobShopCreateRequest(0,7,0x10203040,0x1122,0x3344,0xFFFF),
            LocalExpertJobShopPackets.ReadCreate(Convert.FromHexString("0001000000074030201022114433FFFF")));
        Check.Equal(new LocalExpertJobShopCreateRequest(3,11,uint.MaxValue,0,65535,0),
            LocalExpertJobShopPackets.ReadCreate(Convert.FromHexString("03010000000BFFFFFFFF0000FFFF0000")));
        foreach (string hex in new[]
        {
            "000100000007403020102211443366",
            "0001000000074030201022114433665500",
            "02010000000740302010221144336655",
            "000000000040302010221144336655",
            "0002000000070040302010221144336655",
            "00FFFFFFFF0740302010221144336655",
            "00010000003740302010221144336655"
        })
            Check.Throws<ProtocolException>(()=>LocalExpertJobShopPackets.ReadCreate(Convert.FromHexString(hex)));

        Check.Equal((ushort)0x1234,LocalExpertJobShopPackets.ReadEnter(Convert.FromHexString("3412")));
        Check.Throws<ProtocolException>(()=>LocalExpertJobShopPackets.ReadEnter([0x34]));
        Check.Throws<ProtocolException>(()=>LocalExpertJobShopPackets.ReadEnter([0x34,0x12,0]));
        LocalExpertJobShopPackets.ReadClose([]);
        Check.Throws<ProtocolException>(()=>LocalExpertJobShopPackets.ReadClose([0]));
        return Task.CompletedTask;
    }

    private static Task ShopLifecycle()
    {
        Check.Bytes([1],LocalExpertJobShopPackets.Created());
        Check.Bytes(Convert.FromHexString("00341201000000074433221188776655221144336100000001"),
            LocalExpertJobShopPackets.Opened(0,0x1234,7,0x11223344,0x55667788,0x1122,0x3344,97,LocalExpertJobShopPackets.DeployedState,[]));
        Check.Bytes(Convert.FromHexString("033412010000000B0200000003000000221144336400000001020406"),
            LocalExpertJobShopPackets.Opened(3,0x1234,11,2,3,0x1122,0x3344,100,LocalExpertJobShopPackets.DeployedState,[4,6]));
        Check.Bytes(Convert.FromHexString("010007610000002C010000"),
            LocalExpertJobShopPackets.EnteredDisassembly(7,97,300));
        Check.Bytes(Convert.FromHexString("01033412BC020000"),
            LocalExpertJobShopPackets.EnteredEnchant(0x1234,700));
        Check.Bytes(Convert.FromHexString("3412"),LocalExpertJobShopPackets.Closed(0x1234));
        Check.Bytes(Convert.FromHexString("0034120100000007"),LocalExpertJobShopPackets.Updated(0,0x1234,7,[]));
        Check.Bytes(Convert.FromHexString("033412010000000B020406"),LocalExpertJobShopPackets.Updated(3,0x1234,11,[4,6]));
        Check.Bytes(Convert.FromHexString("033412010000000100"),LocalExpertJobShopPackets.Updated(3,0x1234,1,[]));

        Check.Throws<ProtocolException>(()=>LocalExpertJobShopPackets.Opened(0,1,7,2,3,4,5,-1,0,[]));
        Check.Throws<ProtocolException>(()=>LocalExpertJobShopPackets.Updated(2,1,7,[]));
        Check.Throws<ProtocolException>(()=>LocalExpertJobShopPackets.Updated(0,1,7,[4]));
        Check.Throws<ProtocolException>(()=>LocalExpertJobShopPackets.Updated(3,1,7,new byte[256]));
        Check.Throws<ProtocolException>(()=>LocalExpertJobShopPackets.EnteredDisassembly(0,10,300));
        Check.Throws<ProtocolException>(()=>LocalExpertJobShopPackets.EnteredEnchant(1,-1));
        return Task.CompletedTask;
    }

    private static Task ShopSellerNotifications()
    {
        Check.Bytes(Convert.FromHexString("01785634122C010000C2000000"),
            LocalExpertJobShopPackets.DisassemblyServed(0x12345678,300,194));
        Check.Bytes(Convert.FromHexString("7856341204030201"),LocalExpertJobShopPackets.EnchantServed(0x12345678,0x01020304));
        Check.Throws<ProtocolException>(()=>LocalExpertJobShopPackets.DisassemblyServed(100,300,-1));
        return Task.CompletedTask;
    }
}
