using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore : ILocalPlayerMailStore
{
    public async Task<LocalPlayerMailContext> ReadPlayerMailContextAsync(LocalAccountSnapshot expected,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);using var transaction=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,transaction,token);FenceAssets(current,expected);
            if(!LocalAssetsRules.SameAccountFacts(current with {EmptyRosterProbe=expected.EmptyRosterProbe,LastSceneTransition=expected.LastSceneTransition},expected))
                throw new LocalEntryLeaseException();
            var assets=await ReadAssets(db,transaction,current,token);LocalAssetsRules.Validate(assets,current);
            token.ThrowIfCancellationRequested();transaction.Commit();return new(current,assets);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("PlayerMailQuery",ex);}
    }
    public ValueTask<IPreparedLocalAssetsWrite> PreparePlayerMailAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalPlayerMailPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Sender,plan.Assets,plan,token);
    private void RevalidatePlayerMail(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPlayerMailPlan plan)
    {
        LocalPlayerMailValidation.ValidatePlan(account,before,plan);
        if(_currentCarryPolicy is not ILocalPlayerMailPolicy policy)
            throw new InvalidDataException("Player mail requires the existing preheated asset carry and attachment policy");
        var verified=LocalPlayerMailRules.Plan(account,before,plan.Request,policy,plan.PlannedAt,plan.Operation);
        if(!LocalItemRules.SameAssets(verified.Assets,plan.Assets)
            || !LocalItemRules.SameProfile(verified.Sender.Gameplay,plan.Sender.Gameplay)
            || !LocalItemRules.SameProfile(verified.Recipient.Gameplay,plan.Recipient.Gameplay)
            || verified.MailId!=plan.MailId || verified.Fee!=plan.Fee)
            throw new InvalidDataException("Player mail qualification changed before the shared commit");
    }
    private async Task SavePlayerMailRecipient(SqliteConnection db,SqliteTransaction transaction,
        LocalAccountSnapshot expected,long previousRevision,LocalCharacter recipient,CancellationToken token)
    {
        using var update=db.CreateCommand();update.Transaction=transaction;
        update.CommandText="""
            UPDATE local_entry_characters SET revision=$nextRevision,gameplay_json=$gameplay
            WHERE account='local' AND id=$recipient AND revision=$revision
            AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account='local' AND owner=$owner AND epoch=$epoch
                AND phase=$phase AND selected_id=$sender AND asset_revision=$assetRevision AND cera=$oldCera);
            """;
        update.Parameters.AddWithValue("$nextRevision",recipient.Revision);update.Parameters.AddWithValue("$gameplay",await SerializeGameplayAsync(db,transaction,recipient.Id,recipient.Gameplay,token));
        update.Parameters.AddWithValue("$recipient",recipient.Id);update.Parameters.AddWithValue("$revision",previousRevision);
        update.Parameters.AddWithValue("$sender",expected.Selected!.Id);update.Parameters.AddWithValue("$assetRevision",expected.AssetRevision);
        update.Parameters.AddWithValue("$oldCera",expected.Cera);LocalExpected(update,expected);
        if(await update.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
    }
}
