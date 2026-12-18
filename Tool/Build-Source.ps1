[CmdletBinding()]
param(
    [ValidateSet('Build','Check','Quick','Full','CompileRun')][string]$Mode='Build',
    [ValidateSet('Debug','Release')][string]$Configuration='Release',
    [string]$TaskBaseline='',
    [switch]$CaptureBaseline,
    [string]$EvidenceRoot='',
    [string[]]$Group=@(),
    [string[]]$Case=@(),
    [string]$RerunFailed='',
    [switch]$All,
    [switch]$List,
    [switch]$Rebuild
)
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
$entryRoot=[IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$entryNext=Join-Path $entryRoot 'Server'
$entryShell=if($env:OS -eq 'Windows_NT'){Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'}else{Join-Path $PSHOME 'pwsh'}
$entryExit=1
Push-Location -LiteralPath $entryRoot
try {
    if(($TaskBaseline -or $CaptureBaseline) -and $Mode -ne 'Check'){throw 'Task baseline arguments belong to Mode Check.'}
    if($EvidenceRoot -and $Mode -ne 'Full'){throw 'External evidence belongs to Mode Full.'}
    if(($Group.Count -or $Case.Count -or $RerunFailed -or $All -or $List) -and $Mode -notin @('Check','Quick','Full')){throw 'Test selection arguments require Mode Check, Quick or Full.'}
    . (Join-Path $entryNext 'Tool/Test-Source.ps1') -DefineOnly -Configuration $Configuration
    $entrySelection=@()
    if($Mode -eq 'Full'){$entrySelection+=@('--suite','full')}
    foreach($entryGroup in $Group){$entrySelection+=@('--group',$entryGroup)}
    foreach($entryCase in $Case){$entrySelection+=@('--case',$entryCase)}
    if($RerunFailed){$entrySelection+=@('--rerun-failed',$RerunFailed)}
    if($EvidenceRoot){$entrySelection+=@('--evidence-root',$EvidenceRoot)}
    if($All){$entrySelection+='--all'}
    if($List){$entrySelection+='--list'}
    if($Rebuild){$entrySelection+='--rebuild'}
    $entryRequest=Get-TestSourceRequest $entrySelection
    if($Mode -eq 'Check') {
        if($CaptureBaseline -and !$TaskBaseline){throw 'CaptureBaseline requires -TaskBaseline Work/CodeCheck/<task>.json.'}
        if($TaskBaseline) {
        $entryBaseline=[IO.Path]::GetFullPath($(if([IO.Path]::IsPathRooted($TaskBaseline)){$TaskBaseline}else{Join-Path $entryRoot $TaskBaseline}))
        $entryAllowed=[IO.Path]::GetFullPath((Join-Path $entryRoot 'Work'))+[IO.Path]::DirectorySeparatorChar
        $entryComparison=if($env:OS -eq 'Windows_NT'){[StringComparison]::OrdinalIgnoreCase}else{[StringComparison]::Ordinal}
        if(!$entryBaseline.StartsWith($entryAllowed,$entryComparison)){throw 'Task baseline must remain in this repository Work directory.'}
        . (Join-Path $entryRoot 'Tool/Build-LocalCandidate.ps1') -Root $entryRoot
        $entryState=Get-LocalCandidateSourceState $entryRoot
        $entryManifest=@($entryState.Files | ForEach-Object {
            [ordered]@{Path=$_.Path;Exists=$_.Exists;SHA256=$(if($_.Exists){$_.SHA256}else{$null})}
        })
        if($CaptureBaseline) {
            if([IO.File]::Exists($entryBaseline)){throw 'Existing task baseline will not be replaced.'}
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($entryBaseline))|Out-Null
            [IO.File]::WriteAllText($entryBaseline,(ConvertTo-Json -Depth 6 -InputObject ([ordered]@{Schema=1;SourceCommit=$entryState.SourceCommit;Files=$entryManifest})),[Text.UTF8Encoding]::new($false))
            Write-Host "Captured task baseline: $TaskBaseline"
            exit 0
        }
        if(![IO.File]::Exists($entryBaseline)){throw 'Capture the task baseline before editing.'}
        $entryBefore=Get-Content -LiteralPath $entryBaseline -Raw -Encoding UTF8|ConvertFrom-Json
        if($entryBefore.Schema -ne 1 -or !$entryBefore.Files){throw 'Invalid task baseline.'}
        $entryBeforePaths=@($entryBefore.Files|ForEach-Object{$_.Path+'='+$_.SHA256+'='+$_.Exists})
        $entryAfterPaths=@($entryManifest|ForEach-Object{$_.Path+'='+$_.SHA256+'='+$_.Exists})
        $entryChanged=@(Compare-Object $entryBeforePaths $entryAfterPaths).Count
        Write-Host "Check task difference records=$entryChanged."
        }
        Write-Host 'Running public source, Markdown link and platform template scan.'
        & python (Join-Path $entryRoot 'Tool/Check-PublicSource.py') --root $entryRoot
        if($LASTEXITCODE -ne 0){throw 'Public source boundary check failed.'}
    }
    if($Mode -in @('Check','Quick','Full')) {
        $entryTestExit=Invoke-TestSourceRequest $entryRequest $entryNext $Configuration
        if($entryTestExit -ne 0){throw "Tests failed (exit=$entryTestExit)."}
    } else {
        $entryBuildArguments=@('-NoProfile','-ExecutionPolicy','Bypass','-File',(Join-Path $entryNext 'BUILD.ps1'),'-Root',$entryNext,'-Configuration',$Configuration)
        if($Rebuild){$entryBuildArguments+='-Rebuild'}
        & $entryShell @entryBuildArguments
        if($LASTEXITCODE -ne 0){throw "Build failed (exit=$LASTEXITCODE)."}
    }
    $entryExit=0
}catch{[Console]::Error.WriteLine($_.Exception.Message)}finally{Pop-Location}
exit $entryExit
