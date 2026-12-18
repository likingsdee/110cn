using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlSnapshotBatchTests
{
    private static async Task MailboxUnrelatedScopedProfile()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(fixture);
        var store=new MySqlStateStore(lease);
        var owner=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
        owner=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(owner,"MailOmission",
            new(0,new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)),new string('A',64)),100,token));
        await using var db=await fixture.Factory.OpenAsync(token);
        await SeedInvalidForeignProfile(db,token);
        using var cmd=db.CreateCommand();
        cmd.CommandText="""
            INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                VALUES('local',@owner,@uid,@template,1,0,65,'{}',@raw,X'');
            UPDATE local_entry_characters SET gameplay_json=JSON_OBJECT('Mailbox',JSON_OBJECT('RowsVersion',1),'Padding',REPEAT('x',200000)) WHERE id=65000;
            INSERT INTO local_character_mail_rows(character_id,kind,entry_key,position,payload) VALUES
                (65000,0,X'',0,LOWER(REPLACE(UUID(),'-',''))),(65000,1,'1',0,'{"MailId":"unreadable"}');
            INSERT INTO local_asset_identity_lookup(source,row_key,kind,token,account,reference)
                VALUES(5,'65000',0,UNHEX(@uid),'cloud:1',65000);
            """;
        cmd.Parameters.AddWithValue("@owner",owner.Characters[0].Id);
        cmd.Parameters.AddWithValue("@uid",Guid.NewGuid().ToString("N"));
        cmd.Parameters.AddWithValue("@template",JsonSerializer.SerializeToUtf8Bytes(
            new LocalItemTemplate(101,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,1,new string('B',64))));
        cmd.Parameters.AddWithValue("@raw",new byte[119]);
        await cmd.ExecuteNonQueryAsync(token);
        Check.Equal(1,(await ScopedIdentityRows(db,owner.Account,token))[2]);
        var snapshot=await VerifyPartialProfileReuse(store,db,cmd,owner,token);
        await using(var tx=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,token))
        {
            await Check.ThrowsAsync<JsonException>(()=>ReadGlobal(store,db,tx,snapshot,token));
            await tx.RollbackAsync(token);
        }

        // Matching the same owned token through a physical mail row must bypass any earlier partial result.
        cmd.CommandText="""
            INSERT INTO local_asset_identity_lookup(source,row_key,kind,token,account,reference)
                VALUES(6,'65000:1',0,UNHEX(@uid),'cloud:1',65000);
            """;
        await cmd.ExecuteNonQueryAsync(token);
        await Check.ThrowsAsync<JsonException>(()=>store.ReadLocalEntryAsync(owner.OwnerGuid,owner.Epoch,token));

        cmd.CommandText="""
            DELETE FROM local_asset_identity_lookup WHERE source=6 AND reference=65000;
            UPDATE local_entry_characters SET gameplay_json='{"Mailbox":{"RowsVersion":2}}' WHERE id=65000;
            INSERT IGNORE INTO local_asset_identity_lookup(source,row_key,kind,token,account,reference)
                VALUES(5,'65000',0,UNHEX(@uid),'cloud:1',65000);
            """;
        await cmd.ExecuteNonQueryAsync(token);
        await Check.ThrowsAsync<InvalidDataException>(()=>store.ReadLocalEntryAsync(owner.OwnerGuid,owner.Epoch,token));
    }

    private static async Task MailboxScopedIdentity()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(fixture);
        var store=new MySqlStateStore(lease);
        var owner=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
        owner=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(owner,"MailIdentity",
            new(0,new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)),new string('A',64)),100,token));
        owner=MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(owner,
            owner with {Phase=LocalEntryPhase.TownReady,Selected=owner.Characters[0]},false,token));
        var inventory=await store.ReadAssetsAsync(owner,token);
        var item=new LocalItemTemplate(101,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,1,new string('B',64));
        var grant=LocalAssetsRules.PlanChange(owner,inventory,[],[new(item,3,new(0,0))],new());
        using(var write=await store.PrepareGameplayChangeAsync(owner,inventory,owner.Selected!,grant,token))
        {write.Commit();owner=write.ProposedAccount;inventory=write.ProposedAssets;}
        var bag=inventory.Items.Single(i=>i.Template.TemplateId==101);
        var spend=LocalAssetsRules.PlanChange(owner,inventory,[new(bag.InstanceId,1,bag)],[],new());
        await using var db=await fixture.Factory.OpenAsync(token);
        await SeedInvalidForeignProfile(db,token);
        using var cmd=db.CreateCommand();
        var expired=new LocalMailExpiredDiscardReceipt(1,bag,10);
        var letter=new LocalMail(1,"mail","hash","sender","title","body",0,1,[new(1,bag,true)]);
        var receipt=JsonSerializer.SerializeToNode(expired)!.AsObject();
        // Unknown extension fields are lookup candidates. Ownership still comes from the typed profile.
        receipt["NativeSerial"]=4294967295L;
        cmd.CommandText="""
            UPDATE local_entry_characters SET gameplay_json='{"Mailbox":{"RowsVersion":1}}' WHERE id=65000;
            INSERT INTO local_character_mail_rows(character_id,kind,entry_key,position,payload) VALUES
            (65000,0,X'',0,LOWER(REPLACE(UUID(),'-',''))),(65000,1,'1',0,@letter),(65000,4,'1',0,@receipt)
            """;
        cmd.Parameters.AddWithValue("@letter",JsonSerializer.SerializeToUtf8Bytes(letter));
        cmd.Parameters.AddWithValue("@receipt",JsonSerializer.SerializeToUtf8Bytes(receipt));
        await cmd.ExecuteNonQueryAsync(token);
        cmd.CommandText="SELECT COUNT(*) FROM local_asset_identity_lookup WHERE source=6 AND reference=65000 AND kind=1 AND token=UNHEX(LPAD('FFFFFFFF',32,'0'))";
        Check.Equal(1L,Convert.ToInt64(await cmd.ExecuteScalarAsync(token)));
        // Several matching physical mail rows in one mailbox must return one complete profile.
        Check.Equal(1,(await ScopedIdentityRows(db,owner.Account,token))[2]);
        await Check.ThrowsAsync<InvalidDataException>(()=>store.ReadLocalEntryAsync(owner.OwnerGuid,owner.Epoch,token));
        await Check.ThrowsAsync<InvalidDataException>(async()=>{
            using var unexpected=await store.PrepareGameplayChangeAsync(owner,inventory,owner.Selected!,spend,token);
        });
        // A claimed letter alone is history, not a retired or active owner.
        cmd.CommandText="""
            DELETE FROM local_character_mail_rows WHERE character_id=65000 AND kind=4;
            UPDATE local_character_mail_rows SET payload=LOWER(REPLACE(UUID(),'-','')) WHERE character_id=65000 AND kind=0
            """;
        await cmd.ExecuteNonQueryAsync(token);
        await store.ReadLocalEntryAsync(owner.OwnerGuid,owner.Epoch,token);
        using(var write=await store.PrepareGameplayChangeAsync(owner,inventory,owner.Selected!,spend,token))write.Commit();
        cmd.CommandText="DELETE FROM local_character_receipts WHERE character_id=65000; DELETE FROM local_entry_characters WHERE id=65000";
        await cmd.ExecuteNonQueryAsync(token);
        cmd.CommandText="SELECT COUNT(*) FROM local_asset_identity_lookup WHERE source=6 AND reference=65000";
        Check.Equal(0L,Convert.ToInt64(await cmd.ExecuteScalarAsync(token)));

        // Use keys whose index order disagrees with position, including positions
        // that would sort differently as text. The live read must retain both rows.
        cmd.CommandText="""
            UPDATE local_entry_characters SET gameplay_json='{"Mailbox":{"RowsVersion":1}}' WHERE id=@own;
            INSERT INTO local_character_mail_rows(character_id,kind,entry_key,position,payload) VALUES
            (@own,0,X'',0,LOWER(REPLACE(UUID(),'-',''))),(@own,1,'1',10,@first),
            (@own,1,'3',2,@third),(@own,1,'2',2,@second);
            """;
        cmd.Parameters.AddWithValue("@own",owner.Selected!.Id);
        cmd.Parameters.AddWithValue("@first",JsonSerializer.SerializeToUtf8Bytes(letter with {Attachments=[]}));
        cmd.Parameters.AddWithValue("@second",JsonSerializer.SerializeToUtf8Bytes(letter with {MailId=2,DeliveryKey="second",Attachments=[]}));
        cmd.Parameters.AddWithValue("@third",JsonSerializer.SerializeToUtf8Bytes(letter with {MailId=3,DeliveryKey="third",Attachments=[]}));
        await cmd.ExecuteNonQueryAsync(token);
        var snapshot=await new MySqlStateStore(lease).ReadLocalEntryAsync(owner.OwnerGuid,owner.Epoch,token);
        Check.Equal(3,snapshot.Selected!.Gameplay.Mailbox.Mails.Length);
        Check.Equal(2L,snapshot.Selected.Gameplay.Mailbox.Mails[0].MailId);
        Check.Equal(3L,snapshot.Selected.Gameplay.Mailbox.Mails[1].MailId);
        Check.Equal(1L,snapshot.Selected.Gameplay.Mailbox.Mails[2].MailId);

        cmd.CommandText="""
            DELETE FROM local_character_mail_rows WHERE character_id=@own;
            UPDATE local_entry_characters SET gameplay_json='{"Mailbox":{"Mails":{"Rows":[]},"DeliveryReceipts":{}}}' WHERE id=@own;
            """;
        await cmd.ExecuteNonQueryAsync(token);
        await Check.ThrowsAsync<JsonException>(()=>store.ReadLocalEntryAsync(owner.OwnerGuid,owner.Epoch,token));
        await Check.ThrowsAsync<JsonException>(()=>store.ReadOwnedItemTemplateIdsAsync(token));
    }
}
