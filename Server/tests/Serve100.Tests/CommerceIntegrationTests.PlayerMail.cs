using MySqlConnector;
using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private sealed class TcpMailPolicy : ILocalPlayerMailPolicy
    {
        public long GoldCarryLimit(byte level)=>10000000;
        public long ItemWeight(uint templateId)=>0;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id)=>id is 10 or 20?new(id,Hash,LocalMailAttachmentRule.Free):null;
    }
    private static async Task SeedPlayerMail(CommerceTestDatabase path,TcpMailPolicy policy)
    {
        await path.InitializeFreshAsync();
        var store=(await path.OpenStoreAsync(policy));await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        foreach(string name in new[]{"MailSender","MailReceiver"})
            using(var write=await store.PrepareCreateAsync(account,name,new Characters().Get(0)!,1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Selected=account.Characters[0],Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        var next=LocalAssetsRules.PlanChange(account,before,[],[new(new Items().Get(10)!,8,new(0,0))],new(Gold:10000));
        using(var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected! with {Level=5},next,default)){write.Commit();account=write.ProposedAccount;}
        using(var write=await store.PrepareSaveAsync(account,account with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))write.Commit();
        Sql(path,"UPDATE local_entry_characters SET town=38,area=0,revision=revision+1");
    }
    private static async Task PlayerMailTcp()
    {
        string folder=Path.Combine(Program.Work,"player-mail-tcp");Directory.CreateDirectory(folder);var policy=new TcpMailPolicy();
        await using var database=await CommerceTestDatabase.CreateAsync();await SeedPlayerMail(database,policy);
        long goldMail,firstClaim,secondClaim;Guid firstUid,secondUid;
        await using(var fixture=await Fixture.Create(folder,database,mailPolicy:policy))
        {
            using var socket=await fixture.Open();await Enter(socket);
            byte[] query=Convert.FromHexString("0C0000004D61696C526563656976657200");
            await Send(socket,324,query,70);
            Check.Bytes(Convert.FromHexString("010C0000004D61696C52656365697665720601000000000000"),(await Expected(socket,1,324,70)).Body);
            var explicitQuery=(byte[])query.Clone();explicitQuery[^1]=6;
            await Send(socket,324,explicitQuery,170);
            Check.Bytes(Convert.FromHexString("010C0000004D61696C52656365697665720601000000000000"),(await Expected(socket,1,324,170)).Body);
            await Send(socket,324,Convert.FromHexString("0A0000004D61696C53656E64657200"),71);Check.Bytes([0,7,0],(await Expected(socket,1,324,71)).Body);
            await Send(socket,324,query.Concat(new byte[1]).ToArray(),72);Check.Bytes([0,2,0],(await Expected(socket,1,324,72)).Body);
            // Independent native-field request literals, without transport/plaintext alignment padding.
            byte[] single=Convert.FromHexString("0C0000004D61696C52656365697665726400000000000000000000000000000500000068656C6C6F0000000006");
            await Send(socket,94,single,73);Check.Bytes([1],(await Expected(socket,1,94,73)).Body);
            var postage=(await Expected(socket,0,14,73)).Body;
            Check.Equal(156,postage.Length);
            Check.Bytes(new PacketWriter().U8(0).U16(1).U16(0).U32(0).U32(9795).Bytes(),postage[..13]);
            var receiver=fixture.Account.Characters.Single(c=>c.Name=="MailReceiver");goldMail=receiver.Gameplay.Mailbox.Mails.Single().MailId;
            long senderRevision=fixture.Account.Selected!.Revision,recipientRevision=receiver.Revision;
            foreach(byte server in new byte[]{5,7,255})
            {
                var wrongQuery=(byte[])query.Clone();wrongQuery[^1]=server;
                await Send(socket,324,wrongQuery,171);Check.Bytes([0,2,0],(await Expected(socket,1,324,171)).Body);
                var wrongServer=(byte[])single.Clone();wrongServer[^1]=server;
                await Send(socket,94,wrongServer,173);Check.Bytes([0,17,0],(await Expected(socket,1,94,173)).Body);
                Check.Equal(senderRevision,fixture.Account.Selected!.Revision);
                Check.Equal(recipientRevision,fixture.Account.Characters.Single(c=>c.Name=="MailReceiver").Revision);
            }
            var defaultServer=(byte[])single.Clone();defaultServer[^1]=0;
            await Send(socket,94,defaultServer,73);Check.Bytes([1],(await Expected(socket,1,94,73)).Body);AssertBag((await Expected(socket,0,13,73)).Body,9795,8);
            Check.Equal(senderRevision,fixture.Account.Selected!.Revision);Check.Equal(recipientRevision,fixture.Account.Characters.Single(c=>c.Name=="MailReceiver").Revision);
            byte[] multi=Convert.FromHexString("0C0000004D61696C526563656976657200000000020003000A000000010000000004000A000000010000000300000074776F0000000006");
            await Send(socket,315,multi,74);Check.Bytes([1],(await Expected(socket,1,315,74)).Body);
            var attachments=(await Expected(socket,0,14,74)).Body;
            Check.Equal(462,attachments.Length);
            Check.Bytes(new PacketWriter().U8(0).U16(3).U16(0).U32(0).U32(7795).Bytes(),attachments[..13]);
            Check.Bytes(new PacketWriter().U16(3).U32(10).U32(4).Bytes(),attachments[156..166]);
            Check.Bytes(new PacketWriter().U16(4).U32(10).U32(2).Bytes(),attachments[309..319]);
            var escrow=fixture.Account.Characters.Single(c=>c.Name=="MailReceiver").Gameplay.Mailbox.Mails.Single(m=>m.Attachments.Length==2);
            firstClaim=escrow.Attachments[0].ClaimId;secondClaim=escrow.Attachments[1].ClaimId;
            firstUid=escrow.Attachments[0].Asset.InstanceId;secondUid=escrow.Attachments[1].Asset.InstanceId;
            Check.True(goldMail>uint.MaxValue && firstClaim>uint.MaxValue && secondClaim>uint.MaxValue);
            Check.True(firstUid!=Guid.Empty && secondUid!=Guid.Empty && firstUid!=secondUid);
        }
        await using(var receiver=await Fixture.Create(folder,database,mailPolicy:policy,townMail:true))
        {
            using var socket=await receiver.Open();await Enter(socket,index:1,townMail:true);Check.Equal("MailReceiver",receiver.Account.Selected!.Name);
            await Send(socket,96,[],75);Check.Bytes([1,0,0],(await Expected(socket,1,96,75)).Body);
            var mail=await Expected(socket,0,97,75);Check.Equal((byte)3,mail.Body[0]);Check.Equal((byte)0,mail.Body[1]);
            Check.True(new[]{goldMail,firstClaim,secondClaim}.Contains(BinaryPrimitives.ReadInt64LittleEndian(mail.Body.AsSpan(2))));
            await Send(socket,95,new Serve100.Protocol.PacketWriter().U32(2).I64(goldMail).I64(firstClaim).Bytes(),76);
            var ack=await Expected(socket,1,95,76);Check.Equal(45,ack.Body.Length);Check.Equal((byte)1,ack.Body[0]);
            var firstDelta=(await Expected(socket,0,14,76)).Body;
            Check.Equal(309,firstDelta.Length);
            Check.Bytes(new PacketWriter().U8(0).U16(2).U16(0).U32(0).U32(100).Bytes(),firstDelta[..13]);
            Check.Bytes(new PacketWriter().U16(65).U32(10).U32(1).Bytes(),firstDelta[156..166]);
            await Expected(socket,0,97,76);Check.Bytes([0,0],(await Expected(socket,0,99,76)).Body);
            var assets=await receiver.Store.ReadAssetsAsync(receiver.Account,default);Check.Equal(firstUid,LocalItemRules.All(assets).Single().InstanceId);
            await Send(socket,95,new Serve100.Protocol.PacketWriter().U32(1).I64(secondClaim).Bytes(),77);await Expected(socket,1,95,77);
            var secondDelta=(await Expected(socket,0,14,77)).Body;
            Check.Equal(156,secondDelta.Length);
            Check.Bytes(new PacketWriter().U8(0).U16(1).U16(65).U32(10).U32(2).Bytes(),secondDelta[..13]);
            await Expected(socket,0,97,77);
            assets=await receiver.Store.ReadAssetsAsync(receiver.Account,default);Check.Equal(firstUid,LocalItemRules.All(assets).Single().InstanceId);
            Check.True(receiver.Account.Selected!.Gameplay.Mailbox.Mails.All(m=>m.FullyClaimed));
            await Send(socket,95,new Serve100.Protocol.PacketWriter().U32(1).I64(firstClaim).Bytes(),78);Check.Bytes([0,4,0],(await Expected(socket,1,95,78)).Body);
        }
    }
}
