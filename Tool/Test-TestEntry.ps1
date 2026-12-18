[CmdletBinding()]
param([string]$Root = '')
$ErrorActionPreference = 'Stop'
if (!$Root) { $Root = Split-Path -Parent $PSScriptRoot }
$entryRoot = [IO.Path]::GetFullPath($Root)
$entryShell = if ($env:OS -eq 'Windows_NT') { Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe' } else { Join-Path $PSHOME 'pwsh' }
$entryFiles = @('Server/Tool/BuildIdentity.ps1','Server/BUILD.ps1','Server/Tool/Test-Source.ps1',
    'Tool/Check-Repository.ps1','Tool/Build-Source.ps1','Server/Tool/Check-Portable.ps1','Tool/Test-TestEntry.ps1')
foreach ($entryFile in $entryFiles) {
    $entryTokens = $null; $entryErrors = $null
    [void][Management.Automation.Language.Parser]::ParseFile((Join-Path $entryRoot $entryFile),[ref]$entryTokens,[ref]$entryErrors)
    if ($entryErrors.Count) { throw ($entryFile+': '+($entryErrors -join '; ')) }
    if ($env:OS -eq 'Windows_NT') {
        $entryBytes = [IO.File]::ReadAllBytes((Join-Path $entryRoot $entryFile))
        if ($entryBytes.Length -lt 3 -or $entryBytes[0] -ne 239 -or $entryBytes[1] -ne 187 -or $entryBytes[2] -ne 191) { throw "Missing UTF-8 BOM: $entryFile" }
    }
}
. (Join-Path $entryRoot 'Server/Tool/Test-Source.ps1') -DefineOnly
function Assert-Entry([bool]$Condition,[string]$Message) { if (!$Condition) { throw $Message } }
$entryDefault = Get-TestSourceRequest @()
Assert-Entry ($entryDefault.RunnerArguments.Count -eq 0) 'Default must preserve runner smoke selection.'
$entryList = Get-TestSourceRequest @('--list')
Assert-Entry (($entryList.RunnerArguments -join ' ') -eq '--list') 'List must enumerate the complete default catalog.'
$entrySelected = Get-TestSourceRequest @('--group','tcp,protocol','--group','storage','--case','space test','--case','other','--rebuild')
Assert-Entry ($entrySelected.Groups.Count -eq 3 -and $entrySelected.Cases.Count -eq 2 -and $entrySelected.Rebuild) 'Repeated selections and comma groups must survive parsing.'
$entryFull = Get-TestSourceRequest @('--suite','basic')
Assert-Entry (($entryFull.RunnerArguments -join ' ') -eq '--suite basic') 'Explicit suite must retain complete-suite meaning.'
foreach ($entryBad in @(@('--unknown'),@('--suite','invalid'),@('--group'),@('--group','tcp,'),@('--all','--case','tcp'),@('--suite','basic','--suite','full'))) {
    $entryRejected = $false
    try { [void](Get-TestSourceRequest $entryBad) } catch { $entryRejected = $true }
    Assert-Entry $entryRejected ('Invalid selection accepted: '+($entryBad -join ' '))
}

# Stand-in files exercise hashes and Git boundaries; this does not compile or
# run a server and cannot be mistaken for a measured production build.
$entryWork = Join-Path $entryRoot ('Work/TestEntry/'+[Guid]::NewGuid().ToString('N'))
$entryFramework = Join-Path $entryWork 'Server'
$entryUtf8 = [Text.UTF8Encoding]::new($false)
function Write-Entry([string]$Path,[string]$Value) {
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path)) | Out-Null
    [IO.File]::WriteAllText($Path,$Value,$entryUtf8)
}
Write-Entry (Join-Path $entryWork '.gitignore') "Server/artifacts/`nServer/src/ignored.cs`n"
Write-Entry (Join-Path $entryFramework 'src/sample.cs') "class Sample { }`n"
Write-Entry (Join-Path $entryWork 'outside.txt') "outside`n"
function Invoke-EntryGit([string[]]$Arguments) {
    & git -C $entryWork @Arguments | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Synthetic Git fixture failed.' }
}
Invoke-EntryGit @('init','--initial-branch=main','--quiet')
Invoke-EntryGit @('config','user.name','Entry contract test')
Invoke-EntryGit @('config','user.email','entry-tests@example.invalid')
Invoke-EntryGit @('config','core.autocrlf','false')
Invoke-EntryGit @('add','.')
Invoke-EntryGit @('commit','--quiet','-m','Synthetic input')
$entryConfiguration = 'Release'
foreach ($entryProject in @('Serve100.Tests','Serve100.Host')) {
    $entryOutput = Join-Path $entryFramework ('artifacts/bin/'+$entryProject+'/release')
    $entryNames = @('Serve100.Host.dll','Serve100.Protocol.dll','Serve100.Game.dll','Serve100.Infrastructure.dll','Serve100.Host.deps.json','Serve100.Host.runtimeconfig.json',
        'MySqlConnector.dll','Fixtures/synthetic.json')
    if ($entryProject -eq 'Serve100.Tests') { $entryNames += @('Serve100.Tests.dll','Serve100.Tests.deps.json','Serve100.Tests.runtimeconfig.json') }
    foreach ($entryName in $entryNames) { Write-Entry (Join-Path $entryOutput $entryName) ('Synthetic artifact '+$entryProject+'/'+$entryName) }
}
$entryIdentity = Join-Path $entryFramework 'artifacts/identity.json'
$entryVerified = Join-Path $entryFramework 'artifacts/bin/Serve100.Tests/release/build-verified.json'
$entryExecution = Join-Path $entryFramework 'artifacts/execution.json'
$entryTool = Join-Path $entryRoot 'Server/Tool/BuildIdentity.ps1'
function Invoke-EntryIdentity([string]$Operation,[string]$Output,[string]$Sdk = '10.synthetic') {
    & $entryShell -NoProfile -ExecutionPolicy Bypass -File $entryTool -Mode $Operation -Root $entryFramework -Output $Output -SnapshotPath $entryIdentity -SdkVersion $Sdk -Configuration $entryConfiguration
    return $LASTEXITCODE
}
Assert-Entry ((Invoke-EntryIdentity 'Capture' $entryIdentity) -eq 0) 'Capture failed.'
Assert-Entry ((Invoke-EntryIdentity 'Verify' $entryVerified) -eq 0) 'Frozen verification failed.'
$entryOriginalReceipt = [IO.File]::ReadAllText($entryVerified)
Assert-Entry ((Invoke-EntryIdentity 'Reuse' $entryExecution) -eq 0) 'Identical inputs must be reusable.'
Write-Entry (Join-Path $entryWork 'outside.txt') "outside commit`n"
Invoke-EntryGit @('add','outside.txt')
Invoke-EntryGit @('commit','--quiet','-m','Synthetic unrelated commit')
Assert-Entry ((Invoke-EntryIdentity 'Reuse' $entryExecution) -eq 0) 'Unrelated parent commit must not invalidate build reuse.'
$entryReceipt = [IO.File]::ReadAllText($entryExecution) | ConvertFrom-Json
Assert-Entry ($entryReceipt.CompiledSourceCommit -ne $entryReceipt.RequestedSourceCommit -and $entryReceipt.BuildReused) 'Reuse must retain actual compilation identity.'
Assert-Entry ([IO.File]::ReadAllText($entryVerified) -eq $entryOriginalReceipt) 'Reuse must not rewrite the frozen verification receipt.'
Assert-Entry ((Invoke-EntryIdentity 'Verify' (Join-Path $entryFramework 'artifacts/rejected-verify.json')) -ne 0) 'Strict frozen verification must still reject changed HEAD.'
Write-Entry (Join-Path $entryFramework 'src/sample.cs') "class Changed { }`n"
Assert-Entry ((Invoke-EntryIdentity 'Reuse' $entryExecution) -ne 0) 'Changed source must invalidate reuse.'
Write-Entry (Join-Path $entryFramework 'src/sample.cs') "class Sample { }`n"
Write-Entry (Join-Path $entryFramework 'src/ignored.cs') "class IgnoredInput { }`n"
Assert-Entry ((Invoke-EntryIdentity 'Reuse' $entryExecution) -ne 0) 'Ignored compiler input must invalidate reuse.'
[IO.File]::Delete((Join-Path $entryFramework 'src/ignored.cs'))
foreach ($entryRelative in @('Serve100.Tests/release/Serve100.Tests.dll','Serve100.Host/release/Serve100.Host.dll',
    'Serve100.Tests/release/Serve100.Tests.runtimeconfig.json','Serve100.Tests/release/Fixtures/synthetic.json',
    'Serve100.Host/release/MySqlConnector.dll')) {
    $entryArtifact = Join-Path $entryFramework ('artifacts/bin/'+$entryRelative)
    $entryBefore = [IO.File]::ReadAllBytes($entryArtifact)
    Write-Entry $entryArtifact 'tampered'
    Assert-Entry ((Invoke-EntryIdentity 'Reuse' $entryExecution) -ne 0) ('Modified output was reusable: '+$entryRelative)
    [IO.File]::WriteAllBytes($entryArtifact,$entryBefore)
}
$entryMissing = Join-Path $entryFramework 'artifacts/bin/Serve100.Tests/release/Serve100.Tests.deps.json'
$entryBefore = [IO.File]::ReadAllBytes($entryMissing); [IO.File]::Delete($entryMissing)
Assert-Entry ((Invoke-EntryIdentity 'Reuse' $entryExecution) -ne 0) 'Missing dependency manifest must invalidate reuse.'
[IO.File]::WriteAllBytes($entryMissing,$entryBefore)
Assert-Entry ((Invoke-EntryIdentity 'Reuse' $entryExecution '10.changed') -ne 0) 'Changed SDK must invalidate reuse.'
$entryConfiguration = 'Debug'
Assert-Entry ((Invoke-EntryIdentity 'Reuse' $entryExecution) -ne 0) 'Changed configuration must invalidate reuse.'
$entryConfiguration = 'Release'
Assert-Entry ((Invoke-EntryIdentity 'Reuse' $entryExecution) -eq 0) 'Restored identical inputs must be reusable.'
$entryBuildScript = @'
param([string]$Root,[string]$Configuration,[string]$RequestPath,[switch]$Rebuild)
Write-Output 'Synthetic build stdout is visible.'
exit 0
'@
Write-Entry (Join-Path $entryFramework 'BUILD.ps1') $entryBuildScript
function dotnet { Write-Output 'Synthetic runner stdout is visible.'; $global:LASTEXITCODE = 2 }
try {
    $entryRequest = Get-TestSourceRequest @('--group','synthetic-unknown-group')
    $entryReturn = @(Invoke-TestSourceRequest $entryRequest $entryFramework 'Release')
    Assert-Entry ($entryReturn.Count -eq 1 -and $entryReturn[0] -eq 2) 'Native stdout must stay visible while the runner exit code remains the only return value.'
} finally { Remove-Item Function:dotnet }
Write-Host ('PASS test entry parsing, strict frozen identity and content-based build reuse; synthetic evidence '+$entryWork)
