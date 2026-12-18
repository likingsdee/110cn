using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    internal static async Task WeiyangMailTcp()
    {
        string folder=Path.Combine(Program.Work,"weiyang-mail-tcp");Directory.CreateDirectory(folder);
        await using var database=await CommerceTestDatabase.CreateAsync();await Seed(database);
        LocalMail original;
        await using(var fixture=await Fixture.Create(folder,database))
        {
            using var socket=await fixture.Open();await Enter(socket);
            Check.Equal(LocalCommerceStatus.MailDelivered,(await Run(fixture.Sessions.Last(),new LocalSystemMailCommand("odd-tcp",WeiyangMailTests.TwoOddDraft(),10))).Result);
            original=fixture.Account.Selected!.Gameplay.Mailbox.Mails.Single();
            await Send(socket,96,[],50);Check.Bytes([1,0,0],(await Expected(socket,1,96,50)).Body);
            var list=await Expected(socket,0,97,50);var reader=new PacketReader(list.Body);
            Check.Equal((byte)2,reader.U8());reader.U8();
            foreach(byte value in new byte[]{unchecked((byte)-30),250})
            {
                reader.I64();reader.I32();reader.Block(30);reader.U32();reader.U32();reader.U8();reader.U32();reader.U16();reader.U8();
                reader.U32();reader.U8();reader.U8();reader.U16();var raw=reader.Raw(153);
                Check.Equal((byte)6,raw[128]);Check.Equal(value,raw[132]);reader.U32();reader.I64();reader.U8();
            }
            var request=new PacketWriter().U32(2).I64(original.Attachments[0].ClaimId).I64(original.Attachments[1].ClaimId).Bytes();
            await Send(socket,95,request,51);Check.Equal((byte)1,(await Expected(socket,1,95,51)).Body[0]);
            var wallet=(await Expected(socket,0,14,51)).Body;
            Check.Equal(156,wallet.Length);
            Check.Bytes(new PacketWriter().U8(0).U16(1).U16(0).U32(0).U32(517).Bytes(),wallet[..13]);
            var inventory=await Expected(socket,0,13,51);AssertWeiyangMailInventory(inventory.Body);
            await Expected(socket,0,97,51);
            var assets=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            foreach(var attachment in original.Attachments)Check.True(LocalItemRules.Same(attachment.Asset,assets.Items.Single(a=>a.InstanceId==attachment.Asset.InstanceId)));
            long revision=assets.Revision;
            await Send(socket,95,request,51);Check.Equal((byte)1,(await Expected(socket,1,95,51)).Body[0]);
            AssertWeiyangMailInventory((await Expected(socket,0,13,51)).Body);await Expected(socket,0,97,51);
            Check.Equal(revision,fixture.Account.Selected!.Revision);
            await Send(socket,95,request,52);Check.Bytes([0,4,0],(await Expected(socket,1,95,52)).Body);
        }
        await using(var reopened=await Fixture.Create(folder,database))
        {
            using var socket=await reopened.Open();await Send(socket,8,[255,255,2],1);await Expected(socket,0,2,1);
            await Send(socket,4,[0,0],10);await Until(socket,0,1378);await Send(socket,143,Convert.FromHexString("002400000001"),11);
            bool found=false;
            for(int n=0;n<20;n++)
            {
                var packet=await Read(socket);
                if(packet.Opcode==13&&packet.Body[0]==47){AssertWeiyangMailInventory(packet.Body);found=true;break;}
            }
            Check.True(found);var assets=await reopened.Store.ReadAssetsAsync(reopened.Account,default);
            foreach(var attachment in original.Attachments)Check.True(LocalItemRules.Same(attachment.Asset,assets.Items.Single(a=>a.InstanceId==attachment.Asset.InstanceId)));
            Check.True(reopened.Account.Selected!.Gameplay.Mailbox.Mails.Single().FullyClaimed);
        }
    }
    private static void AssertWeiyangMailInventory(byte[] body)
    {
        Check.Equal(309,body.Length);Check.Equal((byte)47,body[0]);Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1)));
        foreach(var (index,slot,value) in new[]{(0,0,unchecked((byte)-30)),(1,100,(byte)250)})
        {
            var row=body.AsSpan(3+index*153,153);Check.Equal((ushort)slot,BinaryPrimitives.ReadUInt16LittleEndian(row));
            Check.Equal((byte)6,row[128]);Check.Equal(value,row[132]);Check.Equal((byte)1,row[13]);
        }
    }
}
