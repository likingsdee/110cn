using MySqlConnector;
using Serve100.Infrastructure.Storage;
using Serve100.LegacySqliteImport;
using Serve100.Tests;
using Assert=Serve100.Tests.Check;

internal static class RaidEmptyMapTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Legacy v35 empty target maps match current MySQL columns and keys in Full and Spool",Maps);
        yield return("Legacy v35 full and batched imports reject nonempty raid facts and verify empty ledgers",EmptyFacts);
        yield return("Legacy SQLite37 and unknown raid catalog facts remain unsupported",Unsupported);
    }
    private static async Task Maps()
    {
        using var source=await Fixture.CreateAsync(allModules:true);string hash=source.Hash();
        var captured=await SourceSnapshotPlanner.ReadSnapshotAsync(source.Path,hash,default);
        var full=SnapshotTargetMap.Full(captured,default);
        using var seal=await SealedSqliteSnapshot.OpenAsync(source.Path,hash,default);
        using var spool=SnapshotSpool.Create();
        var plan=await SourceSnapshotPlanner.ReadSnapshotIntoAsync(seal,spool,default);
        var order=spool.Complete(plan);var batches=spool.ReadBatches(order,default).ToArray();
        Assert.True(full.Select(table=>table.Name).SequenceEqual(order));
        var raids=full.Where(table=>table.Name.StartsWith("local_raid_",StringComparison.Ordinal)).ToArray();
        Assert.Equal(7,raids.Length);
        var defaults=SnapshotTargetMap.EmptyAccountAndGuildTables().Concat(SnapshotTargetMap.EmptyRaidTables())
            .Select(table=>table.Name).ToHashSet(StringComparer.Ordinal);
        await using var target=await MySqlTestDatabase.CreateAsync();
        await MySqlSchemaMigrations.PrepareAsync(target.Factory,["foundation","counter","adjustment","local-entry"],default);
        await using var db=await target.Factory.OpenAsync(default);
        foreach(var table in full.Where(table=>defaults.Contains(table.Name)))
        {
            Assert.Equal(0,table.Rows.Count);
            var batch=batches.Single(batch=>batch.Table.Name==table.Name);Assert.Equal(0,batch.Table.Rows.Count);
            Assert.Bytes(table.Digest(default),batch.Table.Digest(default));
            using var query=new MySqlCommand("SELECT COLUMN_NAME,DATA_TYPE FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@table ORDER BY ORDINAL_POSITION",db);
            query.Parameters.AddWithValue("@table",table.Name);int index=0;
            using(var rows=await query.ExecuteReaderAsync())while(await rows.ReadAsync())
            {
                var column=table.Columns[index++];Assert.Equal(rows.GetString(0),column.Name);
                Assert.Equal(rows.GetString(1) switch
                    {"bigint" or "int"=>ImportField.Integer,"binary" or "varbinary" or "mediumblob" or "longblob"=>ImportField.Bytes,_=>ImportField.Unicode},column.Field);
            }
            Assert.Equal(table.Columns.Length,index);
            query.CommandText="SELECT COLUMN_NAME FROM information_schema.KEY_COLUMN_USAGE WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@table AND CONSTRAINT_NAME='PRIMARY' ORDER BY ORDINAL_POSITION";
            var keys=new List<string>();using(var rows=await query.ExecuteReaderAsync())while(await rows.ReadAsync())keys.Add(rows.GetString(0));
            Assert.True(keys.SequenceEqual(table.Keys.Select(key=>table.Columns[key].Name)));
        }
        Assert.Equal(hash,source.Hash());
    }
    private static async Task EmptyFacts()
    {
        foreach(bool batched in new[]{false,true})
        {
            using var source=await Fixture.CreateAsync(allModules:true);string hash=source.Hash();
            await using var target=await MySqlTestDatabase.CreateAsync();
            var state=await MySqlSchemaMigrations.PrepareAsync(target.Factory,["foundation","counter","adjustment","local-entry"],default);
            await using var db=await target.Factory.OpenAsync(default);
            await Mutate("INSERT INTO local_raid_completions VALUES(REPEAT('a',32),0,'{}')");
            await Assert.ThrowsAsync<InvalidDataException>(Import);
            Assert.Equal(state,(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",default))!);
            Assert.Equal(0L,await Count("local_entry_characters"));Assert.Equal(0L,await Count("s9a1_import_ledger"));
            await Mutate("DELETE FROM local_raid_completions");await Import();await Import();
            // v35 keeps the mailbox in the character document. A row in the newer table
            // must invalidate a read-only replay without changing historical ledger digests.
            await Mutate("INSERT INTO local_character_mail_rows(character_id,kind,entry_key,position,payload) VALUES(7,0,X'',0,REPEAT('a',32))");
            await Assert.ThrowsAsync<InvalidDataException>(Import);
            Assert.Equal(1L,await Count("local_character_mail_rows"));
            await Mutate("DELETE FROM local_character_mail_rows");await Import();
            var captured=await SourceSnapshotPlanner.ReadSnapshotAsync(source.Path,hash,default);
            foreach(var table in SnapshotTargetMap.Full(captured,default).Where(t=>t.Name.StartsWith("local_raid_",StringComparison.Ordinal)))
            {
                Assert.Equal(0L,await Count(table.Name));
                using var query=new MySqlCommand("SELECT row_count,payload_sha256 FROM s9a1_import_ledger WHERE table_name=@table",db);
                query.Parameters.AddWithValue("@table",table.Name);using var row=await query.ExecuteReaderAsync();
                Assert.True(await row.ReadAsync());Assert.Equal(0L,row.GetInt64(0));Assert.Bytes(table.Digest(default),row.GetFieldValue<byte[]>(1));
                Assert.True(!await row.ReadAsync());
            }
            await Mutate("INSERT INTO local_raid_completions VALUES(REPEAT('b',32),0,'{}')");
            await Assert.ThrowsAsync<InvalidDataException>(Import);Assert.Equal(hash,source.Hash());
            async Task Import()
            {
                if(batched)await SnapshotBatchImport.ImportAsync(source.Path,hash,null,target.Factory,state.DatabaseId,default);
                else await SnapshotRehearsal.ImportAsync(source.Path,hash,target.Factory,state.DatabaseId,default);
            }
            async Task Mutate(string sql){using var query=new MySqlCommand(sql,db);await query.ExecuteNonQueryAsync();}
            async Task<long> Count(string table){using var query=new MySqlCommand($"SELECT COUNT(*) FROM `{table}`",db);return Convert.ToInt64(await query.ExecuteScalarAsync());}
        }
    }
    private static async Task Unsupported()
    {
        using var source=await Fixture.CreateAsync();
        source.Execute("UPDATE next_schema_modules SET version=37 WHERE module='local-entry'");
        string hash=source.Hash();await Assert.ThrowsAsync<InvalidDataException>(async()=>{await SourceSnapshotPlanner.BuildAsync(source.Path,hash,default);});
        Assert.Equal(hash,source.Hash());
        source.Execute("UPDATE next_schema_modules SET version=35 WHERE module='local-entry'; CREATE TABLE local_raid_completions(raid_id TEXT PRIMARY KEY,manifest TEXT); INSERT INTO local_raid_completions VALUES('old','{}')");
        hash=source.Hash();await Assert.ThrowsAsync<InvalidDataException>(async()=>{await SourceSnapshotPlanner.BuildAsync(source.Path,hash,default);});Assert.Equal(hash,source.Hash());
    }
}
