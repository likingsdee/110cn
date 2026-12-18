using System.Buffers.Binary;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceTests
{
    // SYNTHETIC little-endian vectors, derived from the matched native sender grammar.
    // These literals are independent of production PacketWriter and the new parsers.
    private static void PlayerMailWire()
    {
        byte[] query=Convert.FromHexString("04000000B2E2CAD400");
        var recipient=LocalPlayerMailPackets.ReadRecipient(query,LocalMailBodyForm.NativeFields);
        Check.Equal("测试",recipient.Name);Check.Equal((byte)0,recipient.RecipientServer);
        var selectedServer=(byte[])query.Clone();selectedServer[^1]=6;
        Check.Equal((byte)6,LocalPlayerMailPackets.ReadRecipient(selectedServer,LocalMailBodyForm.NativeFields).RecipientServer);
        Check.Bytes(Convert.FromHexString("0104000000B2E2CAD40637000001000000"),LocalPlayerMailPackets.RecipientAccepted("测试",6,55,0,1));
        byte[] padded=new byte[16];query.CopyTo(padded,0);
        Check.Equal("测试",LocalPlayerMailPackets.ReadRecipient(padded,LocalMailBodyForm.FinalizedPlaintext).Name);
        Check.Throws<ProtocolException>(()=>LocalPlayerMailPackets.ReadRecipient(padded,LocalMailBodyForm.NativeFields));
        Check.Throws<ProtocolException>(()=>LocalPlayerMailPackets.ReadRecipient(query,LocalMailBodyForm.FinalizedPlaintext));
        padded[^1]=1;Check.Throws<ProtocolException>(()=>LocalPlayerMailPackets.ReadRecipient(padded,LocalMailBodyForm.FinalizedPlaintext));
        foreach(string hex in new[]{"010000008100","010000000000","14000000000000000000000000000000000000000000000000"})
            Check.Throws<ProtocolException>(()=>LocalPlayerMailPackets.ReadRecipient(Convert.FromHexString(hex),LocalMailBodyForm.NativeFields));

        byte[] send=Convert.FromHexString("04000000B2E2CAD464000000000000000000000000000004000000C4E3BAC30000000000");
        var mail=LocalPlayerMailPackets.ReadSend(94,send,LocalMailBodyForm.NativeFields);
        Check.Equal("测试",mail.Recipient);Check.Equal(100u,mail.Gold);Check.Equal("你好",mail.Body);Check.Equal(0,mail.Attachments.Length);
        Check.Equal((byte)0,mail.RecipientServer);
        var selectedSend=(byte[])send.Clone();selectedSend[^1]=6;
        Check.Equal((byte)6,LocalPlayerMailPackets.ReadSend(94,selectedSend,LocalMailBodyForm.NativeFields).RecipientServer);
        LocalPlayerMailPackets.ReadSend(94,send,LocalMailBodyForm.FinalizedPlaintext);
        Check.Throws<ProtocolException>(()=>LocalPlayerMailPackets.ReadSend(94,send[..^1],LocalMailBodyForm.NativeFields));
        Check.Throws<ProtocolException>(()=>LocalPlayerMailPackets.ReadSend(94,send.Concat(new byte[4]).ToArray(),LocalMailBodyForm.FinalizedPlaintext));
        byte[] multi=Convert.FromHexString("01000000610000000002000900D16B000001000000000A006400000002000000000000000000000000");
        var many=LocalPlayerMailPackets.ReadSend(315,multi,LocalMailBodyForm.NativeFields);
        Check.Equal(2,many.Attachments.Length);Check.Equal(new LocalPlayerMailAttachmentRequest(0,9,27601,1),many.Attachments[0]);
        Check.Equal(new LocalPlayerMailAttachmentRequest(0,10,100,2),many.Attachments[1]);
        byte[] duplicate=(byte[])multi.Clone();duplicate[22]=9;Check.Throws<ProtocolException>(()=>LocalPlayerMailPackets.ReadSend(315,duplicate,LocalMailBodyForm.NativeFields));
        byte[] excessive=(byte[])multi.Clone();excessive[9]=11;Check.Throws<ProtocolException>(()=>LocalPlayerMailPackets.ReadSend(315,excessive,LocalMailBodyForm.NativeFields));
        byte[] signed=(byte[])send.Clone();signed[11]=128;Check.Throws<ProtocolException>(()=>LocalPlayerMailPackets.ReadSend(94,signed,LocalMailBodyForm.NativeFields));
        Check.Bytes([1],LocalPlayerMailPackets.Accepted());
        Check.Throws<ProtocolException>(()=>LocalPlayerMailPackets.ReadSend(314,send,LocalMailBodyForm.NativeFields));
    }
    private static void MailboxWire()
    {
        const long id=0x123456789ABCDE01;
        var text=new LocalMailView(id,"s","t",0,10,[],false,false,false,false);
        byte[] body=LocalMailPackets.Mailbox([text]);
        Check.Bytes(Convert.FromHexString("00000000010001DEBC9A7856341200000000010000007301000000740A000000010000"),body);
        Check.Bytes([1,7,0],LocalMailPackets.OpenAccepted(7));Check.Bytes([1,255,127],LocalMailPackets.OpenAccepted(int.MaxValue));
        Check.Bytes([9,0],LocalMailPackets.AlarmCount(9));
        foreach(ushort expansion in new ushort[]{0,8,16,24})
        {
            byte[] bag=LocalAssetsPackets.OrdinaryBag(100,0,[new(64,10,1,0,new byte[119])],expansion);
            Check.Equal(expansion,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(1)));
            Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3)));
            Check.Equal((ushort)64,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(311)));
        }
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBag(100,0,[],4));
        byte[] raw=new byte[119];raw[10]=7;raw[13]=1;
        var attachments=Enumerable.Range(1,254).Select(n=>new LocalMailAttachmentView(id+n,new(65,10,1,0,raw),false)).ToArray();
        var pages=LocalMailPackets.MailboxPages([text with {Attachments=attachments},text with {Id=id+500,Created=9,Attachments=[new(id+501,new(66,10,2,0,raw),false),new(id+502,new(67,10,3,0,raw),false)]}],4);
        Check.Equal(2,pages.Count);Check.Equal((byte)254,pages[0][0]);Check.Equal((byte)0,pages[0][1]);Check.Equal((byte)2,pages[1][0]);Check.Equal((byte)1,pages[1][1]);
        var reader=new PacketReader(pages[0]);reader.U8();reader.U8();Check.Equal(id+1,reader.I64());reader.U32();reader.Block(30);
        reader.U32();reader.U32();reader.U8();reader.U32();reader.U16();Check.Equal((byte)7,reader.U8());
        reader.U32();reader.U8();reader.U8();reader.U16();var preview=reader.Raw(153);Check.Equal((byte)7,preview[10]);Check.Equal((byte)1,preview[13]);
        reader.U32();Check.Equal(id,reader.I64());reader.U8();
        Check.Throws<ProtocolException>(()=>LocalMailPackets.Mailbox([text with {Attachments=attachments},text with {Id=id+500,Attachments=[new(id+501,new(66,10,2,0,raw),false),new(id+502,new(67,10,3,0,raw),false)]}]));
        byte[] gold=LocalMailPackets.Mailbox([text with {Gold=100}]);Check.Equal((byte)1,gold[0]);Check.Equal(id,BinaryPrimitives.ReadInt64LittleEndian(gold.AsSpan(2)));
        var finished=text with {Gold=100,GoldClaimed=true,Attachments=[new(id+1,new(65,10,1,0,raw),true)]};Check.Equal((byte)0,LocalMailPackets.Mailbox([finished])[0]);
        // Stored legacy text is retained; the native fixed-size read buffers receive complete encoded characters.
        byte[] longText=LocalMailPackets.Mailbox([text with {Sender=new string('测',15),Body=new string('你',256)}]);
        var letter=new PacketReader(longText);letter.Raw(6);letter.I64();letter.U32();Check.Equal(28,letter.Block(30).Length);Check.Equal(510,letter.Block(512).Length);
    }
}
