using Serve100.Protocol;

namespace Serve100.Tests;

internal static class RaidPartyProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid party N9 one two and four real rows match complete independent literals",()=>Run(RosterLiterals));
        yield return("Raid party N9 physical slots preserve row order and all unsigned raw widths",()=>Run(RosterSlotsAndRaw));
        yield return("Raid party N9 rejects absent oversized duplicate and invalid identities",()=>Run(RosterMemberBoundaries));
        yield return("Raid party N9 requires the actual recipient N1 group and channel",()=>Run(RosterRecipientBoundaries));
        yield return("Raid party N9 preserves bounded original title bytes and complete zero-list tail",()=>Run(RosterTitlesAndTail));
        yield return("Raid party auto C11 kind0 retains typed raw fields without accepting recruit kind10",()=>Run(AutoFields));
        yield return("Raid party auto C11 rejects every truncated surplus kind and nonzero tail form",()=>Run(AutoBoundaries));
        yield return("Raid party auto ACK11 uses dedicated four byte local variant0 shapes",()=>Run(AutoAcknowledgements));
        yield return("Raid party complete N9 C11 and ACK11 frames match independent CRC literals",()=>Run(Frames));
    }

    private static Task Run(Action action){action();return Task.CompletedTask;}

    // Independent synthetic values. A physical slot is deliberately different
    // from the row ordinal. No player/capture bytes and no inferred raw semantics.
    private static LocalRaidPartyView View(int count=4)=>new(0xFEDC,0x8001,0xAB,0xCD,0x89ABCDEF,0xFF,
        [0x81,0x40,0xFE,0xFF],new(0x81,0xFE,0xFF),
        new(0x80,0x82,4,0xFEDC,0x83,0x84,0x85,0x86,0x87,0xFEDCBA98,0x88,0x89,0x8A,0x8B,0x8C),
        new LocalRaidPartyMemberView[]
        {
            new(3,0xFFFF,new(0x90,0x91,0x92,0x93,0x94,0x95,0x89ABCDEF)),
            new(0,0x8000,new(0xA0,0xA1,0xA2,0xA3,0xA4,0xA5,0xFEDCBA98)),
            new(2,1,new(0xB0,0xB1,0xB2,0xB3,0xB4,0xB5,0x80000000)),
            new(1,0xABCD,new(0xC0,0xC1,0xC2,0xC3,0xC4,0xC5,uint.MaxValue))
        }.Take(count).ToArray(),new(0xD0,0xD1,0xD2,0xD3,0xD4,0xD5,0xD6,0xD7,0xD8));

    // Both body AND frame strings are frozen literals. CRC was calculated by
    // evidence/literal_vectors.py's separate bit-at-a-time algorithm. This test
    // never constructs expected bytes through a production packet builder.
    private static readonly (int Count,ushort Sequence,string Body,string Frame)[] Golden=
    [
        (1,0x8201,
            "0100DCFE0180ABCD8100FEFF8000040000008140FEFF8204EFCDAB89FFDCFE830000008485868798BADCFE88898A8B8C0103FFFF909192939495EFCDAB8900D0D1D2D3D4D5D600D7D80000000000",
            "0009005E0000006B1A60AB01820000000100DCFE0180ABCD8100FEFF8000040000008140FEFF8204EFCDAB89FFDCFE830000008485868798BADCFE88898A8B8C0103FFFF909192939495EFCDAB8900D0D1D2D3D4D5D600D7D80000000000"),
        (2,0x8202,
            "0100DCFE0180ABCD8100FEFF8000040000008140FEFF8204EFCDAB89FFDCFE830000008485868798BADCFE88898A8B8C0203FFFF909192939495EFCDAB89000080A0A1A2A3A4A598BADCFE00D0D1D2D3D4D5D600D7D80000000000",
            "0009006B0000001C47F0C502820000000100DCFE0180ABCD8100FEFF8000040000008140FEFF8204EFCDAB89FFDCFE830000008485868798BADCFE88898A8B8C0203FFFF909192939495EFCDAB89000080A0A1A2A3A4A598BADCFE00D0D1D2D3D4D5D600D7D80000000000"),
        (4,0x8204,
            "0100DCFE0180ABCD8100FEFF8000040000008140FEFF8204EFCDAB89FFDCFE830000008485868798BADCFE88898A8B8C0403FFFF909192939495EFCDAB89000080A0A1A2A3A4A598BADCFE020100B0B1B2B3B4B50000008001CDABC0C1C2C3C4C5FFFFFFFF00D0D1D2D3D4D5D600D7D80000000000",
            "00090085000000BD2FBE8704820000000100DCFE0180ABCD8100FEFF8000040000008140FEFF8204EFCDAB89FFDCFE830000008485868798BADCFE88898A8B8C0403FFFF909192939495EFCDAB89000080A0A1A2A3A4A598BADCFE020100B0B1B2B3B4B50000008001CDABC0C1C2C3C4C5FFFFFFFF00D0D1D2D3D4D5D600D7D80000000000")
    ];

    private static void RosterLiterals()
    {
        Check.Equal((ushort)9,LocalRaidPartyPackets.PartyOpcode);
        foreach(var golden in Golden)
        {
            byte[] body=LocalRaidPartyPackets.Roster(0xAB,0xCD,View(golden.Count));
            Check.Equal(65+13*golden.Count,body.Length);
            Check.Bytes(Convert.FromHexString(golden.Body),body);
        }
    }

    private static void RosterSlotsAndRaw()
    {
        var view=View();
        byte[] body=LocalRaidPartyPackets.Roster(0xAB,0xCD,view);
        // Member count@48 and 13B rows start@49 for this explicit 4B title.
        Check.Equal((byte)4,body[48]);
        Check.Bytes(Convert.FromHexString("03FFFF909192939495EFCDAB89000080A0A1A2A3A4A598BADCFE020100B0B1B2B3B4B50000008001CDABC0C1C2C3C4C5FFFFFFFF"),body.AsSpan(49,52).ToArray());
        var reversed=view with {Members=view.Members.Reverse().ToArray()};
        byte[] reordered=LocalRaidPartyPackets.Roster(0xAB,0xCD,reversed);
        Check.Bytes(Convert.FromHexString("01CDABC0C1C2C3C4C5FFFFFFFF020100B0B1B2B3B4B500000080000080A0A1A2A3A4A598BADCFE03FFFF909192939495EFCDAB89"),reordered.AsSpan(49,52).ToArray());
        // U16 party/header and U32 fields retain their upper bits. No style,
        // semiRaidType or mode knob can select an unsupported grammar.
        Check.Bytes(Convert.FromHexString("0100DCFE0180ABCD8100FEFF8000040000008140FEFF8204EFCDAB89FFDCFE830000008485868798BADCFE88898A8B8C"),body.AsSpan(0,48).ToArray());
    }

    private static void RosterMemberBoundaries()
    {
        var view=View();
        Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.Roster(0xAB,0xCD,null!));
        Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.Roster(0xAB,0xCD,view with {Members=null!}));
        Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.Roster(0xAB,0xCD,view with {Members=[]}));
        Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.Roster(0xAB,0xCD,view with {Members=[..view.Members,new(0,2,default)]}));
        Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.Roster(0xAB,0xCD,view with {Members=[null!]}));
        Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.Roster(0xAB,0xCD,view with {Members=[view.Members[0],view.Members[1] with {Slot=3}]}));
        Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.Roster(0xAB,0xCD,view with {Members=[view.Members[0],view.Members[1] with {Uid=ushort.MaxValue}]}));
        Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.Roster(0xAB,0xCD,view with {Members=[view.Members[0] with {Uid=0}]}));
        for(int n=4;n<=byte.MaxValue;n++)
        {
            byte slot=(byte)n;
            Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.Roster(0xAB,0xCD,view with {Members=[view.Members[0] with {Slot=slot}]}));
        }
        foreach(byte slot in new byte[]{0,1,2,3})
            Check.Equal(78,LocalRaidPartyPackets.Roster(0xAB,0xCD,view with {Members=[view.Members[0] with {Slot=slot}]}).Length);
    }

    private static void RosterRecipientBoundaries()
    {
        var view=View(1);
        for(int n=0;n<=byte.MaxValue;n++)
        {
            byte other=(byte)n;
            if(other!=view.ChannelGroup)
            {
                Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.Roster(other,0xCD,view));
                Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.Roster(0xAB,0xCD,view with {ChannelGroup=other}));
            }
            if(other!=view.ChannelIndex)
            {
                Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.Roster(0xAB,other,view));
                Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.Roster(0xAB,0xCD,view with {ChannelIndex=other}));
            }
        }
        Check.Equal(78,LocalRaidPartyPackets.Roster(0,0,view with {ChannelGroup=0,ChannelIndex=0}).Length);
        Check.Equal(78,LocalRaidPartyPackets.Roster(255,255,view with {ChannelGroup=255,ChannelIndex=255}).Length);
    }

    private static void RosterTitlesAndTail()
    {
        var view=View(1);
        for(int count=1;count<=4;count++)
        {
            byte[] body=LocalRaidPartyPackets.Roster(0xAB,0xCD,View(count) with {TitleBytes=[]});
            Check.Equal(61+13*count,body.Length);Check.Equal((byte)count,body[44]);
        }
        Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.Roster(0xAB,0xCD,view with {TitleBytes=null!}));
        // Matching N9 native reader has a 0x40-byte title buffer; 64 would desynchronize the tail.
        Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.Roster(0xAB,0xCD,view with {TitleBytes=Enumerable.Repeat((byte)65,64).ToArray()}));
        Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.Roster(0xAB,0xCD,view with {TitleBytes=new byte[256]}));
        Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.Roster(0xAB,0xCD,view with {TitleBytes=Enumerable.Repeat((byte)255,256).ToArray()}));
        foreach(byte[] title in new byte[][]{[0],[0,128],[128,0],[128,0,255]})
            Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.Roster(0xAB,0xCD,view with {TitleBytes=title}));
        foreach(byte[] title in new byte[][]{[],[128],[255,254,129],Enumerable.Range(1,63).Select(n=>(byte)n).ToArray()})
        {
            byte[] body=LocalRaidPartyPackets.Roster(0xAB,0xCD,view with {TitleBytes=title});
            Check.Equal(74+title.Length,body.Length);
            Check.Equal((byte)0,body[13]);
            Check.Equal((uint)title.Length,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(14)));
            Check.Bytes(title,body.AsSpan(18,title.Length).ToArray());
            // Complete post-member body: auxiliaryCount0, raw fields,
            // semiRaidType0, pairCountU32(0), extraCountU8(0).
            Check.Bytes(Convert.FromHexString("00D0D1D2D3D4D5D600D7D80000000000"),body.AsSpan(body.Length-16).ToArray());
        }
    }

    private static void AutoFields()
    {
        Check.Equal((ushort)11,LocalRaidPartyPackets.AutoConfirmOpcode);Check.Equal((byte)0,LocalRaidPartyPackets.AutoKindRaw);
        foreach(var (hex,uid) in new (string,ushort)[]
        {("00000000000000",0),("01000000000000",1),("00800000000000",0x8000),("CDAB0000000000",0xABCD),("FFFF0000000000",ushort.MaxValue)})
        {
            LocalRaidPartyAutoConfirmRequest request=LocalRaidPartyPackets.ReadAutoConfirm(Convert.FromHexString(hex));
            Check.Equal(uid,request.TargetUid);Check.Equal((byte)0,request.KindRaw);Check.Equal(0U,request.TailRaw);
        }
        // Grammar is separate from the recruit kind10 parser. Neither decoder
        // creates or approves a member; authorization remains with the owner.
        Check.Throws<ProtocolException>(()=>LocalRaidRecruitPackets.ReadReply(Convert.FromHexString("CDAB0000000000")));
        Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.ReadAutoConfirm(Convert.FromHexString("CDAB0A00000000")));
    }

    private static void AutoBoundaries()
    {
        byte[] body=Convert.FromHexString("CDAB0000000000");
        for(int n=0;n<body.Length;n++)
        {int length=n;Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.ReadAutoConfirm(body.AsSpan(0,length)));}
        Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.ReadAutoConfirm([..body,0]));
        Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.ReadAutoConfirm([..body,0,0]));
        Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.ReadAutoConfirm(new byte[1024]));
        for(int n=1;n<=byte.MaxValue;n++)
        {
            byte[] bad=(byte[])body.Clone();bad[2]=(byte)n;
            Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.ReadAutoConfirm(bad));
        }
        foreach(int offset in new[]{3,4,5,6})
        foreach(byte raw in new byte[]{1,128,255})
        {
            byte[] bad=(byte[])body.Clone();bad[offset]=raw;
            Check.Throws<ProtocolException>(()=>LocalRaidPartyPackets.ReadAutoConfirm(bad));
        }
    }

    private static void AutoAcknowledgements()
    {
        // The variant0 value is explicit local server policy, not a claim about
        // commercial ACK values or request-kind to reply-variant equivalence.
        Check.Equal((byte)0,LocalRaidPartyPackets.AutoReplyVariantRaw);
        foreach(var (uid,hex) in new (ushort,string)[]
        {(0,"01000000"),(1,"01010000"),(0x8000,"01008000"),(0xABCD,"01CDAB00"),(ushort.MaxValue,"01FFFF00")})
            Check.Bytes(Convert.FromHexString(hex),LocalRaidPartyPackets.AutoConfirmed(uid));
        foreach(var (error,hex) in new (ushort,string)[]
        {(0,"00000000"),(1,"00010000"),(0x8000,"00008000"),(0xFEDC,"00DCFE00"),(ushort.MaxValue,"00FFFF00")})
            Check.Bytes(Convert.FromHexString(hex),LocalRaidPartyPackets.AutoRejected(error));
        Check.Bytes(Convert.FromHexString("01CDAB0A"),LocalRaidRecruitPackets.ReplyAccepted(0xABCD));
        Check.Bytes(Convert.FromHexString("00DCFE0A"),LocalRaidRecruitPackets.ReplyRejected(0xFEDC));
    }

    private static void Frames()
    {
        foreach(var golden in Golden)
        {
            byte[] body=Convert.FromHexString(golden.Body),frame=Convert.FromHexString(golden.Frame);
            VerifyFrame(PacketDirection.ServerToClient,0,9,golden.Sequence,body,frame);
            Check.Bytes(frame,PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,9,golden.Sequence,LocalRaidPartyPackets.Roster(0xAB,0xCD,View(golden.Count))));
        }
        foreach(var (direction,sequence,bodyHex,frameHex) in new (PacketDirection,ushort,string,string)[]
        {
            (PacketDirection.ClientToServer,0x8210,"CDAB0000000000","010B001400000087752DE41082CDAB0000000000"),
            (PacketDirection.ServerToClient,0x8211,"01CDAB00","010B0014000000841BE2A5118200000001CDAB00"),
            (PacketDirection.ServerToClient,0x8212,"00DCFE00","010B00140000005BFB0CAC128200000000DCFE00")
        })
        {
            byte[] body=Convert.FromHexString(bodyHex),frame=Convert.FromHexString(frameHex);
            VerifyFrame(direction,1,11,sequence,body,frame);
            if(direction==PacketDirection.ClientToServer)Check.Equal((ushort)0xABCD,LocalRaidPartyPackets.ReadAutoConfirm(body).TargetUid);
            else Check.Bytes(body,sequence==0x8211?LocalRaidPartyPackets.AutoConfirmed(0xABCD):LocalRaidPartyPackets.AutoRejected(0xFEDC));
        }
    }

    private static void VerifyFrame(PacketDirection direction,byte packetClass,ushort opcode,ushort sequence,byte[] body,byte[] frame)
    {
        var packet=PacketCodec.Decode(frame,TransportKind.Game,direction);
        Check.Equal(new RouteKey(TransportKind.Game,direction,packetClass,opcode),packet.Key);
        Check.Equal(sequence,packet.Sequence);Check.True(!packet.Compressed);Check.Bytes(body,packet.Body);
        Check.Bytes(frame,PacketCodec.EncodeGame(direction,packetClass,opcode,sequence,body));
        byte[] corrupt=(byte[])frame.Clone();corrupt[^1]^=128;
        Check.Throws<ProtocolException>(()=>PacketCodec.Decode(corrupt,TransportKind.Game,direction));
        for(int n=0;n<frame.Length;n++)
        {int length=n;Check.Throws<ProtocolException>(()=>PacketCodec.Decode(frame.AsSpan(0,length),TransportKind.Game,direction));}
        Check.Throws<ProtocolException>(()=>PacketCodec.Decode([..frame,0],TransportKind.Game,direction));
    }
}
