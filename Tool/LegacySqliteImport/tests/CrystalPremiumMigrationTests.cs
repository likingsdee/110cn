using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class CrystalPremiumMigrationTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Crystal97 schema28 preserves old deadlines rowids auxiliary objects and rolls back upgrade failures",Migration);
        yield return("Crystal schema28 accepts main26 main27 and exact legacy Crystal26 Crystal27 with full asset preservation and read-only foreign module validation",MigrationCompatibility);
        yield return("Crystal legacy26 legacy27 strict catalog mismatch and missing main migrations failure cancellation roll back every fact",MigrationCompatibilityFailure);
    }

    private static void Sql(SqliteConnection db,string sql,SqliteTransaction? tx=null)
    {using var command=db.CreateCommand();command.Transaction=tx;command.CommandText=sql;command.ExecuteNonQuery();}
    private static string Rows(SqliteConnection db,string sql)
    {
        using var command=db.CreateCommand();command.CommandText=sql;using var rows=command.ExecuteReader();var lines=new List<string>();
        while(rows.Read())lines.Add(JsonSerializer.Serialize(Enumerable.Range(0,rows.FieldCount).Select(i=>rows.IsDBNull(i)?null:rows.GetValue(i)).ToArray()));
        return string.Join('\n',lines);
    }
    private static string Image(SqliteConnection db)=>ItemQuickSlotMigrationTests.Image(db);
    private static async Task<SqliteConnection> V25(HistoricalSqliteFile file)
    {
        await ItemQuickSlotMigrationTests.V24(file);
        var db=file.Open();
        try
        {
            using(var tx=db.BeginTransaction())
            {
                await SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry)[24].Apply(db,tx,default);
                Sql(db,"UPDATE next_schema_modules SET version=25 WHERE module='local-entry'",tx);tx.Commit();
            }
            Sql(db,"""
                INSERT INTO local_account_premium(rowid,account,premium_type,expires_at) VALUES(73,'local',22,1800000001),(91,'local',27,1800000002);
                CREATE TABLE crystal_audit(value INTEGER NOT NULL);
                CREATE INDEX crystal_deadline_index ON local_account_premium(expires_at);
                CREATE TRIGGER crystal_premium_trigger AFTER INSERT ON local_account_premium BEGIN INSERT INTO crystal_audit VALUES(NEW.premium_type); END;
                CREATE VIEW crystal_premium_view AS SELECT rowid,* FROM local_account_premium;
                CREATE VIEW crystal_indirect_view AS SELECT premium_type,expires_at FROM crystal_premium_view;
                """);
            return db;
        }
        catch { db.Dispose(); throw; }
    }
    private static async Task Migration()
    {
        using(var file=new HistoricalSqliteFile())
        using(var db=await V25(file))
        {
            string prior=Rows(db,"SELECT rowid,* FROM local_account_premium ORDER BY rowid"),account=AccountFacts(db),
                extras=Rows(db,"SELECT type,name,sql FROM sqlite_schema WHERE name GLOB 'crystal_*' ORDER BY type,name");
            await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);
            Check.Equal(prior,Rows(db,"SELECT rowid,* FROM local_account_premium ORDER BY rowid"));Check.Equal(account,AccountFacts(db));
            Check.Equal("[0,\"blob\"]",Rows(db,"SELECT length(hotkeys),typeof(hotkeys) FROM local_entry_accounts"));
            Check.Equal(extras,Rows(db,"SELECT type,name,sql FROM sqlite_schema WHERE name GLOB 'crystal_*' ORDER BY type,name"));
            Check.Equal("["+SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Count+"]",Rows(db,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));Check.Equal("",Rows(db,"SELECT * FROM crystal_audit"));
            Sql(db,"INSERT INTO local_account_premium VALUES('local',97,1800000003)");
            Check.Equal("[97]",Rows(db,"SELECT * FROM crystal_audit"));Check.Equal("[97,1800000003]",Rows(db,"SELECT * FROM crystal_indirect_view WHERE premium_type=97"));
            // 契约修复：premium_type 84（成长之契约）已是合法类型，非法值集合相应收缩。
            foreach(int invalid in new[]{0,96,98})Check.Throws<SqliteException>(()=>Sql(db,$"INSERT INTO local_account_premium VALUES('local',{invalid},1)"));
            Sql(db,"INSERT INTO local_account_premium VALUES('local',84,1800000004)");
            Check.Equal("[84,1800000004]",Rows(db,"SELECT * FROM crystal_indirect_view WHERE premium_type=84"));
            Check.Equal("",Rows(db,"PRAGMA foreign_key_check"));
            string stable=Image(db);await SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default);Check.Equal(stable,Image(db));
        }
        foreach(bool cancel in new[]{false,true})
        {
            using var file=new HistoricalSqliteFile();using var db=await V25(file);string prior=Image(db);using var cts=new CancellationTokenSource();
            var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();int crystal=Array.FindIndex(steps,step=>step.Version==28);var published=steps[crystal];
            steps[crystal]=published with {Apply=async(connection,tx,token)=>
            {
                await published.Apply(connection,tx,token);
                if(cancel){cts.Cancel();token.ThrowIfCancellationRequested();}
                throw new InvalidOperationException("crystal migration failure after rebuild");
            }};
            if(cancel)await Check.ThrowsAsync<OperationCanceledException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,cts.Token));
            else await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            Check.Equal(prior,Image(db));Check.Equal("",Rows(db,"PRAGMA foreign_key_check"));
        }
        // v34（成长契约 premium 84 重建表）同样必须在失败/取消时原子回滚到迁移前镜像，
        // 且不能把版本标记推进到新版本（评审要求：迁移回滚在最新主线上验证）。
        foreach(bool cancel in new[]{false,true})
        {
            using var file=new HistoricalSqliteFile();using var db=await V25(file);string prior=Image(db);using var cts=new CancellationTokenSource();
            var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();
            int growth=Array.FindIndex(steps,step=>step.Version==34);var published=steps[growth];
            steps[growth]=published with {Apply=async(connection,tx,token)=>
            {
                await published.Apply(connection,tx,token);
                if(cancel){cts.Cancel();token.ThrowIfCancellationRequested();}
                throw new InvalidOperationException("growth premium migration failure after rebuild");
            }};
            if(cancel)await Check.ThrowsAsync<OperationCanceledException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,cts.Token));
            else await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            Check.Equal(prior,Image(db));Check.Equal("",Rows(db,"PRAGMA foreign_key_check"));
            Check.Equal("[25]",Rows(db,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        }
        using(var file=new HistoricalSqliteFile())
        using(var db=await V25(file))
        {
            Sql(db,"CREATE TABLE crystal_external(account TEXT,type INTEGER,FOREIGN KEY(account,type) REFERENCES local_account_premium(account,premium_type));INSERT INTO crystal_external VALUES('local',22)");
            string prior=Image(db);await Check.ThrowsAsync<InvalidDataException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default));
            Check.Equal(prior,Image(db));Check.Equal("[\"local\",22]",Rows(db,"SELECT * FROM crystal_external"));
        }
        using(var file=new HistoricalSqliteFile())
        using(var db=await V25(file))
        {
            Sql(db,"ALTER TABLE local_account_premium ADD COLUMN future_fact TEXT;UPDATE local_account_premium SET future_fact='preserve-future-owner'");
            string prior=Image(db);await Check.ThrowsAsync<InvalidDataException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,default));
            Check.Equal(prior,Image(db));Check.Equal("[25]",Rows(db,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
            Check.Equal("[2]",Rows(db,"SELECT count(*) FROM local_account_premium WHERE future_fact='preserve-future-owner'"));
        }
    }
}
