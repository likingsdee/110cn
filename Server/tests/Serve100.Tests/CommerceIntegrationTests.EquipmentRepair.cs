using MySqlConnector;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    internal static async Task EquipmentRepairTcp()
    {
        string folder=Path.Combine(Program.Work,"repair-tcp");Directory.CreateDirectory(folder);await using var database=await CommerceTestDatabase.CreateAsync();
        await Seed(database);
        Sql(database,"UPDATE local_entry_characters SET gameplay_json=json_set(CONVERT(gameplay_json USING utf8mb4),'$.Initialized',CAST('true' AS JSON),'$.Progression.Hp',100,'$.Progression.Mp',80),revision=revision+1");
        var store=await database.OpenStoreAsync();
        await using(var owner=Owner(store))
        {
            await Enter(owner);
            var draft=new LocalSystemMailDraft("Synthetic","Repair","Independent damaged equipment fixture",0,
                [new(new Items().Get(20)!,1,new(123,10),new byte[119].ToImmutableArray())]);
            await Run(owner,new LocalSystemMailCommand("synthetic-repair-fixture",draft,1));
            long claim=Account(owner).Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().ClaimId;
            await Run(owner,new LocalMailClaimCommand(970,[claim]));await owner.SubmitAsync(new LocalExitCommand(0));
        }
        await using var fixture=await Fixture.Create(folder,database,commerce:new EquipmentRepairTests.Catalog(38));
        using var socket=await fixture.Open();await Enter(socket);
        var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var source=LocalItemRules.All(before).Single();
        Check.Equal((ushort)9,source.Slot);Check.Equal((ushort)10,source.Attributes.Durability);
        byte[] request=Convert.FromHexString("000900FFFF000000");
        Sql(database,"CREATE TRIGGER reject_repair_tcp BEFORE UPDATE ON local_weapon_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='repair TCP rollback'");
        await Send(socket,23,request,971);Check.Equal((byte)0,(await Expected(socket,1,23,971)).Body[0]);
        Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        Sql(database,"DROP TRIGGER reject_repair_tcp");
        await Send(socket,23,Convert.FromHexString("00FFFFFFFF000000"),972);
        Check.Bytes(Convert.FromHexString("019C01000000FFFF0000"),(await Expected(socket,1,23,972)).Body);
        await Expected(socket,0,13,972);await Expected(socket,0,14,972);
        var repaired=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(412L,repaired.Gold);
        Check.Equal((ushort)45,LocalItemRules.All(repaired).Single().Attributes.Durability);
        Check.Equal(source.InstanceId,LocalItemRules.All(repaired).Single().InstanceId);
        var receipt=repaired.Receipts.Values.Single(row=>row.Key.StartsWith("equipment-repair:",StringComparison.Ordinal));
        Check.True(!System.Text.Json.JsonSerializer.Deserialize<LocalEquipmentRepairInput>(receipt.Input)!.Request.OneClick);
        await Send(socket,23,request,972);await Expected(socket,1,23,972);await Expected(socket,0,13,972);await Expected(socket,0,14,972);
        Check.True(LocalItemRules.SameAssets(repaired,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        await Send(socket,23,Convert.FromHexString("00FFFFFFFF000000"),973);await Expected(socket,1,23,973);await Expected(socket,0,13,973);await Expected(socket,0,14,973);
        Check.True(LocalItemRules.SameAssets(repaired,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        await Send(socket,23,Convert.FromHexString("0009000200000000"),974);Check.Equal((byte)0,(await Expected(socket,1,23,974)).Body[0]);
        await Send(socket,23,request[..7],975);Check.Equal((byte)0,(await Expected(socket,1,23,975)).Body[0]);
        Check.True(LocalItemRules.SameAssets(repaired,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        await CashCartBarrier(socket,976);
    }
}
