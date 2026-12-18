[CmdletBinding()]
param([ValidateSet('Menu','Start','Snapshot','Network','Watch')][string]$Mode='Menu',
    [string]$Root='', [string]$ServerRoot='', [string]$CaptureId='',
    [ValidateRange(0,256)][int]$Interface=0,[ValidateRange(1,3600)][int]$Seconds=60)
$ErrorActionPreference='Stop'
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
$taskRoot=[IO.Path]::GetFullPath($Root).TrimEnd('\','/')
$taskNext=if($ServerRoot){[IO.Path]::GetFullPath($ServerRoot).TrimEnd('\','/')}else{Join-Path $taskRoot 'Server'}
. (Join-Path $PSScriptRoot 'Runtime-Config.ps1')
. (Join-Path $PSScriptRoot 'Capture-Source.ps1')
try {
    $taskAllowedNext=Join-Path $taskRoot 'Server'
    $taskAllowedWork=([IO.Path]::GetFullPath((Join-Path $taskRoot 'Work'))).TrimEnd('\')+'\'
    if(![string]::Equals($taskNext,$taskAllowedNext,[StringComparison]::OrdinalIgnoreCase) -and !$taskNext.StartsWith($taskAllowedWork,[StringComparison]::OrdinalIgnoreCase)){throw 'Capture ServerRoot must belong to this project.'}
    if($Mode -eq 'Watch') {
        & (Join-Path $PSScriptRoot 'Capture-Console.ps1') -Root $taskRoot -ServerRoot $ServerRoot -CaptureId $CaptureId
        exit $LASTEXITCODE
    }
    if($Mode -eq 'Menu') {
        Write-Host '1 Start server with full application-frame logging'
        Write-Host '2 Snapshot complete frame-log records from this runtime'
        Write-Host '3 Optional TShark network capture (Npcap/interface required)'
        switch(Read-Host 'Choose1/2/3') {1 {$Mode='Start'} 2 {$Mode='Snapshot'} 3 {$Mode='Network'} default {throw 'Choose1/2/3'}}
    }
    if($Mode -eq 'Start') {& (Join-Path $taskRoot 'Tool/Commands/START_SERVER.bat');exit $LASTEXITCODE}
    $taskOutput=Join-Path $taskNext ('runtime/diagnostics/capture-'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff')+'-'+[Guid]::NewGuid().ToString('N').Substring(0,8))
    [IO.Directory]::CreateDirectory($taskOutput)|Out-Null
    if($Mode -eq 'Network') {
        $taskCommand=Get-Command tshark -ErrorAction SilentlyContinue
        $taskTshark=if($taskCommand){$taskCommand.Source}else{Join-Path ${env:ProgramFiles} 'Wireshark/tshark.exe'}
        if(!(Test-Path -LiteralPath $taskTshark -PathType Leaf)){throw 'TShark is not installed; application-frame capture remains available without it'}
        if($Interface -eq 0){& $taskTshark -D;if($LASTEXITCODE -ne 0){throw 'Cannot list capture interfaces'};$Interface=[int](Read-Host 'Interface number (select loopback for local client)')}
        if($Interface -lt 1 -or $Interface -gt 256){throw 'Invalid interface'}
        $taskChannel=[int](Get-RuntimeValue $taskNext 'Server' 'ChannelPort');$taskGame=[int](Get-RuntimeValue $taskNext 'Server' 'GamePort')
        $taskCapture=Join-Path $taskOutput 'network.pcapng'
        & $taskTshark -i $Interface -f "tcp port $taskChannel or tcp port $taskGame" -a "duration:$Seconds" -w $taskCapture
        if($LASTEXITCODE -ne 0){throw 'Network capture failed; check Npcap and capture permission'}
        Write-Host "Private network capture: $taskCapture";exit 0
    }
    $taskFrame=Get-FramePath $taskNext
    $taskFiles=@();$taskTotal=0L;$taskRaw=0L;$taskIncomplete=0L;$taskIncompleteBytes=0L
    # Open retained identities before reading. A writer can rename or delete
    # them afterwards; each fixed byte boundary still belongs to its handle.
    $taskSnapshot=Open-CaptureSourceSnapshot $taskFrame
    try{
        if(!$taskSnapshot.Sources.Count){throw 'No frame logs yet; start with Tool/Commands/START_SERVER.bat, reproduce the action, then snapshot'}
        foreach($taskInput in $taskSnapshot.Sources){
            $taskTarget=Join-Path $taskOutput ($taskInput.Name+'.snapshot.jsonl')
            $taskCopied=Copy-CaptureCompleteLines $taskInput $taskTarget
            $taskTotal+=$taskCopied.Records;$taskRaw+=$taskCopied.RawRecords
            $taskIncomplete+=$taskCopied.DroppedPartialTailLines;$taskIncompleteBytes+=$taskCopied.DroppedPartialTailBytes
            $taskFiles+=@{Name=[IO.Path]::GetFileName($taskTarget);SourceName=$taskInput.Name;SourceIdentity=$taskInput.Identity;CapturedSourceBytes=$taskInput.Length;Records=$taskCopied.Records;DroppedPartialTailBytes=$taskCopied.DroppedPartialTailBytes;SHA256=(Get-FileHash -LiteralPath $taskTarget -Algorithm SHA256).Hash}
        }
    }finally{foreach($taskInput in $taskSnapshot.Sources){$taskInput.Stream.Dispose()}}
    if($taskTotal -eq 0){throw 'No complete frame records found'}
    $taskManifest=@{Schema=2;CreatedUtc=[DateTime]::UtcNow.ToString('o');CapturedUtc=$taskSnapshot.CapturedUtc;Scope='Complete lines inside captured retained-file byte boundaries; RawHex unchanged; newline normalized; no IP/TCP headers';
        Retention='Automatic runtime logs are bounded by the configured runtime log quota; older records may have been evicted. This export is not full history and excludes pending writer queues. Explicit evidence exports use the project storage budget separately.';
        Records=$taskTotal;RawRecords=$taskRaw;DroppedPartialTailLines=$taskIncomplete;DroppedPartialTailBytes=$taskIncompleteBytes;SkippedDuringOpen=$taskSnapshot.SkippedDuringOpen;Files=$taskFiles;Private=$true;ClientUI='NOT_OBSERVED'}
    [IO.File]::WriteAllText((Join-Path $taskOutput 'manifest.json'),($taskManifest|ConvertTo-Json -Depth 6),[Text.UTF8Encoding]::new($false))
    Write-Host "Private application-frame snapshot: $taskOutput; records=$taskTotal raw=$taskRaw"
    if($taskRaw -eq 0){Write-Host 'Metadata only: restart normally with Tool/Commands/START_SERVER.bat to record full RawHex'}
    exit 0
}catch{[Console]::Error.WriteLine($_.Exception.Message);exit 1}
