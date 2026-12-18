param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot),
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
$taskRoot = [IO.Path]::GetFullPath($Root)
$taskServer = Join-Path $taskRoot 'Server'
$taskSelectionArguments = @($args)
. (Join-Path $taskServer 'Tool/Test-Source.ps1') -DefineOnly -Configuration $Configuration
try { $taskRequest = Get-TestSourceRequest $taskSelectionArguments }
catch { [Console]::Error.WriteLine('Invalid CHECK test selection: '+$_.Exception.Message); exit 2 }
Push-Location -LiteralPath $taskRoot
try {
    & python (Join-Path $taskRoot 'Tool/Check-PublicSource.py') --root $taskRoot
    if ($LASTEXITCODE -ne 0) { throw 'Public file, Markdown link or platform template check failed.' }
    exit (Invoke-TestSourceRequest $taskRequest $taskServer $Configuration)
} catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
finally { Pop-Location }
