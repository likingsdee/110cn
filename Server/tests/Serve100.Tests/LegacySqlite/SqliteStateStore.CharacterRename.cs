using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore : ILocalCharacterRenameStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareCharacterRenameGrantAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacterRenameGrantPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,characterRename:plan);
    private static async Task<bool> NameUnavailable(SqliteConnection db,SqliteTransaction transaction,string name,long now,CancellationToken token)
    {
        using var query=db.CreateCommand();query.Transaction=transaction;
        query.CommandText="""
            SELECT EXISTS(SELECT 1 FROM local_entry_characters WHERE name_key=$key)
                OR EXISTS(SELECT 1 FROM local_name_reservations WHERE name_key=$key AND expires_at>$now);
            """;
        query.Parameters.AddWithValue("$key",LocalEntryRules.NameKey(name));query.Parameters.AddWithValue("$now",now);
        return Convert.ToInt64(await query.ExecuteScalarAsync(token),System.Globalization.CultureInfo.InvariantCulture)!=0;
    }
    public async Task<bool> IsLocalNameAvailableAsync(LocalAccountSnapshot expected,string name,CancellationToken token)
    {
        if(!LocalEntryRules.ValidName(name))return false;
        try
        {
            using var db=await OpenLocal(token);using var transaction=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,transaction,token);Fence(current,expected);
            bool available=!await NameUnavailable(db,transaction,name,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),token);
            token.ThrowIfCancellationRequested();transaction.Commit();return available;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("Query",ex);}
    }
    public async ValueTask<IPreparedLocalEntryWrite> PrepareCharacterRenameAsync(LocalAccountSnapshot expected,
        LocalCharacterRenameCommand request,long now,CancellationToken token)
    {
        var planned=LocalCharacterRenameRules.Complete(expected,request,now);
        SqliteConnection? db=null;SqliteTransaction? transaction=null;
        try
        {
            db=await OpenLocal(token);transaction=db.BeginTransaction();
            var current=await ReadLocalSnapshot(db,transaction,token);Fence(current,expected);
            if(!LocalAssetsRules.SameAccountFacts(current with {EmptyRosterProbe=expected.EmptyRosterProbe,LastSceneTransition=expected.LastSceneTransition},expected))
                throw new LocalEntryLeaseException();
            var changed=LocalCharacterRenameRules.Complete(current,request,now);
            if(JsonSerializer.Serialize(changed)!=JsonSerializer.Serialize(planned))throw new LocalEntryLeaseException();
            if(await NameUnavailable(db,transaction,changed.Name,now,token))throw new LocalEntryNameTakenException();
            var old=current.Characters[request.DisplayIndex];
            if(LocalCharacterRenameRules.State(old).PendingSource==LocalCharacterRenameRules.PurchaseSource)
            {
                using var reserve=db.CreateCommand();reserve.Transaction=transaction;
                reserve.CommandText="""
                    INSERT INTO local_name_reservations(name_key,character_id,expires_at) VALUES($key,$id,$until)
                    ON CONFLICT(name_key) DO UPDATE SET character_id=excluded.character_id,expires_at=excluded.expires_at
                    WHERE local_name_reservations.expires_at<=$now;
                    """;
                reserve.Parameters.AddWithValue("$key",LocalEntryRules.NameKey(old.Name));reserve.Parameters.AddWithValue("$id",old.Id);
                reserve.Parameters.AddWithValue("$until",checked(now+LocalCharacterRenameRules.ReservationSeconds));reserve.Parameters.AddWithValue("$now",now);
                if(await reserve.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Old character name has a conflicting active reservation");
            }
            using var update=db.CreateCommand();update.Transaction=transaction;
            update.CommandText="""
                UPDATE local_entry_characters SET name=$name,name_key=$key,gameplay_json=$gameplay,revision=$next
                WHERE account='local' AND id=$id AND revision=$revision AND name=$old
                AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account='local' AND owner=$owner AND epoch=$epoch AND phase=$phase AND selected_id IS NULL);
                """;
            update.Parameters.AddWithValue("$name",changed.Name);update.Parameters.AddWithValue("$key",LocalEntryRules.NameKey(changed.Name));
            update.Parameters.AddWithValue("$gameplay",await SerializeGameplayAsync(db,transaction,changed.Id,changed.Gameplay,token));update.Parameters.AddWithValue("$next",changed.Revision);
            update.Parameters.AddWithValue("$id",old.Id);update.Parameters.AddWithValue("$revision",old.Revision);update.Parameters.AddWithValue("$old",old.Name);
            LocalExpected(update,current);
            if(await update.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
            var next=await ReadLocalSnapshot(db,transaction,token);
            var proposed=current with {Characters=current.Characters.Select(c=>c.Id==changed.Id?changed:c).ToImmutableArray()};
            if(!LocalAssetsRules.SameAccountFacts(next,proposed))throw new InvalidDataException("Character rename durable readback differs from its exact plan");
            token.ThrowIfCancellationRequested();return new LocalWrite(db,transaction,next);
        }
        catch(Exception ex)
        {
            try{transaction?.Dispose();}finally{db?.Dispose();}
            if(ex is SqliteException)throw new LocalEntryPersistenceException("Prepare",ex);
            throw;
        }
    }
}
