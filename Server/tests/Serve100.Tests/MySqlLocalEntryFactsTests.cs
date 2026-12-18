using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MySqlLocalEntryFactsTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("MySQL local entry cold reads binary gameplay, premium, exchange and global asset identities", ImportedFacts);
    }

    private static async Task ImportedFacts()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var schema = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token);
        await using var db = await fixture.Factory.OpenAsync(token);
        using var command = db.CreateCommand();

        const int epoch = 7;
        var owner = Guid.NewGuid();
        var uid = Guid.ParseExact("0123456789abcdef1032547698badcfe", "N");
        const uint product = 490023504;
        var item = new LocalItemTemplate(product, LocalItemKind.Stackable, 65, 120, ushort.MaxValue,
            999, 0, 1, ushort.MaxValue, new string('B', 64));
        var material = new LocalItemTemplate(LocalFateExchangeRules.MaterialId, LocalItemKind.Stackable,
            121, 176, ushort.MaxValue, int.MaxValue, 0, 1, ushort.MaxValue, new string('C', 64))
        { AccountCommonInventory = true };
        var offer = new LocalFateExchangeOffer(item, material, 300, 0, "2030-11-11 06:00:00");
        var shop = new LocalFateExchangeShop(400001285, 400000197, 38, 1);
        var input = new LocalFateExchangeInput(offer, shop, new(1, product, 1, shop.Npc, shop.Shop),
            "", 1_792_972_800L, new string('A', 64));
        var grant = new LocalFateExchangeGrant(offer.Product, 1, offer.Cost, offer.Material);
        var delivery = new LocalAssetGrantResult(uid, product, 0, 65, 1);
        var profile = LocalGameplayProfile.Empty with
        {
            Initialized = true,
            Progression = LocalProgressionState.Empty with { Experience = 12345, Hp = 250, Mp = 100 }
        };
        string json = JsonSerializer.Serialize(profile);
        byte[] gameplay = Encoding.UTF8.GetBytes(json[..^1] + ""","Future":{"Title":"雪山","Amount":18446744073709551615}}""");
        var pass = new LocalBattlePassState(new string('a', 64), Certificate: true, Level: 8, Experience: 120);
        command.CommandText = """
            INSERT INTO local_entry_accounts(account,owner,epoch,phase,selected_id,asset_revision,character_slot_expansion)
                VALUES('local',@owner,@epoch,4,1,1,4);
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,
                resource_hash,town,area,x,y,direction,state,wire_tail,gameplay_json)
                VALUES(1,'local',0,'雪山','雪山',0,100,1,9,'{"Values":{}}',REPEAT('A',64),38,1,450,234,5,0,100,@gameplay);
            INSERT INTO local_character_id_sequence(account,high_water) VALUES('local',1);
            INSERT INTO local_asset_sequences(name,`next`) VALUES('pet_serial',1);
            INSERT INTO local_character_receipts(character_id) VALUES(1);
            INSERT INTO local_account_premium VALUES('local',22,200),('local',27,300),('local',84,400),('local',97,500);
            INSERT INTO local_account_character_services VALUES('local',6,600);
            INSERT INTO local_account_battle_pass VALUES('local',@pass);
            INSERT INTO local_asset_uid_registry VALUES(UNHEX(@uid));
            INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                VALUES(1,@uid,@template,1,0,65,'{"QualitySeed":0,"Durability":0}',UNHEX(REPEAT('00',119)),X'');
            INSERT INTO local_fate_exchange_purchases(account,event_id,product_id,period,period_key,purchased,buyer_character_id,
                account_revision,character_revision,receipt_key,receipt_input_json,receipt_result_json,receipt_grants_json)
                VALUES('local',4171,@product,0,'',1,1,1,8,@receipt,@input,@result,@grants);
            UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1;
            """;
        command.Parameters.AddWithValue("@owner", Encoding.ASCII.GetBytes(owner.ToString("N")));
        command.Parameters.AddWithValue("@epoch", epoch);
        command.Parameters.AddWithValue("@gameplay", gameplay);
        command.Parameters.AddWithValue("@pass", JsonSerializer.SerializeToUtf8Bytes(pass));
        command.Parameters.AddWithValue("@uid", uid.ToString("N"));
        command.Parameters.AddWithValue("@template", JsonSerializer.SerializeToUtf8Bytes(offer.Product));
        command.Parameters.AddWithValue("@product", product);
        command.Parameters.AddWithValue("@receipt", Encoding.ASCII.GetBytes(LocalFateExchangeRules.ReceiptKey(product, 0, "")));
        command.Parameters.AddWithValue("@input", JsonSerializer.SerializeToUtf8Bytes(input));
        command.Parameters.AddWithValue("@result", JsonSerializer.SerializeToUtf8Bytes(grant));
        command.Parameters.AddWithValue("@grants", JsonSerializer.SerializeToUtf8Bytes(new[] { delivery }));
        await command.ExecuteNonQueryAsync(token);

        await using var lease = await MySqlWriteLease.AcquireAsync(fixture.Factory, schema.DatabaseId, token);
        ILocalEntryStore store = new MySqlStateStore(lease);
        var cold = await store.ReadLocalEntryAsync(owner, epoch, token);
        Check.Equal("雪山", cold.Selected!.Name);
        Check.True(cold.Selected.Gameplay.Initialized);
        Check.Equal(profile.Progression, cold.Selected.Gameplay.Progression);
        Check.Equal(new LocalAccountPremium(200, 300)
        {
            CharacterSlotExpansion = 4, GrowthExpiresAt = 400, CrystalExpiresAt = 500,
            Services = new LocalServiceDeadlines(Slot6: 600)
        }, cold.Premium with { BattlePass = LocalBattlePassState.Empty });
        Check.Equal(pass.Season, cold.Premium.BattlePass.Season);
        Check.Equal(pass.Certificate, cold.Premium.BattlePass.Certificate);
        Check.Equal(pass.Level, cold.Premium.BattlePass.Level);
        Check.Equal(pass.Experience, cold.Premium.BattlePass.Experience);
        Check.Equal(1L, cold.Exchange.Total);
        Check.Equal(delivery, cold.Exchange.Latest.Single().Receipt.Grants.Single());

        command.CommandText = "SELECT gameplay_json FROM local_entry_characters WHERE id=1";
        Check.Bytes(gameplay, (byte[])(await command.ExecuteScalarAsync(token))!);
        // The two asset tables accept distinct byte keys. The cold read must
        // compare their decoded GUIDs, even when the hexadecimal case differs.
        command.CommandText = """
            INSERT INTO local_shared_material_assets(instance_id,template_json,count,slot,attributes_json,raw119,detail)
                VALUES(UPPER(@uid),'{"TemplateId":3033}',1,363,'null',UNHEX(REPEAT('00',119)),X'');
            """;
        await command.ExecuteNonQueryAsync(token);
        await Check.ThrowsAsync<InvalidDataException>(() => store.ReadLocalEntryAsync(owner, epoch, token));
    }
}
