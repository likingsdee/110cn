using MySqlConnector;
using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    internal static async Task ItemQuickSlotTypesTcp()
    {
        string folder=Path.Combine(Program.Work,"quickbar-types-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await using var database=await CommerceTestDatabase.CreateAsync();
        await using var seed=await PotionTests.Fixture.CreateMySql(database.Database);
        var granted=LocalAssetsRules.PlanGrant(seed.F.Account,seed.F.Assets,ItemQuickSlotsTests.OrdinaryTypes()
            .Select(t=>new LocalAssetGrant(t,t.Kind==LocalItemKind.Stackable?7u:1u,t.Kind==LocalItemKind.Stackable?new(0,0):new(12345,45))).ToArray());
        using(var write=await seed.F.AssetsStore.PrepareGameplayChangeAsync(seed.F.Account,seed.F.Assets,seed.F.Account.Selected!,granted,default))
        {write.Commit();seed.F.Account=write.ProposedAccount;seed.F.Assets=write.ProposedAssets;}
        var originals=LocalItemRules.All(seed.F.Assets).Where(r=>r.Template.TemplateId is >=700 and <=704).OrderBy(r=>r.Template.TemplateId).ToArray();
        await seed.F.EntryStore.ReleaseOwnerAsync(seed.F.Account.OwnerGuid,default);
        await seed.DisposeAsync();
        await using var fixture=await Fixture.Create(folder,database);
        using(var socket=await fixture.Open())
        {
            await Enter(socket);
            for(int i=0;i<originals.Length;i++)
            {
                var original=originals[i];ushort quick=checked((ushort)(3+i)),sequence=checked((ushort)(850+i));
                byte[] move=new PacketWriter().U8(0).U16(quick).U32(0).U32(0).U8(0).U16(original.Slot)
                    .U32(original.Template.TemplateId).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
                if(i==0)
                {
                    var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
                    Sql(database,"CREATE TRIGGER fail_quick_weapon BEFORE UPDATE ON local_weapon_assets FOR EACH ROW BEGIN IF NEW.slot=3 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='quick weapon rollback'; END IF; END");
                    await Send(socket,19,move,849);Check.Equal((byte)0,(await Expected(socket,1,19,849)).Body[0]);
                    Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
                    Sql(database,"DROP TRIGGER fail_quick_weapon");
                }
                await Send(socket,19,move,sequence);
                Check.Bytes(LocalAssetsPackets.MoveAccepted(0,quick,0,0,original.Slot),(await Expected(socket,1,19,sequence)).Body);
                var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
                Check.True(LocalItemRules.Same(original with {Slot=quick},LocalItemRules.All(saved).Single(r=>r.InstanceId==original.InstanceId)));
            }
            await Send(socket,3,[0],860);await Expected(socket,1,3,860);
        }
        using var reconnect=await fixture.Open();await Enter(reconnect);
        var restored=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        for(int i=0;i<originals.Length;i++)
            Check.True(LocalItemRules.Same(originals[i] with {Slot=checked((ushort)(3+i))},LocalItemRules.All(restored).Single(r=>r.InstanceId==originals[i].InstanceId)));
    }
    internal static async Task AcquisitionEquipmentTcp()
    {
        string folder=Path.Combine(Program.Work,"acquisition-equipment-tcp");Directory.CreateDirectory(folder);
        await using var database=await CommerceTestDatabase.CreateAsync();await Seed(database);
        await using var fixture=await Fixture.Create(folder,database,commerce:CommerceTests.FixtureCatalog(equipment:true),acquisitionProjection:true);
        using var socket=await fixture.Open();await Enter(socket);
        var request=Convert.FromHexString("1400000000000000020000000100000000");
        await Send(socket,21,request,880);var ack=await Expected(socket,1,21,880);Check.Equal((byte)1,ack.Body[0]);
        var delta=(await Expected(socket,0,14,880)).Body;
        Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(1)));
        Check.Equal((ushort)9,BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(3+306)));
        Check.Equal(20u,BinaryPrimitives.ReadUInt32LittleEndian(delta.AsSpan(3+306+2)));
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);long revision=saved.Revision;
        Check.Equal(saved.Weapons.Single().Weapon.QualitySeed,BinaryPrimitives.ReadUInt32LittleEndian(delta.AsSpan(3+306+6)));
        await Send(socket,21,request,880);Check.Bytes(ack.Body,(await Expected(socket,1,21,880)).Body);
        await Expected(socket,0,13,880);
        Check.Equal(revision,(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Revision);
        await CashCartBarrier(socket,881);
    }
    internal static async Task AcquisitionMailTcp()
    {
        string folder=Path.Combine(Program.Work,"acquisition-mail-tcp");Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        await using var fixture=await Fixture.Create(folder,path,acquisitionProjection:true);
        using var socket=await fixture.Open();await Enter(socket);
        Guid firstUid=Guid.Empty;
        for(int index=0;index<2;index++)
        {
            var draft=Draft();
            // Header bytes are projected from typed slot/template/count. A
            // different acquisition source may retain zeroes in these bytes.
            if(index==1)draft=draft with {Attachments=[draft.Attachments[0] with {Raw119=default}]};
            await Run(fixture.Sessions.Last(),new LocalSystemMailCommand("acquisition-mail-"+index,draft,(uint)(10+index)));
            var mail=fixture.Account.Selected!.Gameplay.Mailbox.Mails.Last();
            long claimId=mail.Attachments[0].ClaimId;
            var request=new PacketWriter().U32(1).I64(claimId).Bytes();
            await Send(socket,96,[],(ushort)(840+index));
            await Expected(socket,1,96,(ushort)(840+index));await Expected(socket,0,97,(ushort)(840+index));
            if(index==0)
            {
                firstUid=mail.Attachments[0].Asset.InstanceId;
                Sql(path,"CREATE TRIGGER acquisition_fail BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='acquisition rollback'");
                await Send(socket,95,request,850);Check.Bytes([0,4,0],(await Expected(socket,1,95,850)).Body);
                Check.Equal(0,(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Items.Length);
                Sql(path,"DROP TRIGGER acquisition_fail");
            }
            ushort sequence=(ushort)(851+index);
            await Send(socket,95,request,sequence);await Expected(socket,1,95,sequence);
            var delta=(await Expected(socket,0,14,sequence)).Body;
            Check.Equal((byte)0,delta[0]);
            Check.Equal((ushort)(index==0?2:3),BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(1)));
            Check.Equal((ushort)65,BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(3+153)));
            Check.Equal((uint)(index==0?3:5),BinaryPrimitives.ReadUInt32LittleEndian(delta.AsSpan(3+153+6)));
            await Expected(socket,0,97,sequence);
            var stored=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(firstUid,stored.Items.Single(row=>row.Slot==65).InstanceId);
            if(index==1)Check.Equal(1u,stored.Items.Single(row=>row.Slot==66).Count);
            await Send(socket,95,request,(ushort)(860+index));
            Check.Bytes([0,4,0],(await Expected(socket,1,95,(ushort)(860+index))).Body);
        }
        await Send(socket,3,[0],870);await Expected(socket,1,3,870);
        using var reconnect=await fixture.Open();await Enter(reconnect);
        var cold=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        Check.Equal(6L,cold.Items.Sum(row=>(long)row.Count));Check.Equal(firstUid,cold.Items.Single(row=>row.Slot==65).InstanceId);
        await CashCartBarrier(reconnect,871);
    }
    internal static async Task ItemQuickSlotsTcp()
    {
        string folder=Path.Combine(Program.Work,"quickbar-tcp");Directory.CreateDirectory(folder);await using var database=await CommerceTestDatabase.CreateAsync();
        await using var seed=await PotionTests.Fixture.CreateMySql(database.Database);await seed.F.EntryStore.ReleaseOwnerAsync(seed.F.Account.OwnerGuid,default);
        await seed.DisposeAsync();
        await using var fixture=await Fixture.Create(folder,database,items:new ItemQuickSlotsTests.Items(),potions:new PotionTests.Catalog(),acquisitionProjection:true);
        using(var socket=await fixture.Open())
        {
            await Enter(socket,nativeSequenceStart:816);var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var original=LocalItemRules.All(before).Single(r=>r.Template.TemplateId==10);
            byte[] move=Convert.FromHexString("00080000000000000000000041000A00000000000000FFFFFFFF0000");
            Sql(database,"CREATE TRIGGER fail_quick_tcp BEFORE UPDATE ON local_item_assets FOR EACH ROW BEGIN IF NEW.slot=8 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='quick TCP rollback'; END IF; END");
            await Send(socket,19,move,820);Check.Bytes(Convert.FromHexString("000400000000000000"),(await Expected(socket,1,19,820)).Body);
            Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));Sql(database,"DROP TRIGGER fail_quick_tcp");
            await Send(socket,19,move,821);Check.Bytes(Convert.FromHexString("0100080000000000004100"),(await Expected(socket,1,19,821)).Body);
            var moved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal((ushort)8,LocalItemRules.All(moved).Single(r=>r.InstanceId==original.InstanceId).Slot);
            await Send(socket,19,move,821);await Expected(socket,1,19,821);await Expected(socket,0,14,821);
            Check.True(LocalItemRules.SameAssets(moved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            byte[] use=Convert.FromHexString("080000040302010A00000000000000");
            await Send(socket,44,use,822);Check.Bytes(Convert.FromHexString("01080000040302010A000000"),(await Expected(socket,1,44,822)).Body);await Expected(socket,0,14,822);
            Check.Equal(2u,LocalItemRules.All(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Single(r=>r.InstanceId==original.InstanceId).Count);
            await Send(socket,44,use,822);Check.Equal((byte)0,(await Expected(socket,1,44,822)).Body[0]);await Expected(socket,0,14,822);
            // The final two units are discarded to prove clearing a quick position.
            await Send(socket,18,Convert.FromHexString("0E00000010001A0808011008180A2002200000"),823);await Expected(socket,1,18,823);
            Check.Bytes(LocalAssetsPackets.OrdinaryBagDelta(null,[],[8]),(await Expected(socket,0,14,823)).Body);
            Check.True(LocalItemRules.All(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).All(r=>r.Slot!=8));
            await Send(socket,3,[0],824);await Expected(socket,1,3,824);
        }
        using var reconnect=await fixture.Open();await Enter(reconnect,nativeSequenceStart:821);
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.True(LocalItemRules.All(saved).All(r=>r.Template.TemplateId!=10));
        byte[] reverse=Convert.FromHexString("00420000000000000000000003000B00000000000000FFFFFFFF0000");
        // Put MP into3, then use the empty bag endpoint to move it back.
        byte[] into=Convert.FromHexString("00030000000000000000000042000B00000000000000FFFFFFFF0000");
        await Send(reconnect,19,into,825);await Expected(reconnect,1,19,825);
        await Send(reconnect,19,reverse,826);await Expected(reconnect,1,19,826);
        Check.Equal((ushort)66,LocalItemRules.All(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Single(r=>r.Template.TemplateId==11).Slot);
        await Send(reconnect,19,Convert.FromHexString("00040000000000000000000044000D00000000000000FFFFFFFF0000"),827);
        await Expected(reconnect,1,19,827);
        var lastUid=LocalItemRules.All(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Single(r=>r.Template.TemplateId==13).InstanceId;
        foreach(ushort sequence in new ushort[]{828,829,830})
        {
            await Send(reconnect,44,Convert.FromHexString("040000040302010D00000000000000"),sequence);
            Check.Equal((byte)1,(await Expected(reconnect,1,44,sequence)).Body[0]);await Expected(reconnect,0,14,sequence);
            var rows=LocalItemRules.All(await fixture.Store.ReadAssetsAsync(fixture.Account,default));
            if(sequence==830)Check.True(rows.All(r=>r.InstanceId!=lastUid));
            else Check.Equal((uint)(830-sequence),rows.Single(r=>r.InstanceId==lastUid).Count);
        }
        await CashCartBarrier(reconnect,831);
    }
}
