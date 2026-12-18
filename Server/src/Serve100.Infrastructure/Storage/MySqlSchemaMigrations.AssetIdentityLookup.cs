using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private sealed record AssetIdentitySource(int Source,string Table,string Key,string Account,string Reference,string? Json);
    private sealed record AssetIdentityGuard(string Name,string Table,string Event,string Statement);
    private static readonly AssetIdentitySource[] AssetIdentitySources =
    [
        new(0,"local_weapon_assets","instance_id","account","NULL",null),
        new(1,"local_item_assets","instance_id","account","NULL",null),
        new(2,"local_shared_material_assets","instance_id","account","NULL",null),
        new(3,"local_guild_cargo_items","uid","NULL","NULL",null),
        new(4,"local_fate_exchange_purchases","CONCAT({0}.account,':',{0}.account_revision)","account","account_revision","receipt_grants_json"),
        new(5,"local_entry_characters","CAST({0}.id AS CHAR)","account","id","gameplay_json")
    ];
    private static readonly AssetIdentityGuard[] AssetIdentityGuards =
        (from source in AssetIdentitySources from operation in new[]{"INSERT","UPDATE","DELETE"}
         select new AssetIdentityGuard($"next_asset_identity_{source.Source}_{operation.ToLowerInvariant()}",source.Table,operation,
             AssetIdentityStatement(source,operation))).ToArray();

    private static string AssetColumn(string expression,string row)
        =>expression=="NULL"?expression:expression.Contains("{0}",StringComparison.Ordinal)
            ?string.Format(System.Globalization.CultureInfo.InvariantCulture,expression,row):row+"."+expression;

    private static string AssetJsonIdentities(AssetIdentitySource source,string row)
        =>$"JSON_EXTRACT(CONVERT({row}.{source.Json} USING utf8mb4),'$**.InstanceId','$**.DetailId')";

    private static string AssetJsonIdentitySignature(AssetIdentitySource source,string row)
        =>$"JSON_EXTRACT(CONVERT({row}.{source.Json} USING utf8mb4),'$**.InstanceId','$**.DetailId'"+
            (source.Source==5?",'$**.NativeSerial')":")");

    private static string AssetIdentityInsert(AssetIdentitySource source,string row,bool backfill=false)
    {
        string key=AssetColumn(source.Key,row),account=AssetColumn(source.Account,row),reference=AssetColumn(source.Reference,row);
        string from=backfill?$"{source.Table} {row} JOIN ":"";
        string sql="INSERT INTO local_asset_identity_lookup(source,row_key,kind,token,account,reference) ";
        if(source.Json is null)
            return sql+$"SELECT {source.Source},{key},0,{(source.Source==3?row+".uid":"UNHEX("+row+".instance_id)")},{account},{reference}"+
                (backfill?$" FROM {source.Table} {row}":"");
        sql+=$"SELECT DISTINCT {source.Source},{key},0,UNHEX(REPLACE(j.value,'-','')),{account},{reference} "+
            $"FROM {from}JSON_TABLE(COALESCE({AssetJsonIdentities(source,row)},JSON_ARRAY()),'$[*]' COLUMNS(value varchar(64) PATH '$' NULL ON ERROR)) j "+
            "WHERE REGEXP_LIKE(REPLACE(j.value,'-',''),'^[0-9A-Fa-f]{32}$','c')";
        if(source.Source==5)
            sql+=$" UNION ALL SELECT DISTINCT 5,{key},1,UNHEX(LPAD(HEX(j.value),32,'0')),{account},{reference} "+
                $"FROM {from}JSON_TABLE(COALESCE(JSON_EXTRACT(CONVERT({row}.{source.Json} USING utf8mb4),'$**.NativeSerial'),JSON_ARRAY()),'$[*]' "+
                "COLUMNS(value bigint PATH '$' NULL ON ERROR)) j WHERE j.value BETWEEN 0 AND 4294967295";
        return sql;
    }

    private static string AssetIdentityStatement(AssetIdentitySource source,string operation,bool byteShortCircuit=true,bool tailShortCircuit=true)
    {
        string Delete(string row)=>$"DELETE FROM local_asset_identity_lookup WHERE source={source.Source} AND row_key={AssetColumn(source.Key,row)}";
        string Add(string row)=>AssetIdentityInsert(source,row)+(source.Source==5?"":"; "+
            // Only a binary(16) primary key exists on this table. Existing
            // lifetime reservations survive transfers and external imports.
            $"INSERT IGNORE INTO local_asset_uid_registry(uid) SELECT token FROM local_asset_identity_lookup WHERE source={source.Source} AND row_key={AssetColumn(source.Key,row)} AND kind=0 ORDER BY token");
        if(operation=="DELETE")return Delete("OLD");
        if(operation=="INSERT")return $"BEGIN {Add("NEW")}; END";
        if(source.Source==5&&source.Json is not null&&byteShortCircuit&&tailShortCircuit)
        {
            string fullSigChanged=$"NOT ({AssetJsonIdentitySignature(source,"OLD")} <=> {AssetJsonIdentitySignature(source,"NEW")})";
            return "BEGIN DECLARE p_old INT DEFAULT 0; DECLARE p_new INT DEFAULT 0; DECLARE old_head LONGTEXT; DECLARE new_head LONGTEXT; DECLARE sig_changed TINYINT(1) DEFAULT 0; "
                +$"IF NOT ({AssetColumn(source.Key,"OLD")} <=> {AssetColumn(source.Key,"NEW")}) OR NOT ({AssetColumn(source.Account,"OLD")} <=> {AssetColumn(source.Account,"NEW")}) THEN SET sig_changed=1; "
                +$"ELSEIF NOT (OLD.{source.Json} <=> NEW.{source.Json}) THEN "
                +$"SET p_old=LOCATE(_binary ',\"SpecialAssets\":{{',OLD.{source.Json}); "
                +$"SET p_new=LOCATE(_binary ',\"SpecialAssets\":{{',NEW.{source.Json}); "
                +$"IF p_old>1 AND p_new>1 AND SUBSTRING(OLD.{source.Json},p_old) <=> SUBSTRING(NEW.{source.Json},p_new) THEN "
                +$"SET old_head=CONCAT(CONVERT(LEFT(OLD.{source.Json},p_old-1) USING utf8mb4),'}}'); "
                +$"SET new_head=CONCAT(CONVERT(LEFT(NEW.{source.Json},p_new-1) USING utf8mb4),'}}'); "
                +"IF JSON_VALID(old_head) AND JSON_VALID(new_head) THEN "
                +"SET sig_changed=NOT (JSON_EXTRACT(old_head,'$**.InstanceId','$**.DetailId','$**.NativeSerial') <=> JSON_EXTRACT(new_head,'$**.InstanceId','$**.DetailId','$**.NativeSerial')); "
                +$"ELSE SET sig_changed={fullSigChanged}; END IF; "
                +$"ELSE SET sig_changed={fullSigChanged}; END IF; "
                +"END IF; "
                +$"IF sig_changed THEN {Delete("OLD")}; {Add("NEW")}; END IF; END";
        }
        string changed=$"NOT ({AssetColumn(source.Key,"OLD")} <=> {AssetColumn(source.Key,"NEW")}) OR NOT ({AssetColumn(source.Account,"OLD")} <=> {AssetColumn(source.Account,"NEW")})";
        if(source.Json is not null)
        {
            string signatureChanged=$"NOT ({AssetJsonIdentitySignature(source,"OLD")} <=> {AssetJsonIdentitySignature(source,"NEW")})";
            changed+=byteShortCircuit
                ? $" OR (NOT (OLD.{source.Json} <=> NEW.{source.Json}) AND {signatureChanged})"
                : $" OR {signatureChanged}";
        }
        return $"BEGIN IF {changed} THEN {Delete("OLD")}; {Add("NEW")}; END IF; END";
    }

    private static async Task UpgradeAssetIdentityLookupAsync(MySqlConnection db,
        IReadOnlyDictionary<string,(string Type,string? Engine)> present,MySqlTableDefinition[] definitions,
        MySqlStoragePhase phase,bool maintenance,CancellationToken token)
    {
        using var marker=db.CreateCommand();marker.CommandText="SELECT format_version FROM s9a1_storage_state WHERE singleton=1";
        int version=Convert.ToInt32(await marker.ExecuteScalarAsync(token));
        if(version>=6)
        {
            if(phase!=MySqlStoragePhase.Preparing)
            {
                await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.AssetIdentityLookup,token);
                await EnsureAssetIdentityGuardsAsync(db,false,token,upgradeLegacy:maintenance);
            }
            return;
        }
        if(phase==MySqlStoragePhase.Preparing)return;
        if(phase==MySqlStoragePhase.Active&&!maintenance)
            throw new InvalidDataException("Asset identity lookup upgrade requires stopped database maintenance");
        foreach(var table in definitions.Where(t=>t!=MySqlSchemaDefinition.AssetIdentityLookup))
            await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
        if(!present.ContainsKey(MySqlSchemaDefinition.AssetIdentityLookup.Name))
            await ExecuteAsync(db,MySqlSchemaDefinition.AssetIdentityLookup.CreateSql,token);
        await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.AssetIdentityLookup,token);
        await EnsureAssetIdentityGuardsAsync(db,true,token,upgradeLegacy:true);
        // Interrupted maintenance may rebuild this derived table. The lifetime
        // registry, including identities without surviving rows, is never reset.
        await ExecuteAsync(db,"DELETE FROM local_asset_identity_lookup",token);
        foreach(var source in AssetIdentitySources)
            await ExecuteAsync(db,AssetIdentityInsert(source,"s",backfill:true),token);
        await ExecuteAsync(db,"INSERT IGNORE INTO local_asset_uid_registry(uid) SELECT DISTINCT token FROM local_asset_identity_lookup WHERE kind=0 AND source<>5 ORDER BY token",token);
    }

    private static async Task EnsureAssetIdentityGuardsAsync(MySqlConnection db,bool createMissing,CancellationToken token,bool upgradeLegacy=false)
    {
        var present=new HashSet<string>(StringComparer.Ordinal);
        var toUpgrade=new List<AssetIdentityGuard>();
        using(var command=db.CreateCommand())
        {
            command.CommandText="SELECT TRIGGER_NAME,EVENT_OBJECT_TABLE,EVENT_MANIPULATION,ACTION_TIMING,ACTION_STATEMENT FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA=DATABASE() AND LEFT(TRIGGER_NAME,20)='next_asset_identity_'";
            await using var rows=await command.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))
            {
                var expected=AssetIdentityGuards.SingleOrDefault(g=>g.Name==rows.GetString(0));
                string actualStatement=rows.GetString(4);
                // MySQL ACTION_STATEMENT can omit these two _binary introducers
                // when rendering LOCATE against the binary gameplay column.
                bool exactMatch=expected is not null && expected.Table==rows.GetString(1) && expected.Event==rows.GetString(2)
                    && rows.GetString(3)=="AFTER" && (expected.Statement==actualStatement ||
                        expected.Name=="next_asset_identity_5_update" &&
                        expected.Statement.Replace("LOCATE(_binary ", "LOCATE( ", StringComparison.Ordinal)==actualStatement);
                bool legacyMatch=false;
                if(!exactMatch && expected is not null && expected.Table==rows.GetString(1) && expected.Event==rows.GetString(2)
                    && rows.GetString(3)=="AFTER" && expected.Event=="UPDATE"
                    && AssetIdentitySources.FirstOrDefault(s=>$"next_asset_identity_{s.Source}_update"==expected.Name) is { Json: not null } jsonSrc)
                {
                    legacyMatch=AssetIdentityStatement(jsonSrc,"UPDATE",byteShortCircuit:true,tailShortCircuit:false)==actualStatement
                        || AssetIdentityStatement(jsonSrc,"UPDATE",byteShortCircuit:false,tailShortCircuit:false)==actualStatement;
                }
                if((!exactMatch && !legacyMatch) || !present.Add(expected!.Name))
                    throw new InvalidDataException("Asset identity lookup trigger definition differs");
                if(legacyMatch && upgradeLegacy)
                    toUpgrade.Add(expected!);
            }
        }
        if(!createMissing&&present.Count!=AssetIdentityGuards.Length)
            throw new InvalidDataException("Asset identity lookup triggers are missing");
        foreach(var guard in toUpgrade)
        {
            await ExecuteAsync(db,$"DROP TRIGGER `{guard.Name}`",token);
            await ExecuteAsync(db,$"CREATE TRIGGER `{guard.Name}` AFTER {guard.Event} ON `{guard.Table}` FOR EACH ROW {guard.Statement}",token);
        }
        foreach(var guard in AssetIdentityGuards.Where(g=>!present.Contains(g.Name)))
            await ExecuteAsync(db,$"CREATE TRIGGER `{guard.Name}` AFTER {guard.Event} ON `{guard.Table}` FOR EACH ROW {guard.Statement}",token);
    }
}
