using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

public sealed record LocalAuctionWireListRequest(byte Subtype,byte SourceList,ushort SourceSlot,int TemplateId,int Quantity,int BidPrice,int BuyoutPrice,int UnitPrice,int DurationHours,byte[] OptionTail9);
public sealed record LocalAuctionWirePurchaseRequest(byte Subtype,int Price,long ListingId,int Quantity,int TemplateId);
public sealed record LocalAuctionWireCancelRequest(byte Subtype,long ListingId);
public sealed record LocalAuctionWireAverageRequest(byte Subtype,int TemplateId,byte[] Filters)
{
    public uint RawTailValue { get; init; }
    public byte RawTailFlag { get; init; }
}
public sealed record LocalAuctionWireSearchKey(int TemplateId,int AveragePrice);
public sealed record LocalAuctionWireSearchRequest(byte Subtype,int Offset,byte MinUpgrade,byte MaxUpgrade,ushort Category,byte[] Filters,LocalAuctionWireSearchKey[] Keys,ushort[] Options,byte[] ExtraFlags3,byte[] AdvancedFilter164)
{
    public int MinPrice { get; init; }
    public int MaxPrice { get; init; } = int.MaxValue;
    public byte[] RawTail48 { get; init; } = [];
    public byte JobFilter { get; init; } = byte.MaxValue;
    public string Keyword { get; init; } = "";
}

