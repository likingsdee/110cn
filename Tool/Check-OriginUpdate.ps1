[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$Root,[Parameter(Mandatory=$true)][string]$ReportPath,[switch]$Fetch)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'Build-LocalCandidate.ps1') -Root $Root
. (Join-Path $PSScriptRoot 'Launcher-UI.ps1')
. (Join-Path $PSScriptRoot 'Sync-Origin.ps1')
try {
    [void](Get-OriginUpdatePlan -Root $Root -Path $ReportPath -Fetch:$Fetch)
    exit 0
}catch{
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
