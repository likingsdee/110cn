[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$ConfigPath)
$ErrorActionPreference = 'Stop'
$profile = Get-Item -LiteralPath $ConfigPath
if ($profile.PSIsContainer) { throw 'The MySQL test profile must be a file.' }
$root = Split-Path -Parent $PSScriptRoot
$previous = [Environment]::GetEnvironmentVariable('S9A1_MYSQL_TEST_CONFIG', 'Process')
try {
    [Environment]::SetEnvironmentVariable('S9A1_MYSQL_TEST_CONFIG', $profile.FullName, 'Process')
    & (Join-Path $root 'Tool/Commands/TEST.bat') --suite full --group MySqlLiveConnectionTests
    $result = $LASTEXITCODE
} finally {
    [Environment]::SetEnvironmentVariable('S9A1_MYSQL_TEST_CONFIG', $previous, 'Process')
}
exit $result
