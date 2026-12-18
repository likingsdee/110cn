using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore : IAdjustmentStore
{
    public async Task InitializeAdjustmentAsync(CancellationToken token)
    {
        using var db=new SqliteConnection(_connectionString);await db.OpenAsync(token);
        await SqliteSchemaMigrations.InitializeAsync(db, NextSchemaModule.Adjustment, token);
    }
    public async Task<AdjustmentSnapshot> ReadAdjustmentAsync(uint id,CancellationToken token)
    {
        using var db=new SqliteConnection(_connectionString);await db.OpenAsync(token);
        return await ReadAdjustment(db,null,id,token) ?? AdjustmentSnapshot.Empty(id);
    }
    private static async Task<AdjustmentSnapshot?> ReadAdjustment(SqliteConnection db,SqliteTransaction? transaction,uint id,CancellationToken token)
    {
        using var command=db.CreateCommand();command.Transaction=transaction;
        command.CommandText="SELECT total_applied,operations,last_value,last_revision FROM test_adjustment_state WHERE counter_id=$id";
        command.Parameters.AddWithValue("$id",(long)id);using var reader=await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token)?new(id,reader.GetInt64(0),reader.GetInt64(1),reader.GetInt64(2),reader.GetInt64(3)):null;
    }
    public async ValueTask<IPreparedAdjustmentWrite> PrepareAdjustmentAsync(CounterSnapshot expectedCounter,CounterSnapshot nextCounter,
        AdjustmentSnapshot expectedAdjustment,AdjustmentSnapshot nextAdjustment,CancellationToken token)
    {
        var db=new SqliteConnection(_connectionString);SqliteTransaction? transaction=null;
        try
        {
            await db.OpenAsync(token);db.DefaultTimeout=2;transaction=db.BeginTransaction();
            // Same writer/epoch/revision fence as the first module. Receipt is in this transaction too.
            await UpdateCounterAndReceipt(db,transaction,expectedCounter,nextCounter,token);
            var actual=await ReadAdjustment(db,transaction,expectedCounter.CounterId,token) ?? AdjustmentSnapshot.Empty(expectedCounter.CounterId);
            if(actual!=expectedAdjustment)throw new CounterLeaseException();
            using var command=db.CreateCommand();command.Transaction=transaction;
            command.CommandText="""
                INSERT INTO test_adjustment_state(counter_id,total_applied,operations,last_value,last_revision)
                VALUES($id,$total,$operations,$value,$revision)
                ON CONFLICT(counter_id) DO UPDATE SET total_applied=excluded.total_applied,operations=excluded.operations,
                    last_value=excluded.last_value,last_revision=excluded.last_revision;
                """;
            command.Parameters.AddWithValue("$id",(long)nextAdjustment.CounterId);command.Parameters.AddWithValue("$total",nextAdjustment.TotalApplied);
            command.Parameters.AddWithValue("$operations",nextAdjustment.Operations);command.Parameters.AddWithValue("$value",nextAdjustment.LastCounterValue);
            command.Parameters.AddWithValue("$revision",nextAdjustment.LastCounterRevision);await command.ExecuteNonQueryAsync(token);
            token.ThrowIfCancellationRequested();return new AdjustmentWrite(db,transaction,nextCounter,nextAdjustment,token);
        }
        catch(Exception ex)
        {
            transaction?.Dispose();db.Dispose();
            if(ex is SqliteException)throw new CounterPersistenceException("Shared counter/adjustment transaction failed",ex);
            throw;
        }
    }
    private sealed class AdjustmentWrite(SqliteConnection db,SqliteTransaction transaction,CounterSnapshot counter,
        AdjustmentSnapshot adjustment,CancellationToken token) : IPreparedAdjustmentWrite
    {
        private bool _committed;
        public CounterSnapshot ProposedCounter=>counter;
        public AdjustmentSnapshot ProposedAdjustment=>adjustment;
        public void Commit()
        {
            token.ThrowIfCancellationRequested();
            try {transaction.Commit();_committed=true;}
            catch(SqliteException ex){throw new CounterPersistenceException("Shared durable commit failed",ex);}
        }
        public void Dispose()
        {
            try {if(!_committed)transaction.Rollback();}
            finally {transaction.Dispose();db.Dispose();}
        }
    }
}
