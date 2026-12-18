[CmdletBinding()]
param([string]$Root='')
$ErrorActionPreference='Stop'
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
$Root=[IO.Path]::GetFullPath($Root).TrimEnd('\','/')
. (Join-Path $PSScriptRoot 'Capture-Source.ps1')
$testPowerShell=Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
$testClock=[Diagnostics.Stopwatch]::StartNew()
$testUtf8=[Text.UTF8Encoding]::new($false,$true)
$testOutput=Join-Path $Root ('Work/CaptureConsoleTests/'+[Guid]::NewGuid().ToString('N'))
$testServer=Join-Path $testOutput 'server'
$testId=[Guid]::NewGuid().ToString('N')
$testCapture=Join-Path $testServer ('runtime/logs/captures/'+$testId)
$testFrames=Join-Path $testServer 'runtime/logs/frames.jsonl'
$testStatus=Join-Path $testCapture 'status.json'
$testPackets=Join-Path $testCapture 'packets.log'
$testViewer=Join-Path $testCapture 'viewer.log'
$testStdout=Join-Path $testOutput 'console.txt'
$testStderr=Join-Path $testOutput 'console-error.txt'
$testChild=$null;$testIdentity=$null;$testMaximumWorkingSet=0L;$testChecks=@();$testFailure=$null

function Assert-Test([bool]$Condition,[string]$Message){
    if(!$Condition){throw $Message}
    $script:testChecks+=$Message
}
function Test-Budget{
    if($testClock.Elapsed.TotalSeconds -ge 60){throw 'Capture-console test exceeded its 60-second deadline.'}
    $total=(Get-Process -Id $PID -ErrorAction Stop).WorkingSet64
    if($testChild -and !$testChild.HasExited){$testChild.Refresh();$total+=$testChild.WorkingSet64}
    $script:testMaximumWorkingSet=[Math]::Max($testMaximumWorkingSet,$total)
    if($total -gt 300MB){throw 'Capture-console test exceeded its 300-MiB working-set budget.'}
}
function Wait-Test([scriptblock]$Condition,[string]$Message,[int]$Seconds=5){
    $deadline=[DateTime]::UtcNow.AddSeconds($Seconds)
    do{
        Test-Budget
        if(& $Condition){return}
        if($testChild -and $testChild.HasExited){throw ($Message+'; viewer exited '+$testChild.ExitCode+'; '+[IO.File]::ReadAllText($testStderr))}
        Start-Sleep -Milliseconds 50
    }while([DateTime]::UtcNow -lt $deadline)
    throw ($Message+'; deadline exceeded')
}
function Read-TestStatus{
    try{return ([IO.File]::ReadAllText($testStatus,$testUtf8)|ConvertFrom-Json)}catch{return $null}
}
function Append-TestBytes([byte[]]$Bytes){
    $stream=[IO.FileStream]::new($testFrames,'Append','Write',[IO.FileShare]::ReadWrite)
    try{$stream.Write($Bytes,0,$Bytes.Length);$stream.Flush()}finally{$stream.Dispose()}
}
function New-TestFrame([string]$Direction,[string]$Detail,[string]$Raw,[string]$Plain,
    [string]$Decode='Decoded',[string]$Encoding='wire',[string]$Transport='Game',[int]$Opcode=623,[string]$Outcome=''){
    if(!$Outcome){$Outcome=if($Direction -eq 'ClientToServer'){'Received'}else{'Sent'}}
    return ([ordered]@{
        Time='2026-10-11T00:00:00.0000000Z';Transport=$Transport;Connection='fixture';
        Direction=$Direction;Class=35;Opcode=$Opcode;Length=($Raw.Length/2);
        Outcome=$Outcome;DecodeStatus=$Decode;PlainBodyEncoding=$Encoding;
        RawHex=$Raw;PlainBodyHex=$Plain;Detail=$Detail
    }|ConvertTo-Json -Compress)
}
function Assert-TestChildIdentity{
    $actual=Get-Process -Id $testIdentity.ProcessId -ErrorAction Stop
    if(![string]::Equals($actual.Path,$testIdentity.Path,[StringComparison]::OrdinalIgnoreCase) -or
        $actual.StartTime.ToUniversalTime().Ticks -ne $testIdentity.StartedUtcTicks){
        throw 'Refusing to stop a process whose executable path, PID or start time changed.'
    }
    return $actual
}
function Assert-TestUnlocked([string]$Path){
    $stream=[IO.FileStream]::new($Path,'Open','ReadWrite',[IO.FileShare]::None)
    $stream.Dispose()
}

try{
    [IO.Directory]::CreateDirectory($testCapture)|Out-Null
    [IO.Directory]::CreateDirectory((Join-Path $testServer 'config'))|Out-Null
    [IO.File]::WriteAllText((Join-Path $testServer 'config/server.json'),'{"Diagnostics":{"Frames":"runtime/logs/frames.jsonl"}}',$testUtf8)
    $oldLine=New-TestFrame 'ClientToServer' 'PRE_SESSION_RECORD_MUST_BE_SKIPPED' 'AABB' 'CCDD'
    [IO.File]::WriteAllText($testFrames,($oldLine+"`n"),$testUtf8)
    $driver=Get-Process -Id $PID
    $session=[ordered]@{
        Schema=1;Id=$testId;ProjectRoot=$Root;ServerRoot=$testServer;
        Server=@{ProcessId=$PID;StartedUtcTicks=$driver.StartTime.ToUniversalTime().Ticks};
        FramePath=$testFrames;StartOffset=([IO.FileInfo]::new($testFrames)).Length
    }
    $startSource=Open-CaptureReadFile $testFrames
    try{$session.StartFileIdentity=$startSource.Identity}finally{$startSource.Stream.Dispose()}
    [IO.File]::WriteAllText((Join-Path $testCapture 'session.json'),($session|ConvertTo-Json -Depth 5),$testUtf8)
    if(!(Test-Path -LiteralPath $testPowerShell -PathType Leaf)){throw 'Windows PowerShell 5 executable is missing.'}
    $entry=Join-Path $PSScriptRoot 'Capture-Frames.ps1'
    $command="[Console]::OutputEncoding=[Text.UTF8Encoding]::new(`$false); & '"+$entry.Replace("'","''")+"' -Mode Watch -Root '"+$Root.Replace("'","''")+"' -ServerRoot '"+$testServer.Replace("'","''")+"' -CaptureId '"+$testId+"'; exit `$LASTEXITCODE"
    $encoded=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
    # A process-local override could redirect an otherwise isolated fixture to a real log.
    $override=[Environment]::GetEnvironmentVariable('SERVE100_NEXT_Diagnostics__Frames','Process')
    try{
        # .NET9+ preserves null as an empty environment entry. WinPS5 then sees
        # a nonnull empty override and correctly rejects it, hiding our fixture.
        Remove-Item Env:SERVE100_NEXT_Diagnostics__Frames -ErrorAction SilentlyContinue
        $testChild=Start-Process -FilePath $testPowerShell -ArgumentList @('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-EncodedCommand',$encoded) -WindowStyle Hidden -RedirectStandardOutput $testStdout -RedirectStandardError $testStderr -PassThru
        # Keep the process handle so WinPS5 can read ExitCode after a fast exit.
        $null=$testChild.Handle
    }finally{
        if($null -eq $override){Remove-Item Env:SERVE100_NEXT_Diagnostics__Frames -ErrorAction SilentlyContinue}
        else{[Environment]::SetEnvironmentVariable('SERVE100_NEXT_Diagnostics__Frames',$override,'Process')}
    }
    $started=Get-Process -Id $testChild.Id -ErrorAction Stop
    if(![string]::Equals($started.Path,$testPowerShell,[StringComparison]::OrdinalIgnoreCase)){throw 'Viewer executable is not the expected Windows PowerShell.'}
    $testIdentity=@{Path=$started.Path;ProcessId=$started.Id;StartedUtcTicks=$started.StartTime.ToUniversalTime().Ticks}
    Wait-Test { $state=Read-TestStatus; $state -and $state.State -eq 'Ready' } 'Viewer did not become ready' 10
    Assert-Test ((Read-TestStatus).Records -eq 0) 'StartOffset skips records from before this session'

    $longRaw='A1B2'*700
    $longPlain='C3D4'*650
    $incoming=New-TestFrame 'ClientToServer' 'LONG_FRAME_FIXTURE' $longRaw $longPlain
    $outgoing=New-TestFrame 'ServerToClient' 'OUTGOING_FRAME_FIXTURE' '01020304' '05060708'
    Append-TestBytes ($testUtf8.GetBytes($incoming+"`n"+$outgoing+"`n"))
    Wait-Test { $state=Read-TestStatus; $state -and $state.Records -eq 2 } 'Complete incoming/outgoing records were not consumed'

    $chinese=[string][char]0x4E2D+[char]0x6587+[char]0x5206+[char]0x6BB5
    $partial=New-TestFrame 'ClientToServer' $chinese '11223344' '55667788'
    $partialBytes=$testUtf8.GetBytes($partial)
    $unicodeOffset=$testUtf8.GetByteCount($partial.Substring(0,$partial.IndexOf($chinese)))
    $cut=$unicodeOffset+1
    Append-TestBytes ([byte[]]$partialBytes[0..($cut-1)])
    $length=([IO.FileInfo]::new($testFrames)).Length
    Wait-Test { $state=Read-TestStatus; $state -and $state.SourceOffset -eq $length } 'Split UTF-8 prefix was not read'
    $state=Read-TestStatus
    Assert-Test ($state.Records -eq 2 -and $state.Errors -eq 0) 'A split Chinese UTF-8 sequence is held without a false error'
    Append-TestBytes ([byte[]]$partialBytes[$cut..($partialBytes.Length-1)])
    $length=([IO.FileInfo]::new($testFrames)).Length
    Wait-Test { $state=Read-TestStatus; $state -and $state.SourceOffset -eq $length } 'Incomplete JSON tail was not read'
    $state=Read-TestStatus
    Assert-Test ($state.Records -eq 2 -and $state.Errors -eq 0) 'A valid JSON tail without a newline is held without a false error'
    Append-TestBytes ([byte[]]@(10))
    Wait-Test { $state=Read-TestStatus; $state -and $state.Records -eq 3 } 'Split UTF-8/JSON record was lost after its newline'
    # These are independent display fixtures, not production encoder output.
    $scriptText='[server][/server]'
    $scriptPlain='5B7365727665725D5B2F7365727665725D'+('00'*15)
    $textRecords=@(
        (New-TestFrame 'ServerToClient' 'SCRIPT_TEXT' 'AABB' $scriptPlain 'Decoded' 'channel-zlib-aes' 'Channel' 10),
        (New-TestFrame 'ServerToClient' 'BAD_UTF8_SCRIPT' 'BBCC' ('FF'+$scriptPlain.Substring(2)) 'Decoded' 'channel-zlib-aes' 'Channel' 10),
        (New-TestFrame 'ServerToClient' 'EXCESS_SCRIPT_PADDING' 'CCDD' ($scriptPlain+('00'*16)) 'Decoded' 'channel-zlib-aes' 'Channel' 10),
        (New-TestFrame 'ServerToClient' 'MISSING_PLAIN' 'DDEE' 'DEADBEEF' 'Unavailable' 'channel-zlib-aes' 'Channel' 18),
        (New-TestFrame 'ServerToClient' 'INVALID_PLAIN' 'EEFF' 'DEADBEEF' 'Invalid' 'zlib'),
        (New-TestFrame 'ClientToServer' 'EMPTY_BODY' '0102' '')
    )
    Append-TestBytes ($testUtf8.GetBytes(($textRecords -join "`n")+"`n"))
    Wait-Test { $state=Read-TestStatus; $state -and $state.Records -eq 9 } 'Plaintext display boundary records were not consumed'
    $lifecycle=@(
        (New-TestFrame 'ServerToClient' 'ENQUEUE_STAGE_MUST_BE_HIDDEN' 'FAFB' '0102' 'Decoded' 'wire' 'Game' 623 'SendEnqueued'),
        (New-TestFrame 'ServerToClient' 'SENDING_STAGE_MUST_BE_HIDDEN' 'FAFB' '0102' 'Decoded' 'wire' 'Game' 623 'Sending'),
        (New-TestFrame 'ClientToServer' 'DISPATCH_STAGE_MUST_BE_HIDDEN' 'FAFB' '0102' 'Decoded' 'wire' 'Game' 623 'DispatchStarted'),
        (New-TestFrame 'ServerToClient' 'SEND_FAILED_SUMMARY' 'FEFD' '0102' 'Decoded' 'wire' 'Game' 623 'SendFailed')
    )
    Append-TestBytes ($testUtf8.GetBytes(($lifecycle -join "`n")+"`n"))
    Wait-Test { $state=Read-TestStatus; $state -and $state.Records -eq 13 } 'Lifecycle records were not consumed'
    Assert-Test ((Read-TestStatus).SuppressedRecords -eq 3 -and (Read-TestStatus).DisplayedRecords -eq 10) 'Only actual Received/Sent and failure summaries reach the display'

    $sameLength=([IO.FileInfo]::new($testFrames)).Length
    $newLine=New-TestFrame 'ClientToServer' 'ROTATED_SAME_LENGTH' '10111213' '14151617'
    $padding=[int]($sameLength-$testUtf8.GetByteCount($newLine+"`n"))
    $newLine=New-TestFrame 'ClientToServer' ('ROTATED_SAME_LENGTH'+(' '*$padding)) '10111213' '14151617'
    $firstArchive=$testFrames+'.'+[DateTime]::UtcNow.Ticks.ToString('D20')+'-'+[Guid]::NewGuid().ToString('N')+'.retained'
    [IO.File]::Move($testFrames,$firstArchive)
    [IO.File]::WriteAllText($testFrames,($newLine+"`n"),$testUtf8)
    Assert-Test (([IO.FileInfo]::new($testFrames)).Length -eq $sameLength) 'Replacement generation deliberately has the same length as the consumed file'
    Wait-Test { $state=Read-TestStatus; $state -and $state.Records -eq 14 -and $state.Rotations -eq 1 } 'Same-length replacement generation was missed'

    $rotatedTail=New-TestFrame 'ClientToServer' 'ROTATED_TAIL_MUST_BE_DROPPED' '21222324' '25262728'
    Append-TestBytes ($testUtf8.GetBytes($rotatedTail))
    $tailLength=([IO.FileInfo]::new($testFrames)).Length
    Wait-Test { $state=Read-TestStatus; $state -and $state.SourceOffset -eq $tailLength } 'Rotated partial tail was not buffered'
    $secondArchive=$testFrames+'.'+[DateTime]::UtcNow.Ticks.ToString('D20')+'-'+[Guid]::NewGuid().ToString('N')+'.retained'
    [IO.File]::Delete($firstArchive)
    [IO.File]::Move($testFrames,$secondArchive)
    $afterRotation=New-TestFrame 'ServerToClient' 'AFTER_PARTIAL_ROTATION' '31323334' '35363738'
    [IO.File]::WriteAllText($testFrames,($afterRotation+"`n"),$testUtf8)
    Wait-Test { $state=Read-TestStatus; $state -and $state.Records -eq 15 -and $state.Rotations -eq 2 -and $state.Errors -eq 1 } 'Rotation combined an old partial tail with the new generation'
    $badLine='{BROKEN_JSON:'+ $chinese +'}'
    Append-TestBytes ($testUtf8.GetBytes($badLine+"`n"))
    Wait-Test { $state=Read-TestStatus; $state -and $state.Errors -eq 2 } 'Invalid complete JSON was not reported'
    [IO.File]::WriteAllText((Join-Path $testCapture 'stop.request'),'fixture stop',$testUtf8)
    $stopDeadline=[DateTime]::UtcNow.AddSeconds(5)
    while(!$testChild.HasExited -and [DateTime]::UtcNow -lt $stopDeadline){Test-Budget;Start-Sleep -Milliseconds 50}
    Assert-Test $testChild.HasExited 'Viewer exits after stop.request without a hanging process'
    # Join redirected-output callbacks before asserting bytes and released locks.
    $testChild.WaitForExit()
    Assert-Test ($testChild.ExitCode -eq 0) ('Viewer stop completes successfully; exit='+$testChild.ExitCode)
    $state=Read-TestStatus
    Assert-Test ($state.State -eq 'Stopped' -and $state.Records -eq 15 -and $state.Errors -eq 2 -and $state.Rotations -eq 2) 'Final status seals the rotated session with exact record/error totals'
    Assert-Test ($state.SourceOffset -eq ([IO.FileInfo]::new($testFrames)).Length) 'Stop drains every complete source record'

    $packets=[IO.File]::ReadAllText($testPackets,$testUtf8)
    $console=[IO.File]::ReadAllText($testStdout,$testUtf8)
    $viewer=[IO.File]::ReadAllText($testViewer,$testUtf8)
    Assert-Test ($packets.Contains('C->S') -and $packets.Contains('S->C') -and $console.Contains('C->S') -and $console.Contains('S->C')) 'Both directions appear in disk and console output'
    $spacedRaw=('A1 B2 '*699)+'A1 B2'
    $spacedPlain=('C3 D4 '*649)+'C3 D4'
    Assert-Test ($packets.Contains(' raw: '+$spacedRaw) -and $packets.Contains(' plain: '+$spacedPlain)) 'Disk keeps every raw/plain byte with readable byte spacing and no truncation'
    $rawDisplay=(' raw: '+$spacedRaw).Substring(0,1024)+' '+[char]0x2026
    $plainDisplay=(' plain: '+$spacedPlain).Substring(0,1024)+' '+[char]0x2026
    Assert-Test (!$console.Contains($spacedRaw) -and !$console.Contains($spacedPlain) -and $console.Contains($rawDisplay) -and $console.Contains($plainDisplay)) 'Console truncates each long hex line at exactly 1024 characters while retaining its prefix'
    Assert-Test ($packets.Contains('body=4B plain=OK codec=plaintext') -and $packets.Contains('body=32B plain=OK codec=zlib+AES-128-ECB')) 'Headers identify plaintext length and confirmed codec'
    Assert-Test ($packets.Contains(' text: '+$scriptText) -and $console.Contains(' text: '+$scriptText)) 'Confirmed channel script has a UTF-8 text view at the 15-byte padding boundary'
    Assert-Test (@([regex]::Matches($packets,'text-error: channel script')).Count -eq 2) 'Invalid UTF-8 and excessive padding do not produce a fabricated text view'
    Assert-Test ($packets.Contains('body=-B plain=UNAVAILABLE') -and $packets.Contains('body=-B plain=DECODE_FAILED') -and !$packets.Contains(' plain: DE AD BE EF')) 'Unavailable and invalid records never claim an OK plaintext view'
    Assert-Test ($packets.Contains('body=0B plain=OK codec=plaintext')) 'An empty decoded body remains valid plaintext'
    Assert-Test ($packets.Contains(' detail: '+$chinese) -and $console.Contains(' detail: '+$chinese) -and !$packets.Contains([string][char]0xFFFD)) 'Split Chinese UTF-8 survives intact in both outputs'
    Assert-Test ($packets.Contains('INVALID_JSON '+$badLine) -and $viewer.Contains('Invalid complete frame-log record')) 'Invalid complete JSON keeps its original text and writes viewer.log'
    Assert-Test (!$packets.Contains('PRE_SESSION_RECORD_MUST_BE_SKIPPED')) 'Earlier session data does not enter the packet log'
    Assert-Test (!$packets.Contains('ENQUEUE_STAGE_MUST_BE_HIDDEN') -and !$packets.Contains('SENDING_STAGE_MUST_BE_HIDDEN') -and !$packets.Contains('DISPATCH_STAGE_MUST_BE_HIDDEN')) 'Sending, enqueue and dispatch stages never duplicate the frame text'
    Assert-Test ($packets.Contains('SEND_FAILED_SUMMARY') -and !$packets.Contains(' raw: FE FD')) 'A send failure remains visible without printing its frame bytes again'
    Assert-Test ($packets.Contains('ROTATED_SAME_LENGTH') -and $packets.Contains('AFTER_PARTIAL_ROTATION') -and !$packets.Contains('ROTATED_TAIL_MUST_BE_DROPPED')) 'Replacement generations start at zero and partial tails stay within their own generation'
    foreach($path in @($testFrames,$testPackets,$testViewer,$testStatus,$testStdout,$testStderr)){Assert-TestUnlocked $path}
    Assert-Test $true 'Source, output and status files have no surviving exclusive locks'
    Assert-Test ($null -eq (Get-Process -Id $testIdentity.ProcessId -ErrorAction SilentlyContinue)) 'The sole helper process no longer exists'
}catch{
    $testFailure=$_.Exception.Message
}finally{
    if($testChild -and !$testChild.HasExited){
        try{
            [IO.File]::WriteAllText((Join-Path $testCapture 'stop.request'),'test cleanup',$testUtf8)
            if(!$testChild.WaitForExit(1000)){
                $owned=Assert-TestChildIdentity
                Stop-Process -Id $owned.Id -Force -ErrorAction Stop
                if(!$testChild.WaitForExit(1000)){throw 'Owned test viewer remained alive after cleanup.'}
            }
        }catch{if(!$testFailure){$testFailure=$_.Exception.Message}else{$testFailure+='; cleanup: '+$_.Exception.Message}}
    }
    $testClock.Stop()
    $result=[ordered]@{
        Schema=2;State=$(if($testFailure){'Failed'}else{'Passed'});Baseline=(@(& git -C $Root rev-parse HEAD)[0]);
        Root=$Root;PowerShell=$testPowerShell;Output=$testOutput;Checks=$testChecks;
        ElapsedSeconds=[Math]::Round($testClock.Elapsed.TotalSeconds,3);
        MaximumWorkingSetMiB=[Math]::Round($testMaximumWorkingSet/1MB,2);Failure=$testFailure;
        ClientUI='NOT_OBSERVED';Host='NOT_RUN';HelperProcesses=1;
        ScriptSHA256=@{
            Test=(Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256).Hash;
            Console=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'Capture-Console.ps1') -Algorithm SHA256).Hash;
            Watch=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'Capture-Frames.ps1') -Algorithm SHA256).Hash;
            Configuration=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'Runtime-Config.ps1') -Algorithm SHA256).Hash
            Source=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'Capture-Source.ps1') -Algorithm SHA256).Hash
            Bounded=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'Bounded-Logs.ps1') -Algorithm SHA256).Hash
            BoundedSource=(Get-FileHash -LiteralPath (Join-Path $Root 'Server/src/Serve100.Infrastructure/Diagnostics/BoundedLogFile.cs') -Algorithm SHA256).Hash
        }
    }
    [IO.Directory]::CreateDirectory($testOutput)|Out-Null
    [IO.File]::WriteAllText((Join-Path $testOutput 'result.json'),($result|ConvertTo-Json -Depth 5),$testUtf8)
    if($testChild){$testChild.Dispose()}
}
if($testFailure){[Console]::Error.WriteLine($testFailure);Write-Host ('Evidence: '+$testOutput);exit 1}
Write-Host ('PASS: '+$testChecks.Count+' checks; '+$result.ElapsedSeconds+'s; peak '+$result.MaximumWorkingSetMiB+' MiB; '+$testOutput)
exit 0
