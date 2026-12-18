using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class SpecialAssetsIntegrationTests
{
    private sealed class HatchCatalog:ILocalPetHatchCatalog
    {
        public LocalPetHatchDefinition? Get(uint egg)=>egg==200?new(SpecialAssetsTests.Template(LocalSpecialItemKind.Pet,id:200),
            SpecialAssetsTests.Template(LocalSpecialItemKind.Pet,id:201),"HATCHED"):null;
    }
    private static async Task HatchTcp()
    {
        string folder=Path.Combine(Program.Work,"pet-hatch-tcp");Directory.CreateDirectory(folder);await using var path=await CommerceTestDatabase.CreateAsync();
        var seed=await Seed(path);var original=seed.Items.Single(x=>x.Pet is not null);LocalSpecialAsset? committed=null;
        Sql(path,"UPDATE local_entry_characters SET gameplay_json=json_set(CONVERT(gameplay_json USING utf8mb4),'$.Initialized',CAST('true' AS JSON),'$.Progression.Hp',90)");
        await using(var fixture=await Fixture.Create(folder,path))
        {
            using var socket=await fixture.Open();await Enter(socket);
            long revision=fixture.Account.Selected!.Revision;
            var assets=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var catalog=new HatchCatalog();
            foreach(var bad in new[]{original with {Attributes=original.Attributes with {Locked=true}},
                original with {Attributes=original.Attributes with {ExpiresAt=1}},original with {Template=original.Template with {ResourceHash=new string('B',64)}}})
            {
                var changed=fixture.Account.Selected with {Gameplay=fixture.Account.Selected.Gameplay with {SpecialAssets=seed with
                    {Items=seed.Items.Select(x=>x.InstanceId==original.InstanceId?bad:x).ToImmutableArray()}}};
                Check.Throws<InvalidDataException>(()=>LocalPetHatchRules.Plan(fixture.Account with {Selected=changed},assets,new(69,7,0),catalog,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
            }
            var plan=LocalPetHatchRules.Plan(fixture.Account,assets,new(69,7,0),catalog,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            await Check.ThrowsAsync<InvalidDataException>(async ()=>
            {using var forged=await fixture.Store.PreparePetHatchAsync(fixture.Account,assets,plan with {Character=plan.Character with {Level=99}},default);});
            Sql(path,"CREATE TRIGGER reject_pet_hatch BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='hatch rollback'");
            await Send(socket,102,[7,0,0],70);Check.Bytes([0,0,0],(await Expected(socket,1,102,70)).Body);
            Check.Equal(revision,fixture.Account.Selected.Revision);Check.True(LocalSpecialAssetsRules.SameState(seed,fixture.Account.Selected.Gameplay.SpecialAssets));
            Sql(path,"DROP TRIGGER reject_pet_hatch");
            await Send(socket,102,[7,0,0],71);Check.Bytes([1],(await Expected(socket,1,102,71)).Body);
            var bag=await Expected(socket,0,13,71);Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(bag.Body.AsSpan(3)));
            Check.Equal(201u,BinaryPrimitives.ReadUInt32LittleEndian(bag.Body.AsSpan(5)));Check.Equal(original.Pet!.NativeSerial,BinaryPrimitives.ReadUInt32LittleEndian(bag.Body.AsSpan(9)));
            var details=await Expected(socket,0,105,71);Check.True(details.Body.AsSpan().IndexOf("HATCHED"u8)>=0);
            committed=fixture.Account.Selected.Gameplay.SpecialAssets.Items.Single(x=>x.Pet is not null);
            Check.Equal(original.InstanceId,committed.InstanceId);Check.Equal(original.Pet.DetailId,committed.Pet!.DetailId);
            Check.Equal(original.Pet with {Name="HATCHED"},committed.Pet);Check.Equal(original.Core153[130],committed.Core153[130]);Check.Equal(original.Core153[152],committed.Core153[152]);
            revision=fixture.Account.Selected.Revision;
            await Send(socket,102,[7,0,0],71);Check.Bytes([0,0,0],(await Expected(socket,1,102,71)).Body);
            await Expected(socket,0,13,71);await Expected(socket,0,105,71);Check.Equal(revision,fixture.Account.Selected.Revision);
            await Send(socket,102,[7,0,0],72);Check.Bytes([0,0,0],(await Expected(socket,1,102,72)).Body);Check.Equal(revision,fixture.Account.Selected.Revision);
            foreach(byte[] invalid in new byte[][]{[7,160,0],[3,26,0],[7,159,0]})
            {await Send(socket,102,invalid,73);Check.Bytes([0,0,0],(await Expected(socket,1,102,73)).Body);Check.Equal(revision,fixture.Account.Selected.Revision);}
        }
        await using(var restarted=await Fixture.Create(folder,path))
        {
            using var socket=await restarted.Open();await Enter(socket);
            Check.True(LocalSpecialAssetsRules.Same(committed!,restarted.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Pet is not null)));
            await Send(socket,102,[7,0,0],74);Check.Bytes([0,0,0],(await Expected(socket,1,102,74)).Body);
        }
    }
}
