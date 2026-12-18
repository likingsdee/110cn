function Assert-MySqlReceiptGenerationGuards([Diagnostics.Process]$Process, [string]$Modules) {
    if ($Modules.Split(',') -cnotcontains 'local-entry') { return }
    $format = Read-MySqlLine $Process "SELECT COLUMN_DEFAULT FROM INFORMATION_SCHEMA.COLUMNS WHERE BINARY TABLE_SCHEMA=BINARY DATABASE() AND BINARY TABLE_NAME='local_character_receipts' AND BINARY COLUMN_NAME='generation_format';"
    if ($format -cne '1' -and $format -cne '2') { throw 'The published receipt generation format is missing or unsupported.' }
    $legacy = $format -ceq '1'
    $expected = @()
    $names = @()
    foreach ($table in @(@{ Name = 'local_character_receipts'; Prefix = 'base' }, @{ Name = 'local_character_receipt_appends'; Prefix = 'append' })) {
        foreach ($operation in @('INSERT', 'UPDATE', 'DELETE')) {
            $name = 'next_receipt_' + $table.Prefix + '_' + $operation.ToLowerInvariant()
            $names += "'$name'"
            $old = 'INSERT INTO local_character_receipt_generations(character_id,receipt_generation,prefix_generation) VALUES(OLD.character_id,RANDOM_BYTES(32),RANDOM_BYTES(32)) ON DUPLICATE KEY UPDATE receipt_generation=RANDOM_BYTES(32)'
            $new = 'INSERT INTO local_character_receipt_generations(character_id,receipt_generation,prefix_generation) VALUES(NEW.character_id,RANDOM_BYTES(32),RANDOM_BYTES(32)) ON DUPLICATE KEY UPDATE receipt_generation=RANDOM_BYTES(32)'
            if ($legacy) {
                $old = 'INSERT INTO local_character_receipt_generations(character_id,receipt_generation) VALUES(OLD.character_id,RANDOM_BYTES(32)) ON DUPLICATE KEY UPDATE receipt_generation=RANDOM_BYTES(32)'
                $new = 'INSERT INTO local_character_receipt_generations(character_id,receipt_generation) VALUES(NEW.character_id,RANDOM_BYTES(32)) ON DUPLICATE KEY UPDATE receipt_generation=RANDOM_BYTES(32)'
            } elseif ($table.Prefix -cne 'append' -or $operation -cne 'INSERT') {
                $old += ',prefix_generation=RANDOM_BYTES(32)'
                $new += ',prefix_generation=RANDOM_BYTES(32)'
            }
            if ($operation -ceq 'UPDATE') { $statement = 'BEGIN ' + $old + '; ' + $new + '; END' }
            elseif ($operation -ceq 'DELETE') { $statement = $old }
            else { $statement = $new }
            $escaped = $statement.Replace("'", "''")
            $expected += "(BINARY TRIGGER_NAME='$name' AND BINARY EVENT_OBJECT_TABLE='$($table.Name)' AND ACTION_TIMING='AFTER' AND EVENT_MANIPULATION='$operation' AND BINARY ACTION_STATEMENT='$escaped')"
        }
    }
    if (-not $legacy) {
    $names += "'next_receipt_append_identity'"
    $expected += "(BINARY TRIGGER_NAME='next_receipt_append_identity' AND BINARY EVENT_OBJECT_TABLE='local_character_receipt_appends' AND EVENT_MANIPULATION='INSERT' AND ACTION_TIMING='BEFORE' AND BINARY ACTION_STATEMENT='SET NEW.insert_generation=RANDOM_BYTES(32)')"
    }
    $matches = $expected -join ' OR '
    $named = $names -join ','
    $sql = @"
SELECT COUNT(*),COALESCE(SUM(ACTION_ORIENTATION='ROW' AND ACTION_ORDER=1 AND ($matches)),0)
FROM INFORMATION_SCHEMA.TRIGGERS
WHERE BINARY TRIGGER_SCHEMA=BINARY DATABASE()
  AND (BINARY EVENT_OBJECT_TABLE IN ('local_character_receipts','local_character_receipt_appends')
       OR BINARY TRIGGER_NAME IN ($named) OR LEFT(TRIGGER_NAME,13)='next_receipt_');
"@
    $count = if ($legacy) { "6`t6" } else { "7`t7" }
    if ((Read-MySqlLine $Process $sql) -cne $count) {
        throw 'The required MySQL receipt generation triggers are missing, different or hidden from maintenance.'
    }
    $rows = 'SELECT COUNT(*) FROM local_character_receipts r LEFT JOIN local_character_receipt_generations g ON g.character_id=r.character_id WHERE g.character_id IS NULL;'
    if ((Read-MySqlLine $Process $rows) -cne '0') {
        throw 'A permanent receipt history is missing its database generation seal.'
    }
}
