using MySqlConnector;
using System.Data;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalRaidSharedDurableReceiptReader
{
    public async Task<LocalRaidSharedAdmissionReceipt?> ReadCommittedAdmissionAsync(LocalRaidSharedAdmissionRequest request,CancellationToken token)
    {
        var plan=LocalRaidSharedAdmissionRules.Plan(request,token);
        try
        {
            using var db=await _factory.OpenAsync(token);using var transaction=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            int found=0;
            for(int index=0;index<plan.Receipt.Members.Length;index++)
            {
                var identity=plan.Receipt.Members[index].Identity;
                var revision=await ReadRaidReceiptRevision(db,transaction,identity.Account,identity.Uid,token);
                var receipts=(await ReadReceiptJsonAsync(db,transaction,identity.Uid,token)).Values;
                if(!receipts.TryGetValue(LocalRaidSharedAdmissionRules.Key(plan.Receipt.Scope),out var receipt))continue;
                LocalRaidSharedAdmissionRules.ValidateStoredReceipt(plan,index,receipt,revision.Character,revision.Account);found++;
            }
            if(found!=0&&found!=plan.Receipt.Members.Length)throw new InvalidDataException("Partial durable shared admission receipt set");
            if(found==plan.Receipt.Members.Length)await VerifyCommittedSharedRaidAttempts(db,transaction,plan,token);
            token.ThrowIfCancellationRequested();transaction.Commit();
            return found==plan.Receipt.Members.Length?plan.Receipt:null;
        }
        catch(MySqlException error){throw new LocalEntryPersistenceException("SharedRaidAdmissionHistoricalRead",error);}
    }
    public async Task<bool> ReadCommittedRevivalAsync(LocalRaidSharedRevivalPlan plan,CancellationToken token)
    {
        try
        {
            using var db=await _factory.OpenAsync(token);using var transaction=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            var identity=plan.Claim.Identity;
            var revision=await ReadRaidReceiptRevision(db,transaction,identity.Account,identity.Uid,token);
            var receipts=(await ReadReceiptJsonAsync(db,transaction,identity.Uid,token)).Values;
            bool found=receipts.TryGetValue(LocalRaidSharedRevivalRules.Key(plan.Claim),out var receipt);
            if(found)LocalRaidSharedRevivalRules.ValidateStoredReceipt(plan,receipt!,revision.Character);
            token.ThrowIfCancellationRequested();transaction.Commit();return found;
        }
        catch(MySqlException error){throw new LocalEntryPersistenceException("SharedRaidRevivalHistoricalRead",error);}
    }
    private static async Task<(long Character,long Account)> ReadRaidReceiptRevision(MySqlConnection db,MySqlTransaction transaction,
        string account,ushort uid,CancellationToken token)
    {
        using var query=db.CreateCommand();query.Transaction=transaction;
        query.CommandText="SELECT c.revision,a.asset_revision FROM local_entry_characters c JOIN local_entry_accounts a ON a.account=c.account WHERE c.account=@account AND c.id=@uid";
        query.Parameters.AddWithValue("@account",account);query.Parameters.AddWithValue("@uid",uid);
        using var reader=await query.ExecuteReaderAsync(token);
        if(!await reader.ReadAsync(token))throw new InvalidDataException("The original shared transaction's account and character no longer exist");
        return(reader.GetInt64(0),reader.GetInt64(1));
    }
}
