using Serve100.Protocol;

namespace Serve100.Tests;

internal static class RaidRecruitProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid recruit C10 preserves unsigned raw fields without granting membership",()=>Run(ApplyFields));
        yield return("Raid recruit C10 rejects incomplete bodies unsupported kinds and nonzero tails",()=>Run(ApplyBoundaries));
        yield return("Raid recruit C11 reads the selected applicant kind10 seven byte form",()=>Run(ReplyFields));
        yield return("Raid recruit C11 refuses auto kind0 guard9 and all unsupported tails",()=>Run(ReplyBoundaries));
        yield return("Raid recruit N7 uses explicit raw words and recipient raid channel profile",()=>Run(RequestedFields));
        yield return("Raid recruit N7 rejects unproven profiles and mismatched Ozma tails",()=>Run(RequestedBoundaries));
        yield return("Raid recruit ACK10 has its dedicated kind10 failure shape",()=>Run(ApplyAcknowledgements));
        yield return("Raid recruit ACK11 uses explicit local variant10 success and failure shapes",()=>Run(ReplyAcknowledgements));
        yield return("Raid recruit C883 target query and ACK883 replies enforce exact wire shapes",()=>Run(TargetInfo));
        yield return("Raid recruit synthetic Game class opcode sequence and CRC frames match independent literals",()=>Run(Frames));
    }

    private static Task Run(Action action){action();return Task.CompletedTask;}

    private static void ApplyFields()
    {
        Check.Equal((ushort)10,LocalRaidRecruitPackets.ApplyOpcode);
        Check.Equal((byte)10,LocalRaidRecruitPackets.RecruitKindRaw);
        // Synthetic little-endian vectors from 02D513E0's exact field widths.
        // UID/raw summaries are bytes on the wire, never membership credentials.
        foreach(var (hex,uid,summary,auxiliary) in new (string,ushort,uint,ushort)[]
        {
            ("CDAB0AEFCDAB8980FE00000000",0xABCD,0x89ABCDEF,0xFE80),
            ("00000A00000000000000000000",0,0,0),
            ("00800A00000080008000000000",0x8000,0x80000000,0x8000),
            ("FFFF0AFFFFFFFFFFFF00000000",ushort.MaxValue,uint.MaxValue,ushort.MaxValue)
        })
        {
            LocalRaidRecruitApplyRequest request=LocalRaidRecruitPackets.ReadApply(Convert.FromHexString(hex));
            Check.Equal(uid,request.TargetLeaderUid);Check.Equal((byte)10,request.KindRaw);
            Check.Equal(summary,request.SummaryRaw);Check.Equal(auxiliary,request.AuxiliaryRaw);
            Check.Equal(0U,request.TailRaw);
        }
    }

    private static void ApplyBoundaries()
    {
        byte[] body=Convert.FromHexString("CDAB0AEFCDAB8980FE00000000");
        for(int n=0;n<body.Length;n++)
        {int length=n;Check.Throws<ProtocolException>(()=>LocalRaidRecruitPackets.ReadApply(body.AsSpan(0,length)));}
        Check.Throws<ProtocolException>(()=>LocalRaidRecruitPackets.ReadApply([..body,0]));
        Check.Throws<ProtocolException>(()=>LocalRaidRecruitPackets.ReadApply(new byte[1024]));
        for(int n=0;n<=byte.MaxValue;n++)
        {
            if(n==10)continue;
            var invalid=(byte[])body.Clone();invalid[2]=(byte)n;
            Check.Throws<ProtocolException>(()=>LocalRaidRecruitPackets.ReadApply(invalid));
        }
        foreach(int offset in new[]{9,10,11,12})
        foreach(byte value in new byte[]{1,128,255})
        {
            var invalid=(byte[])body.Clone();invalid[offset]=value;
            Check.Throws<ProtocolException>(()=>LocalRaidRecruitPackets.ReadApply(invalid));
        }
    }

    private static void ReplyFields()
    {
        Check.Equal((ushort)11,LocalRaidRecruitPackets.ReplyOpcode);
        // Slot79 04C4D620: UID is the actual selected applicant, not the leader
        // or N581 auto kind0 peer. The kind10 U32 local remains zero.
        foreach(var (hex,uid) in new (string,ushort)[]
        {
            ("80FF0A00000000",0xFF80),("00000A00000000",0),
            ("00800A00000000",0x8000),("FFFF0A00000000",ushort.MaxValue)
        })
        {
            LocalRaidRecruitReplyRequest request=LocalRaidRecruitPackets.ReadReply(Convert.FromHexString(hex));
            Check.Equal(uid,request.ApplicantUid);Check.Equal((byte)10,request.KindRaw);Check.Equal(0U,request.TailRaw);
        }
    }

    private static void ReplyBoundaries()
    {
        byte[] body=Convert.FromHexString("80FF0A00000000");
        for(int n=0;n<body.Length;n++)
        {int length=n;Check.Throws<ProtocolException>(()=>LocalRaidRecruitPackets.ReadReply(body.AsSpan(0,length)));}
        Check.Throws<ProtocolException>(()=>LocalRaidRecruitPackets.ReadReply([..body,0]));
        // The separate 9B guard-failure form has no supported user-decline contract.
        Check.Throws<ProtocolException>(()=>LocalRaidRecruitPackets.ReadReply([..body,0,0]));
        Check.Throws<ProtocolException>(()=>LocalRaidRecruitPackets.ReadReply(new byte[1024]));
        for(int n=0;n<=byte.MaxValue;n++)
        {
            if(n==10)continue;
            var invalid=(byte[])body.Clone();invalid[2]=(byte)n;
            Check.Throws<ProtocolException>(()=>LocalRaidRecruitPackets.ReadReply(invalid));
        }
        foreach(int offset in new[]{3,4,5,6})
        foreach(byte value in new byte[]{1,128,255})
        {
            var invalid=(byte[])body.Clone();invalid[offset]=value;
            Check.Throws<ProtocolException>(()=>LocalRaidRecruitPackets.ReadReply(invalid));
        }
    }

    private static void RequestedFields()
    {
        Check.Equal((ushort)7,LocalRaidRecruitPackets.RequestedOpcode);
        var view=new LocalRaidRecruitNotificationView(0xFF80,10,0x89ABCDEF,0x8001,0xABCD,0xFFFF,null);
        Check.Bytes(Convert.FromHexString("80FF0AEFCDAB890180CDABFFFF"),LocalRaidRecruitPackets.Requested(50,view));
        Check.Bytes(Convert.FromHexString("80FF0AEFCDAB890180CDABFFFF"),LocalRaidRecruitPackets.Requested(67,view));
        var ozma=view with {OzmaTail=new LocalRaidRecruitOzmaTailView(0,128,255)};
        Check.Bytes(Convert.FromHexString("80FF0AEFCDAB890180CDABFFFF0080FF"),LocalRaidRecruitPackets.Requested(76,ozma));
        Check.Bytes(Convert.FromHexString("00000A00000000000000000000"),
            LocalRaidRecruitPackets.Requested(50,new(0,10,0,0,0,0,null)));
        Check.Bytes(Convert.FromHexString("FFFF0AFFFFFFFFFFFFFFFFFFFF"),
            LocalRaidRecruitPackets.Requested(67,new(ushort.MaxValue,10,uint.MaxValue,ushort.MaxValue,ushort.MaxValue,ushort.MaxValue,null)));
    }

    private static void RequestedBoundaries()
    {
        var view=new LocalRaidRecruitNotificationView(0xFF80,10,0x89ABCDEF,0x8001,0xABCD,0xFFFF,null);
        for(int n=0;n<=byte.MaxValue;n++)
        {
            if(n is 50 or 67 or 76)continue;
            byte channelType=(byte)n;
            Check.Throws<ProtocolException>(()=>LocalRaidRecruitPackets.Requested(channelType,view));
        }
        Check.Throws<ProtocolException>(()=>LocalRaidRecruitPackets.Requested(76,view));
        var ozma=view with {OzmaTail=new LocalRaidRecruitOzmaTailView(1,2,3)};
        Check.Throws<ProtocolException>(()=>LocalRaidRecruitPackets.Requested(50,ozma));
        Check.Throws<ProtocolException>(()=>LocalRaidRecruitPackets.Requested(67,ozma));
        for(int n=0;n<=byte.MaxValue;n++)
        {
            if(n==10)continue;
            var invalid=view with {KindRaw=(byte)n};
            Check.Throws<ProtocolException>(()=>LocalRaidRecruitPackets.Requested(50,invalid));
        }
    }

    private static void ApplyAcknowledgements()
    {
        Check.Bytes([1],LocalRaidRecruitPackets.ApplyAccepted());
        foreach(var (error,hex) in new (ushort,string)[]
        {(0,"0000000A"),(0x8000,"0000800A"),(0xFEDC,"00DCFE0A"),(ushort.MaxValue,"00FFFF0A")})
            Check.Bytes(Convert.FromHexString(hex),LocalRaidRecruitPackets.ApplyRejected(error));
        // Generic ACK10 raw4/raw13 with an extra U32 belongs to another codec.
    }

    private static void ReplyAcknowledgements()
    {
        // variant10 is this server's policy; no commercial reply value is asserted.
        Check.Equal((byte)10,LocalRaidRecruitPackets.ReplyVariantRaw);
        foreach(var (uid,hex) in new (ushort,string)[]
        {(0,"0100000A"),(0x8000,"0100800A"),(0xFF80,"0180FF0A"),(ushort.MaxValue,"01FFFF0A")})
            Check.Bytes(Convert.FromHexString(hex),LocalRaidRecruitPackets.ReplyAccepted(uid));
        foreach(var (error,hex) in new (ushort,string)[]
        {(0,"0000000A"),(0x8000,"0000800A"),(0xFEDC,"00DCFE0A"),(ushort.MaxValue,"00FFFF0A")})
            Check.Bytes(Convert.FromHexString(hex),LocalRaidRecruitPackets.ReplyRejected(error));
    }

    private static void TargetInfo()
    {
        Check.Equal((ushort)883,LocalRaidRecruitPackets.TargetInfoOpcode);
        var query=LocalRaidRecruitPackets.ReadTargetInfo(Convert.FromHexString("01CDAB4C"));
        Check.Equal((byte)1,query.ServerId);Check.Equal((ushort)0xABCD,query.TargetUid);Check.Equal((byte)0x4C,query.ChannelFlag);
        foreach(byte[] bad in new byte[][]{[],[1,2,3],[1,2,3,4,5]})
            Check.Throws<ProtocolException>(()=>LocalRaidRecruitPackets.ReadTargetInfo(bad));
        Check.Bytes(Convert.FromHexString("0100000000000000000000"),LocalRaidRecruitPackets.TargetInfoAccepted(0,0,0));
        Check.Bytes(Convert.FromHexString("0101004C00341203000000"),LocalRaidRecruitPackets.TargetInfoAccepted(0x004C0001,0x1234,3));
        Check.Bytes(Convert.FromHexString("000000"),LocalRaidRecruitPackets.TargetInfoRejected());
        Check.Bytes(Convert.FromHexString("00DCFE"),LocalRaidRecruitPackets.TargetInfoRejected(0xFEDC));
    }

    private static void Frames()
    {
        // All bodies AND complete frames are frozen independent synthetic literals.
        // CRCs were computed by a separate bit-at-a-time implementation, never
        // by PacketCodec or the builders under test. No captured player bytes.
        foreach(var (direction,packetClass,opcode,sequence,bodyHex,frameHex) in new
            (PacketDirection,byte,ushort,ushort,string,string)[]
        {
            (PacketDirection.ClientToServer,1,10,0x8102,"CDAB0AEFCDAB8980FE00000000","010A001A0000008247DFBB0281CDAB0AEFCDAB8980FE00000000"),
            (PacketDirection.ClientToServer,1,11,0x8103,"80FF0A00000000","010B0014000000FF5F1FF4038180FF0A00000000"),
            (PacketDirection.ServerToClient,1,10,0x8104,"01","010A00110000004A62CCAD048100000001"),
            (PacketDirection.ServerToClient,1,10,0x8105,"00DCFE0A","010A00140000009FA385FD058100000000DCFE0A"),
            (PacketDirection.ServerToClient,1,11,0x8106,"0180FF0A","010B001400000019FBD18206810000000180FF0A"),
            (PacketDirection.ServerToClient,1,11,0x8107,"00DCFE0A","010B001400000015BEE5B6078100000000DCFE0A"),
            (PacketDirection.ServerToClient,0,7,0x8108,"80FF0AEFCDAB890180CDABFFFF","0007001D000000340264A9088100000080FF0AEFCDAB890180CDABFFFF"),
            (PacketDirection.ServerToClient,0,7,0x8109,"80FF0AEFCDAB890180CDABFFFF0080FF","0007002000000022ABBB8E098100000080FF0AEFCDAB890180CDABFFFF0080FF")
        })
        {
            byte[] body=Convert.FromHexString(bodyHex),frame=Convert.FromHexString(frameHex);
            var packet=PacketCodec.Decode(frame,TransportKind.Game,direction);
            Check.Equal(new RouteKey(TransportKind.Game,direction,packetClass,opcode),packet.Key);
            Check.Equal(sequence,packet.Sequence);Check.True(!packet.Compressed);Check.Bytes(body,packet.Body);
            Check.Bytes(frame,PacketCodec.EncodeGame(direction,packetClass,opcode,sequence,body));
            var badCrc=(byte[])frame.Clone();badCrc[^1]^=0x80;
            Check.Throws<ProtocolException>(()=>PacketCodec.Decode(badCrc,TransportKind.Game,direction));
            if(direction==PacketDirection.ClientToServer&&opcode==10)
                Check.Equal((ushort)0xABCD,LocalRaidRecruitPackets.ReadApply(packet.Body).TargetLeaderUid);
            if(direction==PacketDirection.ClientToServer&&opcode==11)
                Check.Equal((ushort)0xFF80,LocalRaidRecruitPackets.ReadReply(packet.Body).ApplicantUid);
        }
    }
}
