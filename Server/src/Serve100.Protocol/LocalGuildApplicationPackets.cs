using System.Text;

namespace Serve100.Protocol;

public sealed record LocalGuildApplicationRequest(string Name,string Message,uint Reference,uint Server);
public sealed record LocalGuildApplicantRow(ushort Id,string Name,byte Job,byte Grow,byte Level,string Message,uint Created);

public static partial class LocalGuildPackets
{
    public const byte ApprovalRequired=0;

    public static LocalGuildApplicationRequest ReadApplication(ushort opcode,ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);string name="",message="";uint reference=0,server=0;
        switch(opcode)
        {
            case 348:name=ApplicationText(ref r,14);message=ApplicationText(ref r,160);break;
            case 349:reference=r.U32();break;
            case 350:reference=r.U32();server=r.U8();break;
            case 351:reference=r.U32();server=r.U32();break;
            case 352:case 365:case 736:break;
            default:throw new ProtocolException("Unknown guild application opcode");
        }
        r.End();return new(name,message,reference,server);
    }
    private static string ApplicationText(ref PacketReader r,int maximum)
    {
        try
        {
            string value=Encoding.GetString(r.Block(maximum));
            if(value.Any(char.IsControl)||value.Contains('\uFFFD'))throw new ProtocolException("Invalid guild application text");
            return value;
        }
        catch(DecoderFallbackException){throw new ProtocolException("Invalid guild application encoding");}
    }
    public static byte[] Applied(uint id,string name,string master,ushort members,byte recruitmentMode=ApprovalRequired)
    {
        var w=new PacketWriter().U8(1).U32(id);Text(w,name,512);return Text(w,master,512).U32(members).U8(recruitmentMode).Bytes();
    }
    public static byte[] PendingApplication(uint id,string name,string master,ushort members,string promotion="")
    {
        if(id==0)return [0];
        var w=new PacketWriter().U8(1).U32(id);Text(w,name,512);Text(w,master,512).U32(0).U32(members).U8(0);
        return w.Raw(LocalGuildServicesPackets.Notice(promotion)).Bytes();
    }
    public static byte[] AccountApplications(IReadOnlyList<(string Character,string Guild)> applications)
    {
        var w=new PacketWriter().U8(1).U8(checked((byte)applications.Count));
        foreach(var row in applications){Text(w,row.Character,256);Text(w,row.Guild,256).U8(1);}
        return w.Bytes();
    }
    public static byte[] ApplicationList(IReadOnlyList<LocalGuildApplicantRow> rows)
    {
        var w=new PacketWriter().U8(1).U32(checked((uint)rows.Count));
        foreach(var row in rows)
        {
            Text(w.U32(row.Id),row.Name,512).U8(row.Job).U8(row.Grow).U8(row.Level).U8(0);
            Text(w,row.Message,512).U32(row.Created).U8(0).U8(1);
        }
        return w.Bytes();
    }
}
