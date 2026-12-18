using System.Buffers.Binary;
using System.Text;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalAuctionProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Auction100 native listing and shortened purchase bodies",Requests);
        yield return("Auction100 search preserves paired keys and advanced filters",Search);
        yield return("Auction100 response headers use 208-byte records and subtype tails",Replies);
        yield return("Auction100 native134 display projection refuses unknown instance bytes",Rows);
        yield return("Auction100 fixed seller display abbreviates legal full names without splitting encoded characters",SellerDisplay);
    }
    private static Task Requests()
    {
        var listing=LocalAuctionPackets.ReadList(Convert.FromHexString("00004100DD17000002000000FFFFFFFF140000000A00000018000000000000000000000000"));
        Check.Equal((byte)0,listing.Subtype);Check.Equal((ushort)65,listing.SourceSlot);
        Check.Equal(6109,listing.TemplateId);Check.Equal(2,listing.Quantity);Check.Equal(10,listing.UnitPrice);
        Check.Equal(20,listing.BuyoutPrice);Check.Equal(-1,listing.BidPrice);Check.Equal(24,listing.DurationHours);
        Check.Equal(9,listing.OptionTail9.Length);
        var quote=LocalAuctionPackets.ReadAverage(Convert.FromHexString("006E0000000203040000000000"));
        Check.Equal(110,quote.TemplateId);
        Check.Bytes([2,3,4],quote.Filters);
        var extended=LocalAuctionPackets.ReadAverage(Convert.FromHexString("006E00000002030478563412AB"));
        Check.Equal(0x12345678U,extended.RawTailValue);
        Check.Equal((byte)0xAB,extended.RawTailFlag);
        Check.Equal((byte)1,LocalAuctionPackets.ReadAverage(Convert.FromHexString("016E00000000")).Subtype);
        foreach(int length in new[]{9,10,11,12,14})
            Check.Throws<ProtocolException>(()=>LocalAuctionPackets.ReadAverage(new byte[length]));
        Check.Throws<ProtocolException>(()=>LocalAuctionPackets.ReadAverage(Convert.FromHexString("016E0000000000")));
        var buy=LocalAuctionPackets.ReadPurchase(185,Convert.FromHexString("00140000000807060504030201DD170000"));
        Check.Equal(0x0102030405060708L,buy.ListingId);Check.Equal(20,buy.Price);Check.Equal(0,buy.Quantity);
        var partial=LocalAuctionPackets.ReadPurchase(334,Convert.FromHexString("14000000020000000807060504030201DD170000"));
        Check.Equal(2,partial.Quantity);Check.Equal(6109,partial.TemplateId);
        Check.Equal(0x0102030405060708L,LocalAuctionPackets.ReadCancel(Convert.FromHexString("010807060504030201")).ListingId);
        Check.Throws<ProtocolException>(()=>LocalAuctionPackets.ReadPurchase(185,new byte[30]));
        Check.Throws<ProtocolException>(()=>LocalAuctionPackets.ReadPurchase(334,new byte[33]));
        Check.Throws<ProtocolException>(()=>LocalAuctionPackets.ReadList(new byte[38]));
        return Task.CompletedTask;
    }
    private static Task Search()
    {
        var gold=LocalAuctionPackets.ReadSearch(186,Convert.FromHexString("0100000000001F02000064000000C8000000"));
        Check.Equal((byte)1,gold.Subtype);Check.Equal(2,gold.Keys.Length);Check.Equal(100,gold.Keys[0].TemplateId);Check.Equal(200,gold.Keys[1].TemplateId);
        var body=new byte[191];Convert.FromHexString("0000000000001F010000DD170000FFFFFFFF").CopyTo(body,0);
        // 183 fixed bytes plus one 8-byte key/average pair, not the old 22-byte request.
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(18),30000);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(20),30000);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(22),30000);
        body[26]=7;body[190]=9;
        var ordinary=LocalAuctionPackets.ReadSearch(186,body);
        Check.Equal(-1,ordinary.Keys[0].AveragePrice);Check.Equal((ushort)30000,ordinary.Options[0]);
        Check.Equal((byte)7,ordinary.ExtraFlags3[2]);Check.Equal((byte)9,ordinary.AdvancedFilter164[163]);
        Check.Throws<ProtocolException>(()=>LocalAuctionPackets.ReadSearch(186,body[..^1]));
        Check.Throws<ProtocolException>(()=>LocalAuctionPackets.ReadSearch(187,new byte[20]));
        Check.Throws<ProtocolException>(()=>LocalAuctionPackets.ReadSearch(187,new byte[186]));
        return Task.CompletedTask;
    }
    private static Task Replies()
    {
        Check.Bytes([1,1],LocalAuctionPackets.Accepted(1));
        Check.Bytes([0,0x99,0,1],LocalAuctionPackets.Rejected(1,0x99));
        Check.Bytes([1],LocalAuctionPackets.PartialAccepted());
        Check.Bytes([0,0x99,0],LocalAuctionPackets.PartialRejected(0x99));
        Check.Bytes([1,1,0,0,0,0,0,0],LocalAuctionPackets.SearchReply(1,0,[]));
        Check.Bytes([1,1,0,0],LocalAuctionPackets.MineReply(1,0,[]));
        var raw=new byte[208];raw[207]=0x5A;
        var search=LocalAuctionPackets.SearchReply(0,1,[raw]);
        Check.Equal(216,search.Length);Check.Equal((byte)0x5A,search[215]);
        var mine=LocalAuctionPackets.MineReply(0,0,[raw]);
        Check.Equal(212,mine.Length);Check.Equal((byte)0x5A,mine[211]);
        Check.Throws<ProtocolException>(()=>LocalAuctionPackets.SearchReply(0,1,[new byte[168]]));
        Check.Throws<ProtocolException>(()=>LocalAuctionPackets.MineReply(0,0,[new byte[151]]));
        Check.Equal(58,LocalAuctionPackets.AverageUnavailable(0).Length);
        Check.Equal(58,LocalAuctionPackets.AverageUnavailable(1).Length);
        Check.Equal(321,BinaryPrimitives.ReadInt32LittleEndian(LocalAuctionPackets.AverageReply(1,321).AsSpan(2)));
        Check.Bytes([1,0,0,0],LocalAuctionPackets.BidsEmpty(0));
        Check.Bytes([0,1],LocalAuctionPackets.ServiceState(0,true));
        Check.Bytes([1,1],LocalAuctionPackets.ServiceState(1,true));
        Check.Equal((ushort)183,LocalAuctionPackets.ServiceStateOpcode);
        return Task.CompletedTask;
    }
    private static Task Rows()
    {
        var core=new byte[119];core[10]=7;core[19]=2;core[20]=0x34;core[21]=0x12;core[87]=3;
        var item=new LocalBagItemView(65,6109,123456,80,core,Equipment:true,Reinforcement:7,Forge:3,AmplificationType:2,AmplificationValue:0x1234);
        var display=LocalAuctionPackets.ItemDisplay(item);
        Check.Equal(134,display.Length);Check.Equal(6109,BinaryPrimitives.ReadInt32LittleEndian(display.AsSpan(2)));
        Check.Equal((byte)7,display[6]);Check.Equal(123456,BinaryPrimitives.ReadInt32LittleEndian(display.AsSpan(7)));
        Check.Equal((ushort)80,BinaryPrimitives.ReadUInt16LittleEndian(display.AsSpan(11)));
        Check.Equal((byte)2,display[17]);Check.Equal((ushort)0x1234,BinaryPrimitives.ReadUInt16LittleEndian(display.AsSpan(18)));
        Check.Equal((byte)3,display[59]);
        var search=LocalAuctionPackets.SearchRow(123,200,24,item);
        Check.Equal(208,search.Length);Check.Equal(123L,BinaryPrimitives.ReadInt64LittleEndian(search));
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(search.AsSpan(12)));
        Check.Equal(200,BinaryPrimitives.ReadInt32LittleEndian(search.AsSpan(16)));
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(search.AsSpan(20)));
        Check.Equal((byte)24,search[24]);Check.Bytes(display,search.AsSpan(25,134).ToArray());
        var mine=LocalAuctionPackets.MineRow(123,200,"Seller",24,item);
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(mine.AsSpan(8)));
        Check.Equal(200,BinaryPrimitives.ReadInt32LittleEndian(mine.AsSpan(12)));
        Check.Bytes("Seller"u8.ToArray(),mine.AsSpan(16,6).ToArray());Check.Equal((byte)24,mine[29]);
        Check.Bytes(display,mine.AsSpan(30,134).ToArray());Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(mine.AsSpan(200)));
        core[23]=1;Check.Throws<ProtocolException>(()=>LocalAuctionPackets.ItemDisplay(item));
        return Task.CompletedTask;
    }
    private static Task SellerDisplay()
    {
        var item=new LocalBagItemView(0,6109,1,0,new byte[119]);
        byte[] Row(string name)=>LocalAuctionPackets.MineRow(1,1,name,24,item);
        var ascii=Row("abcdefghijklm");
        Check.Bytes("abcdefghijkl"u8.ToArray(),ascii.AsSpan(16,12).ToArray());
        Check.Equal((byte)0,ascii[28]);Check.Equal((byte)24,ascii[29]);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding=Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
        var boundary=Row("abcdefghijk中");
        Check.Bytes("abcdefghijk"u8.ToArray(),boundary.AsSpan(16,11).ToArray());
        Check.Equal((byte)0,boundary[27]);Check.Equal((byte)0,boundary[28]);Check.Equal((byte)24,boundary[29]);
        var chinese=Row("一二三四五六七");
        Check.Bytes(encoding.GetBytes("一二三四五六"),chinese.AsSpan(16,12).ToArray());
        Check.Equal((byte)0,chinese[28]);Check.Equal((byte)24,chinese[29]);
        // GB18030 encodes this supplementary scalar in four bytes.
        var supplementary=Row("abcdefghij\U0001F600");
        Check.Bytes("abcdefghij"u8.ToArray(),supplementary.AsSpan(16,10).ToArray());
        Check.Equal((byte)0,supplementary[26]);Check.Equal((byte)0,supplementary[28]);
        Check.Throws<ProtocolException>(()=>Row(""));Check.Throws<ProtocolException>(()=>Row("bad\0name"));
        Check.Throws<ProtocolException>(()=>Row(new string('a',31)));
        return Task.CompletedTask;
    }
}
