using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalPartyProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Party peer native requests preserve conditional lengths and reject malformed answers",Requests);
        yield return("Party peer native replies invitations and declines match independent byte vectors",Replies);
        yield return("Party native N9 publishes two and four stable slots and a nonzero leader",Rosters);
        yield return("Party native N9 rejects ambiguous members and preserves the Oculus self vector",RosterBoundaries);
        yield return("Party native N153 uses six bytes per real member",Realtime);
        yield return("Exile and Black Purgatory native N9 retain the common member grammar and both type fields",SpecialRosters);
    }

    private static Task Requests()
    {
        byte[] invite=Convert.FromHexString("34120078563412EFCD04030201");
        Check.Equal(new LocalPartyInviteRequest(0x1234,0,0x12345678,0xCDEF,0x01020304),LocalPartyPeerPackets.ReadInvite(invite));
        for(int size=0;size<=15;size++)
            if(size!=13)Check.Throws<ProtocolException>(()=>LocalPartyPeerPackets.ReadInvite(new byte[size]));
        foreach(byte kind in new byte[]{1,4,10,13,15,255})
        {
            byte[] other=(byte[])invite.Clone();other[2]=kind;
            Check.Equal(kind,LocalPartyPeerPackets.ReadInvite(other).Kind);
            Check.Equal(kind,LocalPartyPeerPackets.ReadInvite(other[..7]).Kind);
        }
        foreach(uint value in new uint[]{0,1})
        {
            byte[] answer=[0x34,0x12,0,(byte)value,0,0,0];
            Check.Equal(new LocalPartyAnswerRequest(0x1234,0,value,true),LocalPartyPeerPackets.ReadAnswer(answer));
        }
        Check.Equal(new LocalPartyAnswerRequest(0x1234,0,0,false),LocalPartyPeerPackets.ReadAnswer([0x34,0x12,0,0,0,0,0,0x85,0]));
        foreach(int size in new[]{0,1,2,3,4,5,6,8,10,11,12,13})
            Check.Throws<ProtocolException>(()=>LocalPartyPeerPackets.ReadAnswer(new byte[size]));
        foreach(byte[] answer in new byte[][]{[1,0,0,2,0,0,0],[1,0,0,0,1,0,0],
            [1,0,0,1,0,0,0,0x85,0],[1,0,0,0,0,0,0,0x84,0],[1,0,0,0,0,0,0,0x85,1]})
            Check.Throws<ProtocolException>(()=>LocalPartyPeerPackets.ReadAnswer(answer));
        var unsupported=LocalPartyPeerPackets.ReadAnswer([1,0,1,0,0,0,0]);
        Check.Equal((byte)1,unsupported.Kind);Check.True(!unsupported.Accepted);
        Check.Equal((byte)1,LocalPartyPeerPackets.ReadLeaderSlot([1]));
        Check.Throws<ProtocolException>(()=>LocalPartyPeerPackets.ReadLeaderSlot([]));
        Check.Throws<ProtocolException>(()=>LocalPartyPeerPackets.ReadLeaderSlot([1,0]));
        Check.Equal((byte)3,LocalPartyPeerPackets.ReadKick([3]));
        Check.Throws<ProtocolException>(()=>LocalPartyPeerPackets.ReadKick([]));
        Check.Throws<ProtocolException>(()=>LocalPartyPeerPackets.ReadKick([0,0]));
        return Task.CompletedTask;
    }

    private static Task Replies()
    {
        Check.Bytes([1],LocalPartyPeerPackets.InviteReply(true,0));
        Check.Bytes([0,0x34,0x12,0],LocalPartyPeerPackets.InviteReply(false,0,0x1234));
        Check.Bytes([0,0x34,0x12,1],LocalPartyPeerPackets.InviteReply(false,1,0x1234));
        Check.Bytes([1,0x34,0x12,0],LocalPartyPeerPackets.AnswerReply(true,0x1234,0));
        Check.Bytes([0,0x34,0x12,0],LocalPartyPeerPackets.AnswerReply(false,0x5678,0,0x1234));
        Check.Throws<ProtocolException>(()=>LocalPartyPeerPackets.AnswerReply(true,0x1234,1));
        Check.Bytes(Convert.FromHexString("3412007856341200000000000004030201"),LocalPartyPeerPackets.Invite(0x1234,0x12345678,0x01020304));
        Check.Bytes(Convert.FromHexString("3412007856341200006400000004030201"),LocalPartyPeerPackets.Invite(0x1234,0x12345678,0x01020304,100));
        Check.Bytes(Convert.FromHexString("34120078563412"),LocalPartyPeerPackets.Declined(0x1234,0x12345678));
        Check.Bytes([0x34,0x12],LocalPartyPeerPackets.LeaveActor(0x1234));
        Check.Throws<ProtocolException>(()=>LocalPartyPeerPackets.LeaveActor(0));
        Check.Bytes([1],LocalPartyPeerPackets.KickReply(true));
        Check.Bytes([0,0x34,0x12],LocalPartyPeerPackets.KickReply(false,0x1234));
        return Task.CompletedTask;
    }

    private static LocalOculusPartySelfView View()=>new(9999,0x2233,2,5,0,0x1234,0x12345678,3,0,0,0,
        new(1,2,3),new(4,5,4,0x0607,8,9,10,11,12,0x10111213,14,15,16,17,18),
        default,new(0x21,0x22,0,0x23,0x24,0x25,0x26,0x27,0x28)){TitleBytes=new byte[]{65,66}};
    private static LocalPartyMemberView Member(byte slot,ushort uid,byte raw)=>new(slot,uid,
        new(raw,(byte)(raw+1),(byte)(raw+2),(byte)(raw+3),(byte)(raw+4),(byte)(raw+5),0x0A0B0C0DU+raw));

    private static Task Rosters()
    {
        // Independent synthetic bodies transcribed from native read order. They
        // exercise slot3 in ordinal1 and a leader who does not occupy slot0.
        byte[] two=Convert.FromHexString("01000F273322020501000203040002000000414205047856341203070608000000090A0B0C131211100E0F101112020034120102030405060E0C0B0A0378560B0C0D0E0F10180C0B0A00210300232425260027280000000000");
        byte[] four=Convert.FromHexString("01000F273322020501000203040002000000414205047856341203070608000000090A0B0C131211100E0F101112040034120102030405060E0C0B0A0135120B0C0D0E0F10180C0B0A02361215161718191A220C0B0A0337121F20212223242C0C0B0A00210200232425260027280000000000");
        Check.Bytes(two,LocalPartyPackets.Members(View(),[Member(0,0x1234,1),Member(3,0x5678,11)],3));
        Check.Bytes(four,LocalPartyPackets.Members(View(),[Member(0,0x1234,1),Member(1,0x1235,11),Member(2,0x1236,21),Member(3,0x1237,31)],2));
        return Task.CompletedTask;
    }

    private static Task RosterBoundaries()
    {
        var view=View();var a=Member(0,1,0);var b=Member(3,2,0);
        foreach(LocalPartyMemberView[] members in new LocalPartyMemberView[][]{[],[a,a],[a,a with {Uid=2}],
            [a,b with {Uid=1}],[a,b with {Uid=0}],[a,b with {Slot=4}],
            [a,Member(1,2,0),Member(2,3,0),b,Member(4,5,0)]})
            Check.Throws<ProtocolException>(()=>LocalPartyPackets.Members(view,members,0));
        Check.Throws<ProtocolException>(()=>LocalPartyPackets.Members(view,[a,b],2));
        Check.Throws<ProtocolException>(()=>LocalPartyPackets.Members(view with {TitleBytes=new byte[64]},[a],0));
        Check.Throws<ProtocolException>(()=>LocalPartyPackets.Members(view with {TitleStyleRaw=1},[a],0));
        Check.Throws<ProtocolException>(()=>LocalPartyPackets.Members(view with {DetailRaw=view.DetailRaw with {Raw3=3}},[a,b],0));
        Check.Equal(137,LocalPartyPackets.Members(view with {TitleBytes=new byte[63]},[a],0).Length);
        var oculus=new LocalOculusPartySelfView(9999,0x1234,0x56,0x78,0,0x9ABC,0x12345678,5,8,6,0x0201,
            new(0x82,0x84,0x85),new(0xA0,0x5A,1,0xBEEF,0x89,0x64,0x6D,0x6E,0x77,0xC1C2C3C4,0x28,0x2C,0x30,0x39,0x78),
            new(0xC5,0xB8,0xC0,0xA7,0xA0,0x90,0x11223344),new(0xDA,0x50,0,0xE4,0xED,0xEE,0xF7,0xF9,0xF8));
        Check.Bytes(Convert.FromHexString("01000F273412567882008485A0085A017856341205EFBE89060102646D6E77C4C3C2C1282C3039780100BC9AC5B8C0A7A0904433221100DA5000E4EDEEF706F9F80000000000"),LocalOculusPackets.PartySelf(oculus));
        return Task.CompletedTask;
    }

    private static Task Realtime()
    {
        Check.Bytes(Convert.FromHexString("02341264020301785632050600"),LocalPartyPeerPackets.Realtime([
            new(0x1234,100,2,3,1),new(0x5678,50,5,6,0)]));
        Check.Bytes([0],LocalPartyPeerPackets.Realtime([]));
        Check.Throws<ProtocolException>(()=>LocalPartyPeerPackets.Realtime([new(0,0,0,0,0)]));
        Check.Throws<ProtocolException>(()=>LocalPartyPeerPackets.Realtime([new(1,0,0,0,0),new(1,0,0,0,0)]));
        Check.Throws<ProtocolException>(()=>LocalPartyPeerPackets.Realtime(Enumerable.Range(1,5).Select(i=>new LocalPartyRealtimeView((ushort)i,0,0,0,0)).ToArray()));
        return Task.CompletedTask;
    }

    private static Task SpecialRosters()
    {
        // Matching client 03407020 reads the same member body for types7/8;
        // 00781E70 maps channel72/73 to those native types. This independent
        // vector retains two real members and a leader in slot3.
        const string body="01000F273322020501000203040002000000414205047856341203070608000000090A0B0C131211100E0F101112020034120102030405060E0C0B0A0378560B0C0D0E0F10180C0B0A00210300232425260027280000000000";
        foreach(byte nativeType in new byte[]{7,8})
        foreach(ushort mode in new ushort[]{0,2,5,6})
        {
            var expected=Convert.FromHexString(body);
            expected[30]=nativeType;expected[31]=(byte)mode;expected[32]=0;expected[^8]=nativeType;
            var view=View() with {SemiRaidType=nativeType,SemiRaidMode=mode};
            Check.Bytes(expected,LocalPartyPackets.Members(view,[Member(0,0x1234,1),Member(3,0x5678,11)],3));
            Check.Equal(nativeType,LocalPartyPackets.Self(view)[30]);
        }
        foreach(byte unsupported in new byte[]{1,2,3,4,9,255})
            Check.Throws<ProtocolException>(()=>LocalPartyPackets.Members(View() with {SemiRaidType=unsupported},[Member(0,1,0)],0));
        return Task.CompletedTask;
    }
}
