using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    private static async Task UpgradeMedalInventoryAsync(SqliteConnection db,SqliteTransaction tx,CancellationToken token)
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
                throw new InvalidDataException("External item foreign keys require an explicit medal inventory migration");
        }
        string ddl;
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="SELECT sql FROM sqlite_schema WHERE type='table' AND name='local_item_assets'";
            ddl=(string?)await read.ExecuteScalarAsync(token)??throw new InvalidDataException("Medal inventory table is absent");
        }
        var location=new Regex(@"location\s+IN\s*\(\s*0\s*,\s*2\s*,\s*3\s*,\s*7\s*,\s*12\s*,\s*44\s*,\s*45\s*,\s*255\s*\)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        if(location.Matches(ddl).Count!=1)throw new InvalidDataException("Medal inventory location constraint differs from its published schema");
        string widened=location.Replace(ddl,"location IN (0,2,3,7,12,38,44,45,255)");
        int close=widened.LastIndexOf(')');
        if(close<0)throw new InvalidDataException("Medal inventory table definition is incomplete");
        widened=widened.Insert(close,",CHECK(location<>38 OR (slot BETWEEN 0 AND 55 AND count=1 AND COALESCE(json_extract(template_json,'$.Kind'),-1)=1 AND COALESCE(json_type(template_json,'$.WornSlotIsNative'),'null')='true' AND COALESCE(json_extract(template_json,'$.WornSlot'),-1)=32))");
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
        var originalRows=await Snapshot();var extras=new List<(string Type,string Name,string Sql)>();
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
        await ExecuteAsync(db,tx,"ALTER TABLE local_item_assets RENAME TO next_item_assets_v24;"+widened+";",token);
        await ExecuteAsync(db,tx,"INSERT INTO local_item_assets("+columnList+") SELECT "+columnList+
            " FROM next_item_assets_v24; DROP TABLE next_item_assets_v24;",token);
        foreach(var extra in extras)await ExecuteAsync(db,tx,"DROP "+extra.Type+" IF EXISTS "+Quote(extra.Name)+";",token);
        foreach(var extra in extras.OrderBy(x=>x.Type=="view"?0:x.Type=="index"?1:2))await ExecuteAsync(db,tx,extra.Sql,token);
        var changes=new List<(long Row,long Character,long OldSlot,int Slot)>();var counts=new Dictionary<long,int>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="SELECT rowid,character_id,template_json,slot,count FROM local_item_assets WHERE location=0 ORDER BY character_id,slot,rowid";
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))
            {
                var template=JsonSerializer.Deserialize<LocalItemTemplate>(rows.GetString(2))??throw new InvalidDataException("Saved item template is absent");
                if(!LocalMedalInventory.IsMedal(template))continue;
                if(rows.IsDBNull(1)||!LocalItemRules.ValidTemplate(template)||rows.GetInt64(4)!=1||rows.GetInt64(3) is <9 or >64)
                    throw new InvalidDataException("Legacy medal does not match the supported ordinary acquisition shape");
                long character=rows.GetInt64(1);int slot=counts.GetValueOrDefault(character);
                if(slot>LocalMedalInventory.LastSlot)throw new InvalidDataException("Medal migration exceeds the native56-slot partition");
                counts[character]=slot+1;changes.Add((rows.GetInt64(0),character,rows.GetInt64(3),slot));
            }
        }
        foreach(var row in changes)
        {
            using var update=db.CreateCommand();update.Transaction=tx;
            update.CommandText="UPDATE local_item_assets SET location=38,slot=$slot WHERE rowid=$row AND character_id=$character AND location=0 AND slot=$before";
            update.Parameters.AddWithValue("$slot",row.Slot);update.Parameters.AddWithValue("$row",row.Row);
            update.Parameters.AddWithValue("$character",row.Character);update.Parameters.AddWithValue("$before",row.OldSlot);
            if(await update.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Medal migration lost its source instance");
            var expected=originalRows[row.Row];expected[columns.IndexOf(Quote("location"))+1]=38L;expected[columns.IndexOf(Quote("slot"))+1]=(long)row.Slot;
        }
        var actualRows=await Snapshot();
        static bool EqualValue(object left,object right)=>left is byte[] a&&right is byte[] b?a.AsSpan().SequenceEqual(b):Equals(left,right);
        if(originalRows.Count!=actualRows.Count||originalRows.Any(pair=>!actualRows.TryGetValue(pair.Key,out var row)
            ||pair.Value.Length!=row.Length||pair.Value.Where((value,index)=>!EqualValue(value,row[index])).Any()))
            throw new InvalidDataException("Medal migration changed an unrelated saved asset field or identity");
    }
}
