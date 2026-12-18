using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    internal static IEnumerable<(string,Func<Task>)> EquipmentCraftCases()
    {
        yield return("Ozma exchange mode5 real MySQL TCP1561 rollback exact mode tails replay costs and cold read",OzmaSoulExchangeTcp);
        yield return("Soul exchange real MySQL TCP1561 rollback exact projection replay and cold read",SoulExchangeTcp);
        yield return("Equipment texture real TCP1538 rollback rejection replay and cold read retain one UID",EquipmentTextureTcp);
        yield return("Equipment texture portable real TCP1538 voucher rollback replay and cold read",()=>EquipmentTextureTcp(true));
        yield return ("Title enchant real TCP272 projects state before ACK mutually replaces cards replays once and cold reads",EquipmentTitleEnchantTcp);
        yield return ("Equipment crafting real TCP reinforce amplify ACK absolute projections replay and SQL rejection preserve the connection",EquipmentUpgradeTcp);
        yield return ("Equipment crafting real TCP forge and bead use their distinct projection order and retain complete native fields",EquipmentForgeBeadTcp);
        yield return ("Protected amplification TCP80 resets equipment and projects the ticket once without native notice 35068",ProtectedAmplificationTcp);
        yield return ("Equipment crafting real TCP downgrade destruction returns and immediate replay preserve committed costs and identities",EquipmentFailureTcp);
        yield return ("Equipment crafting serial owner replay reuses one random draw and expires after a new click or owner retirement",EquipmentOwnerReplay);
        yield return ("Equipment crafting TCP upgrade delta clears exhausted material stacks and updates only the worn target",EquipmentUpgradeDeltaEdges);
    }
    private static LocalItemAsset CraftItem(LocalAssetsSnapshot assets,uint id)=>LocalItemRules.All(assets).Single(x=>x.Template.TemplateId==id);
    private static async Task<string> CraftSeed(CommerceTestDatabase database,string suffix,bool amplified=false,byte reinforcement=0,uint protectionCount=0,uint sacredProtectionCount=0)
    {
        string folder=Path.Combine(Program.Work,"craft-tcp-"+suffix+"-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await Seed(database);
        Sql(database,"UPDATE local_entry_characters SET gameplay_json=json_set(CONVERT(gameplay_json USING utf8mb4),'$.Initialized',CAST('true' AS JSON),'$.Progression.Hp',100,'$.Progression.Mp',80),revision=revision+1");
        var store=(await database.OpenStoreAsync());LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Selected=account.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default))
        {select.Commit();account=select.Proposed;}
        var templates=new EquipmentCraftTests.Templates();var before=await store.ReadAssetsAsync(account,default);
        var grants=new[]{new LocalAssetGrant(templates.Get(EquipmentCraftTests.Weapon)!,1,new(123456,45)),
            new LocalAssetGrant(templates.Get(EquipmentCraftTests.Armor)!,1,new(987654,50)),
            new LocalAssetGrant(templates.Get(EquipmentCraftTests.Material)!,20,new(0,0)),
            new LocalAssetGrant(templates.Get(EquipmentCraftTests.Bead)!,3,new(0,0))};
        if(protectionCount>0)
            grants=[..grants,new LocalAssetGrant(templates.Get(EquipmentCraftTests.AmplifyProtect)!,protectionCount,new(0,0))];
        if(sacredProtectionCount>0)
            grants=[..grants,new LocalAssetGrant(templates.Get(EquipmentCraftTests.SacredAmplifyProtect)!,sacredProtectionCount,new(0,0))];
        var next=LocalAssetMutations.PlanChange(account,before,[],grants.ToImmutableArray(),new(Gold:9500));LocalAssetsSnapshot saved;
        using(var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default))
        {write.Commit();account=write.ProposedAccount;saved=write.ProposedAssets;}
        using(var exit=await store.PrepareSaveAsync(account,account with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
        if(amplified || reinforcement!=0)
        {
            // Independent, offline synthetic fixture data models an already infected/upgraded saved item.
            var original=CraftItem(saved,EquipmentCraftTests.Weapon);
            var changed=LocalEquipmentCraftRules.WithAttributes(original,original.Attributes with
                {AmplificationType=amplified?(byte)1:(byte)0,AmplificationValue=amplified?(ushort)12:(ushort)0,Reinforcement=reinforcement});
            using var db=Open(database);using var sql=db.CreateCommand();
            sql.CommandText="UPDATE local_weapon_assets SET attributes_json=@attributes,raw119=@raw WHERE template_id=@id; UPDATE local_entry_characters SET revision=revision+1";
            sql.Parameters.Add("@attributes",MySqlDbType.LongBlob).Value=JsonSerializer.SerializeToUtf8Bytes(changed.Attributes);sql.Parameters.Add("@raw",MySqlDbType.VarBinary,119).Value=changed.Raw119.ToArray();
            sql.Parameters.AddWithValue("@id",(long)EquipmentCraftTests.Weapon);Check.Equal(2,sql.ExecuteNonQuery());
        }
        return folder;
    }
    private static byte[] UpgradeRequest(LocalAssetsSnapshot assets,byte method,short? material=null,short protection=-1)
    {
        var target=CraftItem(assets,EquipmentCraftTests.Weapon);
        return new PacketWriter().U8(method).U8(target.Location).U16(target.Slot).U32(target.Template.TemplateId)
            .U16(unchecked((ushort)(material??checked((short)CraftItem(assets,EquipmentCraftTests.Material).Slot))))
            .U16(unchecked((ushort)protection)).U32(0).U16(1).U16(65535).Bytes();
    }
    private static byte[] UpgradeAck(byte method,ushort material,uint remaining,byte previous,byte result,byte level,ushort slot,LocalItemAsset? reward=null)
    {
        var w=new PacketWriter().U8(1).U8(method).U16(material).U32(remaining).U16(65535).U8(0)
            .U8(previous).U8(result).U8(level).U8(0).U16(slot).U16(65535);
        if(result==3)
        {w.U8(reward is null?(byte)0:(byte)1);if(reward is not null)w.U16(reward.Slot).U32(reward.Template.TemplateId).U32(reward.Count);}
        return w.U16(65535).U32(0).U8(0).U8(0).Bytes();
    }
    private static byte[] CraftBagRow(byte[] body,uint id)
    {
        Check.Equal((byte)0,body[0]);int count=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3));Check.Equal(5+153*count,body.Length);
        return Enumerable.Range(0,count).Select(i=>body.AsSpan(5+153*i,119).ToArray()).Single(row=>BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(2))==id);
    }
    private static async Task<byte[]> CraftProjection(Socket socket,ushort sequence)
    {
        var bag=(await Expected(socket,0,13,sequence)).Body;
        var worn=(await Expected(socket,0,14,sequence)).Body;Check.Equal((byte)3,worn[0]);
        Check.Equal(3+153*(LocalItemRules.OrdinaryWearSlots.Length+1),worn.Length);await Expected(socket,0,2,sequence);return bag;
    }
    private static byte[] CraftDeltaRow(byte[] body,uint id)
    {
        Check.Equal((byte)0,body[0]);int count=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1));Check.Equal(3+153*count,body.Length);
        return Enumerable.Range(0,count).Select(i=>body.AsSpan(3+153*i,119).ToArray()).Single(row=>BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(2))==id);
    }
    private static async Task<byte[]> CraftUpgradeProjection(Socket socket,ushort sequence)=>(await Expected(socket,0,14,sequence)).Body;
    private static async Task EquipmentUpgradeTcp()
    {
        foreach(byte method in new byte[]{0,1})
        {
            await using var database=await CommerceTestDatabase.CreateAsync();string folder=await CraftSeed(database,"upgrade-"+method,amplified:method==1);
            var catalog=new EquipmentCraftTests.Catalog(38);catalog.Cost=catalog.Cost with {FailureWeight=0};
            await using var fixture=await Fixture.Create(folder,database,items:new EquipmentCraftTests.Templates(),craft:catalog);
            using var socket=await fixture.Open();await Enter(socket);var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            var target=CraftItem(before,EquipmentCraftTests.Weapon);var material=CraftItem(before,EquipmentCraftTests.Material);byte[] request=UpgradeRequest(before,method);
            if(method==0)
            {
                Sql(database,"CREATE TRIGGER reject_craft_tcp BEFORE UPDATE ON local_weapon_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='craft TCP rollback'");
                await Send(socket,80,request,1800);Check.Bytes([0,19,0],(await Expected(socket,1,80,1800)).Body);
                Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
                Sql(database,"DROP TRIGGER reject_craft_tcp");
            }
            await Send(socket,80,request,1801);byte[] ack=(await Expected(socket,1,80,1801)).Body;
            Check.Bytes(UpgradeAck(method,material.Slot,18,0,0,1,target.Slot),ack);
            byte[] bag=await CraftUpgradeProjection(socket,1801);Check.Equal(9900U,BinaryPrimitives.ReadUInt32LittleEndian(CraftDeltaRow(bag,0).AsSpan(6)));
            Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(1))); // Wallet, material, selected weapon; no unrelated shoes.
            byte[] row=CraftDeltaRow(bag,EquipmentCraftTests.Weapon);Check.Equal((byte)1,row[10]);Check.Equal((byte)(method==1?1:0),row[19]);
            var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(target.InstanceId,CraftItem(saved,EquipmentCraftTests.Weapon).InstanceId);
            int quotes=catalog.QuoteCalls;long revision=saved.Revision;
            await Send(socket,80,request,1801);Check.Bytes(ack,(await Expected(socket,1,80,1801)).Body);Check.Bytes(bag,await CraftUpgradeProjection(socket,1801));
            Check.Equal(quotes,catalog.QuoteCalls);Check.Equal(revision,fixture.Account.Selected!.Revision);
            await Send(socket,80,request[..^1],1802);Check.Bytes([0,19,0],(await Expected(socket,1,80,1802)).Body);
            await Send(socket,80,UpgradeRequest(saved,method,checked((short)CraftItem(saved,EquipmentCraftTests.Bead).Slot)),1803);
            Check.Bytes([0,19,0],(await Expected(socket,1,80,1803)).Body);await CashCartBarrier(socket,1804);
            Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            await Send(socket,80,UpgradeRequest(saved,method),1805);
            Check.Bytes(UpgradeAck(method,material.Slot,16,1,0,2,target.Slot),(await Expected(socket,1,80,1805)).Body);
            var second=await CraftUpgradeProjection(socket,1805);Check.Equal((byte)2,CraftDeltaRow(second,EquipmentCraftTests.Weapon)[10]);
            var twice=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(target.InstanceId,CraftItem(twice,EquipmentCraftTests.Weapon).InstanceId);
            Check.Equal((byte)0,CraftItem(twice,EquipmentCraftTests.Armor).Attributes.Reinforcement);
            Check.Equal(9800L,twice.Gold);await CashCartBarrier(socket,1806);
        }
    }
    private static async Task EquipmentForgeBeadTcp()
    {
        await using var database=await CommerceTestDatabase.CreateAsync();string folder=await CraftSeed(database,"forge-bead");var catalog=new EquipmentCraftTests.Catalog(38);catalog.Cost=catalog.Cost with {FailureWeight=0};
        await using var fixture=await Fixture.Create(folder,database,items:new EquipmentCraftTests.Templates(),craft:catalog);
        using var socket=await fixture.Open();await Enter(socket);var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        var target=CraftItem(before,EquipmentCraftTests.Weapon);var material=CraftItem(before,EquipmentCraftTests.Material);var bead=CraftItem(before,EquipmentCraftTests.Bead);
        byte[] forge=new PacketWriter().U8(0).U16(target.Slot).U32(target.Template.TemplateId).U16(material.Slot).U32(0).U8(0).Bytes();
        await Send(socket,430,forge,1810);byte[] forgeAck=(await Expected(socket,1,430,1810)).Body;
        Check.Bytes(new PacketWriter().U8(1).U16(material.Slot).U32(18).U8(0).U8(0).U8(1).U8(0).U16(target.Slot).Bytes(),forgeAck);
        var forgeBag=await CraftUpgradeProjection(socket,1810);Check.Equal((byte)1,CraftDeltaRow(forgeBag,EquipmentCraftTests.Weapon)[87]);int quotes=catalog.QuoteCalls;
        await Send(socket,430,forge,1810);Check.Bytes(forgeAck,(await Expected(socket,1,430,1810)).Body);Check.Bytes(forgeBag,await CraftUpgradeProjection(socket,1810));Check.Equal(quotes,catalog.QuoteCalls);
        await Send(socket,430,forge,1815);
        Check.Bytes(new PacketWriter().U8(1).U16(material.Slot).U32(16).U8(1).U8(0).U8(2).U8(0).U16(target.Slot).Bytes(),(await Expected(socket,1,430,1815)).Body);
        Check.Equal((byte)2,CraftDeltaRow(await CraftUpgradeProjection(socket,1815),EquipmentCraftTests.Weapon)[87]);
        byte[] enchant=new PacketWriter().U8(0).U16(bead.Slot).U8(0).U16(target.Slot).I32(0).Bytes();
        await Send(socket,272,enchant,1811);byte[] bag=await CraftProjection(socket,1811);
        Check.Bytes(new PacketWriter().U8(1).U8(0).U16(target.Slot).Bytes(),(await Expected(socket,1,272,1811)).Body);
        var row=CraftBagRow(bag,EquipmentCraftTests.Weapon);Check.Equal(EquipmentCraftTests.Card,BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(14)));
        Check.Equal((byte)0,row[18]);Check.Equal((byte)2,row[87]);Check.Equal(2U,BinaryPrimitives.ReadUInt32LittleEndian(CraftBagRow(bag,EquipmentCraftTests.Bead).AsSpan(6)));
        Check.Equal(9800U,BinaryPrimitives.ReadUInt32LittleEndian(CraftBagRow(bag,0).AsSpan(6)));var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        await Send(socket,272,enchant,1811);Check.Bytes(bag,await CraftProjection(socket,1811));await Expected(socket,1,272,1811);
        Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        await Send(socket,272,enchant[..^1],1812);Check.Bytes([0,19,0],(await Expected(socket,1,272,1812)).Body);
        await Send(socket,272,new PacketWriter().U8(0).U16(bead.Slot).U8(0).U16(target.Slot).I32(1).Bytes(),1813);
        Check.Bytes([0,19,0],(await Expected(socket,1,272,1813)).Body);await CashCartBarrier(socket,1814);
        Check.Equal(target.InstanceId,CraftItem(await fixture.Store.ReadAssetsAsync(fixture.Account,default),EquipmentCraftTests.Weapon).InstanceId);
    }
    private static async Task ProtectedAmplificationTcp()
    {
        const uint ticket=EquipmentCraftTests.AmplifyProtect;
        var templates=new EquipmentCraftTests.Templates();
        var catalog=new EquipmentCraftTests.Catalog(38)
        {
            ProtectionTickets=ImmutableDictionary<uint,LocalEquipmentProtectionDefinition>.Empty
                .Add(ticket,new(ticket,LocalEquipmentCraftMethod.Amplify,0,31,templates.Get(ticket)!.ResourceHash))
        };
        catalog.Cost=catalog.Cost with {FailureWeight=100000,PenaltyType=3};
        await using var database=await CommerceTestDatabase.CreateAsync();
        string folder=await CraftSeed(database,"protected-amplify",amplified:true,reinforcement:12,protectionCount:7);
        await using var fixture=await Fixture.Create(folder,database,items:templates,craft:catalog);
        using var socket=await fixture.Open();
        await Enter(socket);
        var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        var target=CraftItem(before,EquipmentCraftTests.Weapon);
        var material=CraftItem(before,EquipmentCraftTests.Material);
        var request=UpgradeRequest(before,1);
        await Send(socket,80,request,1825);
        var ack=(await Expected(socket,1,80,1825)).Body;
        byte[] expected=UpgradeAck(1,material.Slot,18,12,2,0,target.Slot);
        BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(19),CraftItem(before,ticket).Slot);
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(21),6);
        Check.Bytes(expected,ack);
        var bag=await CraftUpgradeProjection(socket,1825);
        Check.Equal(6u,BinaryPrimitives.ReadUInt32LittleEndian(CraftDeltaRow(bag,ticket).AsSpan(6)));
        Check.Equal((byte)0,CraftDeltaRow(bag,EquipmentCraftTests.Weapon)[10]);
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        Check.Equal(target.InstanceId,CraftItem(saved,EquipmentCraftTests.Weapon).InstanceId);
        Check.Equal(6u,CraftItem(saved,ticket).Count);
        await Send(socket,80,request,1825);
        Check.Bytes(ack,(await Expected(socket,1,80,1825)).Body);
        Check.Bytes(bag,await CraftUpgradeProjection(socket,1825));
        Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));

        // Sacred amplify protection ticket (10007370) coexisting with ordinary ticket:
        // prioritizes sacred ticket even when client supplies ordinary slot, preserves +12 (ResultCode=1), and replays identically.
        const uint sacred=EquipmentCraftTests.SacredAmplifyProtect;
        var sacredCatalog=new EquipmentCraftTests.Catalog(38)
        {
            ProtectionTickets=catalog.ProtectionTickets.Add(sacred,
                new(sacred,LocalEquipmentCraftMethod.Amplify,0,31,templates.Get(sacred)!.ResourceHash){PreserveLevelOnFailure=true})
        };
        sacredCatalog.Cost=sacredCatalog.Cost with {FailureWeight=100000,PenaltyType=3};
        await using var sacredDb=await CommerceTestDatabase.CreateAsync();
        string sacredFolder=await CraftSeed(sacredDb,"sacred-protected-amplify",amplified:true,reinforcement:12,protectionCount:5,sacredProtectionCount:2);
        await using var sacredFixture=await Fixture.Create(sacredFolder,sacredDb,items:templates,craft:sacredCatalog);
        using var sacredSocket=await sacredFixture.Open();
        await Enter(sacredSocket);
        var sacredBefore=await sacredFixture.Store.ReadAssetsAsync(sacredFixture.Account,default);
        var sacredTarget=CraftItem(sacredBefore,EquipmentCraftTests.Weapon);
        var sacredMaterial=CraftItem(sacredBefore,EquipmentCraftTests.Material);
        var ordinaryRow=CraftItem(sacredBefore,ticket);
        var sacredRow=CraftItem(sacredBefore,sacred);
        var sacredReq=UpgradeRequest(sacredBefore,1,protection:checked((short)ordinaryRow.Slot));
        await Send(sacredSocket,80,sacredReq,1826);
        var sacredAck=(await Expected(sacredSocket,1,80,1826)).Body;
        byte[] expectedSacred=UpgradeAck(1,sacredMaterial.Slot,18,12,1,12,sacredTarget.Slot);
        BinaryPrimitives.WriteUInt16LittleEndian(expectedSacred.AsSpan(19),sacredRow.Slot);
        BinaryPrimitives.WriteUInt32LittleEndian(expectedSacred.AsSpan(21),1);
        Check.Bytes(expectedSacred,sacredAck);
        var sacredBag=await CraftUpgradeProjection(sacredSocket,1826);
        Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(CraftDeltaRow(sacredBag,sacred).AsSpan(6)));
        var sacredSaved=await sacredFixture.Store.ReadAssetsAsync(sacredFixture.Account,default);
        Check.Equal(sacredTarget.InstanceId,CraftItem(sacredSaved,EquipmentCraftTests.Weapon).InstanceId);
        Check.Equal((byte)12,CraftItem(sacredSaved,EquipmentCraftTests.Weapon).Attributes.Reinforcement);
        Check.Equal((byte)1,CraftItem(sacredSaved,EquipmentCraftTests.Weapon).Attributes.AmplificationType);
        Check.Equal(5u,CraftItem(sacredSaved,ticket).Count);
        Check.Equal(1u,CraftItem(sacredSaved,sacred).Count);
        await Send(sacredSocket,80,sacredReq,1826);
        Check.Bytes(sacredAck,(await Expected(sacredSocket,1,80,1826)).Body);
        Check.Bytes(sacredBag,await CraftUpgradeProjection(sacredSocket,1826));
        Check.True(LocalItemRules.SameAssets(sacredSaved,await sacredFixture.Store.ReadAssetsAsync(sacredFixture.Account,default)));
    }
    private static async Task EquipmentFailureTcp()
    {
        await using var database=await CommerceTestDatabase.CreateAsync();string folder=await CraftSeed(database,"penalties",reinforcement:3);var catalog=new EquipmentCraftTests.Catalog(38);
        catalog.Cost=catalog.Cost with {FailureWeight=100000,PenaltyType=2,PenaltyLoss=2};
        await using var fixture=await Fixture.Create(folder,database,items:new EquipmentCraftTests.Templates(),craft:catalog);
        using var socket=await fixture.Open();await Enter(socket);var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        var target=CraftItem(before,EquipmentCraftTests.Weapon);var material=CraftItem(before,EquipmentCraftTests.Material);byte[] request=UpgradeRequest(before,0);
        await Send(socket,80,request,1820);Check.Bytes(UpgradeAck(0,material.Slot,18,3,2,1,target.Slot),(await Expected(socket,1,80,1820)).Body);
        Check.Equal((byte)1,CraftDeltaRow(await CraftUpgradeProjection(socket,1820),EquipmentCraftTests.Weapon)[10]);
        catalog.Cost=catalog.Cost with {PenaltyType=3,DestroyRewards=ImmutableDictionary<uint,uint>.Empty.Add(EquipmentCraftTests.Reward,7)};
        await Send(socket,80,request,1821);var ack=await Expected(socket,1,80,1821);var bag=await CraftUpgradeProjection(socket,1821);
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var reward=CraftItem(saved,EquipmentCraftTests.Reward);
        Check.Bytes(UpgradeAck(0,material.Slot,16,1,3,0,target.Slot,reward),ack.Body);
        Check.True(LocalItemRules.All(saved).All(x=>x.InstanceId!=target.InstanceId));Check.Equal(7U,reward.Count);
        Check.Equal(9800U,BinaryPrimitives.ReadUInt32LittleEndian(CraftDeltaRow(bag,0).AsSpan(6)));
        Check.Equal(target.Slot,BinaryPrimitives.ReadUInt16LittleEndian(CraftDeltaRow(bag,uint.MaxValue)));
        int quotes=catalog.QuoteCalls;await Send(socket,80,request,1821);Check.Bytes(ack.Body,(await Expected(socket,1,80,1821)).Body);
        Check.Bytes(bag,await CraftUpgradeProjection(socket,1821));Check.Equal(quotes,catalog.QuoteCalls);
        Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));await CashCartBarrier(socket,1822);
    }
    private static async Task EquipmentUpgradeDeltaEdges()
    {
        await using var database=await CommerceTestDatabase.CreateAsync();string split=await CraftSeed(database,"split-materials");
        // Fully offline synthetic split, before the fixture acquires its first owner.
        using(var db=Open(database))using(var tx=db.BeginTransaction())using(var splitRow=db.CreateCommand())
        {
            var uid=Guid.NewGuid();splitRow.Transaction=tx;
            splitRow.CommandText="""
                INSERT INTO local_asset_uid_registry(uid) VALUES (@uid);
                UPDATE local_item_assets SET count=1
                  WHERE json_extract(CONVERT(template_json USING utf8mb4),'$.TemplateId')=@material;
                INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                  SELECT account,character_id,@instance,template_json,19,0,122,attributes_json,raw119,detail FROM local_item_assets
                  WHERE json_extract(CONVERT(template_json USING utf8mb4),'$.TemplateId')=@material;
                UPDATE local_entry_characters SET revision=revision+1;
                """;
            splitRow.Parameters.Add("@uid",MySqlDbType.Binary,16).Value=uid.ToByteArray(bigEndian:true);
            splitRow.Parameters.Add("@instance",MySqlDbType.VarBinary,32).Value=System.Text.Encoding.ASCII.GetBytes(uid.ToString("N"));
            splitRow.Parameters.Add("@material",MySqlDbType.Int64).Value=(long)EquipmentCraftTests.Material;
            Check.Equal(4,splitRow.ExecuteNonQuery());tx.Commit();
        }
        var catalog=new EquipmentCraftTests.Catalog(38);catalog.Cost=catalog.Cost with {FailureWeight=0};
        await using(var fixture=await Fixture.Create(split,database,items:new EquipmentCraftTests.Templates(),craft:catalog))
        {
            using var socket=await fixture.Open();await Enter(socket);var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            var material=LocalItemRules.All(before).Single(r=>r.Template.TemplateId==EquipmentCraftTests.Material&&r.Count==1);
            byte[] request=UpgradeRequest(before,0,checked((short)material.Slot));
            await Send(socket,80,request,1840);await Expected(socket,1,80,1840);byte[] delta=await CraftUpgradeProjection(socket,1840);
            Check.Equal((ushort)4,BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(1)));
            Check.Equal(material.Slot,BinaryPrimitives.ReadUInt16LittleEndian(CraftDeltaRow(delta,uint.MaxValue)));
            Check.Equal(18u,BinaryPrimitives.ReadUInt32LittleEndian(CraftDeltaRow(delta,EquipmentCraftTests.Material).AsSpan(6)));
            var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(18u,CraftItem(saved,EquipmentCraftTests.Material).Count);
            await Send(socket,80,request,1840);await Expected(socket,1,80,1840);Check.Bytes(delta,await CraftUpgradeProjection(socket,1840));
            Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));await CashCartBarrier(socket,1841);
        }
        await using var wornDatabase=await CommerceTestDatabase.CreateAsync();string worn=await CraftSeed(wornDatabase,"worn-delta");
        Sql(wornDatabase,"UPDATE local_weapon_assets SET location=3,slot=12; UPDATE local_entry_characters SET revision=revision+1");
        await using(var fixture=await Fixture.Create(worn,wornDatabase,items:new EquipmentCraftTests.Templates(),craft:catalog))
        {
            using var socket=await fixture.Open();await Enter(socket);var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            await Send(socket,80,UpgradeRequest(before,0),1842);await Expected(socket,1,80,1842);var bag=await CraftUpgradeProjection(socket,1842);
            Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(1)));
            var update=(await Expected(socket,0,14,1842)).Body;Check.Equal((byte)3,update[0]);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(update.AsSpan(1)));
            Check.Equal(156,update.Length);Check.Equal((ushort)12,BinaryPrimitives.ReadUInt16LittleEndian(update.AsSpan(3)));
            Check.Equal(EquipmentCraftTests.Weapon,BinaryPrimitives.ReadUInt32LittleEndian(update.AsSpan(5)));Check.Equal((byte)1,update[13]);
            await Expected(socket,0,2,1842);await Expected(socket,0,2,1842);await CashCartBarrier(socket,1843);
        }
    }
    private sealed record EquipmentCraftBoot(QuestCinematicTests.Fixture Fixture) : IModuleOutcome
    {public string Status=>"SyntheticEquipmentCraftBoot";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets];}
    private sealed class EquipmentCraftBootstrap : ICommandExecutor
    {
        public QuestCinematicTests.Fixture Fixture=null!;public ICommandExecutor Executor=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SyntheticEquipmentCraftBoot"}?ValueTask.FromResult(new CommandEffect("SyntheticEquipmentCraftBoot",new EquipmentCraftBoot(Fixture)))
                :Executor.ExecuteAsync(command,context,token);
    }
    private static async Task EquipmentOwnerReplay()
    {
        int draws=0;var boot=new EquipmentCraftBootstrap();await using var owner=new GameSession(8,boot);
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var f=await EquipmentCraftTests.Seed("owner-replay",owner.Id,database);boot.Fixture=f;var catalog=new EquipmentCraftTests.Catalog();
        catalog.Cost=catalog.Cost with {FailureWeight=0};boot.Executor=new LocalEquipmentCraftExecutor(f.AssetsStore,catalog,new EquipmentCraftTests.Templates(),new FoundationExecutor(),()=>{draws++;return 99999;});
        await owner.SubmitAsync(new ObserveFrameCommand("SyntheticEquipmentCraftBoot"));var target=CraftItem(f.Assets,EquipmentCraftTests.Weapon);
        var command=new LocalEquipmentCraftCommand(1830,LocalEquipmentCraftMethod.Reinforce,0,target.Slot,target.Template.TemplateId,
            MaterialSlot:checked((short)CraftItem(f.Assets,EquipmentCraftTests.Material).Slot),Npc:1);
        var first=(LocalEquipmentCraftOutcome)(await owner.SubmitAsync(command)).Outcome!;Check.True(first.Apply);Check.True(first.Result!.Succeeded);Check.Equal(1,draws);
        var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;int quotes=catalog.QuoteCalls;
        var replay=(LocalEquipmentCraftOutcome)(await owner.SubmitAsync(command)).Outcome!;Check.Equal(first.Result,replay.Result);Check.Equal(1,draws);Check.Equal(quotes,catalog.QuoteCalls);
        Check.True(LocalItemRules.SameAssets(committed,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        await owner.SubmitAsync(command with {Sequence=1831});Check.Equal(2,draws);Check.Equal((byte)2,CraftItem(owner.Snapshot.Get<LocalAssetsSnapshot>()!,EquipmentCraftTests.Weapon).Attributes.Reinforcement);
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;await f.Reconnect(Guid.NewGuid());
        var retired=(LocalEquipmentCraftOutcome)(await owner.SubmitAsync(command with {Sequence=1832})).Outcome!;Check.True(retired.LeaseLost);Check.Equal(2,draws);
        Check.Equal(9800L,f.Assets.Gold);Check.Equal(16U,CraftItem(f.Assets,EquipmentCraftTests.Material).Count);
    }
}
