using MySqlConnector;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MySqlQuickChatSchemaTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("MySQL quick chat explicit schema3 upgrade and committed CREATE prefix preserve account facts",Upgrade);
        yield return("MySQL quick chat marked table loss drift and unowned prefix rows refuse repair",RejectDrift);
    }
    private static async Task Upgrade()
    {
        foreach(bool prefix in new[]{false,true})
        {
            await using var fixture=await MySqlTestDatabase.CreateAsync();
            var initial=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default);
            await using var db=await fixture.Factory.OpenAsync(default);
            await Sql(db,"INSERT INTO local_entry_accounts(account,phase,cera,game_options,hotkeys) VALUES('cloud:17',5,123,UNHEX(REPEAT('01',372)),X'4567'); UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1,writer_generation=17,format_version=3 WHERE singleton=1");
            if(!prefix)await Sql(db,"DROP TABLE local_account_quick_chat,local_account_adventure,local_guild_applications");
            var before=await MySqlSchemaMigrations.ReadStateAsync(db,null,"",default);
            // A committed CREATE prefix is not a published schema. Runtime must
            // not write chat rows before explicit maintenance publishes format4.
            await Check.ThrowsAsync<InvalidDataException>(async()=>
                await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db,before!.Modules,default));
            await Check.ThrowsAsync<InvalidDataException>(async()=>
            {await using var denied=await MySqlWriteLease.AcquireAsync(fixture.Factory,initial.DatabaseId,default);});
            Check.Equal(17L,await Scalar(db,"SELECT writer_generation FROM s9a1_storage_state"));
            await Check.ThrowsAsync<InvalidDataException>(async()=>{await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default,initial.DatabaseId);});
            Check.Equal(3L,await Scalar(db,"SELECT format_version FROM s9a1_storage_state"));
            var upgraded=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default,initial.DatabaseId,activeCloudOnly:true);
            Check.Equal(before,upgraded);Check.Equal((long)MySqlSchemaMigrations.FormatVersion,await Scalar(db,"SELECT format_version FROM s9a1_storage_state"));
            Check.Equal(1L,await Scalar(db,"SELECT COUNT(*) FROM local_entry_accounts WHERE account='cloud:17' AND cera=123 AND game_options=UNHEX(REPEAT('01',372)) AND hotkeys=X'4567'"));
            Check.Equal(0L,await Scalar(db,"SELECT COUNT(*) FROM local_account_quick_chat"));
            await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db,upgraded.Modules,default);
            Check.Equal(upgraded,await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default,initial.DatabaseId,activeCloudOnly:true));
        }
    }
    private static async Task RejectDrift()
    {
        foreach(int mode in new[]{0,1,2,3})
        {
            await using var fixture=await MySqlTestDatabase.CreateAsync();
            var initial=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default);
            await using var db=await fixture.Factory.OpenAsync(default);
            await Sql(db,"UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1");
            if(mode==0)await Sql(db,"DROP TABLE local_account_quick_chat");
            else
            {
                await Sql(db,"UPDATE s9a1_storage_state SET format_version=3 WHERE singleton=1");
                if(mode==1)await Sql(db,"ALTER TABLE local_account_quick_chat ADD COLUMN wrong int NULL");
                if(mode==2)await Sql(db,"INSERT INTO local_entry_accounts(account,phase,cera) VALUES('cloud:17',5,123); INSERT INTO local_account_quick_chat VALUES('cloud:17',X'',X'')");
                if(mode==3)await Sql(db,"DROP TABLE local_account_quick_chat; ALTER TABLE foundation_state ADD COLUMN wrong int NULL");
            }
            int count=(await MySqlSchemaValidator.ReadTablesAsync(db,default)).Count;
            await Check.ThrowsAsync<InvalidDataException>(async()=>{await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default,initial.DatabaseId,activeCloudOnly:true);});
            Check.Equal(count,(await MySqlSchemaValidator.ReadTablesAsync(db,default)).Count);
            Check.Equal(mode==0?(long)MySqlSchemaMigrations.FormatVersion:3L,await Scalar(db,"SELECT format_version FROM s9a1_storage_state"));
        }
    }
    private static async Task Sql(MySqlConnection db,string sql)
    {using var command=new MySqlCommand(sql,db);await command.ExecuteNonQueryAsync();}
    private static async Task<long> Scalar(MySqlConnection db,string sql)
    {using var command=new MySqlCommand(sql,db);return Convert.ToInt64(await command.ExecuteScalarAsync());}
}
