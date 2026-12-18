using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RaidProtocolTests
{
    private const string MemberHex="341202020000004142FE030405060708090A0B0C0D0E0F1011121314151617010000004318191A1B1C1D1E010000001F202122232425262728292A2B2C2D2E2F303132333435363738393A3B3C3D3E3F40";
    private const string MetadataHex="5634120001000000520600FF1213141501001112131415160318191A"+MemberHex;
    private static IEnumerable<(string,Func<Task>)> WireCases()
    {
        yield return("Raid create and modify native mode bytes retain encoded title and reject malformed boundaries",CreateBoundaries);
        yield return("Raid start leave cost and waiting command bodies have exact native widths",Commands);
        yield return("Raid success and failure replies preserve create leave and extended start tails",Replies);
        yield return("Raid member and metadata notices match independent native field vectors",MembersAndMetadata);
        yield return("Raid modify actions and state notices preserve their complete conditional grammar",ModifyAndState);
        yield return("Raid notice native string capacities member width and frame budgets reject overflow",NoticeBounds);
    }
    private static LocalRaidMemberView Member()=>new(0x1234,2,[0x41,0x42],
        new(-2,3,4,5,0x09080706,10,11,12,0x100F0E0D,0x1211,0x16151413,23),[0x43],
        new(24,0x1A19,0x1E1D1C1B),[new(0x2221201F,0x26252423)],
        new(39,40,0x2C2B2A29,45,0x2F2E,48,0x34333231,53,54,55,0x3B3A3938,0x3F3E3D3C,64));
    private static LocalRaidMetadataView Metadata()=>new(0x00123456,[0x52],6,0,255,0x15141312,
        new(1,0,17,18,19,20,21,22,3,24,25,26),Member());
    private static Task CreateBoundaries()
    {
        foreach(var (hex,type,single,hard,subtype) in new (string,byte,byte,byte,byte)[]
        {
            ("03010000005200000007",3,0,0,0),("06010000005200000007",6,0,0,0),
            ("06010000005201000007",6,1,0,0),("06010000005201000307",6,1,0,3),
            ("06010000005200010007",6,0,1,0),("07010000005200000007",7,0,0,0)
        })
        {
            byte[] body=Convert.FromHexString(hex);var request=LocalRaidPackets.ReadCreate(body);
            Check.Equal(type,request.RaidType);Check.Equal(single,request.SingleRaw);Check.Equal(hard,request.HardRaw);
            Check.Equal(subtype,request.SingleSubtypeRaw);Check.Equal((byte)7,request.RecruitRolesRaw);Check.Bytes([0x52],request.TitleBytes);
            for(int length=0;length<body.Length;length++)
            {int truncated=length;Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadCreate(body.AsSpan(0,truncated)));}
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadCreate([..body,0]));
        }
        byte[] encoded=Convert.FromHexString("07040000008130813001000001");
        var retained=LocalRaidPackets.ReadCreate(encoded);Check.Bytes(Convert.FromHexString("81308130"),retained.TitleBytes);
        encoded[5]=0;Check.Equal((byte)0x81,retained.TitleBytes[0]);
        var oversized=new byte[265];oversized[0]=3;oversized[2]=1;
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadCreate(oversized));
        var modified=LocalRaidPackets.ReadModify(Convert.FromHexString("06010000005205"));
        Check.Equal((byte)6,modified.RaidType);Check.Bytes([0x52],modified.TitleBytes);Check.Equal((byte)5,modified.OptionRaw);
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadModify(Convert.FromHexString("0601000000520500")));
        return Task.CompletedTask;
    }
    private static Task Commands()
    {
        Check.Equal((ushort)0x1234,LocalRaidPackets.ReadLeave([0x34,0x12]));
        Check.Equal((byte)0,LocalRaidPackets.ReadEntryCost([0]));Check.Equal((byte)1,LocalRaidPackets.ReadEntryCost([1]));
        Check.Equal((byte)7,LocalRaidPackets.ReadEntryCost([7]));
        var waiting=LocalRaidPackets.ReadWaiting([0,6]);Check.Equal((byte)0,waiting.ActionRaw);Check.Equal((byte)6,waiting.RaidType);
        LocalRaidPackets.ReadStart([]);
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadStart([0]));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadLeave([0]));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadLeave([0,0,0]));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadEntryCost([]));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadEntryCost([7,0]));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadWaiting([0]));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadWaiting([0,7,0]));
        return Task.CompletedTask;
    }
    private static Task Replies()
    {
        uint id=LocalRaidPackets.ComposeId(0x1234,0x34,0xAB);Check.Equal(0xAB341234U,id);
        Check.Bytes(Convert.FromHexString("01341234AB"),LocalRaidPackets.CreateAccepted(id));
        Check.Bytes([1,0],LocalRaidPackets.LeaveAccepted(0));Check.Bytes([1,5],LocalRaidPackets.LeaveAccepted(5));
        Check.Bytes([1],LocalRaidPackets.Accepted());Check.Bytes(Convert.FromHexString("005634"),LocalRaidPackets.Rejected(0x3456));
        Check.Bytes(Convert.FromHexString("0011000200000001000000AABBCCDD"),LocalRaidPackets.StartRejected(17,[1,0xDDCCBBAA]));
        Check.Bytes(Convert.FromHexString("00D90000000000"),LocalRaidPackets.StartRejected(217,[]));
        Check.Bytes([0,7,0],LocalRaidPackets.StartRejected(7));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.StartRejected(17));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.StartRejected(217));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.StartRejected(7,[1]));
        return Task.CompletedTask;
    }
    private static Task MembersAndMetadata()
    {
        byte[] member=Convert.FromHexString(MemberHex),metadata=Convert.FromHexString(MetadataHex);
        Check.Equal(LocalRaidPackets.MemberFixedBytes+2+1+8,member.Length);
        Check.Equal(LocalRaidPackets.MetadataFixedBytes+1+2+1+8,metadata.Length);
        Check.Bytes([..Convert.FromHexString("563412000300000001"),..member],LocalRaidPackets.MembersChanged(0x00123456,[Member()]));
        Check.Bytes([..Convert.FromHexString("5634120000000000"),..metadata,1,..member],LocalRaidPackets.Created(Metadata(),[Member()]));
        Check.Bytes([..Convert.FromHexString("01000000"),..metadata,0x7F],LocalRaidPackets.List([new(Metadata(),0x7F)]));
        Check.Bytes([..Convert.FromHexString("5634120002000000"),..metadata],LocalRaidPackets.MetadataChanged(Metadata()));
        var roles=Metadata() with {Flags=Metadata().Flags with {RecruitRolesRaw=7}};
        byte[] roleNotice=LocalRaidPackets.MetadataChanged(roles);
        Check.Equal((byte)7,roleNotice[32]); // Native metadata+140 is the role mask, not the single subtype.
        return Task.CompletedTask;
    }
    private static Task ModifyAndState()
    {
        Check.Bytes(Convert.FromHexString("5634120001000000"),LocalRaidPackets.Removed(0x00123456));
        Check.Bytes(Convert.FromHexString("56341200040000000102030405060708"),LocalRaidPackets.StatusChanged(0x00123456,new(1,2,3,4,5,6,7,8)));
        Check.Bytes([3,255],LocalRaidPackets.State(3,-1));Check.Equal(0,LocalRaidPackets.Prepare().Length);
        Check.Bytes(Convert.FromHexString("010000003412569A78"),LocalRaidPackets.Costs([new(0x1234,0x56,0x789A)]));
        Check.Bytes([0,0,0,0],LocalRaidPackets.Costs([]));Check.Bytes([0,0,0,0],LocalRaidPackets.List([]));
        return Task.CompletedTask;
    }
    private static Task NoticeBounds()
    {
        var member=Member();var raid=Metadata();
        Check.True(LocalRaidPackets.MembersChanged(raid.Id,[member with {NameBytes=Enumerable.Repeat((byte)0x41,255).ToArray()}]).Length>255);
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.Created(raid with {TitleBytes=new byte[256]},[member]));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.MembersChanged(raid.Id,[member with {NameBytes=new byte[256]}]));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.MembersChanged(raid.Id,[member with {NameBytes=[0x41,0]}]));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.MembersChanged(raid.Id,[member with {SecondaryNameBytes=new byte[17]}]));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.MembersChanged(raid.Id,Enumerable.Repeat(member,256).ToArray()));
        var oversizedCosts=Enumerable.Repeat(new LocalRaidCostRow(1,1,1),WireRules.MaximumFrameBytes/5+1).ToArray();
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.Costs(oversizedCosts));
        return Task.CompletedTask;
    }
}