public static class LocalAuctionPackets
{
    public const ushort AverageOpcode=182,ListOpcode=183,CancelOpcode=184,PurchaseOpcode=185,SearchOpcode=186,CategorySearchOpcode=187,MineOpcode=188,BidsOpcode=189,PartialPurchaseOpcode=334;
    public const int RecordSize=208,ItemDisplaySize=134;
    public const int RecordSize110=264,ItemDisplaySize110=186,AdvancedFilterSize110=168,SearchTailSize110=62;
    public const ushort ServiceStateOpcode=183;
    // Expanded auction134 is independent from the launcher's inventory119 adapter.
    // Only the basic fields proved by 038ED8AA..B94 are projected. Unknown instance
    // bytes must reject the listing rather than silently disappear from its preview.
    public static byte[] ItemDisplay(LocalBagItemView item)
    {
        // Native auction134 has independent offsets. Its proved preview scope
        // excludes modified selection instances rather than losing their state.
        if(item.Inherited||item.FusionSource!=0||LocalEquipmentSelectionPackets.HasAbilities(item.SelectionAbilities))
            throw new ProtocolException("Auction display does not support selected equipment");
        byte[] raw=LocalAssetsPackets.ItemPrefix(item);
        if(item.Equipment)
        {
            if(item.Reinforcement>31&&item.Reinforcement!=item.Raw119[10])
                throw new ProtocolException("Auction packed attribute conflicts with the saved high bits");
            raw[10]=(byte)((item.Raw119[10]&0xE0)|(item.Reinforcement&31));
        }
        for(int i=14;i<raw.Length;i++)
            if(i is not (>=14 and <=21) and not (>=56 and <=68) and not (>=71 and <=87)
                and not (>=97 and <=100) and not (>=114 and <=118) && raw[i]!=0)
                throw new ProtocolException("Auction display does not support this item instance field");
        if(raw[13]>1||raw[87]>31||raw[60]>2
            ||raw[60]==0&&raw.AsSpan(61,8).IndexOfAnyExcept((byte)0)>=0
            // Early socket opening filled both IDs with -1 even on single-socket equipment.
            ||raw[60]==1&&BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(65)) is not (0 or -1))
            throw new ProtocolException("Auction item bit field is outside the matched consumer");
        var display=new byte[ItemDisplaySize];display[0]=raw[13];raw.AsSpan(2,4).CopyTo(display.AsSpan(2));
        display[6]=raw[10];raw.AsSpan(6,4).CopyTo(display.AsSpan(7));raw.AsSpan(11,2).CopyTo(display.AsSpan(11));
        raw.AsSpan(14,4).CopyTo(display.AsSpan(13));display[17]=raw[19];raw.AsSpan(20,2).CopyTo(display.AsSpan(18));
        raw.AsSpan(56,4).CopyTo(display.AsSpan(33));raw.AsSpan(61,4*raw[60]).CopyTo(display.AsSpan(37));
        int optionCount=0;
        for(int i=0;i<3;i++)
        {
            byte id=raw[72+i],first=raw[75+i],second=raw[78+i];
            if(id==0&&(first!=0||second!=0)||first>100||second>100)throw new ProtocolException("Auction magic option is incomplete");
            if(id!=0)optionCount++;
            display[45+3*i]=id;display[46+3*i]=first;display[47+3*i]=second;
        }
        if(raw[71]!=optionCount||optionCount==0&&raw.AsSpan(81,6).IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Auction magic option count differs from its complete native columns");
        display[54]=raw[81];
        if(optionCount!=0&&raw[82]!=byte.MaxValue)
        {
            if(raw[82]>=optionCount||raw[82]!=(raw[83]&3)||raw[84]==0||raw[85]>100||raw[86]>100)
                throw new ProtocolException("Auction changed magic option cannot be represented exactly");
            raw.AsSpan(84,3).CopyTo(display.AsSpan(55));display[58]=raw[83];
        }
        else if(raw.AsSpan(83,4).IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Auction magic option contains an unowned change payload");
        display[59]=raw[87];display[65]=raw[18];raw.AsSpan(97,4).CopyTo(display.AsSpan(70));
        raw.AsSpan(114,5).CopyTo(display.AsSpan(82));
        if(item.WeiyangAttributes16 is {} weiyang16)
        {
            if(weiyang16.Length!=16)throw new ProtocolException("Auction Weiyang attribute block requires 16 bytes");
            // Native 110CN ItemDisplay110 (0x144478dc7) copies display[0x5C..0x6B] -> CreateData+0xA4 (matching ParseItem188 +0x80).
            weiyang16.CopyTo(display.AsSpan(0x5C,16));
        }
        return display;
    }
    // The native mine-to-search conversion (0499EBDD..ECB7) explicitly maps these
    // fields and does not carry the seller name into the ordinary search record.
    public static byte[] SearchRow(long id,long totalPrice,byte hours,LocalBagItemView item,int averagePrice=-1)
    {
        ValidateListing(id,totalPrice,hours);var row=new byte[RecordSize];
        BinaryPrimitives.WriteInt64LittleEndian(row,id);BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(12),-1);
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(16),(int)totalPrice);
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(20),averagePrice);row[24]=hours;
        ItemDisplay(item).CopyTo(row,25);return row;
    }
    public static byte[] MineRow(long id,long totalPrice,string sellerName,byte hours,LocalBagItemView item,int averagePrice=-1)
    {
        ValidateListing(id,totalPrice,hours);var row=new byte[RecordSize];
        BinaryPrimitives.WriteInt64LittleEndian(row,id);BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(8),-1);
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(12),(int)totalPrice);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);byte[] name;
        var encoding=Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
        try{name=encoding.GetBytes(sellerName);}
        catch(EncoderFallbackException){throw new ProtocolException("Invalid auction seller name encoding");}
        if(name.Length is 0 or >30||name.Contains((byte)0))throw new ProtocolException("Invalid auction seller name");
        // A full valid character name can exceed this fixed native preview field.
        // Retain the longest complete GB18030 prefix in12B and the13th byte as NUL.
        int shown=Math.Min(12,name.Length);
        while(true)
        {
            try{_=encoding.GetCharCount(name.AsSpan(0,shown));break;}
            catch(DecoderFallbackException){shown--;}
        }
        name.AsSpan(0,shown).CopyTo(row.AsSpan(16,12));row[29]=hours;ItemDisplay(item).CopyTo(row,30);
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(200),averagePrice);return row;
    }
    // C1B772AC text snapshot: ordinary 049B116E..127B; gold 0380004F..00F7.
    public static LocalAuctionWireListRequest ReadList(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);byte subtype=Subtype(r.U8()),list=r.U8();ushort slot=r.U16();
        int item=r.I32(),quantity=r.I32(),bid=r.I32(),buyout=r.I32(),unit=r.I32(),hours=r.I32();
        byte[] options=subtype==0?r.Raw(9).ToArray():[];r.End();
        return new(subtype,list,slot,item,quantity,bid,buyout,unit,hours,options);
    }
    // 100 ordinary C185 is 17B and C334 is 20B; the 90-era option tails are absent.
    public static LocalAuctionWirePurchaseRequest ReadPurchase(ushort opcode,ReadOnlySpan<byte> body)
    {
        if(opcode is not (PurchaseOpcode or PartialPurchaseOpcode))throw new ProtocolException("Unknown auction purchase opcode");
        var r=new PacketReader(body);byte subtype=opcode==PurchaseOpcode?Subtype(r.U8()):(byte)0;
        int price=r.I32(),quantity=opcode==PartialPurchaseOpcode?r.I32():0;long id=r.I64();int item=r.I32();r.End();
        return new(subtype,price,id,quantity,item);
    }
    public static LocalAuctionWireCancelRequest ReadCancel(ReadOnlySpan<byte> body)
    {var r=new PacketReader(body);byte subtype=Subtype(r.U8());long id=r.I64();r.End();return new(subtype,id);}
    public static LocalAuctionWireAverageRequest ReadAverage(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);byte subtype=Subtype(r.U8());int item=r.I32();
        byte[] filters=r.Raw(subtype==0?3:1).ToArray();
        var request=new LocalAuctionWireAverageRequest(subtype,item,filters);
        if(subtype==0 && r.Remaining==5)
            request=request with {RawTailValue=r.U32(),RawTailFlag=r.U8()};
        r.End();
        return request;
    }
    public static byte ReadSubtype(ReadOnlySpan<byte> body)
    {var r=new PacketReader(body);byte subtype=Subtype(r.U8());r.End();return subtype;}
    // The 164B advanced selector is opaque here. Callers must qualify supported filters.
    public static LocalAuctionWireSearchRequest ReadSearch(ushort opcode,ReadOnlySpan<byte> body)
    {
        if(opcode is not (SearchOpcode or CategorySearchOpcode))throw new ProtocolException("Unknown auction search opcode");
        var r=new PacketReader(body);byte subtype=Subtype(r.U8());int offset=r.I32();
        byte min=0,max=31;ushort category;byte[] filters=[];LocalAuctionWireSearchKey[] keys=[];
        if(opcode==SearchOpcode)
        {
            min=r.U8();max=r.U8();byte count=r.U8();category=r.U16();
            if(count==0)throw new ProtocolException("Auction name search has no item keys");
            keys=new LocalAuctionWireSearchKey[count];
            for(int i=0;i<count;i++){int item=r.I32();keys[i]=new(item,subtype==0?r.I32():0);}
        }
        else
        {category=r.U16();filters=r.Raw(5).ToArray();min=filters[1];max=filters[2];}
        ushort[] options=[];byte[] extra=[],advanced=[];
        if(subtype==0)
        {options=[r.U16(),r.U16(),r.U16()];extra=r.Raw(3).ToArray();advanced=r.Raw(164).ToArray();}
        r.End();if(offset<0||min>max)throw new ProtocolException("Auction search range is invalid");
        return new(subtype,offset,min,max,category,filters,keys,options,extra,advanced);
    }
    // ACK183/184/185 consume subtype on success and ordinary default failure.
    public static byte[] Accepted(byte subtype)=>[1,Subtype(subtype)];
    public static byte[] Rejected(byte subtype,ushort error=0x99)=>new PacketWriter(4).U8(0).U16(error).U8(Subtype(subtype)).Bytes();
    // ACK334/0339AA80 has no subtype read.
    public static byte[] PartialAccepted()=>[1];
    public static byte[] PartialRejected(ushort error=0x99)=>new PacketWriter(3).U8(0).U16(error).Bytes();
    public static byte[] SearchReply(byte subtype,int total,IReadOnlyList<byte[]> rows)
    {
        if(total<0||rows.Count>60||rows.Count>total)throw new ProtocolException("Invalid auction search page");
        var w=new PacketWriter(8+RecordSize*rows.Count).U8(1).U8(Subtype(subtype)).I32(total).U16((ushort)rows.Count);
        foreach(var row in rows){ValidateRow(row);w.Raw(row);}return w.Bytes();
    }
    // ACK188/0339B1C0 reads subtype, an additional byte, then U8 count.
    public static byte[] MineReply(byte subtype,byte state,IReadOnlyList<byte[]> rows)
    {
        if(rows.Count>255)throw new ProtocolException("Too many auction listings");
        var w=new PacketWriter(4+RecordSize*rows.Count).U8(1).U8(Subtype(subtype)).U8(state).U8((byte)rows.Count);
        foreach(var row in rows){ValidateRow(row);w.Raw(row);}return w.Bytes();
    }
    public static byte[] BidsEmpty(byte subtype)=>[1,Subtype(subtype),0,0];
    // N183 is a separate class0 message, registered at 03436624 -> 03422B30.
    public static byte[] ServiceState(byte subtype,bool available)=>[Subtype(subtype),available?(byte)1:(byte)0];
    public static byte[] AverageUnavailable(byte subtype)=>AverageReply(subtype,-1);
    public static byte[] AverageReply(byte subtype,int averagePrice)
    {
        if(averagePrice < -1)throw new ProtocolException("Invalid auction average price");
        // ACK182 consumes two groups of six I32 values for either subtype (0339A596/0339A5D2).
        subtype=Subtype(subtype);const int count=6;
        var w=new PacketWriter(10+8*count).U8(1).U8(subtype).I32(averagePrice).I32(0);
        for(int i=0;i<2*count;i++)w.I32(0);return w.Bytes();
    }
    // Native 110CN auction codecs (verified against DNF.exe-0x140000000.mapped.bin):
    // - ItemDisplay110 (186B, 0x3f69700 / 0x4478c70): first 87B offsets match 100-cap verbatim, zero-extended to 186B.
    // - SearchRow110 & MineRow110 (264B / 0x108, ACK186 0x3f6f1d0 / ACK188 0x3f6e6b0): MineRow averagePrice at +252 (0xFC).
    // - C183 Sub0: 38B (+U8 flag at 0x5279504); C186/C187 Sub0: 168B AdvFilter + 62B Tail (+ DSTR keyword for C186).
    public static byte[] ItemDisplay110(LocalBagItemView item)
    {
        byte[] display134=ItemDisplay(item);
        byte[] display186=new byte[ItemDisplaySize110];
        display134.CopyTo(display186,0);
        return display186;
    }
    public static byte[] SearchRow110(long id,long totalPrice,byte hours,LocalBagItemView item,int averagePrice=-1)
    {
        ValidateListing(id,totalPrice,hours);
        var row=new byte[RecordSize110];
        BinaryPrimitives.WriteInt64LittleEndian(row,id);
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(12),-1);
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(16),(int)totalPrice);
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(20),averagePrice);
        row[24]=hours;
        ItemDisplay110(item).CopyTo(row,25);
        return row;
    }
    public static byte[] MineRow110(long id,long totalPrice,string sellerName,byte hours,LocalBagItemView item,int averagePrice=-1)
    {
        ValidateListing(id,totalPrice,hours);
        var row=new byte[RecordSize110];
        BinaryPrimitives.WriteInt64LittleEndian(row,id);
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(8),-1);
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(12),(int)totalPrice);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        byte[] name;
        var encoding=Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
        try{name=encoding.GetBytes(sellerName);}
        catch(EncoderFallbackException){throw new ProtocolException("Invalid auction seller name encoding");}
        if(name.Length is 0 or >30||name.Contains((byte)0))throw new ProtocolException("Invalid auction seller name");
        int shown=Math.Min(12,name.Length);
        while(true)
        {
            try{_=encoding.GetCharCount(name.AsSpan(0,shown));break;}
            catch(DecoderFallbackException){shown--;}
        }
        name.AsSpan(0,shown).CopyTo(row.AsSpan(16,12));
        row[29]=hours;
        ItemDisplay110(item).CopyTo(row,30);
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(252),averagePrice);
        return row;
    }
    public static LocalAuctionWireListRequest ReadList110(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);
        byte subtype=Subtype(r.U8()),list=r.U8();
        ushort slot=r.U16();
        int item=r.I32(),quantity=r.I32(),bid=r.I32(),buyout=r.I32(),unit=r.I32(),hours=r.I32();
        byte[] options=subtype==0?r.Raw(9).ToArray():[];
        if(subtype==0&&r.Remaining==1)_=r.U8();
        r.End();
        return new(subtype,list,slot,item,quantity,bid,buyout,unit,hours,options);
    }
    public static LocalAuctionWireSearchRequest ReadSearch110(ushort opcode,ReadOnlySpan<byte> body)
    {
        if(opcode is not (SearchOpcode or CategorySearchOpcode))throw new ProtocolException("Unknown auction search opcode");
        var r=new PacketReader(body);
        byte subtype=Subtype(r.U8());
        int offset=r.I32();
        byte min=0,max=31;
        ushort category;
        byte[] filters=[];
        LocalAuctionWireSearchKey[] keys=[];
        if(opcode==SearchOpcode)
        {
            min=r.U8();max=r.U8();byte count=r.U8();category=r.U16();
            if(count==0)throw new ProtocolException("Auction name search has no item keys");
            keys=new LocalAuctionWireSearchKey[count];
            for(int i=0;i<count;i++){int item=r.I32();keys[i]=new(item,subtype==0?r.I32():0);}
        }
        else
        {
            category=r.U16();filters=r.Raw(5).ToArray();min=filters[1];max=filters[2];
        }
        ushort[] options=[];byte[] extra=[],advanced=[],rawTail48=[];
        int minPrice=0,maxPrice=int.MaxValue;
        byte jobFilter=byte.MaxValue;
        string keyword="";
        if(subtype==0)
        {
            options=[r.U16(),r.U16(),r.U16()];
            extra=r.Raw(3).ToArray();
            if(r.Remaining==164)
            {
                // Tolerate legacy 100-cap synthetic payload when testing directly.
                advanced=r.Raw(164).ToArray();
            }
            else
            {
                advanced=r.Raw(AdvancedFilterSize110).ToArray();
                minPrice=r.I32();
                maxPrice=r.I32();
                rawTail48=r.Raw(48).ToArray();
                jobFilter=r.U8();
                _=r.U32();
                _=r.U8();
                if(opcode==SearchOpcode)
                {
                    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                    var encoding=Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
                    try{keyword=encoding.GetString(r.Block(320));}
                    catch(DecoderFallbackException){throw new ProtocolException("Invalid 110CN auction search keyword encoding");}
                }
            }
        }
        r.End();
        if(offset<0||min>max||minPrice<0||maxPrice<0||(maxPrice>0&&minPrice>maxPrice))
            throw new ProtocolException("Auction search range is invalid");
        return new(subtype,offset,min,max,category,filters,keys,options,extra,advanced)
        {
            MinPrice=minPrice,
            MaxPrice=maxPrice==0?int.MaxValue:maxPrice,
            RawTail48=rawTail48,
            JobFilter=jobFilter,
            Keyword=keyword
        };
    }
    public static byte[] SearchReply110(byte subtype,int total,IReadOnlyList<byte[]> rows)
    {
        if(total<0||rows.Count>60||rows.Count>total)throw new ProtocolException("Invalid auction search page");
        var w=new PacketWriter(8+RecordSize110*rows.Count).U8(1).U8(Subtype(subtype)).I32(total).U16((ushort)rows.Count);
        foreach(var row in rows){ValidateRow110(row);w.Raw(row);}
        return w.Bytes();
    }
    public static byte[] MineReply110(byte subtype,byte state,IReadOnlyList<byte[]> rows)
    {
        if(rows.Count>255)throw new ProtocolException("Too many auction listings");
        var w=new PacketWriter(4+RecordSize110*rows.Count).U8(1).U8(Subtype(subtype)).U8(state).U8((byte)rows.Count);
        foreach(var row in rows){ValidateRow110(row);w.Raw(row);}
        return w.Bytes();
    }
    private static byte Subtype(byte value)=>value<=1?value:throw new ProtocolException("Unknown auction subtype");
    private static void ValidateRow(byte[] row)
    {if(row.Length!=RecordSize)throw new ProtocolException("Auction100 requires a complete 208-byte record");}
    private static void ValidateRow110(byte[] row)
    {if(row.Length!=RecordSize110)throw new ProtocolException("Auction110 requires a complete 264-byte record");}
    private static void ValidateListing(long id,long totalPrice,byte hours)
    {if(id<=0||totalPrice is <=0 or >int.MaxValue||hours==0)throw new ProtocolException("Invalid auction listing projection");}
}
