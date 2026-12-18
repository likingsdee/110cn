using System.Text;

namespace Serve100.Protocol;

public sealed record LocalGuildCreationRequest(ushort Opcode,string Introduction="",byte Server=0,string Name="",bool Accepted=false);

// Creation certification is separate from the existing C151/C152 join invitation.
public static class LocalGuildCreationPackets
{
    private const int StringCapacity=256;
    private static readonly Encoding Encoding=CreateEncoding();
    private static Encoding CreateEncoding()
    {
        System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return System.Text.Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }
    public static LocalGuildCreationRequest Read(ushort opcode,ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);var request=new LocalGuildCreationRequest(opcode);
        switch(opcode)
        {
            // 4B7646A..4B764A6 sends the guildpromote_textbox, not a player name.
            case 731:request=request with{Introduction=ReadText(ref reader,true)};break;
            // ACK731 success calls4B76EA0; the approveUser row supplies serverU8.
            case 733:
                byte server=reader.U8();ValidateServer(server);
                request=request with{Server=server,Name=ReadText(ref reader,false)};break;
            case 734:
                byte answer=reader.U8();
                if(answer>1)throw new ProtocolException("Invalid guild creation certification answer");
                request=request with{Accepted=answer==1};break;
            case 735:break;
            default:throw new ProtocolException("Unsupported guild creation certification command");
        }
        reader.End();return request;
    }
    // N672342FCF0 reads all three strings with capacity256 before opening0x116.
    public static byte[] Invitation(string guildName,byte creatorServer,string creatorName,string introduction)
    {
        ValidateServer(creatorServer);
        return new PacketWriter().Block(Text(guildName,false)).U8(creatorServer).Block(Text(creatorName,false))
            .Block(Text(introduction,true)).Bytes();
    }
    // N673 is the certification result. Sending true at C158 disables invite/edit.
    public static byte[] Result(bool accepted)=>[(byte)(accepted?1:0)];
    // N6743423CD0 reads no body and closes the outstanding recipient dialog.
    public static byte[] Ended()=>[];
    private static string ReadText(ref PacketReader reader,bool multiline)
    {
        string value;
        try{value=Encoding.GetString(reader.Block(StringCapacity-1));}
        catch(DecoderFallbackException){throw new ProtocolException("Invalid guild creation text encoding");}
        ValidateText(value,multiline);return value;
    }
    private static byte[] Text(string value,bool multiline)
    {
        ValidateText(value,multiline);byte[] bytes;
        try{bytes=Encoding.GetBytes(value);}
        catch(EncoderFallbackException){throw new ProtocolException("Guild creation text cannot be encoded");}
        if(bytes.Length>=StringCapacity)throw new ProtocolException("Guild creation text exceeds native reader capacity");
        return bytes;
    }
    private static void ValidateText(string value,bool multiline)
    {
        if(value is null||value.Contains('\uFFFD')||value.Any(c=>char.IsControl(c)&&(!multiline||c is not ('\r' or '\n' or '\t'))))
            throw new ProtocolException("Invalid guild creation text characters");
    }
    private static void ValidateServer(byte server)
    {if(server is <1 or >249)throw new ProtocolException("Guild creation certification server is outside native range");}
}
