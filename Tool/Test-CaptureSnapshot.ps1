[CmdletBinding()]
param([string]$Root='')
$ErrorActionPreference='Stop'
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
$Root=[IO.Path]::GetFullPath($Root).TrimEnd('\','/')
. (Join-Path $PSScriptRoot 'Capture-Source.ps1')
. (Join-Path $PSScriptRoot 'Bounded-Logs.ps1')
$testClock=[Diagnostics.Stopwatch]::StartNew();$testUtf8=[Text.UTF8Encoding]::new($false,$true)
$testOutput=Join-Path $Root ('Work/CaptureSnapshotTests/'+[Guid]::NewGuid().ToString('N'))
$testServer=Join-Path $testOutput 'server';$testFrames=Join-Path $testServer 'runtime/logs/frames.jsonl'
$testPowerShell=Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
$testChecks=@();$testFailure=$null;$testSources=$null;$testChild=$null;$testIdentity=$null;$testMaximumWorkingSet=0L
function Assert-Test([bool]$Condition,[string]$Message){if(!$Condition){throw $Message};$script:testChecks+=$Message}
function Test-Budget{
    if($testClock.Elapsed.TotalSeconds -ge 60){throw 'Capture-snapshot test exceeded its 60-second deadline.'}
    $total=(Get-Process -Id $PID -ErrorAction Stop).WorkingSet64
    if($testChild -and !$testChild.HasExited){$testChild.Refresh();$total+=$testChild.WorkingSet64}
    $script:testMaximumWorkingSet=[Math]::Max($testMaximumWorkingSet,$total)
    if($total -gt 300MB){throw 'Capture-snapshot test exceeded its 300-MiB working-set budget.'}
}
function New-TestFrame([string]$Raw,[string]$Outcome='Received'){
    return ([ordered]@{Time='2026-10-13T00:00:00Z';Transport='Game';Direction='ClientToServer';Connection='SyntheticSnapshot';Outcome=$Outcome;Length=($Raw.Length/2);RawHex=$Raw}|ConvertTo-Json -Compress)
}
function Run-TestSnapshot([string]$Label,[int]$ExpectedExit){
    $entry=Join-Path $PSScriptRoot 'Capture-Frames.ps1'
    $command="& '"+$entry.Replace("'","''")+"' -Mode Snapshot -Root '"+$Root.Replace("'","''")+"' -ServerRoot '"+$testServer.Replace("'","''")+"'; exit `$LASTEXITCODE"
    $encoded=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
    $stdout=Join-Path $testOutput ($Label+'.txt');$stderr=Join-Path $testOutput ($Label+'-error.txt')
    $override=[Environment]::GetEnvironmentVariable('SERVE100_NEXT_Diagnostics__Frames','Process')
    try{
        Remove-Item Env:SERVE100_NEXT_Diagnostics__Frames -ErrorAction SilentlyContinue
        $script:testChild=Start-Process -FilePath $testPowerShell -ArgumentList @('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-EncodedCommand',$encoded) -WindowStyle Hidden -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
        $null=$testChild.Handle
    }finally{
        if($null -eq $override){Remove-Item Env:SERVE100_NEXT_Diagnostics__Frames -ErrorAction SilentlyContinue}
        else{[Environment]::SetEnvironmentVariable('SERVE100_NEXT_Diagnostics__Frames',$override,'Process')}
    }
    $process=Get-Process -Id $testChild.Id -ErrorAction Stop
    $script:testIdentity=@{ProcessId=$process.Id;Path=$process.Path;StartedUtcTicks=$process.StartTime.ToUniversalTime().Ticks}
    $deadline=[DateTime]::UtcNow.AddSeconds(10)
    while(!$testChild.HasExited){Test-Budget;if([DateTime]::UtcNow -ge $deadline){throw 'Snapshot helper exceeded its 10-second deadline.'};Start-Sleep -Milliseconds 50}
    # Join redirected output callbacks as well as observing process termination.
    $testChild.WaitForExit()
    Assert-Test ($testChild.ExitCode -eq $ExpectedExit) ($Label+' exit='+$testChild.ExitCode+' expected='+$ExpectedExit+'; '+[IO.File]::ReadAllText($stderr))
    $testChild.Dispose();$script:testChild=$null
}
try{
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($testFrames))
    [void][IO.Directory]::CreateDirectory((Join-Path $testServer 'config'))
    [IO.File]::WriteAllText((Join-Path $testServer 'config/server.json'),'{"Diagnostics":{"Frames":"runtime/logs/frames.jsonl"}}',$testUtf8)
    $receiptPath=Join-Path $testServer 'runtime/local-run.json'
    $captureMetadata=Join-Path $testServer ('runtime/logs/captures/'+[Guid]::NewGuid().ToString('N'))
    $diagnosticMetadata=Join-Path $testServer ('runtime/diagnostics/sessions/'+[Guid]::NewGuid().ToString('N')+'/session.json')
    $receipt=[ordered]@{Schema=2;Sequence=1;Capture=@{Directory=$captureMetadata};DiagnosticSessionFile=$diagnosticMetadata}
    Write-BoundedMetadataJson $testServer $receiptPath $receipt
    $heldReceipt=Open-BoundedMetadataReader $receiptPath
    try{
        $receipt.Sequence=2
        Write-BoundedMetadataJson $testServer $receiptPath $receipt
        $heldValue=$heldReceipt.ReadToEnd()|ConvertFrom-Json
        Assert-Test ($heldValue.Sequence -eq 1) 'An open metadata reader allows atomic replacement and keeps its original receipt bytes'
    }finally{$heldReceipt.Dispose()}
    $currentReader=Open-BoundedMetadataReader $receiptPath
    try{Assert-Test (($currentReader.ReadToEnd()|ConvertFrom-Json).Sequence -eq 2) 'The next metadata reader opens the replacement receipt'}finally{$currentReader.Dispose()}
    $protected=Get-BoundedProtectedPaths $testServer @($diagnosticMetadata)
    Assert-Test ($protected -contains $receiptPath -and $protected -contains (Join-Path $captureMetadata 'session.json') -and $protected -contains (Join-Path $captureMetadata 'status.json') -and $protected -contains $diagnosticMetadata -and $protected -contains (Join-Path ([IO.Path]::GetDirectoryName($diagnosticMetadata)) 'status.json')) 'Receipt protection preserves the current capture and diagnostic metadata paths after replacement'
    $first=New-TestFrame 'AABB';$second=New-TestFrame 'CCDD' 'Sent';$tail=New-TestFrame 'EEFF'
    $archive=$testFrames+'.'+[DateTime]::UtcNow.Ticks.ToString('D20')+'-'+[Guid]::NewGuid().ToString('N')+'.retained'
    [IO.File]::WriteAllText($archive,($first+"`r`n"+$second+"`n"+$tail),$testUtf8)
    $current=New-TestFrame '11223344';$prefix=$testUtf8.GetBytes($current+"`n")
    $splitUtf8=[byte[]]@(0xE4,0xB8)
    [IO.File]::WriteAllBytes($testFrames,([byte[]]($prefix+$splitUtf8)))
    $testSources=Open-CaptureSourceSnapshot $testFrames
    Assert-Test ($testSources.Sources.Count -eq 2) 'Snapshot captures retained archive then current generation'
    $retired=$testFrames+'.opened-test-source'
    [IO.File]::Move($testFrames,$retired)
    [IO.File]::Delete($archive)
    [IO.File]::WriteAllText($testFrames,((New-TestFrame '55667788')+"`n"),$testUtf8)
    $append=[IO.FileStream]::new($retired,'Append','Write',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    try{$bytes=$testUtf8.GetBytes('AFTER_CAPTURED_BOUNDARY');$append.Write($bytes,0,$bytes.Length)}finally{$append.Dispose()}
    $count=0L;$partial=0L;$all=''
    foreach($source in $testSources.Sources){
        $target=Join-Path $testOutput ($source.Name+'.snapshot.jsonl')
        $copied=Copy-CaptureCompleteLines $source $target;$count+=$copied.Records;$partial+=$copied.DroppedPartialTailLines
        $text=[IO.File]::ReadAllText($target,$testUtf8);$all+=$text
        Assert-Test (!$text.Contains("`r")) 'Snapshot output normalizes complete line endings to LF'
    }
    Assert-Test ($count -eq 3 -and $partial -eq 2) 'Valid JSON without newline and split UTF-8 tails are both excluded'
    Assert-Test ($all.Contains('AABB') -and $all.Contains('CCDD') -and $all.Contains('11223344') -and !$all.Contains('55667788') -and !$all.Contains('EEFF')) 'Captured handles preserve original complete frames through rename and deletion'
    Assert-Test (!$all.Contains('AFTER_CAPTURED_BOUNDARY')) 'Concurrent appends beyond captured byte boundaries do not enter the snapshot'
    foreach($source in $testSources.Sources){$source.Stream.Dispose()};$testSources=$null
    $unlocked=[IO.FileStream]::new($retired,'Open','ReadWrite',[IO.FileShare]::None);$unlocked.Dispose()
    Assert-Test $true 'Renamed snapshot sources release their file handles'

    [IO.File]::WriteAllText($archive,($first+"`n"+$second+"`n"),$testUtf8)
    [IO.File]::WriteAllText($testFrames,($current+"`n"+$tail),$testUtf8)
    Run-TestSnapshot 'snapshot-success' 0
    $manifests=@(Get-ChildItem -LiteralPath (Join-Path $testServer 'runtime/diagnostics') -Filter manifest.json -Recurse -File)
    Assert-Test ($manifests.Count -eq 1) 'CLI emits one successful snapshot manifest'
    $manifest=[IO.File]::ReadAllText($manifests[0].FullName,$testUtf8)|ConvertFrom-Json
    Assert-Test ($manifest.Schema -eq 2 -and $manifest.Records -eq 3 -and $manifest.RawRecords -eq 3 -and $manifest.DroppedPartialTailLines -eq 1 -and $manifest.DroppedPartialTailBytes -eq $testUtf8.GetByteCount($tail)) 'CLI manifest records retained frame counts and exact dropped-tail bytes'
    Assert-Test ($manifest.Retention -match 'evicted' -and $manifest.Files.Count -eq 2 -and $manifest.Files[0].SourceIdentity -and $manifest.Files[0].CapturedSourceBytes -gt 0) 'Manifest states bounded retained history and identifies its captured source bytes'
    foreach($file in $manifest.Files){Assert-Test ((Get-FileHash -LiteralPath (Join-Path $manifests[0].DirectoryName $file.Name) -Algorithm SHA256).Hash -eq $file.SHA256) 'Snapshot SHA256 matches actual exported complete lines'}
    [IO.File]::WriteAllText($testFrames,"{BROKEN_COMPLETE_JSON}`n",$testUtf8)
    Run-TestSnapshot 'snapshot-invalid' 1
    Assert-Test ([IO.File]::ReadAllText((Join-Path $testOutput 'snapshot-invalid-error.txt')).Contains('Invalid complete JSON/UTF-8 record')) 'Invalid complete JSON fails explicitly without fabricating a successful snapshot'
    Assert-Test ((Get-ChildItem -LiteralPath (Join-Path $testServer 'runtime/diagnostics') -Filter manifest.json -Recurse -File).Count -eq 1) 'Failed snapshot does not write a success manifest'
    Test-Budget
}catch{$testFailure=$_.Exception.Message}
finally{
    if($testSources){foreach($source in $testSources.Sources){$source.Stream.Dispose()}}
    if($testChild -and !$testChild.HasExited){
        try{
            $owned=Get-Process -Id $testIdentity.ProcessId -ErrorAction Stop
            if(![string]::Equals($owned.Path,$testIdentity.Path,[StringComparison]::OrdinalIgnoreCase) -or $owned.StartTime.ToUniversalTime().Ticks -ne $testIdentity.StartedUtcTicks){throw 'Refusing to stop an unmatched snapshot helper process.'}
            Stop-Process -Id $owned.Id -Force -ErrorAction Stop
            if(!$testChild.WaitForExit(1000)){throw 'Snapshot helper remained alive after cleanup.'}
        }catch{if(!$testFailure){$testFailure=$_.Exception.Message}else{$testFailure+='; cleanup: '+$_.Exception.Message}}
    }
    if($testChild){$testChild.Dispose()}
    $testClock.Stop();[void][IO.Directory]::CreateDirectory($testOutput)
    $result=[ordered]@{Schema=1;State=$(if($testFailure){'Failed'}else{'Passed'});Baseline=(@(& git -C $Root rev-parse HEAD)[0]);Output=$testOutput;Checks=$testChecks;Failure=$testFailure;ElapsedSeconds=[Math]::Round($testClock.Elapsed.TotalSeconds,3);MaximumWorkingSetMiB=[Math]::Round($testMaximumWorkingSet/1MB,2);MaximumConcurrentHelperProcesses=1;Host='NOT_RUN';ClientUI='NOT_OBSERVED';ScriptSHA256=@{Test=(Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256).Hash;Source=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'Capture-Source.ps1') -Algorithm SHA256).Hash;Snapshot=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'Capture-Frames.ps1') -Algorithm SHA256).Hash;Bounded=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'Bounded-Logs.ps1') -Algorithm SHA256).Hash;BoundedSource=(Get-FileHash -LiteralPath (Join-Path $Root 'Server/src/Serve100.Infrastructure/Diagnostics/BoundedLogFile.cs') -Algorithm SHA256).Hash}}
    [IO.File]::WriteAllText((Join-Path $testOutput 'result.json'),($result|ConvertTo-Json -Depth 5),$testUtf8)
}
if($testFailure){[Console]::Error.WriteLine($testFailure);Write-Host ('Evidence: '+$testOutput);exit 1}
Write-Host ('PASS: '+$testChecks.Count+' checks; '+$result.ElapsedSeconds+'s; peak '+$result.MaximumWorkingSetMiB+' MiB; '+$testOutput)
exit 0
