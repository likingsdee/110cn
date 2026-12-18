[CmdletBinding()]
param([string]$Root='', [switch]$Once)
$ErrorActionPreference='Stop'
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
$pluginRoot=Join-Path ([IO.Path]::GetFullPath($Root)) 'runtime/plugins/QuickTest100'
$records=@(Get-ChildItem -LiteralPath (Join-Path $pluginRoot 'Logs') -Filter 'autostart-*.json' -File|Sort-Object LastWriteTimeUtc -Descending)
$chosen=$null
foreach($file in $records){
    $record=Get-Content -LiteralPath $file.FullName -Raw|ConvertFrom-Json
    if($record.State -ne 'Loaded'){continue}
    $game=Get-Process -Id $record.GameProcessId -ErrorAction SilentlyContinue
    if(!$game){continue}
    try{
        if($game.Path -ne (Join-Path $record.ClientRoot 'DNF.exe') -or [string]$game.StartTime.ToUniversalTime().ToFileTimeUtc() -ne [string]$record.CreatedFileTime){continue}
        $chosen=$record;break
    }finally{$game.Dispose()}
}
if(!$chosen){throw ('No loaded plugin was found for a live game. Check auto-start results in '+(Join-Path $pluginRoot 'Logs'))}
$release=[IO.Path]::GetFullPath([string]$chosen.Release)
if(!$release.StartsWith((Join-Path $pluginRoot 'releases')+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Plugin log path is outside the release directory.'}
$log=Join-Path $release ('quicktest100-'+$chosen.GameProcessId+'.log')
Write-Host ('Game PID: '+$chosen.GameProcessId)
Write-Host ('Log: '+$log)
Write-Host 'Insert: kill toggle. Backtick: speed toggle. Ctrl+C stops log viewing only.'
if($Once){Get-Content -LiteralPath $log -Encoding UTF8 -Tail 40}
else{Get-Content -LiteralPath $log -Encoding UTF8 -Tail 40 -Wait}
