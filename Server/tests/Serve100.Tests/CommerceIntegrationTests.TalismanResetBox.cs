using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static async Task TalismanResetBoxRepeatTcp()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var resources=new LocalPvfGiftBoxCatalog(provider);resources.Prepare([10321218]);
        var gift=resources.Get(10321218)??throw new Exception(resources.UnavailableReasons.GetValueOrDefault(10321218u));
        Check.True(gift.RandomUse);Check.Equal((ushort)160,gift.RequestOpcode);
        var reward=gift.RandomPools.Single().Entries.Single().Reward;
        Check.Equal(10317421u,reward.TemplateId);Check.Equal(1u,reward.Count);
        var templates=new LocalPvfItemTemplates(provider);templates.RegisterGiftTemplates(resources.Templates.Values);
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        string folder=Path.Combine(Program.Work,"talisman-reset-box-repeat");Directory.CreateDirectory(folder);
        await using var fixture=await Fixture.Create(folder,path,commerce:new ContractGiftCatalog(gift),items:templates,acquisitionProjection:true);
        LocalAssetsSnapshot committed;
        using(var socket=await fixture.Open())
        {
            await Enter(socket);var owner=fixture.Sessions.Last();
            await Send(socket,64,CommerceTests.CashCartBody(900001,900001,900001),1840);
            for(int index=0;index<3;index++)await Expected(socket,1,64,1840);
            await Expected(socket,0,53,1840);await Expected(socket,0,413,1840);await Expected(socket,0,14,1840);
            var source=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single();Check.Equal(3u,source.Count);
            byte[] body=new byte[6];BinaryPrimitives.WriteUInt16LittleEndian(body,source.Slot);body[2]=1;
            string facts=CashCartFacts(path);
            Sql(path,"CREATE TRIGGER reject_reset_box BEFORE INSERT ON local_item_assets FOR EACH ROW BEGIN IF json_extract(CONVERT(NEW.template_json USING utf8mb4),'$.TemplateId')=10317421 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='reset box rollback'; END IF; END");
            await Send(socket,160,body,1841);await GiftRefused(socket,160,1841,"礼盒开启结果保存失败，请稍后重试。");
            await CashCartBarrier(socket,1842);Check.Equal(facts,CashCartFacts(path));
            Sql(path,"DROP TRIGGER reject_reset_box");
            byte[] finalAck=[];
            for(int index=0;index<3;index++)
            {
                ushort sequence=(ushort)(1843+index*3);
                await Send(socket,160,body,sequence);var ack=(await Expected(socket,1,160,sequence)).Body;
                Check.Equal(28,ack.Length);Check.Equal((byte)1,ack[0]);
                Check.Equal(10321218u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(2)));
                Check.Equal(source.Slot,BinaryPrimitives.ReadUInt16LittleEndian(ack.AsSpan(6)));
                Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(8)));
                Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(12)));
                Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(ack.AsSpan(16)));
                Check.Equal(10317421u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(18)));
                Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(22)));
                var delta=(await Expected(socket,0,14,sequence)).Body;
                Check.Equal((byte)0,delta[0]);int rows=BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(1));
                Check.Equal(3+153*rows,delta.Length);
                var updates=Enumerable.Range(0,rows).Select(row=>3+row*153)
                    .ToDictionary(offset=>BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(offset)),
                        offset=>(Id:BinaryPrimitives.ReadUInt32LittleEndian(delta.AsSpan(offset+2)),Count:BinaryPrimitives.ReadUInt32LittleEndian(delta.AsSpan(offset+6))));
                Check.Equal(index==2?uint.MaxValue:10321218u,updates[source.Slot].Id);
                if(index<2)Check.Equal((uint)(2-index),updates[source.Slot].Count);
                Check.Equal((uint)(index+1),updates.Values.Single(row=>row.Id==10317421).Count);
                await CashCartBarrier(socket,(ushort)(sequence+1));
                var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
                Check.Equal(2-index,saved.Items.Where(r=>r.Template.TemplateId==10321218).Sum(r=>(int)r.Count));
                Check.Equal(index+1,saved.Items.Where(r=>r.Template.TemplateId==10317421).Sum(r=>(int)r.Count));
                finalAck=ack;
                // Closing the native result window is local UI work; the next request
                // carries a new sequence. No invented close opcode is sent by this fixture.
            }
            // Keep the three active requests adjacent: a replay emits N13 and
            // would reset native inventory objects, hiding an N14-only defect.
            facts=CashCartFacts(path);
            await Send(socket,160,body,1849);Check.Bytes(finalAck,(await Expected(socket,1,160,1849)).Body);
            await Expected(socket,0,13,1849);await CashCartBarrier(socket,1851);
            Check.Equal(facts,CashCartFacts(path));
            committed=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        }
        using var reconnect=await fixture.Open();await Enter(reconnect);
        Check.True(LocalItemRules.SameAssets(committed,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
    }
}

