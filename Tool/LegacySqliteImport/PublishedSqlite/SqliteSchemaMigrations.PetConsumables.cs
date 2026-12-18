using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    private static async Task UpgradePetConsumablesAsync(SqliteConnection db,SqliteTransaction tx,CancellationToken token)
    {
        static string Quote(string name)=>"\""+name.Replace("\"","\"\"")+"\"";
        var tables=new List<string>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="SELECT name FROM sqlite_schema WHERE type='table' AND name<>'local_item_assets'";
            using var rows=await read.ExecuteReaderAsync(token);while(await rows.ReadAsync(token))tables.Add(rows.GetString(0));
        }
        foreach(string table in tables)
        {
            using var read=db.CreateCommand();read.Transaction=tx;read.CommandText="PRAGMA foreign_key_list("+Quote(table)+")";
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))if(string.Equals(rows.GetString(2),"local_item_assets",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("External item foreign keys require an explicit pet-supplies migration");
        }
        string ddl;
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="SELECT sql FROM sqlite_schema WHERE type='table' AND name='local_item_assets'";
            ddl=(string?)await read.ExecuteScalarAsync(token)??throw new InvalidDataException("Pet supplies item table is absent");
        }
        var location=new Regex(@"location\s+IN\s*\(\s*0\s*,\s*2\s*,\s*3\s*,\s*12\s*,\s*44\s*,\s*45\s*,\s*255\s*\)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        if(location.Matches(ddl).Count!=1)throw new InvalidDataException("Pet supplies location constraint differs from its published schema");
        string widened=location.Replace(ddl,"location IN (0,2,3,7,12,44,45,255)");
        int close=widened.LastIndexOf(')');
        if(close<0)throw new InvalidDataException("Pet supplies table definition is incomplete");
        widened=widened.Insert(close,",CHECK(location<>7 OR (slot BETWEEN 216 AND 271 AND COALESCE(json_type(template_json,'$.PetConsumable'),'null')='true' AND COALESCE(json_extract(template_json,'$.Kind'),-1)=2))");
        var columns=new List<string>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="PRAGMA table_info(local_item_assets)";
            using var rows=await read.ExecuteReaderAsync(token);while(await rows.ReadAsync(token))columns.Add(Quote(rows.GetString(1)));
        }
        string columnList="rowid,"+string.Join(',',columns);
        async Task<Dictionary<long,object[]>> Snapshot()
        {
            using var read=db.CreateCommand();read.Transaction=tx;read.CommandText="SELECT "+columnList+" FROM local_item_assets";
            using var rows=await read.ExecuteReaderAsync(token);var result=new Dictionary<long,object[]>();
            while(await rows.ReadAsync(token)){var row=new object[rows.FieldCount];rows.GetValues(row);result.Add(rows.GetInt64(0),row);}return result;
        }
        var originalRows=await Snapshot();
        var extras=new List<(string Type,string Name,string Sql)>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="""
                SELECT type,name,sql FROM sqlite_schema
                WHERE ((tbl_name='local_item_assets' AND type IN ('trigger','index')) OR type IN ('view','trigger'))
                    AND name NOT GLOB 'sqlite_*' ORDER BY type,name;
                """;
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))extras.Add((rows.GetString(0),rows.GetString(1),rows.GetString(2)));
        }
        await ExecuteAsync(db,tx,"ALTER TABLE local_item_assets RENAME TO next_item_assets_v16;"+widened+";",token);
        await ExecuteAsync(db,tx,"INSERT INTO local_item_assets("+columnList+") SELECT "+columnList+
            " FROM next_item_assets_v16; DROP TABLE next_item_assets_v16;",token);
        foreach(var extra in extras)await ExecuteAsync(db,tx,"DROP "+extra.Type+" IF EXISTS "+Quote(extra.Name)+";",token);
        foreach(var extra in extras.OrderBy(x=>x.Type=="view"?0:x.Type=="index"?1:2))await ExecuteAsync(db,tx,extra.Sql,token);

        var changes=new List<(long Row,long Character,string Before,string After,ushort Slot)>();
        var counts=new Dictionary<long,int>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="SELECT gameplay_json FROM local_entry_characters";
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))
            {
                var profile=JsonSerializer.Deserialize<LocalGameplayProfile>(rows.GetString(0))??throw new InvalidDataException("Saved gameplay profile is absent");
                foreach(var reserved in profile.ReservedAssets())
                    if(TryMigratePetSupplyTemplate(JsonSerializer.SerializeToNode(reserved.Template)!.AsObject()))
                        throw new InvalidDataException("Legacy pet supplies in committed mail escrow require an explicit receipt-preserving migration");
            }
        }
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="SELECT rowid,character_id,template_json,location,slot FROM local_item_assets ORDER BY character_id,slot,rowid";
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))
            {
                token.ThrowIfCancellationRequested();string before=rows.GetString(2);
                var node=JsonNode.Parse(before) as JsonObject??throw new InvalidDataException("Pet supplies migration requires object template metadata");
                if(!TryMigratePetSupplyTemplate(node))continue;
                if(rows.IsDBNull(1)||rows.GetInt64(3)!=0||rows.GetInt64(4) is not (>=3 and <=8 or >=65 and <=120))
                    throw new InvalidDataException("Legacy pet supplies outside the confirmed character bag require an explicit owner migration");
                long character=rows.GetInt64(1);int count=counts.GetValueOrDefault(character);
                if(count>=56)throw new InvalidDataException("Pet supplies migration exceeds the native 56-slot capacity");
                counts[character]=count+1;
                changes.Add((rows.GetInt64(0),character,before,node.ToJsonString(),checked((ushort)(216+count))));
            }
        }
        foreach(var row in changes)
        {
            token.ThrowIfCancellationRequested();using var update=db.CreateCommand();update.Transaction=tx;
            update.CommandText="UPDATE local_item_assets SET template_json=$next,location=7,slot=$slot WHERE rowid=$row AND character_id=$character AND template_json=$before AND location=0";
            update.Parameters.AddWithValue("$next",row.After);update.Parameters.AddWithValue("$slot",row.Slot);
            update.Parameters.AddWithValue("$row",row.Row);update.Parameters.AddWithValue("$character",row.Character);update.Parameters.AddWithValue("$before",row.Before);
            if(await update.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Pet supplies migration lost its exact source instance");
            var expected=originalRows[row.Row];expected[columns.IndexOf(Quote("template_json"))+1]=row.After;
            expected[columns.IndexOf(Quote("location"))+1]=7L;expected[columns.IndexOf(Quote("slot"))+1]=(long)row.Slot;
        }
        var actualRows=await Snapshot();
        static bool EqualValue(object left,object right)=>left is byte[] a&&right is byte[] b?a.AsSpan().SequenceEqual(b):Equals(left,right);
        if(originalRows.Count!=actualRows.Count||originalRows.Any(pair=>!actualRows.TryGetValue(pair.Key,out var row)
            ||pair.Value.Length!=row.Length||pair.Value.Where((value,index)=>!EqualValue(value,row[index])).Any()))
            throw new InvalidDataException("Pet supplies migration changed an unrelated saved asset field or identity");
    }

    private static bool TryMigratePetSupplyTemplate(JsonObject node)
    {
        var saved=node.Deserialize<LocalItemTemplate>()??throw new InvalidDataException("Saved item template is absent");
        string? hash=saved.TemplateId switch
        {
            24=>"D97E7135ECC340125353D204211E7BEC3E77B7EE2ADA5FAE7F9751F34E477A8F",
            25=>"74210002B066B4B558DD392D7B7603B9FA82AC0BE5E6C1B6C68CC0FC6BE5381C",
            _=>null
        };
        if(hash is null||saved.ResourceHash!=hash)return false;
        var legacy=new LocalItemTemplate(saved.TemplateId,LocalItemKind.Stackable,65,120,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,hash)
            {PvfGiftItem=true,WeaponQualification=LocalWeaponQualification.None};
        if(saved!=legacy)throw new InvalidDataException("Confirmed pet supply resource has unexpected saved template metadata");
        // Preserve every other JSON field, including fields from later/independent owners.
        node["FirstBagSlot"]=216;node["LastBagSlot"]=271;node["PetConsumable"]=true;
        return true;
    }
}
