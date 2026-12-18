using System.Reflection;
using System.Text;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MySqlAssetJsonCacheTests
{
    private static readonly LocalItemTemplate Template = new(101,LocalItemKind.Equipment,9,64,13,1,50,1,1,new string('A',64))
        {WornSlotIsNative=true};
    private static readonly LocalItemAttributes Attributes = new(123456,40);
    private static readonly MethodInfo ReadItem = typeof(MySqlStateStore).GetMethod("ReadLocalItemAsset",
        BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance)!;

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("MySQL asset JSON cache reuses exact current SQL text and observes same-length edits and rollback",CurrentSqlAndRollback);
        yield return("MySQL asset JSON cache bounds entries and source bytes promotes recent entries and skips oversized documents",BoundedLru);
        yield return("MySQL asset JSON cache keeps frozen resource qualification and nested immutable attributes unchanged",FrozenQualification);
    }

    private static async Task CurrentSqlAndRollback()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(35));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(fixture);
        var store=new MySqlStateStore(lease);
        await using var db=await fixture.Factory.OpenAsync(token,dedicated:true);
        using(var create=db.CreateCommand())
        {
            create.CommandText="""
                CREATE TABLE synthetic_asset_json_cache (
                    id int PRIMARY KEY, template_json longblob NOT NULL,
                    attributes_json longblob NOT NULL, amount int NOT NULL DEFAULT 1
                ) ENGINE=InnoDB;
                INSERT INTO synthetic_asset_json_cache(id,template_json,attributes_json) VALUES(1,@template,@attributes)
                """;
            create.Parameters.AddWithValue("@template",JsonSerializer.SerializeToUtf8Bytes(Template));
            create.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(Attributes));
            await create.ExecuteNonQueryAsync(token);
        }
        var original=await ReadStored(store,db,null,token);
        var repeated=await ReadStored(store,db,null,token);
        Check.True(ReferenceEquals(original.Template,repeated.Template),"Identical SQL template documents should reuse their parsed value.");
        Check.True(ReferenceEquals(original.Attributes,repeated.Attributes),"Identical SQL attribute documents should reuse their parsed value.");
        var separate=await ReadStored(new MySqlStateStore(lease),db,null,token);
        Check.True(!ReferenceEquals(original.Template,separate.Template)&&!ReferenceEquals(original.Attributes,separate.Attributes),
            "Parsed asset documents belong to one store, not a process-wide cache.");

        string templateJson=JsonSerializer.Serialize(Template),attributesJson=JsonSerializer.Serialize(Attributes);
        string changedTemplate=JsonSerializer.Serialize(Template with {MaximumDurability=51});
        string changedAttributes=JsonSerializer.Serialize(Attributes with {Durability=41});
        Check.Equal(templateJson.Length,changedTemplate.Length);Check.Equal(attributesJson.Length,changedAttributes.Length);
        await PutStored(db,null,changedTemplate,changedAttributes,token);
        var changed=await ReadStored(store,db,null,token);
        Check.Equal((ushort)51,changed.Template.MaximumDurability);Check.Equal((ushort)41,changed.Attributes.Durability);
        Check.True(!ReferenceEquals(original.Template,changed.Template)&&!ReferenceEquals(original.Attributes,changed.Attributes));
        await using(var transaction=await db.BeginTransactionAsync(token))
        {
            await PutStored(db,transaction,JsonSerializer.Serialize(Template with {MaximumDurability=52}),
                JsonSerializer.Serialize(Attributes with {Durability=42}),token);
            var staged=await ReadStored(store,db,transaction,token);
            Check.Equal((ushort)52,staged.Template.MaximumDurability);Check.Equal((ushort)42,staged.Attributes.Durability);
            await transaction.RollbackAsync(token);
        }
        var rolledBack=await ReadStored(store,db,null,token);
        Check.Equal((ushort)51,rolledBack.Template.MaximumDurability);Check.Equal((ushort)41,rolledBack.Attributes.Durability);
        Check.True(ReferenceEquals(changed.Template,rolledBack.Template)&&ReferenceEquals(changed.Attributes,rolledBack.Attributes));

        // Unknown fields are part of the source key even when the known typed
        // values and the complete document lengths are identical.
        string opaqueTemplate=changedTemplate[..^1]+",\"Future\":\"A\"}";
        string opaqueAttributes=changedAttributes[..^1]+",\"Future\":\"A\"}";
        await PutStored(db,null,opaqueTemplate,opaqueAttributes,token);
        var opaque=await ReadStored(store,db,null,token);
        await PutStored(db,null,opaqueTemplate.Replace("\"Future\":\"A\"","\"Future\":\"B\"",StringComparison.Ordinal),
            opaqueAttributes.Replace("\"Future\":\"A\"","\"Future\":\"B\"",StringComparison.Ordinal),token);
        var edited=await ReadStored(store,db,null,token);
        Check.Equal(opaque.Template,edited.Template);Check.Equal(opaque.Attributes,edited.Attributes);
        Check.True(!ReferenceEquals(opaque.Template,edited.Template)&&!ReferenceEquals(opaque.Attributes,edited.Attributes),
            "Same-length unknown-field edits must not hit a normalized or partial document key.");
        using(var update=db.CreateCommand())
        {update.CommandText="UPDATE synthetic_asset_json_cache SET amount=2 WHERE id=1";Check.Equal(1,await update.ExecuteNonQueryAsync(token));}
        var current=await ReadStored(store,db,null,token);
        Check.Equal(2U,current.Count);Check.True(ReferenceEquals(edited.Template,current.Template)&&ReferenceEquals(edited.Attributes,current.Attributes));
    }

    private static async Task BoundedLru()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(35));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(fixture);
        await using var db=await fixture.Factory.OpenAsync(token,dedicated:true);
        string originalJson=JsonSerializer.Serialize(Template),attributesJson=JsonSerializer.Serialize(Attributes);
        var store=new MySqlStateStore(lease);
        var original=await ReadDocuments(store,db,originalJson,attributesJson,token);
        LocalItemAsset? oldest=null;
        // A shared attributes document plus 8191 templates fill the 8192-entry cap without thrashing large inventories.
        using(var fill=db.CreateCommand())
        {
            fill.CommandText="""
                CREATE TABLE synthetic_asset_json_fill (
                    id int PRIMARY KEY, template_json longblob NOT NULL
                ) ENGINE=InnoDB
                """;
            await fill.ExecuteNonQueryAsync(token);
            const int fillCount=8190;
            for(int start=0;start<fillCount;start+=200)
            {
                int batch=Math.Min(200,fillCount-start);
                var insert=db.CreateCommand();
                var sql=new StringBuilder("INSERT INTO synthetic_asset_json_fill(id,template_json) VALUES ");
                for(int j=0;j<batch;j++)
                {
                    if(j>0)sql.Append(',');
                    int idx=start+j;
                    sql.Append($"({idx},@t{j})");
                    insert.Parameters.AddWithValue($"@t{j}",Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Template with {TemplateId=(uint)(1000+idx)})));
                }
                insert.CommandText=sql.ToString();
                await insert.ExecuteNonQueryAsync(token);
                insert.Dispose();
            }
            fill.CommandText="SELECT @uid,template_json,1,0,9,@attributes,@raw,@detail FROM synthetic_asset_json_fill ORDER BY id";
            AddRowParameters(fill);
            fill.Parameters.AddWithValue("@attributes",Encoding.UTF8.GetBytes(attributesJson));
            await using var reader=await fill.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))
            {
                var row=(LocalItemAsset)ReadItem.Invoke(ReadItem.IsStatic?null:store,[reader,0])!;
                oldest??=row;
            }
        }
        Check.True(ReferenceEquals(original.Template,(await ReadDocuments(store,db,originalJson,attributesJson,token)).Template),
            "8192-entry cap must retain 1000+ distinct templates without thrashing.");
        await ReadDocuments(store,db,JsonSerializer.Serialize(Template with {TemplateId=20000}),attributesJson,token);
        Check.True(ReferenceEquals(original.Template,(await ReadDocuments(store,db,originalJson,attributesJson,token)).Template),
            "A recent template must survive eviction of the least recently used document.");
        var reloaded=await ReadDocuments(store,db,JsonSerializer.Serialize(Template with {TemplateId=1000}),attributesJson,token);
        Check.True(!ReferenceEquals(oldest!.Template,reloaded.Template),"Entry capacity must evict the oldest template.");
        Check.True(ReferenceEquals(original.Attributes,reloaded.Attributes));

        // The UTF-16 source budget is 16 MiB (8M chars) independently of the entry cap.
        var byteBounded=new MySqlStateStore(lease);
        string padded=originalJson[..^1]+",\"Opaque\":\""+new string('P',30000)+"\"}";
        var firstLarge=await ReadDocuments(byteBounded,db,padded,attributesJson,token);
        for(int i=0;i<280;i++)
            await ReadDocuments(byteBounded,db,padded[..^2]+i.ToString(System.Globalization.CultureInfo.InvariantCulture)+"\"}",attributesJson,token);
        var afterBytes=await ReadDocuments(byteBounded,db,padded,attributesJson,token);
        Check.True(!ReferenceEquals(firstLarge.Template,afterBytes.Template),"Source bytes must be bounded even below the entry cap.");
        string oversized=originalJson[..^1]+",\"Opaque\":\""+new string('X',33000)+"\"}";
        var firstOversized=await ReadDocuments(byteBounded,db,oversized,attributesJson,token);
        var secondOversized=await ReadDocuments(byteBounded,db,oversized,attributesJson,token);
        Check.Equal(firstOversized.Template,secondOversized.Template);
        Check.True(!ReferenceEquals(firstOversized.Template,secondOversized.Template),"A document above 64 KiB UTF-16 is parsed without retention.");
    }

    private sealed class QualifiedTemplates(LocalItemTemplate template) : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==template.TemplateId?template:null;
    }

    private static async Task FrozenQualification()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(35));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(fixture);
        await using var db=await fixture.Factory.OpenAsync(token,dedicated:true);
        var store=new MySqlStateStore(lease);
        var saved=Template with {Kind=LocalItemKind.Weapon,WornSlot=12,WornSlotIsNative=false,WeaponQualification=LocalWeaponQualification.Unknown};
        var qualified=saved with {WeaponQualification=new(true,[new(0,5)])};
        var attributes=Attributes with
        {
            MagicSeal=new(new(1,2,3),null,null,4,5,new string('B',64)),
            Mythology=new(new string('C',64),3,6,7,8)
        };
        string templateJson=JsonSerializer.Serialize(saved),attributesJson=JsonSerializer.Serialize(attributes);
        var before=await ReadDocuments(store,db,templateJson,attributesJson,token);
        store.BindWeaponTemplates(new QualifiedTemplates(qualified));
        var after=await ReadDocuments(store,db,templateJson,attributesJson,token);
        Check.True(ReferenceEquals(before.Template,after.Template)&&ReferenceEquals(before.Attributes,after.Attributes));
        Check.True(!after.Template.WeaponQualification.Verified,
            "A parse-only item memo must not replace frozen qualification with a bound catalog's permission.");
        var boundCold=new MySqlStateStore(lease);boundCold.BindWeaponTemplates(new QualifiedTemplates(qualified));
        Check.True(!(await ReadDocuments(boundCold,db,templateJson,attributesJson,token)).Template.WeaponQualification.Verified);
        var changed=after.Attributes with {MagicSeal=after.Attributes.MagicSeal! with {First=new(9,9,9)},Mythology=after.Attributes.Mythology! with {First=9}};
        Check.Equal((byte)9,changed.MagicSeal!.First.Id);Check.Equal((byte)9,changed.Mythology!.First);
        var unchanged=await ReadDocuments(store,db,templateJson,attributesJson,token);
        Check.Equal((byte)1,unchanged.Attributes.MagicSeal!.First.Id);Check.Equal((byte)6,unchanged.Attributes.Mythology!.First);
    }

    private static async Task PutStored(MySqlConnection db,MySqlTransaction? transaction,string template,string attributes,CancellationToken token)
    {
        using var sql=db.CreateCommand();sql.Transaction=transaction;
        sql.CommandText="UPDATE synthetic_asset_json_cache SET template_json=@template,attributes_json=@attributes WHERE id=1";
        sql.Parameters.AddWithValue("@template",Encoding.UTF8.GetBytes(template));sql.Parameters.AddWithValue("@attributes",Encoding.UTF8.GetBytes(attributes));
        Check.Equal(1,await sql.ExecuteNonQueryAsync(token));
    }

    private static async Task<LocalItemAsset> ReadStored(MySqlStateStore store,MySqlConnection db,MySqlTransaction? transaction,CancellationToken token)
    {
        using var sql=db.CreateCommand();sql.Transaction=transaction;
        sql.CommandText="SELECT @uid,template_json,amount,0,9,attributes_json,@raw,@detail FROM synthetic_asset_json_cache WHERE id=1";
        AddRowParameters(sql);return await ReadItemResult(store,sql,token);
    }

    private static async Task<LocalItemAsset> ReadDocuments(MySqlStateStore store,MySqlConnection db,string template,string attributes,CancellationToken token)
    {
        using var sql=db.CreateCommand();sql.CommandText="SELECT @uid,@template,1,0,9,@attributes,@raw,@detail";
        AddRowParameters(sql);sql.Parameters.AddWithValue("@template",Encoding.UTF8.GetBytes(template));
        sql.Parameters.AddWithValue("@attributes",Encoding.UTF8.GetBytes(attributes));return await ReadItemResult(store,sql,token);
    }

    private static void AddRowParameters(MySqlCommand sql)
    {
        sql.Parameters.AddWithValue("@uid",Encoding.ASCII.GetBytes("00112233445566778899aabbccddeeff"));
        sql.Parameters.AddWithValue("@raw",new byte[119]);sql.Parameters.AddWithValue("@detail",Array.Empty<byte>());
    }

    private static async Task<LocalItemAsset> ReadItemResult(MySqlStateStore store,MySqlCommand sql,CancellationToken token)
    {
        await using var reader=await sql.ExecuteReaderAsync(token);Check.True(await reader.ReadAsync(token));
        // The pre-cache static method is accepted so RED fails on missing reuse,
        // rather than failing to compile against an API introduced by the fix.
        return (LocalItemAsset)ReadItem.Invoke(ReadItem.IsStatic?null:store,[reader,0])!;
    }
}
