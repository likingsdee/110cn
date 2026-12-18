using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    public async Task InitializeCounterAsync(CancellationToken token)
    {
        using var db=new SqliteConnection(_connectionString);await db.OpenAsync(token);
        await SqliteSchemaMigrations.InitializeAsync(db, NextSchemaModule.Counter, token);
    }
    public async Task<CounterSnapshot?> ReadCounterAsync(uint id, CancellationToken token)
    {
        using var db=new SqliteConnection(_connectionString);await db.OpenAsync(token);
        return await ReadCounter(db,null,id,token);
    }
    private static async Task<CounterSnapshot?> ReadCounter(SqliteConnection db, SqliteTransaction? transaction, uint id, CancellationToken token)
    {
        using var command=db.CreateCommand();command.Transaction=transaction;
        command.CommandText="SELECT value,revision,last_request,last_delta,epoch,owner FROM test_counter_state WHERE id=$id";
        command.Parameters.AddWithValue("$id",(long)id);
        using var reader=await command.ExecuteReaderAsync(token);
        if(!await reader.ReadAsync(token))return null;
        return new(id,reader.GetInt64(0),reader.GetInt64(1),reader.GetInt64(2),reader.GetInt32(3),reader.GetInt64(4),Guid.ParseExact(reader.GetString(5),"N"));
    }
    public async ValueTask<IPreparedCounterWrite> PrepareOpenAsync(uint id, Guid owner, CancellationToken token)
    {
        var db=new SqliteConnection(_connectionString);SqliteTransaction? transaction=null;
        try
        {
            await db.OpenAsync(token);db.DefaultTimeout=2;transaction=db.BeginTransaction();
            var previous=await ReadCounter(db,transaction,id,token) ?? CounterSnapshot.Empty(id);
            var next=previous with {Epoch=checked(previous.Epoch+1),Owner=owner};
            using var command=db.CreateCommand();command.Transaction=transaction;
            command.CommandText="""
                INSERT INTO test_counter_state(id,value,revision,last_request,last_delta,epoch,owner)
                VALUES($id,$value,$revision,$request,$delta,$epoch,$owner)
                ON CONFLICT(id) DO UPDATE SET epoch=excluded.epoch,owner=excluded.owner;
                """;
            Parameters(command,next);await command.ExecuteNonQueryAsync(token);
            token.ThrowIfCancellationRequested();return new PreparedWrite(db,transaction,next,token);
        }
        catch(Exception ex)
        {
            transaction?.Dispose();db.Dispose();
            if(ex is SqliteException)throw new CounterPersistenceException("Counter open transaction failed",ex);
            throw;
        }
    }
    public async ValueTask<IPreparedCounterWrite> PrepareAddAsync(CounterSnapshot expected, CounterSnapshot next, CancellationToken token)
    {
        var db=new SqliteConnection(_connectionString);SqliteTransaction? transaction=null;
        try
        {
            await db.OpenAsync(token);db.DefaultTimeout=2;transaction=db.BeginTransaction();
            await UpdateCounterAndReceipt(db,transaction,expected,next,token);
            token.ThrowIfCancellationRequested();return new PreparedWrite(db,transaction,next,token);
        }
        catch(Exception ex)
        {
            transaction?.Dispose();db.Dispose();
            if(ex is SqliteException)throw new CounterPersistenceException("Counter state and receipt transaction failed",ex);
            throw;
        }
    }
    private static async Task UpdateCounterAndReceipt(SqliteConnection db,SqliteTransaction transaction,CounterSnapshot expected,CounterSnapshot next,CancellationToken token)
    {
            using(var command=db.CreateCommand())
            {
                command.Transaction=transaction;
                command.CommandText="""
                    UPDATE test_counter_state SET value=$value,revision=$revision,last_request=$request,last_delta=$delta
                    WHERE id=$id AND epoch=$epoch AND owner=$owner AND revision=$beforeRevision AND last_request=$beforeRequest;
                    """;
                Parameters(command,next);command.Parameters.AddWithValue("$beforeRevision",expected.Revision);
                command.Parameters.AddWithValue("$beforeRequest",expected.LastRequestId);
                if(await command.ExecuteNonQueryAsync(token)!=1)throw new CounterLeaseException();
            }
            using(var receipt=db.CreateCommand())
            {
                receipt.Transaction=transaction;
                receipt.CommandText="INSERT INTO test_counter_commits(counter_id,revision,request_id,delta,value) VALUES($id,$revision,$request,$delta,$value)";
                Parameters(receipt,next);await receipt.ExecuteNonQueryAsync(token);
            }
    }
    private static void Parameters(SqliteCommand command,CounterSnapshot s)
    {
        command.Parameters.AddWithValue("$id",(long)s.CounterId);command.Parameters.AddWithValue("$value",s.Value);
        command.Parameters.AddWithValue("$revision",s.Revision);command.Parameters.AddWithValue("$request",s.LastRequestId);
        command.Parameters.AddWithValue("$delta",s.LastDelta);command.Parameters.AddWithValue("$epoch",s.Epoch);
        command.Parameters.AddWithValue("$owner",s.Owner.ToString("N"));
    }
    private sealed class PreparedWrite(SqliteConnection db, SqliteTransaction transaction, CounterSnapshot proposed, CancellationToken token) : IPreparedCounterWrite
    {
        private bool _committed;
        public CounterSnapshot Proposed => proposed;
        public void Commit()
        {
            token.ThrowIfCancellationRequested();
            try {transaction.Commit();_committed=true;}
            catch(SqliteException ex) {throw new CounterPersistenceException("Counter durable commit failed",ex);}
        }
        public void Dispose()
        {
            try {if(!_committed)transaction.Rollback();}
            finally {transaction.Dispose();db.Dispose();}
        }
    }
}
