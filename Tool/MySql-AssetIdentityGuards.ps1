function Assert-MySqlAssetIdentityGuards([Diagnostics.Process]$Process, [string]$Modules) {
    if ($Modules.Split(',') -cnotcontains 'local-entry') { return }

    # Hash each definition separately so even format 6's twenty triggers fit
    # under the default 1024-byte GROUP_CONCAT limit. The definer is local to
    # the target database and is verified separately after a restore.
    $sql = @"
SELECT (SELECT format_version FROM s9a1_storage_state WHERE singleton=1),
       COUNT(*),
       LOWER(SHA2(GROUP_CONCAT(UNHEX(SHA2(CONCAT_WS(CHAR(31),TRIGGER_NAME,
           EVENT_OBJECT_TABLE,EVENT_MANIPULATION,ACTION_TIMING,ACTION_ORIENTATION,
           ACTION_ORDER,ACTION_STATEMENT),256)) ORDER BY BINARY TRIGGER_NAME SEPARATOR ''),256))
FROM INFORMATION_SCHEMA.TRIGGERS
WHERE BINARY TRIGGER_SCHEMA=BINARY DATABASE()
  AND (BINARY EVENT_OBJECT_TABLE='local_fate_exchange_purchases'
       OR BINARY TRIGGER_NAME IN ('next_fate_exchange_no_update','next_fate_exchange_no_delete')
       OR BINARY LEFT(TRIGGER_NAME,20)='next_asset_identity_');
"@
    $fields = (Read-MySqlLine $Process $sql) -split "`t"
    if ($fields.Length -eq 3) {
        # Published MySqlSchemaMigrations.FateExchangeGuards, also joined by
        # AssetIdentityGuards in format 6. Ordering is binary by trigger name.
        if ($fields[0] -in '1','2','3','4','5' -and $fields[1] -ceq '2' -and
            $fields[2] -ceq '030bfec16f0a17c6d3e293797bbfd1e7456d0c16d95bfff7f26cc89727baae54') { return }
        if ($fields[0] -ceq '6' -and $fields[1] -ceq '20' -and
            $fields[2] -ceq 'fc846120c5c74ac7aa5823da087c58ec3111d891347c30b518bfd1d111bd4177') { return }
    }
    throw 'MySQL Fate exchange or asset identity triggers are missing, different or hidden from maintenance.'
}
