param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot),
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [switch]$DefineOnly,
    [switch]$ValidateOnly
)
$ErrorActionPreference = 'Stop'

# Both BAT entry points and the other PowerShell tools use this parser before
# touching build output. Keep command-line selection independent of compilation.
function Get-TestSourceRequest([string[]]$Arguments, [string]$DefaultSuite = 'basic') {
    $taskSuite = $DefaultSuite
    $taskSuiteExplicit = $false
    $taskGroups = @()
    $taskCases = @()
    $taskRerun = ''
    $taskEvidence = ''
    $taskAll = $false
    $taskList = $false
    $taskRebuild = $false
    for ($taskIndex = 0; $taskIndex -lt $Arguments.Count; $taskIndex++) {
        $taskOption = $Arguments[$taskIndex]
        if ($taskOption -in @('--all','--list','--rebuild')) {
            switch ($taskOption) {
                '--all' { if ($taskAll) { throw 'Duplicate --all.' }; $taskAll = $true }
                '--list' { if ($taskList) { throw 'Duplicate --list.' }; $taskList = $true }
                '--rebuild' { if ($taskRebuild) { throw 'Duplicate --rebuild.' }; $taskRebuild = $true }
            }
            continue
        }
        if ($taskOption -notin @('--suite','--group','--case','--rerun-failed','--evidence-root')) {
            throw "Unknown test option: $taskOption"
        }
        $taskIndex++
        if ($taskIndex -ge $Arguments.Count -or [string]::IsNullOrWhiteSpace($Arguments[$taskIndex]) -or $Arguments[$taskIndex].StartsWith('--')) {
            throw "Missing value for $taskOption."
        }
        $taskValue = $Arguments[$taskIndex]
        switch ($taskOption) {
            '--suite' {
                if ($taskSuiteExplicit -or $taskValue -notin @('basic','portable','full')) { throw 'Specify --suite basic|portable|full once.' }
                $taskSuite = $taskValue; $taskSuiteExplicit = $true
            }
            '--group' {
                foreach ($taskGroup in $taskValue.Split(',')) {
                    if ([string]::IsNullOrWhiteSpace($taskGroup)) { throw 'Empty --group name.' }
                    $taskGroups += $taskGroup.Trim()
                }
            }
            '--case' { $taskCases += $taskValue }
            '--rerun-failed' {
                if ($taskRerun) { throw 'Specify --rerun-failed once.' }
                $taskRerun = [IO.Path]::GetFullPath($taskValue)
                if (![IO.File]::Exists($taskRerun)) { throw 'Failed-test report does not exist.' }
                $taskReport = [IO.File]::ReadAllText($taskRerun) | ConvertFrom-Json
                if (!$taskReport.PSObject.Properties['Results']) { throw 'Failed-test report must contain Results.' }
            }
            '--evidence-root' {
                if ($taskEvidence) { throw 'Specify --evidence-root once.' }
                $taskEvidence = [IO.Path]::GetFullPath($taskValue)
                if (![IO.Directory]::Exists($taskEvidence)) { throw 'External evidence directory does not exist.' }
            }
        }
    }
    if ($taskEvidence -and $taskSuite -ne 'full') { throw '--evidence-root requires --suite full.' }
    $taskFiltered = $taskGroups.Count -ne 0 -or $taskCases.Count -ne 0 -or $taskRerun
    if ($taskAll -and $taskFiltered) { throw '--all cannot be combined with --group, --case or --rerun-failed.' }
    $taskRunnerArguments = if ($taskSuiteExplicit -or $DefaultSuite -ne 'basic') { @('--suite',$taskSuite) } else { @() }
    foreach ($taskGroup in $taskGroups) { $taskRunnerArguments += @('--group',$taskGroup) }
    foreach ($taskCase in $taskCases) { $taskRunnerArguments += @('--case',$taskCase) }
    if ($taskRerun) { $taskRunnerArguments += @('--rerun-failed',$taskRerun) }
    if ($taskEvidence) { $taskRunnerArguments += @('--evidence-root',$taskEvidence) }
    if ($taskAll) { $taskRunnerArguments += '--all' }
    if ($taskList) { $taskRunnerArguments += '--list' }
    return [pscustomobject][ordered]@{
        Suite=$taskSuite; SuiteExplicit=$taskSuiteExplicit; Groups=@($taskGroups); Cases=@($taskCases)
        RerunFailed=$taskRerun; EvidenceRoot=$taskEvidence; All=$taskAll; List=$taskList; Rebuild=$taskRebuild
        RunnerArguments=@($taskRunnerArguments)
    }
}

function Invoke-TestSourceRequest($Request, [string]$TestRoot, [string]$BuildConfiguration) {
    $taskRoot = [IO.Path]::GetFullPath($TestRoot)
    $taskShell = if ($env:OS -eq 'Windows_NT') {
        Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
    } else { Join-Path $PSHOME 'pwsh' }
    $taskRequestDirectory = Join-Path $taskRoot 'artifacts/build'
    [IO.Directory]::CreateDirectory($taskRequestDirectory) | Out-Null
    $taskRequestPath = Join-Path $taskRequestDirectory ('test-request-'+[Guid]::NewGuid().ToString('N')+'.json')
    [IO.File]::WriteAllText($taskRequestPath,($Request | ConvertTo-Json -Depth 5),[Text.UTF8Encoding]::new($false))
    $taskBuildArguments = @('-NoProfile','-ExecutionPolicy','Bypass','-File',(Join-Path $taskRoot 'BUILD.ps1'),
        '-Root',$taskRoot,'-Configuration',$BuildConfiguration,'-RequestPath',$taskRequestPath)
    if ($Request.Rebuild) { $taskBuildArguments += '-Rebuild' }
    try {
        & $taskShell @taskBuildArguments | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Framework build failed (exit=$LASTEXITCODE)." }
    } finally { [IO.File]::Delete($taskRequestPath) }
    $taskTests = Join-Path $taskRoot ('artifacts/bin/Serve100.Tests/'+$BuildConfiguration.ToLowerInvariant()+'/Serve100.Tests.dll')
    & dotnet $taskTests --root $taskRoot @($Request.RunnerArguments) | Out-Host
    return $LASTEXITCODE
}

if ($DefineOnly) { return }
try {
    $taskRequest = Get-TestSourceRequest @($args)
} catch {
    [Console]::Error.WriteLine('Use TEST.bat [--suite basic|portable|full] [--group names] [--case substring] [--rerun-failed report.json] [--all] [--list] [--rebuild]. '+$_.Exception.Message)
    exit 2
}
if ($ValidateOnly) { $taskRequest | ConvertTo-Json -Depth 5; exit 0 }
try { exit (Invoke-TestSourceRequest $taskRequest $Root $Configuration) }
catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
