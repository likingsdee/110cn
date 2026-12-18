[CmdletBinding()]
param([string]$Root='')
$ErrorActionPreference='Stop'
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
$Root=[IO.Path]::GetFullPath($Root).TrimEnd('\','/')
$testRepositoryRoot=$Root
. (Join-Path $PSScriptRoot 'Clean-TemporaryArtifacts.ps1') -DefineOnly
$Root=$testRepositoryRoot
$output=Join-Path $Root ('Work/CleanupScriptTests/'+[Guid]::NewGuid().ToString('N'))
$repository=Join-Path $output 'repository'
[void][IO.Directory]::CreateDirectory((Join-Path $repository 'Server'))
[void][IO.Directory]::CreateDirectory((Join-Path $repository 'Work'))
[IO.File]::WriteAllText((Join-Path $repository 'AGENTS.md'),'synthetic repository')
[IO.File]::WriteAllText((Join-Path $repository 'Server/Serve100.Next.slnx'),'<Solution />')
$checks=[Collections.Generic.List[string]]::new()
function Assert-CleanupTest([bool]$Condition,[string]$Message){if(!$Condition){throw $Message};$checks.Add($Message)}
function Save-CleanupTestJson([string]$Path,$Value){[IO.File]::WriteAllText($Path,($Value|ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))}
# Reuse the independent original diagnostic fixture generator, without running
# its test entry or any client/monitor. The cleaner's pinned hash is separate.
$tokens=$null;$errors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'Test-ClientDiagnostics.ps1'),[ref]$tokens,[ref]$errors)
if($errors.Count){throw 'Diagnostic fixture source cannot be parsed'}
foreach($name in @('Set-FixtureInteger','New-DiagnosticDumpFixture')){
    $definition=@($ast.FindAll({param($node)$node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name},$true))
    if($definition.Count -ne 1){throw 'Independent dump fixture generator missing'}
    . ([scriptblock]::Create($definition[0].Extent.Text))
}
function New-CleanupTestFixture([string]$State='Passed',[string]$Damage=''){
    $run=Join-Path $repository ('Work/ClientDiagnosticsTests/'+[Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($run)
    $dump=Join-Path $run 'fixture-x64.dmp'
    New-DiagnosticDumpFixture $dump 9 $true
    if($Damage){
        $stream=[IO.File]::Open($dump,'Open','Write','None')
        try{$stream.Position=if($Damage -eq 'Header'){10}else{8192};$stream.WriteByte(255)}finally{$stream.Dispose()}
    }
    Save-CleanupTestJson (Join-Path $run 'result.json') ([ordered]@{Schema=1;State=$State;Failure=$(if($State -eq 'Failed'){'expected fixture failure'}else{$null});Work=$run;Root=$repository;ActualDNF='NOT_RUN';RealPVF='NOT_READ';MachineWER='NOT_MODIFIED'})
    return $dump
}
$failure=$null;$junction=$null
try{
    $good=New-CleanupTestFixture
    $failed=New-CleanupTestFixture 'Failed'
    $badHeader=New-CleanupTestFixture 'Passed' 'Header'
    $badTail=New-CleanupTestFixture 'Passed' 'Tail'
    $missing=New-CleanupTestFixture
    Remove-Item -LiteralPath (Join-Path ([IO.Path]::GetDirectoryName($missing)) 'result.json')
    $runtime=Join-Path $repository 'Server/runtime'
    [void][IO.Directory]::CreateDirectory($runtime)
    $protectedFiles=@((Join-Path $runtime 'real-crash.dmp'),(Join-Path $runtime 'player.db'),(Join-Path $runtime 'frames.log'))
    foreach($path in $protectedFiles){[IO.File]::WriteAllText($path,'protected original')}
    $preview=Invoke-TemporaryCleanup $repository 'Preview' 0 3 $false
    $previewReport=[IO.File]::ReadAllText($preview.ReportPath)|ConvertFrom-Json
    Assert-CleanupTest ($preview.Outcome -eq 'Preview' -and (Test-Path -LiteralPath $good)) 'Preview does not delete a qualified fixture'
    Assert-CleanupTest ($preview.CandidateCount -eq 2) 'Only completed pinned fixtures qualify; corrupt middle waits for full validation'
    Assert-CleanupTest (@($previewReport.Targets|Where-Object{$_.Path -in @($failed,$badHeader,$missing)}).Count -eq 0) 'Failed, missing-result and wrong-header dumps are preserved'
    $aged=Invoke-TemporaryCleanup $repository 'Preview' 100 3 $false
    Assert-CleanupTest ($aged.CandidateCount -eq 0) 'Recently written artifacts respect the age guard'
    $lockDirectory=Join-Path $repository 'Work/ClientToolsBuild'
    [void][IO.Directory]::CreateDirectory($lockDirectory)
    $lease=[IO.File]::Open((Join-Path $lockDirectory 'build.lock'),'OpenOrCreate','ReadWrite','None')
    try{$blocked=Invoke-TemporaryCleanup $repository 'Clean' 0 3 $false}
    finally{$lease.Dispose()}
    Assert-CleanupTest ($blocked.Outcome -eq 'Failed' -and $blocked.DeletedCount -eq 0 -and (Test-Path -LiteralPath $good)) 'An active build lease prevents every deletion'
    $cleaned=Invoke-TemporaryCleanup $repository 'Clean' 0 3 $false
    Assert-CleanupTest ($cleaned.DeletedCount -eq 1 -and !(Test-Path -LiteralPath $good)) 'Clean removes the fully verified generated dump'
    Assert-CleanupTest ($cleaned.Outcome -eq 'PartialFailure' -and (Test-Path -LiteralPath $badTail)) 'Nonzero bytes inside the large dump are detected and retained'
    Assert-CleanupTest ((Test-Path -LiteralPath (Join-Path ([IO.Path]::GetDirectoryName($good)) 'result.json'))) 'Successful test receipts remain after removing their generated payload'
    Assert-CleanupTest (@($protectedFiles|Where-Object{[IO.File]::ReadAllText($_) -ne 'protected original'}).Count -eq 0) 'Real dump, database and raw log are unchanged'
    $outside=Join-Path $output 'outside'
    [void][IO.Directory]::CreateDirectory($outside)
    [IO.File]::WriteAllText((Join-Path $outside 'sentinel'),'outside original')
    $junction=Join-Path $repository 'ClientTools/Launcher/obj'
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($junction))
    $null=New-Item -ItemType Junction -Path $junction -Target $outside
    $linked=Invoke-TemporaryCleanup $repository 'Preview' 0 3 $false
    $linkedReport=[IO.File]::ReadAllText($linked.ReportPath)|ConvertFrom-Json
    Assert-CleanupTest (@($linkedReport.Preserved|Where-Object{$_.Path -eq $junction -and $_.Reason -like '*重解析点*'}).Count -eq 1) 'Junction caches are refused before traversal'
    Assert-CleanupTest ([IO.File]::ReadAllText((Join-Path $outside 'sentinel')) -eq 'outside original') 'External junction target remains unchanged'
    $refused=$false
    try{[void](Assert-CleanupPath $outside $repository)}catch{$refused=$true}
    Assert-CleanupTest $refused 'A resolved path outside the repository cannot be cleaned'
    [IO.Directory]::Delete($junction);$junction=$null

    # Old current/previous candidates must be preserved independently of age
    # and KeepRecent. The client path is relative to repository/Server.
    $client=Join-Path $output 'client';[void][IO.Directory]::CreateDirectory((Join-Path $client 'LocalTools'))
    $ids=@()
    for($i=0;$i -lt 6;$i++){
        $id=[Guid]::NewGuid().ToString('N');$ids+=$id
        $run=Join-Path $repository ('Work/ClientToolsBuild/'+$id)
        $cache=Join-Path $run 'candidate';[void][IO.Directory]::CreateDirectory($cache)
        [IO.File]::WriteAllText((Join-Path $cache 'generated.dll'),'rebuildable')
        Save-CleanupTestJson (Join-Path $run 'build-result.json') ([ordered]@{Schema=1;BuildId=$id;Outcome='Passed';Failure=$null;Candidate=$cache})
        [IO.Directory]::SetLastWriteTimeUtc($run,[DateTime]::UtcNow.AddMinutes(-20+$i))
    }
    $config=Join-Path $repository 'Server/config';[void][IO.Directory]::CreateDirectory($config)
    Save-CleanupTestJson (Join-Path $config 'local.json') @{Gameplay=@{ClientDirectory='../../client'}}
    Save-CleanupTestJson (Join-Path $client 'LocalTools/source-tools.local.json') @{Schema=1;BuildId=$ids[0]}
    Save-CleanupTestJson (Join-Path $client 'LocalTools/source-tools.previous.local.json') @{Schema=1;BuildId=$ids[1]}
    $tools=Invoke-TemporaryCleanup $repository 'Preview' 0 2 $false
    $toolsReport=[IO.File]::ReadAllText($tools.ReportPath)|ConvertFrom-Json
    $toolTargets=@($toolsReport.Targets|Where-Object{$_.Kind -eq 'SuccessfulClientBuildCache'})
    Assert-CleanupTest ($toolTargets.Count -eq 2) 'Only older successful unselected tool candidates qualify'
    Assert-CleanupTest (@($toolTargets|Where-Object{$_.Path -like ('*'+$ids[0]+'*') -or $_.Path -like ('*'+$ids[1]+'*')}).Count -eq 0) 'Relative client configuration protects the current and previous package'
    Assert-CleanupTest (@($toolTargets|Where-Object{$_.Path -like ('*'+$ids[4]+'*') -or $_.Path -like ('*'+$ids[5]+'*')}).Count -eq 0) 'KeepRecent protects the newest package groups'
    $failedResult=Join-Path $repository ('Work/ClientToolsBuild/'+$ids[2]+'/build-result.json')
    $metadata=[IO.File]::ReadAllText($failedResult)|ConvertFrom-Json;$metadata.Outcome='Failed';$metadata.Failure='expected'
    Save-CleanupTestJson $failedResult $metadata
    $toolsFailed=Invoke-TemporaryCleanup $repository 'Preview' 0 2 $false
    $failedReport=[IO.File]::ReadAllText($toolsFailed.ReportPath)|ConvertFrom-Json
    Assert-CleanupTest (@($failedReport.Targets|Where-Object{$_.Path -like ('*'+$ids[2]+'*')}).Count -eq 0) 'A failed tool build cannot be treated as an old successful cache'

    $bin=Join-Path $repository 'ClientTools/Launcher/bin';[void][IO.Directory]::CreateDirectory($bin)
    $trackedFile=Join-Path $bin 'tracked.dll';[IO.File]::WriteAllText($trackedFile,'tracked original')
    & git -C $repository init -q
    if($LASTEXITCODE -ne 0){throw 'Synthetic Git initialization failed'}
    & git -C $repository add -- ClientTools/Launcher/bin/tracked.dll
    if($LASTEXITCODE -ne 0){throw 'Synthetic Git staging failed'}
    $trackedPreview=Invoke-TemporaryCleanup $repository 'Preview' 0 2 $false
    $trackedReport=[IO.File]::ReadAllText($trackedPreview.ReportPath)|ConvertFrom-Json
    Assert-CleanupTest (@($trackedReport.Preserved|Where-Object{$_.Path -eq $bin -and $_.Reason -like '*Git*'}).Count -eq 1) 'Git tracked files protect a rebuild-cache directory'
    $obj=Join-Path $repository 'ClientTools/Launcher/obj';[void][IO.Directory]::CreateDirectory($obj)
    [IO.File]::WriteAllText((Join-Path $obj 'Script.pvf'),'protected input')
    $resourcePreview=Invoke-TemporaryCleanup $repository 'Preview' 0 2 $false
    $resourceReport=[IO.File]::ReadAllText($resourcePreview.ReportPath)|ConvertFrom-Json
    Assert-CleanupTest (@($resourceReport.Preserved|Where-Object{$_.Path -eq $obj -and $_.Reason -like '*资源*'}).Count -eq 1) 'Unexpected resources inside a cache remain protected'
    # The main index cannot see a tracked fixture in a nested worktree.
    $nested=Join-Path $repository 'Work/nested';[void][IO.Directory]::CreateDirectory((Join-Path $nested 'Work/ClientDiagnosticsTests'))
    $nestedId=[Guid]::NewGuid().ToString('N');$nestedRun=Join-Path $nested ('Work/ClientDiagnosticsTests/'+$nestedId)
    [void][IO.Directory]::CreateDirectory($nestedRun)
    $nestedDump=Join-Path $nestedRun 'fixture-x64.dmp';New-DiagnosticDumpFixture $nestedDump 9 $true
    Save-CleanupTestJson (Join-Path $nestedRun 'result.json') @{Schema=1;State='Passed';Failure=$null;Root=$nested;Work=$nestedRun;ActualDNF='NOT_RUN';RealPVF='NOT_READ';MachineWER='NOT_MODIFIED'}
    & git -C $nested init -q
    if($LASTEXITCODE -ne 0){throw 'Nested synthetic Git initialization failed'}
    & git -C $nested add -- ('Work/ClientDiagnosticsTests/'+$nestedId+'/fixture-x64.dmp')
    if($LASTEXITCODE -ne 0){throw 'Nested synthetic Git staging failed'}
    $nestedPreview=Invoke-TemporaryCleanup $repository 'Preview' 0 2 $false
    $nestedReport=[IO.File]::ReadAllText($nestedPreview.ReportPath)|ConvertFrom-Json
    Assert-CleanupTest (@($nestedReport.Targets|Where-Object{$_.Path -eq $nestedDump}).Count -eq 0) 'A nested Git worktree index protects its tracked fixture'
    Assert-CleanupTest ((Test-Path -LiteralPath $nestedDump) -and [IO.File]::ReadAllText($trackedFile) -eq 'tracked original') 'Both Git tracked fixtures and cache files remain unchanged'
    # Shrink only this test's known synthetic payloads after all assertions pass.
    # If a test fails, preserve the full original fixtures and report.
    foreach($path in @($failed,$badHeader,$badTail,$missing,$nestedDump)){
        [void](Assert-CleanupPath $path $repository)
        $stream=[IO.File]::Open($path,'Open','Write','None');try{$stream.SetLength(16384)}finally{$stream.Dispose()}
    }
}catch{$failure=$_.Exception.ToString()}
finally{
    if($junction -and (Test-Path -LiteralPath $junction)){
        # Remove only the link itself, with no recursive filesystem operation.
        [IO.Directory]::Delete($junction)
    }
    Save-CleanupTestJson (Join-Path $output 'result.json') ([ordered]@{Schema=1;State=$(if($failure){'Failed'}else{'Passed'});Checks=$checks.ToArray();Failure=$failure;ScriptSHA256=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'Clean-TemporaryArtifacts.ps1') -Algorithm SHA256).Hash;ActualClient='NOT_RUN'})
}
if($failure){[Console]::Error.WriteLine($failure);Write-Host ('Evidence: '+$output);exit 1}
Write-Host ('PASS '+$checks.Count+' cleanup checks; '+$output)
exit 0
