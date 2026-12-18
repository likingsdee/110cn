using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

public sealed record LocalMailAttachmentView(long ClaimId,LocalCommerceItemView Item,bool Claimed)
{
    public LocalWeiyangItemRow? Odd {get;init;}
    public Client110ItemExtensionView? Client110Extension {get;init;}
}
public sealed record LocalMailView(long Id,string Sender,string Body,uint Gold,uint Created,IReadOnlyList<LocalMailAttachmentView> Attachments,
    bool Read,bool Saved,bool Deleted,bool GoldClaimed)
{
    public int SenderCharacterId {get;init;}
}

/// <summary>Matched100 mailbox342C370/4FB40F0: U64 message/claim IDs and independent153-byte cores.</summary>
public static class LocalMailPackets
{
    private static readonly Encoding TextEncoding=EncodingForClient();
    private static Encoding EncodingForClient(){Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}
    public static byte[] Open(IReadOnlyList<LocalMailView> mails)=>OpenAccepted(0);
    public static byte[] OpenAccepted(int notLoaded)
    {if(notLoaded<0)throw new ProtocolException("Mailbox overflow is negative");return new PacketWriter(3).U8(1).U16(checked((ushort)Math.Min(short.MaxValue,notLoaded))).Bytes();}
    public static byte[] Alarm(IReadOnlyList<LocalMailView> mails)=>new PacketWriter(2).U16(checked((ushort)mails.Count(m=>!m.Deleted&&!m.Read))).Bytes();
    public static byte[] AlarmCount(int unread)
    {if(unread<0)throw new ProtocolException("Mailbox unread count is negative");return new PacketWriter(2).U16(checked((ushort)Math.Min(short.MaxValue,unread))).Bytes();}
    public static byte[] Mailbox(IReadOnlyList<LocalMailView> all)
    {
        var pages=MailboxPages(all);if(pages.Count!=1)throw new ProtocolException("Mailbox requires multiple continuation packets");return pages[0];
    }
    public static IReadOnlyList<byte[]> MailboxPages(IReadOnlyList<LocalMailView> all,int notLoaded=0)
    {
        if(notLoaded<0)throw new ProtocolException("Mailbox overflow is negative");
        var mails=all.Where(m=>!m.Deleted).OrderByDescending(m=>m.Created).ThenByDescending(m=>m.Id).ToArray();
        if(mails.Length>100 || mails.Any(m=>m.Id<=0 || m.SenderCharacterId<0) || mails.Select(m=>m.Id).Distinct().Count()!=mails.Length)
            throw new ProtocolException("Mailbox letter count or identity invalid");
        var bodies=new List<byte[]>();var group=new List<LocalMailView>();var identities=new HashSet<long>();
        var summaries=new List<(LocalMailView Mail,LocalMailAttachmentView? Attachment,bool Gold)>();
        foreach(var mail in mails)
        {
            int incoming=Math.Max(mail.Attachments.Count(a=>!a.Claimed),!mail.GoldClaimed&&mail.Gold>0?1:0);
            if(incoming>255)throw new ProtocolException("A mailbox letter exceeds the native summary page capacity");
            if(summaries.Count+incoming>255)Flush();
            int added=0;foreach(var attachment in mail.Attachments.Where(a=>!a.Claimed))summaries.Add((mail,attachment,added++==0&&!mail.GoldClaimed));
            if(added==0 && !mail.GoldClaimed && mail.Gold>0)summaries.Add((mail,null,true));
            group.Add(mail);
        }
        if(group.Count>0 || bodies.Count==0)Flush();return bodies;

        void Flush()
        {
            var w=new PacketWriter().U8(checked((byte)summaries.Count)).U8(bodies.Count==0?(byte)0:(byte)1);
            foreach(var (mail,attachment,gold) in summaries)
            {
                long claim=attachment?.ClaimId??mail.Id;if(claim<=0 || !identities.Add(claim))throw new ProtocolException("Mailbox claim identity invalid or duplicated");
                w.I64(claim).I32(mail.SenderCharacterId).Block(Text(mail.Sender,29)).U32(gold?LocalCommercePackets.GoldView(mail.Gold):0);
                var core=attachment is null?new byte[153]:LocalEquipmentSelectionPackets.NativeRow(attachment.Item);
                if(attachment?.Odd is {} odd)
                {
                    if(odd.Raw.IsDefault||odd.Raw.Length!=153||!odd.Raw.AsSpan(0,119).SequenceEqual(core.AsSpan(0,119)))
                        throw new ProtocolException("Mail odd preview differs from its complete native item core");
                    core=odd.Raw.ToArray();
                }
                if(attachment is null)core[93]=255;
                w.U32(attachment?.Item.TemplateId??0).U8(attachment is null?(byte)0:(byte)1).U32(BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(6)))
                    .U16(BinaryPrimitives.ReadUInt16LittleEndian(core.AsSpan(11))).U8(core[10]).U32(BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(14)))
                    .U8(core[18]).U8(core[19]).U16(BinaryPrimitives.ReadUInt16LittleEndian(core.AsSpan(20))).Raw(core).U32(0).I64(mail.Id).U8(0);
            }
            w.U16(checked((ushort)Math.Min(short.MaxValue,notLoaded))).U16(checked((ushort)group.Count));foreach(var mail in group)
                w.I64(mail.Id).I32(mail.SenderCharacterId).Block(Text(mail.Sender,29)).Block(Text(mail.Body,511)).U32(mail.Created).U16(mail.Saved?(ushort)3:mail.Read?(ushort)2:(ushort)1).U8(0);
            bodies.Add(w.Bytes());summaries.Clear();group.Clear();
        }
    }
    private static byte[] Text(string text,int maximum)
    {
        if(text.Contains('\0'))throw new ProtocolException("Mail text contains NUL");
        try
        {
            var writer=new PacketWriter(maximum);int used=0;
            foreach(var rune in text.EnumerateRunes())
            {var bytes=TextEncoding.GetBytes(rune.ToString());if(used+bytes.Length>maximum)break;writer.Raw(bytes);used+=bytes.Length;}
            return writer.Bytes();
        }
        catch(EncoderFallbackException){throw new ProtocolException("Mail text encoding invalid");}
    }
}
