using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class FiniteTradeProjectionTests
{
    internal static Task Run()
    {
        var template=LocalPlayerTradeTests.Stack with {PvfGiftItem=true,AccountAfterFirstTrade=true,
            TradePolicy=new(1,true,LocalPlayerTradeTests.Stack.ResourceHash)};
        var grant=LocalGiftBoxRules.Grant(template,2,DateTimeOffset.UtcNow);
        var source=LocalPlayerTradeTests.Item(2) with {Template=template,Attributes=grant.Attributes,Raw119=grant.Raw119};
        foreach(var item in new[]{source,LocalItemTradeRules.AdvanceTransfer(source)})
        {
            var expected=new byte[153];item.Raw119.CopyTo(expected);
            BinaryPrimitives.WriteUInt16LittleEndian(expected,item.Slot);
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(2),template.TemplateId);
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(6),item.Count);
            expected[120]=checked((byte)item.Attributes.TradeState!.Completed);
            var view=LocalAssetsModule.ItemView(item);
            Check.Bytes(expected,LocalAssetsPackets.ItemRow(view));
            Check.Bytes(expected,LocalAssetsPackets.OrdinaryBag(0,0,[view]).AsSpan(311).ToArray());
            Check.Bytes(expected,LocalAssetsPackets.OrdinaryBagUpdate(null,[view]).AsSpan(3).ToArray());
            Check.Bytes(expected,LocalPlayerTradePackets.OfferChanged(LocalAssetsPackets.ItemRow(view)));
            var commerce=LocalEquipmentSelectionPackets.CommerceView(view);
            Check.Bytes(expected,LocalEquipmentSelectionPackets.NativeRow(commerce));
            byte[] mail=LocalMailPackets.Mailbox([new(1,"A","",0,1,[new(2,commerce,false)],false,false,false,true)]);
            // Independent one-attachment N101 layout: 2B page, claim/sender/name,
            // gold and 20B duplicated summary fields precede the native core.
            Check.Bytes(expected,mail.AsSpan(43,153).ToArray());
            var cargo=view with {Slot=0};BinaryPrimitives.WriteUInt16LittleEndian(expected,0);
            Check.Bytes(expected,LocalAssetsPackets.Cargo(12,8,[cargo]).AsSpan(9).ToArray());
            Check.Bytes(source.Raw119.ToArray(),item.Raw119.ToArray());
            Check.Equal(source.Attributes.Binding,item.Attributes.Binding);
            Check.Equal((byte)0,expected[13]); // seal state is not account binding
        }
        var max=LocalAssetsModule.ItemView(source) with {CompletedTrades=15};
        Check.Equal((byte)15,LocalAssetsPackets.ItemRow(max)[120]);
        foreach(int invalid in new[]{-1,16})
        {
            Check.Throws<ProtocolException>(()=>LocalAssetsPackets.ItemRow(max with {CompletedTrades=invalid}));
            Check.Throws<ProtocolException>(()=>LocalEquipmentSelectionPackets.NativeRow(
                LocalEquipmentSelectionPackets.CommerceView(max) with {CompletedTrades=invalid}));
        }
        // Equipment flags and the trade count coexist in the native row.
        var gear=new LocalBagItemView(9,600000,123,50,new byte[119],Equipment:true)
            {CompletedTrades=1,SelectionAbilities=[1,2,3,4],FusionSource=123456,Inherited=true,
                EpicExchangeInstance=true,DisjointRestricted=true,BanTransportStone=true};
        var expectedGear=new byte[153];
        BinaryPrimitives.WriteUInt16LittleEndian(expectedGear,9);
        BinaryPrimitives.WriteUInt32LittleEndian(expectedGear.AsSpan(2),600000);
        BinaryPrimitives.WriteUInt32LittleEndian(expectedGear.AsSpan(6),123);
        BinaryPrimitives.WriteUInt16LittleEndian(expectedGear.AsSpan(11),50);
        expectedGear[109]=1;
        expectedGear[119]=1;
        expectedGear[120]=1;
        expectedGear[123]=7;
        BinaryPrimitives.WriteUInt32LittleEndian(expectedGear.AsSpan(124),123456);
        new byte[]{1,2,3,4}.CopyTo(expectedGear,144);
        Check.Bytes(expectedGear,LocalAssetsPackets.ItemRow(gear));
        Check.Bytes(expectedGear,LocalEquipmentSelectionPackets.NativeRow(LocalEquipmentSelectionPackets.CommerceView(gear)));
        return Task.CompletedTask;
    }
}
