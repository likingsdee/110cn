using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class OculusRepairTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()=>[];
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Oculus rescued Nayu repairs guide and single equipment with one scene-bound MySQL fee durability receipt rollback and replay",Repairs);
        yield return("Oculus repair storage revalidates the exact rescue scene and elapsed ritual and rejects a substituted receipt source",StorageAuthority);
        yield return("Oculus real TCP ItemShop default context repairs a full instance and rejects item-source contexts without disconnect",Native);
    }
    private static LocalEquipmentRepairCommand Request(ushort sequence=901,ushort context=65535)=>new(sequence,0,9,context,0,0);
    private static async Task<LocalCommerceOutcome> Repair(OculusPartyTests.Fixture f,LocalEquipmentRepairCommand? request=null)
        =>(LocalCommerceOutcome)(await f.Owner.SubmitAsync(request??Request(),f.Token)).Outcome!;
    private static async Task<LocalAssetsSnapshot> Assets(OculusPartyTests.Fixture f)=>await f.AssetsStore.ReadAssetsAsync(f.Account,f.Token);
    private static void Same(LocalAssetsSnapshot expected,LocalAssetsSnapshot actual)
    {Check.True(LocalItemRules.SameAssets(expected,actual));Check.Equal(expected.Revision,actual.Revision);Check.Equal(expected.AccountRevision,actual.AccountRevision);}
    private static LocalItemAsset Weapon(LocalAssetsSnapshot assets)=>LocalItemRules.All(assets).Single(row=>row.Template.TemplateId==20);
    private sealed class DeadlineClock:TimeProvider
    {
        public int Reads {get;private set;}
        public int LastValidRead {get;set;}=int.MaxValue;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>++Reads<=LastValidRead?1000:1201000;
    }

    private static async Task Repairs()
    {
        foreach(ushort mode in new ushort[]{2,6})
        {
            await using var fixture=await OculusCommerceTests.Create(mode,damagedEquipment:true,mySql:true);var f=fixture.Inner;
            var initial=await Assets(f);Check.Equal((ushort)9,Weapon(initial).Slot);Check.Equal((ushort)10,Weapon(initial).Attributes.Durability);
            Check.Equal(LocalCommerceStatus.Rejected,(await Repair(f)).Result);Same(initial,await Assets(f));
            await OculusCommerceTests.KillRescue(f);var before=await Assets(f);var run=OculusCommerceTests.Run(f);var party=f.Party;
            foreach(ushort context in new ushort[]{0,9,317,0xE215,0x8863})
            {Check.Equal(LocalCommerceStatus.Rejected,(await Repair(f,Request(context:context))).Result);Same(before,await Assets(f));}
            await f.ExecuteMySqlAsync("""
                CREATE TRIGGER reject_oculus_repair BEFORE UPDATE ON local_weapon_assets FOR EACH ROW
                BEGIN IF NEW.attributes_json<>OLD.attributes_json THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Oculus repair rollback';
                END IF; END
                """);
            try
            {var failed=await Repair(f);Check.Equal(LocalCommerceStatus.PersistenceFailure,failed.Result);Check.True(failed.StateChanges.IsEmpty);Same(before,await Assets(f));}
            finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_oculus_repair");}
            var result=await Repair(f);Check.Equal(LocalCommerceStatus.EquipmentRepaired,result.Result);var repaired=result.Assets!;
            Check.Equal(before.Gold-88,repaired.Gold);Check.Equal((ushort)45,Weapon(repaired).Attributes.Durability);
            Check.Equal(Weapon(before).InstanceId,Weapon(repaired).InstanceId);Check.Equal(run,OculusCommerceTests.Run(f));Check.Equal(party,f.Party);
            var receipt=repaired.Receipts.Single(pair=>pair.Key.StartsWith("equipment-repair:",StringComparison.Ordinal));
            var input=JsonSerializer.Deserialize<LocalEquipmentRepairInput>(receipt.Value.Input)!;var source=input.DungeonSource!;
            Check.Equal(run.RunId,source.RunId);Check.Equal(run.Definition!.Id,source.Dungeon);Check.Equal(mode,source.Mode);
            Check.Equal(run.Definition.ResourceHash,source.SceneHash);Check.Equal(party.SourceHash,source.AdmissionHash);
            Check.Equal(party.Scenes!.Generation,source.Generation);Check.Equal(mode==2?400001123U:100000277U,source.Merchant);
            Check.True(before.Receipts.ContainsKey(source.RescueDeathKey));
            Check.Equal(LocalCommerceStatus.Replayed,(await Repair(f)).Result);Same(repaired,await Assets(f));
            var cold=await f.ColdMySqlStoreAsync();Same(repaired,await cold.ReadAssetsAsync(f.Account,f.Token));
        }
    }

    private static async Task StorageAuthority()
    {
        await using var fixture=await OculusCommerceTests.Create(damagedEquipment:true,mySql:true);var f=fixture.Inner;
        await OculusCommerceTests.KillRescue(f);var before=await Assets(f);var snapshot=f.Owner.Snapshot;var run=OculusCommerceTests.Run(f);
        var resources=OculusCommerceResourceTests.Fixture();resources.Prepare();
        var offers=new OculusCommerceTests.RepairOffers(resources);
        var scope=new LocalOculusRepairCatalog(offers,f.Account,before,snapshot.Get<LocalChannelState>(),f.Party,run,null,f.Catalog,fixture.Clock);
        var planned=LocalEquipmentRepairRules.Plan(f.Account,before,Request(),scope);
        var added=planned.Receipts.Single(pair=>!before.Receipts.ContainsKey(pair.Key));
        var input=JsonSerializer.Deserialize<LocalEquipmentRepairInput>(added.Value.Input)!;
        foreach(var source in new LocalDungeonRepairSource?[]{null,input.DungeonSource! with {RunId=Guid.NewGuid()},
            input.DungeonSource! with {Merchant=317},input.DungeonSource! with {X=1},input.DungeonSource! with {RescueDeathKey="forged"}})
        {
            var poisoned=planned with {Receipts=planned.Receipts.SetItem(added.Key,added.Value with
                {Input=JsonSerializer.Serialize(input with {DungeonSource=source})})};
            await Check.ThrowsAsync<InvalidDataException>(async()=>
            {using var write=await f.AssetsStore.PrepareEquipmentRepairAsync(f.Account,before,poisoned,scope,f.Token);});
            Same(before,await Assets(f));
        }
        fixture.Clock.Timestamp=1201000;
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var write=await f.AssetsStore.PrepareEquipmentRepairAsync(f.Account,before,planned,scope,f.Token);});
        Same(before,await Assets(f));Check.Equal(run,OculusCommerceTests.Run(f));
        // Cross the deadline after the optimistic validation but before the
        // second validation inside the actual SQLite transaction.
        var deadline=new DeadlineClock();
        var crossingScope=new LocalOculusRepairCatalog(offers,f.Account,before,snapshot.Get<LocalChannelState>(),f.Party,run,null,f.Catalog,deadline);
        var crossingPlan=LocalEquipmentRepairRules.Plan(f.Account,before,Request(),crossingScope);
        int reads=deadline.Reads;deadline.LastValidRead=reads+1;
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var write=await f.AssetsStore.PrepareEquipmentRepairAsync(f.Account,before,crossingPlan,crossingScope,f.Token);});
        Check.Equal(reads+2,deadline.Reads);Same(before,await Assets(f));Check.Equal(run,OculusCommerceTests.Run(f));
    }

    private static async Task Native()
    {
        await using var fixture=await OculusCommerceTests.Create(network:true,damagedEquipment:true,mySql:true);var f=fixture.Inner;var socket=await f.Open();
        var client=new OculusRetreatTests.Client(socket);await OculusRetreatTests.NativeReady(f,socket,client);
        byte[] request=Convert.FromHexString("000900FFFF000000");var initial=await Assets(f);
        var denied=await client.Request(23,request);Check.Equal(1,denied.Count);Check.Bytes([0,0,0],denied[0].Body);Same(initial,await Assets(f));
        await client.Request(39,OculusCommerceTests.RescueDeath(OculusCommerceTests.Run(f),f.Account.Selected!.Id));
        var repaired=await client.Request(23,request);
        Check.True(repaired.Select(packet=>(packet.Class,packet.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,23),(0,13),(0,14)}));
        Check.Bytes(Convert.FromHexString("01F8C200000009000000"),repaired[0].Body);
        var assets=await Assets(f);Check.Equal(49912L,assets.Gold);Check.Equal((ushort)45,Weapon(assets).Attributes.Durability);
        Check.Equal(Weapon(initial).InstanceId,Weapon(assets).InstanceId);
        var wrong=await client.Request(23,Convert.FromHexString("0009000900000000"));Check.Equal(1,wrong.Count);Check.Bytes([0,0,0],wrong[0].Body);
        Same(assets,await Assets(f));Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }
}
