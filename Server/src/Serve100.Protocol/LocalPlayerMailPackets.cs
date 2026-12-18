using System.Collections.Immutable;
using System.Text;

namespace Serve100.Protocol;

/// <summary>The transport adapter explicitly selects unpadded native fields or reference cipher plaintext.</summary>
public enum LocalMailBodyForm { NativeFields, FinalizedPlaintext }
public sealed record LocalPlayerMailAttachmentRequest(byte Space,ushort Slot,uint TemplateId,uint Count);
public sealed record LocalPlayerMailSendRequest(string Recipient,uint Gold,ImmutableArray<LocalPlayerMailAttachmentRequest> Attachments,
    string Body,uint SpecialRecipient,byte RecipientServer);
public sealed record LocalPlayerMailRecipientRequest(string Name,byte RecipientServer);

/// <summary>Matched100 senders RVA04031070 and04029580. These bodies do not own frames, encryption or asset rules.</summary>
public static class LocalPlayerMailPackets
{
    private static readonly Encoding TextEncoding=CreateEncoding(936);
    private static readonly Encoding TextEncoding110=CreateEncoding(54936);
    private static Encoding CreateEncoding(int codePage)
    {Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return Encoding.GetEncoding(codePage,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}

    public static LocalPlayerMailRecipientRequest ReadRecipient(ReadOnlySpan<byte> body,LocalMailBodyForm form,bool client110=false)
    {
        var r=new PacketReader(body);string name=ReadText(ref r,19,client110);byte server=r.U8();Finish(ref r,body.Length,16,form);
        return new(name,server);
    }
    public static LocalPlayerMailSendRequest ReadSend(ushort opcode,ReadOnlySpan<byte> body,LocalMailBodyForm form,bool client110=false)
    {
        if(opcode is not (94 or 315))throw new ProtocolException("Unsupported player mail send opcode");
        var r=new PacketReader(body);string name=ReadText(ref r,19,client110);uint gold=SignedValue(ref r);
        int count=opcode==315?r.U8():1;if(count is <1 or >10)throw new ProtocolException("Mail attachment count outside supported native range");
        var attachments=ImmutableArray.CreateBuilder<LocalPlayerMailAttachmentRequest>();var slots=new HashSet<(byte,ushort)>();
        for(int i=0;i<count;i++)
        {
            byte space=r.U8();ushort slot=r.U16();uint item=SignedValue(ref r),amount=SignedValue(ref r);
            if(opcode==94 && space==0 && slot==0 && item==0 && amount==0)continue;
            if(item==0 || amount==0 || !slots.Add((space,slot)))throw new ProtocolException("Mail attachment is empty or duplicated");
            attachments.Add(new(space,slot,item,amount));
        }
        string text=ReadText(ref r,510,client110);if(!client110 && text.Length>255)throw new ProtocolException("Mail body exceeds native character capacity");
        uint special=r.U32();byte recipientServer=r.U8();Finish(ref r,body.Length,opcode==94?4:8,form);
        return new(name,gold,attachments.ToImmutable(),text,special,recipientServer);
    }
    public static byte[] Accepted()=>[1];
    public static byte[] RecipientAccepted(string name,byte group,ushort level,byte job,byte growType)
    {
        byte[] bytes=Encode(name,19);if(bytes.Length==0)throw new ProtocolException("Recipient name is empty");
        return new PacketWriter().U8(1).Block(bytes).U8(group).U16(level).U8(job).U8(growType).Raw([0,0,0]).Bytes();
    }
    private static uint SignedValue(ref PacketReader r)
    {uint value=r.U32();if(value>int.MaxValue)throw new ProtocolException("Mail numeric field exceeds signed domain");return value;}
    private static string ReadText(ref PacketReader r,int maximum,bool client110=false)
    {
        var encoding=client110?TextEncoding110:TextEncoding;
        string text;try{text=encoding.GetString(r.Block(maximum));}
        catch(DecoderFallbackException){throw new ProtocolException(client110?"Mail text is not valid GB18030":"Mail text is not valid GBK");}
        if(text.Contains('\0'))throw new ProtocolException("Mail text contains NUL");return text;
    }
    private static byte[] Encode(string text,int maximum)
    {
        if(text.Contains('\0'))throw new ProtocolException("Mail text contains NUL");byte[] bytes;
        try{bytes=TextEncoding.GetBytes(text);}catch(EncoderFallbackException){throw new ProtocolException("Mail text is not GBK encodable");}
        if(bytes.Length>maximum)throw new ProtocolException("Mail text exceeds native byte capacity");return bytes;
    }
    private static void Finish(ref PacketReader r,int length,int alignment,LocalMailBodyForm form)
    {
        if(form==LocalMailBodyForm.NativeFields){r.End();return;}
        if(form!=LocalMailBodyForm.FinalizedPlaintext)throw new ProtocolException("Unknown mail body form");
        int used=length-r.Remaining;
        if(length!=(used+alignment-1)/alignment*alignment || r.Raw(r.Remaining).IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Mail reference plaintext padding is invalid");
        r.End();
    }
}
