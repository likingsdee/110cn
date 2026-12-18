using System.Text;

namespace Serve100.Protocol;

public sealed record LocalGuildMembershipRequest(ushort Opcode,byte Server=0,string Name="",byte Grade=0,byte Accept=0,uint Target=0);
public static partial class LocalGuildPackets
{
    // Native03FA4300 tests one bit by the requested permission index. These
    // indices are confirmed by the matching100 member and cargo menus.
    // Bit8 gates the legacy window 0x354 (03BBF3CD). The modern hall windows
    // 0x490 and 0x491 check bit18 (04CC98EA and 04CC9940).
    public static uint GradePermissions(byte grade)=>grade switch
    {1=>(1U<<1)|(1U<<5)|(1U<<17)|(1U<<7)|(1U<<8)|(1U<<10)|(1U<<11)|(1U<<12)|(1U<<15)|(1U<<18),2=>(1U<<1)|(1U<<7)|(1U<<8)|(1U<<10)|(1U<<15),3 or 4=>1U<<15,_=>0};
    public static LocalGuildMembershipRequest ReadMembership(ushort opcode,ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);byte server=0,grade=0,accept=0;string name="";
        switch(opcode)
        {
            case 126:case 151:case 153:case 155:
                server=r.U8();
                try{name=Encoding.GetString(r.Block(19));}catch(DecoderFallbackException){throw new ProtocolException("Invalid guild member encoding");}
                if(name.Any(char.IsControl)||name.Contains('\uFFFD'))throw new ProtocolException("Invalid guild member name");
                if(opcode==126)grade=r.U8();break;
            case 152:accept=r.U8();if(accept>1)throw new ProtocolException("Invalid guild invitation response");break;
            case 303:break;
            case 350:
                var approval=ReadApplication(opcode,body);
                return new(opcode,checked((byte)approval.Server),Target:approval.Reference);
            default:throw new ProtocolException("Unsupported native guild membership request");
        }
        r.End();return new(opcode,server,name,grade,accept);
    }
    public static byte[] Invitation(LocalGuildView guild,string inviter)
    {
        Validate(guild);var master=guild.Members.Single(m=>m.Grade==1);
        var w=Text(new PacketWriter(),guild.Name,50);Text(w,inviter,128);Text(w,"",256)
            .U32(0).U16(checked((ushort)guild.Members.Count)).U8(0).U32(guild.Id);Text(w,master.Name,48);
        return w.U32(0).U32(0).U32(0).U32(0).U8(0).U8(0).Bytes();
    }
    public static byte[] InvitationReply(bool accepted,string name)=>Text(new PacketWriter().U8(accepted?(byte)1:(byte)0),name,50).Bytes();
    public static byte[] Seceded(byte kind,string guild,string target)
    {var w=Text(new PacketWriter().U8(1).U8(kind),guild,50).U8(1);return Text(w,target,50).Bytes();}
    public static byte[] GradeChanged(string target,byte grade)=>Text(new PacketWriter().U8(1).U8(0).U8(1),target,512).U8(grade).Bytes();
    public static byte[] Delegated(string name)=>Text(new PacketWriter(),name,50).Bytes();
    public static byte[] MemberJoined(LocalGuildView guild,uint character,string name)
    {var w=Text(new PacketWriter().U32(guild.Id).U32(character),guild.Name,31);return Text(w,name,31).Bytes();}
    public static byte[] MemberLeft(LocalGuildView guild,uint character,string name,byte kind,bool client110=false)
    {
        var w=Text(new PacketWriter().U32(guild.Id).U32(character).U8(kind),guild.Name,31);
        Text(w,name,31);
        // 110CN N59 (0x4007820..0x4007942) returns right after both DSTR(31) strings without trailing U8(1).
        return client110?w.Bytes():w.U8(1).Bytes();
    }
}
