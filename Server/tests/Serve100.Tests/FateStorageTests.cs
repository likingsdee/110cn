using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class FateStorageTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Fate ordinary asset movement and grants cannot escape the dedicated collection",Movement);
        yield return("Fate100 saved characters retain mainline level100 U64 progression and reject level101",Progression);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Fate collection44 uses shared account ownership exact UID core and strict SQL constraints",Collection);
    }
    private static LocalItemTemplate Template=>new(490023189,LocalItemKind.Stackable,121,176,ushort.MaxValue,1,0,1,ushort.MaxValue,new string('A',64)){FateCollection=true};
    private static async Task Collection()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);
        LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        for(int i=0;i<2;i++)using(var write=await store.PrepareCreateAsync(account,"Collect"+(char)('A'+i),new(0,new(ImmutableDictionary<string,long>.Empty),new string('A',64)),1,default)){write.Commit();account=write.Proposed;}
        Guid uid=Guid.NewGuid();byte[] core=Enumerable.Range(0,119).Select(i=>(byte)i).ToArray();
        await using(var db=await database.Factory.OpenAsync(default))
        {
            await using(var transaction=await db.BeginTransactionAsync())
            {
                using var insert=db.CreateCommand();insert.Transaction=transaction;
                insert.CommandText="""
                    INSERT INTO local_asset_uid_registry(uid) VALUES(@uid);
                    INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                    VALUES(NULL,@instance,@template,1,44,0,@attributes,@raw,X'');
                    """;
                insert.Parameters.Add("@uid",MySqlDbType.Binary).Value=Convert.FromHexString(uid.ToString("N"));
                insert.Parameters.Add("@instance",MySqlDbType.VarBinary).Value=Encoding.ASCII.GetBytes(uid.ToString("N"));
                insert.Parameters.Add("@template",MySqlDbType.LongBlob).Value=JsonSerializer.SerializeToUtf8Bytes(Template);
                insert.Parameters.Add("@attributes",MySqlDbType.LongBlob).Value=JsonSerializer.SerializeToUtf8Bytes(new LocalItemAttributes(0,0));
                insert.Parameters.Add("@raw",MySqlDbType.VarBinary).Value=core;
                await insert.ExecuteNonQueryAsync();await transaction.CommitAsync();
            }
            string original=await CollectionRow(db);
            foreach(var (change,constraint) in new[]{("count=2","chk_11"),("slot=24","chk_11"),("character_id=1","chk_10"),("template_json='{}'","chk_11")})
            {
                using var update=db.CreateCommand();update.CommandText="UPDATE local_item_assets SET "+change+" WHERE location=44";
                try
                {
                    await update.ExecuteNonQueryAsync();
                    throw new InvalidOperationException("Collection44 SQL constraint accepted an invalid row");
                }
                catch(MySqlException error)
                {
                    Check.Equal(3819,error.Number);
                    Check.True(error.Message.Contains("local_item_assets_"+constraint,StringComparison.Ordinal));
                }
                Check.Equal(original,await CollectionRow(db));
            }
        }
        foreach(var character in account.Characters)
        {
            if(account.Selected is not null)
                using(var roster=await store.PrepareSaveAsync(account,account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,default))
                {roster.Commit();account=roster.Proposed;}
            using(var select=await store.PrepareSaveAsync(account,account with {Selected=character,Phase=LocalEntryPhase.TownReady},false,default)){select.Commit();account=select.Proposed;}
            var assets=await store.ReadAssetsAsync(account,default);var collectible=assets.Items.Single();
            Check.Equal(uid,collectible.InstanceId);Check.Bytes(core,collectible.Raw119.ToArray());Check.Equal((byte)44,collectible.Location);
            var removal=assets with {Items=[]};await Check.ThrowsAsync<InvalidDataException>(async()=>
            {using var write=await store.PrepareGameplayChangeAsync(account,assets,character,removal,default);});
        }
    }
    private static async Task<string> CollectionRow(MySqlConnection db)
    {
        using var read=db.CreateCommand();
        read.CommandText="""
            SELECT a.account,a.character_id,a.instance_id,a.template_json,a.count,a.location,a.slot,a.attributes_json,a.raw119,a.detail,r.uid
            FROM local_item_assets a JOIN local_asset_uid_registry r ON r.uid=UNHEX(a.instance_id) WHERE a.location=44
            """;
        await using var row=await read.ExecuteReaderAsync();
        Check.True(await row.ReadAsync());var values=new object[row.FieldCount];row.GetValues(values);
        Check.True(!await row.ReadAsync());return JsonSerializer.Serialize(values);
    }
    private static Task Movement()
    {
        var character=new LocalCharacter(1,0,"Synthetic",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),135,0,454,207,5,0,new string('A',64));
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var item=new LocalItemAsset(Guid.NewGuid(),Template,1,44,0,new(0,0),new byte[119].ToImmutableArray(),[]);
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,1,0,[]){Items=[item]};LocalAssetsRules.Validate(assets,account);
        Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanGrant(account,assets,new LocalAssetGrant(Template,1,new(0,0))));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,assets,new(1,44,0,Template.TemplateId,1,0,121,0,0,uint.MaxValue,0,0)));
        Check.Throws<InvalidDataException>(()=>LocalItemRules.Validate(item with {Location=0,Slot=121},assets));
        return Task.CompletedTask;
    }
    private static Task Progression()
    {
        var profile=LocalProgressionState.Empty with {Sp=100,Hp=100,Mp=100};var stats=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty.Add("hp_max",1000));
        var result=LocalProgressionRules.AddExperience(0,99,stats,profile,9900,new LocalGameplayRulesTests.ProgressionCatalog());
        Check.Equal((byte)100,result.Level);Check.Equal((ushort)300,result.Progression.Sp);Check.Equal(profile.Fatigue,result.Progression.Fatigue);
        var capped=LocalProgressionRules.AddExperience(0,100,result.Stats,result.Progression,uint.MaxValue,new LocalGameplayRulesTests.ProgressionCatalog());
        Check.Equal((byte)100,capped.Level);Check.Equal(result.Progression.Sp,capped.Progression.Sp);
        Check.Equal(9900UL+uint.MaxValue,capped.Progression.Experience);
        Check.Throws<InvalidDataException>(()=>LocalProgressionRules.AddExperience(0,101,stats,profile,1,new LocalGameplayRulesTests.ProgressionCatalog()));
        return Task.CompletedTask;
    }
}
