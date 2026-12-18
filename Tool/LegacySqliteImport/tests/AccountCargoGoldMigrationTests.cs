using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class AccountCargoGoldMigrationTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Account cargo gold schema30 upgrade defaults constraints DDL rollback and restart",Migration);
    }

    private static SqliteConnection Open(string path)
    {
        var db=new SqliteConnection(new SqliteConnectionStringBuilder
            {DataSource=SqliteWindowsLoader.DatabasePath(path),Pooling=false}.ToString());
        db.Open();
        return db;
    }

    private static long Number(SqliteConnection db,string sql)
    {
        using var command=db.CreateCommand();
        command.CommandText=sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static string Facts(string path,bool legacyReceipts=false)
    {
        using var db=Open(path);
        using var command=db.CreateCommand();
        string receipt=legacyReceipts?"receipts_json":
            "(SELECT r.receipts_json FROM local_character_receipts r WHERE r.character_id=local_entry_characters.id)";
        command.CommandText="SELECT revision,level,stats_json,gameplay_json,gold,coin,"+receipt+" FROM local_entry_characters";
        using var rows=command.ExecuteReader();
        Check.True(rows.Read());
        var values=new object[rows.FieldCount];
        rows.GetValues(values);
        Check.True(!rows.Read());
        return JsonSerializer.Serialize(values);
    }

    private static async Task Migration()
    {
        using var source=await WorkCopyUpgradeTests.UpgradeFiles.CreateAsync(30,marked:true);
        source.Execute(source.Source,"""
            UPDATE local_entry_accounts SET cargo_capacity=1;
            UPDATE local_entry_characters SET gold=3000000,receipts_json='{"future":{"Amount":18446744073709551615}}';
            """);
        string before=Facts(source.Source,legacyReceipts:true);
        var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();
        int index=Array.FindIndex(steps,step=>step.Version==31);
        var published=steps[index];
        steps[index]=published with {Apply=async(db,transaction,token)=>
        {
            await published.Apply(db,transaction,token);
            throw new InvalidOperationException("synthetic bank migration failure");
        }};
        using(var db=Open(source.Source))
        {
            await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            Check.Equal(30L,Number(db,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
            Check.Equal(0L,Number(db,"SELECT count(*) FROM pragma_table_info('local_entry_accounts') WHERE name='cargo_gold'"));
        }
        Check.Equal(before,Facts(source.Source,legacyReceipts:true));
        var store=new SqliteStateStore(source.Source);
        await store.InitializeLocalEntryAsync(default);
        using(var db=Open(source.Source))
        {
            Check.Equal(0L,Number(db,"SELECT cargo_gold FROM local_entry_accounts"));
            Check.Equal((long)steps.Length,Number(db,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        }
        foreach(string value in new[]{"-1","2147483648","1.5"})
            Check.Throws<SqliteException>(()=>source.Execute(source.Source,$"UPDATE local_entry_accounts SET cargo_gold={value}"));
        Check.Equal(before,Facts(source.Source));
        await store.InitializeLocalEntryAsync(default);
        Check.Equal(before,Facts(source.Source));
    }
}
