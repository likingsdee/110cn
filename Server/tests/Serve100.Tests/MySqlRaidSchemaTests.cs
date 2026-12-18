using System.Security.Cryptography;
using System.Text;
using MySqlConnector;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MySqlRaidSchemaTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("MySQL raid schema upgrades every committed CREATE prefix without changing old rows catalog or lifecycle",Prefixes);
        yield return("MySQL raid schema rejects drift and nonprefix objects before adding tables",RejectDrift);
        yield return("MySQL raid schema requires the actual maintenance advisory lock",MaintenanceLock);
        yield return("MySQL raid normal writer rejects loss of each individual ledger",MissingRuntimeLedger);
    }
    private static async Task Prefixes()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(110));var token=deadline.Token;
        foreach(int prefix in Enumerable.Range(0,MySqlSchemaDefinition.RaidTables.Count+1))
        {
            await using var fixture=await MySqlTestDatabase.CreateAsync(token);
            var initial=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],token);
            await using var db=await fixture.Factory.OpenAsync(token);
            await Sql(db,"INSERT INTO local_entry_accounts(account,phase,cera) VALUES('cloud:17',5,123); INSERT INTO foundation_key_buckets VALUES(REPEAT(X'01',32)); INSERT INTO foundation_state VALUES(REPEAT(X'01',32),1,X'6B',X'007B20467574757265207DFF'); UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1,writer_generation=17 WHERE singleton=1",token);
            initial=(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",token))!;
            foreach(var table in MySqlSchemaDefinition.RaidTables.Reverse())await Sql(db,$"DROP TABLE `{table.Name}`",token);
            foreach(var table in MySqlSchemaDefinition.RaidTables.Take(prefix))
                await Sql(db,MySqlSchemaDefinition.RaidTableWithIdentity(table).CreateSql,token);
            string before=await OldFacts(db,token);
            if(prefix<MySqlSchemaDefinition.RaidTables.Count)
                await Check.ThrowsAsync<InvalidDataException>(async()=>{await using var refused=await MySqlWriteLease.AcquireAsync(fixture.Factory,initial.DatabaseId,token);});
            var result=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],token,initial.DatabaseId,activeCloudOnly:true);
            Check.Equal(initial,result);Check.Equal(before,await OldFacts(db,token));
            await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db,result.Modules,token);
            foreach(var table in MySqlSchemaDefinition.RaidTables)
            {using var c=new MySqlCommand($"SELECT COUNT(*) FROM `{table.Name}`",db);Check.Equal(0L,Convert.ToInt64(await c.ExecuteScalarAsync(token)));}
            Check.Equal(result,await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],token,initial.DatabaseId,activeCloudOnly:true));
        }
    }
    private static async Task RejectDrift()
    {
        foreach(bool nonprefix in new[]{false,true})
        {
            await using var fixture=await MySqlTestDatabase.CreateAsync();
            var initial=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default);
            await using var db=await fixture.Factory.OpenAsync(default);
            await Sql(db,"UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1",default);
            foreach(var table in MySqlSchemaDefinition.RaidTables.Reverse())await Sql(db,$"DROP TABLE `{table.Name}`",default);
            if(nonprefix)await Sql(db,MySqlSchemaDefinition.RaidTableWithIdentity(MySqlSchemaDefinition.RaidTables[2]).CreateSql,default);
            else{await Sql(db,MySqlSchemaDefinition.RaidTableWithIdentity(MySqlSchemaDefinition.RaidTables[0]).CreateSql,default);await Sql(db,"ALTER TABLE local_raid_attempts ADD COLUMN wrong int NULL",default);}
            int count=(await MySqlSchemaValidator.ReadTablesAsync(db,default)).Count;
            await Check.ThrowsAsync<InvalidDataException>(async()=>{await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default,initial.DatabaseId,activeCloudOnly:true);});
            Check.Equal(count,(await MySqlSchemaValidator.ReadTablesAsync(db,default)).Count);
        }
    }
    private static async Task MaintenanceLock()
    {
        await using var fixture=await MySqlTestDatabase.CreateAsync();
        await using var holder=await fixture.Factory.OpenAsync(default,dedicated:true);
        await MySqlSchemaMigrations.AcquireMaintenanceLockAsync(holder,MySqlSchemaMigrations.LockName(fixture.Factory),default);
        await Check.ThrowsAsync<InvalidOperationException>(async()=>{await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default);});
        Check.Equal(0,(await MySqlSchemaValidator.ReadTablesAsync(holder,default)).Count);
    }
    private static async Task MissingRuntimeLedger()
    {
        foreach(var table in MySqlSchemaDefinition.RaidTables)
        {
            await using var fixture=await MySqlTestDatabase.CreateAsync();
            var state=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default);
            await using var db=await fixture.Factory.OpenAsync(default);
            await Sql(db,"UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1",default);
            // Disabling FK checks is scoped only to this independent fixture's
            // corruption setup. Runtime must reject the lost physical ledger.
            await Sql(db,$"SET FOREIGN_KEY_CHECKS=0; DROP TABLE `{table.Name}`; SET FOREIGN_KEY_CHECKS=1",default);
            await Check.ThrowsAsync<InvalidDataException>(async()=>{await using var refused=await MySqlWriteLease.AcquireAsync(fixture.Factory,state.DatabaseId,default);});
            Check.True(!(await MySqlSchemaValidator.ReadTablesAsync(db,default)).ContainsKey(table.Name));
        }
    }
    private static async Task<string> OldFacts(MySqlConnection db,CancellationToken token)
    {
        var content=new StringBuilder();
        foreach(string table in (await MySqlSchemaValidator.ReadTablesAsync(db,token)).Keys.Where(n=>!n.StartsWith("local_raid_",StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var c=new MySqlCommand($"SHOW CREATE TABLE `{table}`",db);
            using(var row=await c.ExecuteReaderAsync(token)){await row.ReadAsync(token);content.Append(row.GetString(1));}
            c.CommandText=$"SELECT * FROM `{table}`";var facts=new List<string>();
            using(var rows=await c.ExecuteReaderAsync(token))while(await rows.ReadAsync(token))
                facts.Add(string.Join('|',Enumerable.Range(0,rows.FieldCount).Select(i=>rows.IsDBNull(i)?"null":rows.GetValue(i) is byte[] bytes?"b:"+Convert.ToHexString(bytes):"v:"+Convert.ToBase64String(Encoding.UTF8.GetBytes(Convert.ToString(rows.GetValue(i),System.Globalization.CultureInfo.InvariantCulture)!)))));
            foreach(string fact in facts.Order(StringComparer.Ordinal))content.Append('\n').Append(fact);
        }
        using var triggers=new MySqlCommand("SELECT TRIGGER_NAME,ACTION_STATEMENT FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA=DATABASE() ORDER BY TRIGGER_NAME",db);
        using(var rows=await triggers.ExecuteReaderAsync(token))while(await rows.ReadAsync(token))content.Append(rows.GetString(0)).Append(rows.GetString(1));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content.ToString())));
    }
    private static async Task Sql(MySqlConnection db,string text,CancellationToken token)
    {using var c=new MySqlCommand(text,db);await c.ExecuteNonQueryAsync(token);}
}
