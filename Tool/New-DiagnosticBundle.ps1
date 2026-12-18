[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$SessionFile,
    [Parameter(Mandatory=$true)][string]$IncidentFile,
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [switch]$IncludeDump,
    [ValidateRange(1,2147483647)][long]$LogBudgetBytes=64MB,
    [ValidateRange(0,1099511627776)][long]$AutoCopyDumpBytes=128MB,
    [ValidateRange(1,1099511627776)][long]$MaxDumpBytes=2GB
)
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
[AppContext]::SetSwitch('Switch.System.IO.UseLegacyPathHandling',$false)
[AppContext]::SetSwitch('Switch.System.IO.BlockLongPaths',$false)
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Management/Microsoft.PowerShell.Management.psd1')
Import-Module (Join-Path $PSHOME 'Modules/CimCmdlets/CimCmdlets.psd1')
$bundleUtf8=[Text.UTF8Encoding]::new($false,$true)
$bundleEntries=[Collections.Generic.List[object]]::new()
$bundleMissing=[Collections.Generic.List[string]]::new()
$bundleErrors=[Collections.Generic.List[string]]::new()
$bundleRemaining=$LogBudgetBytes
$bundleDirectory='';$bundleSafeIncident='';$bundleSession=$null;$bundleIncident=$null;$bundleCreated=$false
$bundleComparison=[StringComparison]::OrdinalIgnoreCase
. (Join-Path $PSScriptRoot 'Capture-Source.ps1')

function Read-BundleSharedText([string]$Path){
    $stream=[IO.FileStream]::new((Get-BundleIOPath $Path),'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    $reader=$null
    try{$reader=[IO.StreamReader]::new($stream,$bundleUtf8);return $reader.ReadToEnd()}
    finally{if($reader){$reader.Dispose()}else{$stream.Dispose()}}
}

function Get-BundleNormalPath([string]$Path){
    if($Path.StartsWith('\\?\UNC\',[StringComparison]::OrdinalIgnoreCase)){return '\\'+$Path.Substring(8)}
    if($Path.StartsWith('\\?\',[StringComparison]::Ordinal)){return $Path.Substring(4)}
    return $Path
}
function Get-BundleIOPath([string]$Path){
    $Path=$Path.Replace('/','\')
    if($Path.StartsWith('\\?\',[StringComparison]::Ordinal)){return $Path}
    if($Path.StartsWith('\\',[StringComparison]::Ordinal)){return '\\?\UNC\'+$Path.Substring(2)}
    return '\\?\'+$Path
}
function Get-BundleSHA256([string]$Path){
    $stream=$null;$hash=$null
    try{
        $stream=[IO.FileStream]::new((Get-BundleIOPath $Path),'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete),131072)
        $hash=[Security.Cryptography.SHA256]::Create()
        return ([BitConverter]::ToString($hash.ComputeHash($stream))).Replace('-','')
    }finally{if($stream){$stream.Dispose()};if($hash){$hash.Dispose()}}
}

function Get-Field($Value,[string]$Name,$Default=$null){
    if($null -ne $Value -and $Value.PSObject.Properties[$Name]){return $Value.$Name}
    return $Default
}
function Get-FullSafePath([string]$Path){
    $Path=Get-BundleNormalPath $Path
    if([string]::IsNullOrWhiteSpace($Path) -or ![IO.Path]::IsPathRooted($Path)){throw 'A diagnostic path must be absolute.'}
    if(($Path -split '[\\/]') -contains '..'){throw 'Parent traversal is not allowed in diagnostic paths.'}
    return (Get-BundleNormalPath ([IO.Path]::GetFullPath((Get-BundleIOPath $Path)))).TrimEnd('\','/')
}
function Test-Within([string]$Path,[string]$Directory){
    return $Path.Equals($Directory,$bundleComparison) -or $Path.StartsWith($Directory+[IO.Path]::DirectorySeparatorChar,$bundleComparison)
}
function Assert-NoReparse([string]$Path){
    $cursor=$Path
    while($cursor){
        $attributes=$null
        try{$attributes=[IO.File]::GetAttributes((Get-BundleIOPath $cursor))}catch{
            $pathError=$_.Exception.GetBaseException()
            if($pathError -isnot [IO.FileNotFoundException] -and $pathError -isnot [IO.DirectoryNotFoundException]){throw}
        }
        if($null -ne $attributes -and ($attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw ('Reparse points are not accepted: '+$cursor)}
        $parent=Get-BundleNormalPath ([IO.Path]::GetDirectoryName((Get-BundleIOPath $cursor)))
        if(!$parent -or $parent -eq $cursor){break};$cursor=$parent
    }
}
function Write-BundleJson([string]$Path,$Value){
    [IO.File]::WriteAllText((Get-BundleIOPath $Path),($Value|ConvertTo-Json -Depth 24),$bundleUtf8)
}
function Add-Missing([string]$Text){if(!$bundleMissing.Contains($Text)){$bundleMissing.Add($Text)}}
function New-Entry([string]$Kind,[string]$Path){
    $entry=[ordered]@{
        Kind=$Kind;SourcePath=$Path;Status='Pending';Complete=$false;Portable=$false;
        RequestedStartOffset=0L;SnapshotEndOffset=$null;CapturedStartOffset=$null;CapturedEndOffset=$null;
        CapturedBytes=0L;OmittedPrefixBytes=0L;OmittedSuffixBytes=0L;ArtifactPath=$null;
        SHA256=$null;HashScope=$null;SourceLengthBefore=$null;SourceLengthAfter=$null;
        SourceLastWriteUtcBefore=$null;SourceLastWriteUtcAfter=$null;SourceChanged=$null;
        IncompleteTailBytes=0L;ValidJsonRecords=0L;InvalidJsonRecords=0L;JsonValidationSkippedRecords=0L;
        Errors=[Collections.Generic.List[string]]::new()
    }
    $bundleEntries.Add($entry);return $entry
}
function Add-EntryError($Entry,[string]$Code,[string]$Message){
    $Entry.Errors.Add($Code+': '+$Message)
    $bundleErrors.Add($Entry.Kind+' '+$Code+': '+$Message)
}
function Assert-LogPath([string]$Path){
    $full=Get-FullSafePath $Path
    if(!(Test-Within $full $bundleRuntime)){throw 'Log sources must remain in this server runtime directory.'}
    if([IO.Path]::GetExtension($full).ToLowerInvariant() -notin @('.log','.jsonl','.json','.txt')){throw 'Unsupported log source extension.'}
    if(($full -split '[\\/]') -match '^(data|profile|profiles|config)$'){throw 'Player data, profiles and configuration cannot be collected as logs.'}
    Assert-NoReparse $full;return $full
}
function Assert-ArtifactPath([string]$Path,[string]$Kind){
    $full=Get-FullSafePath $Path
    $extension=[IO.Path]::GetExtension($full).ToLowerInvariant()
    $expected=switch($Kind){
        'MiniDump'{'.dmp'}
        'MiniDumpAnalysis'{'.json'}
        'WindowsApplicationEventXml'{'.xml'}
        'NativeCrashReport'{'.cra'}
        'NativeClientLog'{@('.log','.txt')}
        default{throw ('Unsupported incident artifact kind: '+$Kind)}
    }
    if($extension -notin @($expected)){throw 'Incident artifact kind and extension do not match.'}
    $inside=Test-Within $full $bundleSessionDirectory
    $clientCrash=$bundleClientDirectory -and (Test-Within $full $bundleClientDirectory) -and $Kind -in @('MiniDump','NativeCrashReport')
    $clientLog=$false
    if($Kind -eq 'NativeClientLog' -and $bundleClientDirectory){
        foreach($name in @('BugTrace.log','LagLog.txt')){if($full.Equals((Join-Path $bundleClientDirectory $name),$bundleComparison)){$clientLog=$true;break}}
    }
    $werDump=$false
    if($Kind -eq 'MiniDump'){foreach($directory in $bundleDumpDirectories){if(Test-Within $full $directory){$werDump=$true;break}}}
    if(!$inside -and !$clientCrash -and !$werDump -and !$clientLog){throw 'Artifact is outside the allowed session, crash/dump directories and exact native-client log whitelist.'}
    if(($full -split '[\\/]') -match '^(data|profile|profiles|config)$'){throw 'Player data, profiles and configuration cannot be collected as artifacts.'}
    Assert-NoReparse $full;return $full
}
function Get-AllowedDumpDirectories{
    $directories=[Collections.Generic.List[string]]::new()
    if($env:LOCALAPPDATA){$directories.Add((Get-FullSafePath (Join-Path $env:LOCALAPPDATA 'CrashDumps')))}
    foreach($directory in @(Get-Field $bundleSession 'DumpDirectories' @())){
        if($directory){$full=Get-FullSafePath ([string]$directory);Assert-NoReparse $full;if(!$directories.Contains($full)){$directories.Add($full)}}
    }
    # Read only the two known applications' WER folders, never broad event logs or registry exports.
    foreach($view in @([Microsoft.Win32.RegistryView]::Registry64,[Microsoft.Win32.RegistryView]::Registry32)){
        $registry=$null
        try{
            $registry=[Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine,$view)
            foreach($application in @('DNF.exe','DNF100Launcher.exe')){
                $key=$null
                try{
                    $key=$registry.OpenSubKey('SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\'+$application,$false)
                    if($key){$folder=$key.GetValue('DumpFolder');if($folder){$full=Get-FullSafePath ([string]$folder);Assert-NoReparse $full;if(!$directories.Contains($full)){$directories.Add($full)}}}
                }finally{if($key){$key.Dispose()}}
            }
        }catch{Add-Missing ('WER '+$view+' dump directory lookup failed: '+$_.Exception.Message)}finally{if($registry){$registry.Dispose()}}
    }
    return $directories.ToArray()
}
function Select-ProcessIdentity($Value){
    if(!$Value){return $null}
    $identity=[ordered]@{}
    foreach($name in @('ProcessId','ExecutablePath','Path','StartedUtcTicks','HostPath','HostSHA256','BuildId','SourceCommit','SourceDigest','BuildManifestPath')){
        if($Value.PSObject.Properties[$name]){$identity[$name]=$Value.$name}
    }
    return $identity
}
function Get-FileMetadata([string]$Path){
    $info=[IO.FileInfo]::new((Get-BundleIOPath $Path));$info.Refresh()
    if(!$info.Exists){throw [IO.FileNotFoundException]::new('Evidence source was not found.',$Path)}
    return @{Length=$info.Length;LastWriteUtc=$info.LastWriteTimeUtc.ToString('o')}
}
function Set-AfterMetadata($Entry,[string]$Path,$Before){
    try{
        $after=Get-FileMetadata $Path
        $Entry.SourceLengthAfter=$after.Length;$Entry.SourceLastWriteUtcAfter=$after.LastWriteUtc
        $Entry.SourceChanged=($after.Length -ne $Before.Length -or $after.LastWriteUtc -ne $Before.LastWriteUtc)
        if($Entry.SourceChanged){Add-EntryError $Entry 'SourceChanged' 'Length or write time changed during collection; the copied range is a snapshot, not a sealed source.'}
    }catch{Add-EntryError $Entry 'SourceUnavailableAfterRead' $_.Exception.Message;$Entry.SourceChanged=$true}
}
function Get-FreeBytes([string]$Directory){
    $drive=[IO.DriveInfo]::new((Get-BundleNormalPath ([IO.Path]::GetPathRoot((Get-BundleIOPath $Directory)))))
    if(!$drive.IsReady){throw 'Output drive is not ready.'};return $drive.AvailableFreeSpace
}
function Get-ReadErrorCode($Exception){
    while($Exception.InnerException){$Exception=$Exception.InnerException}
    if($Exception -is [UnauthorizedAccessException]){return 'AccessDenied'}
    if($Exception -is [IO.FileNotFoundException] -or $Exception -is [IO.DirectoryNotFoundException]){return 'NotFound'}
    if($Exception -is [IO.IOException]){if(($Exception.HResult -band 65535) -in @(32,33)){return 'SharingViolation'};return 'IOFailure'}
    return 'ReadFailed'
}
function Test-CompleteJsonLine([IO.MemoryStream]$Line,$Entry){
    try{
        $text=$bundleUtf8.GetString($Line.ToArray()).TrimEnd("`r")
        if(!$text.Trim()){throw 'Empty JSONL record.'}
        $null=$text|ConvertFrom-Json -ErrorAction Stop
        $Entry.ValidJsonRecords++
    }catch{
        $Entry.InvalidJsonRecords++
        if($Entry.InvalidJsonRecords -le 8){Add-EntryError $Entry 'InvalidCompleteJsonRecord' $_.Exception.Message}
    }
}
function Copy-LogSnapshot([string]$Kind,[string]$Path,[long]$StartOffset=0,[bool]$JsonLines=$false,[string]$StartFileIdentity='',$OpenedSource=$null,[bool]$RetentionGap=$false){
    $entry=New-Entry $Kind $Path;$entry.RequestedStartOffset=$StartOffset
    $entry['RequestedStartFileIdentity']=$StartFileIdentity;$entry['RetentionGap']=$RetentionGap
    $nativeLog=$Kind -eq 'NativeClientLog'
    $entry['ContentFormat']=if($nativeLog){'RAW_NATIVE_TEXT_UNKNOWN_ENCODING'}elseif($JsonLines){'JSONL'}elseif([IO.Path]::GetExtension($Path) -eq '.json'){'JSON_DOCUMENT'}else{'TEXT'}
    $source=$null;$target=$null;$hash=$null;$line=$null;$before=$null;$targetPath=''
    try{
        $full=if($nativeLog){Assert-ArtifactPath $Path 'NativeClientLog'}else{Assert-LogPath $Path};$entry.SourcePath=$full
        if($StartOffset -lt 0){throw 'The source start offset cannot be negative.'}
        if($OpenedSource){
            Assert-NoReparse (Get-BundleNormalPath $OpenedSource.Path)
            $source=$OpenedSource.Stream;$full=Get-BundleNormalPath $OpenedSource.Path;$entry.SourcePath=$full
            $end=[long]$OpenedSource.Length;$before=@{Length=$end;LastWriteUtc=$null}
            $entry['SourceMetadataScope']='Opened source handle and fixed captured length'
        }else{
            $before=Get-FileMetadata $full
            $source=[IO.FileStream]::new((Get-BundleIOPath $full),'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete),131072)
            $end=$source.Length
        }
        $entry.SourceLengthBefore=$before.Length;$entry.SourceLastWriteUtcBefore=$before.LastWriteUtc
        $entry['SourceIdentity']=Get-CaptureFileIdentity $source;$entry.SnapshotEndOffset=$end
        if($StartOffset -gt 0 -and (!$StartFileIdentity -or $StartFileIdentity -cne $entry.SourceIdentity) -and !$nativeLog){
            $StartOffset=0;$entry.RetentionGap=$true
            Add-EntryError $entry 'UnverifiedSessionStart' 'The session offset has no matching source identity; retained bytes are collected from zero and are not complete session history.'
        }
        if($entry.RetentionGap){Add-EntryError $entry 'RetentionGap' 'The session start generation is unavailable or unverified; only currently retained source ranges are collected.'}
        if($StartOffset -gt $end){$entry.Status='SourceTruncated';throw 'The source is shorter than its session start offset.'}
        $available=$end-$StartOffset
        if($available -gt 0 -and $bundleRemaining -le 0){
            $entry.Status='BudgetExceeded';$entry.OmittedPrefixBytes=$available
            Add-EntryError $entry 'LogBudgetExceeded' 'No log budget remains; source retained in place.';return
        }
        $start=[Math]::Max($StartOffset,$end-$bundleRemaining)
        if($start -gt $StartOffset -and !$nativeLog){
            # Align a bounded tail to the next complete record; never invent a JSON prefix.
            [void]$source.Seek($start-1,[IO.SeekOrigin]::Begin)
            if($source.ReadByte() -ne 10){
                $alignBuffer=New-Object byte[] 131072
                while($source.Position -lt $end){
                    $alignPosition=$source.Position
                    $alignRead=$source.Read($alignBuffer,0,[int][Math]::Min($end-$source.Position,$alignBuffer.Length))
                    if(!$alignRead){throw 'Source ended while locating a complete bounded log line.'}
                    $newline=[Array]::IndexOf($alignBuffer,[byte]10,0,$alignRead)
                    if($newline -ge 0){[void]$source.Seek($alignPosition+$newline+1,[IO.SeekOrigin]::Begin);break}
                }
                $start=$source.Position
            }
            $entry.OmittedPrefixBytes=$start-$StartOffset
            Add-EntryError $entry 'BoundedLogTail' ('Budget omitted '+$entry.OmittedPrefixBytes+' leading session bytes; retained tail starts at a line boundary.')
            if($start -eq $end){$entry.Status='BudgetExceeded';Add-EntryError $entry 'BudgetNoWholeLine' 'No complete line fits in the remaining log budget; source retained in place.';return}
        }
        if($start -gt $StartOffset -and $nativeLog){
            $entry.OmittedPrefixBytes=$start-$StartOffset
            Add-EntryError $entry 'BoundedNativeRawBytes' ('Budget omitted '+$entry.OmittedPrefixBytes+' leading native-log bytes. Encoding and line alignment are unverified; no record boundary is claimed.')
        }
        $entry.CapturedStartOffset=$start
        $copyLength=$end-$start
        if((Get-FreeBytes $bundleDirectory) -lt $copyLength+16MB){$entry.Status='InsufficientDiskSpace';throw 'Insufficient disk space for this log snapshot and metadata reserve.'}
        $name=('{0:D3}-{1}{2}' -f $bundleEntries.Count,($Kind -replace '[^A-Za-z0-9_-]','_'),[IO.Path]::GetExtension($Path))
        $targetPath=Join-Path $bundleDirectory ('evidence/'+$name)
        $target=[IO.FileStream]::new((Get-BundleIOPath $targetPath),'CreateNew','Write',[IO.FileShare]::Read,131072)
        $hash=[Security.Cryptography.SHA256]::Create();$buffer=New-Object byte[] 131072
        [void]$source.Seek($start,[IO.SeekOrigin]::Begin)
        $remaining=$copyLength;$lastNewline=0L;$line=[IO.MemoryStream]::new();$lineTooLong=$false
        while($remaining -gt 0){
            $read=$source.Read($buffer,0,[int][Math]::Min($remaining,$buffer.Length))
            if($read -eq 0){throw 'Source read ended before the frozen snapshot end offset.'}
            $target.Write($buffer,0,$read);[void]$hash.TransformBlock($buffer,0,$read,$buffer,0)
            $lastInBuffer=[Array]::LastIndexOf($buffer,[byte]10,($read-1),$read)
            if($lastInBuffer -ge 0){$lastNewline=$entry.CapturedBytes+$lastInBuffer+1}
            if($JsonLines){
                $scanStart=0
                while($scanStart -lt $read){
                    $newline=[Array]::IndexOf($buffer,[byte]10,$scanStart,($read-$scanStart))
                    $count=if($newline -lt 0){$read-$scanStart}else{$newline-$scanStart}
                    if(!$lineTooLong){
                        if($line.Length+$count -gt 4MB){$lineTooLong=$true;$line.SetLength(0)}
                        elseif($count -gt 0){$line.Write($buffer,$scanStart,$count)}
                    }
                    if($newline -lt 0){break}
                    if($lineTooLong){$entry.JsonValidationSkippedRecords++}else{Test-CompleteJsonLine $line $entry}
                    $line.SetLength(0);$lineTooLong=$false;$scanStart=$newline+1
                }
            }
            $entry.CapturedBytes+=$read;$script:bundleRemaining-=$read;$remaining-=$read
        }
        [void]$hash.TransformFinalBlock([byte[]]@(),0,0)
        $target.Flush();$target.Dispose();$target=$null
        $entry.ArtifactPath='evidence/'+$name;$entry.Portable=$true
        $entry.SHA256=([BitConverter]::ToString($hash.Hash)).Replace('-','');$entry.HashScope='CapturedByteRange'
        $entry.CapturedEndOffset=$start+$entry.CapturedBytes
        $entry.IncompleteTailBytes=$entry.CapturedBytes-$lastNewline
        if($nativeLog){$entry.IncompleteTailBytes=$null;$entry['TailCompleteness']='UNKNOWN_ENCODING_NO_LINE_CLAIM'}
        $jsonDocumentValid=$true
        if($entry.ContentFormat -eq 'JSON_DOCUMENT'){
            $jsonDocumentValid=$false
            try{
                if($entry.OmittedPrefixBytes -gt 0 -or $StartOffset -gt 0){throw 'A bounded JSON document cannot be validated as a complete document.'}
                if($entry.CapturedBytes -gt 4MB){throw 'JSON document parsing is bounded to 4 MiB; raw bytes are retained.'}
                $document=[IO.File]::ReadAllText((Get-BundleIOPath $targetPath),$bundleUtf8)|ConvertFrom-Json -ErrorAction Stop
                if($Kind -in @('ServerRun','ServerFatal') -and [string](Get-Field $document 'RunId') -ne [string]$bundleSession.RunId){throw 'Server metadata RunId does not match the diagnostic session.'}
                $jsonDocumentValid=$true;$entry.IncompleteTailBytes=0L
            }catch{Add-EntryError $entry 'InvalidOrUnverifiedJsonDocument' $_.Exception.Message}
            $entry['JsonDocumentValid']=$jsonDocumentValid
        }
        if(!$nativeLog -and $entry.IncompleteTailBytes -gt 0){Add-EntryError $entry 'IncompleteTail' ('Retained '+$entry.IncompleteTailBytes+' bytes after the last newline; this tail is not a complete record.')}
        if($entry.JsonValidationSkippedRecords){Add-EntryError $entry 'JsonValidationBounded' ('Retained but did not parse '+$entry.JsonValidationSkippedRecords+' JSON records larger than 4 MiB.')}
        $entry.Complete=(!$entry.RetentionGap -and $jsonDocumentValid -and $entry.OmittedPrefixBytes -eq 0 -and ($nativeLog -or $entry.IncompleteTailBytes -eq 0) -and $entry.InvalidJsonRecords -eq 0 -and $entry.JsonValidationSkippedRecords -eq 0)
        $entry.Status=if($nativeLog){if($entry.Complete){'NativeTextReference'}else{'NativeTextReferenceIncomplete'}}elseif($entry.Complete){'SnapshotCollected'}else{'SnapshotIncomplete'}
    }catch{
        if($entry.Status -eq 'Pending'){$entry.Status='ReadFailed'}
        Add-EntryError $entry (Get-ReadErrorCode $_.Exception) $_.Exception.Message
        if($target){$target.Dispose();$target=$null}
        if($targetPath -and [IO.File]::Exists((Get-BundleIOPath $targetPath))){
            $partial=$targetPath+'.partial';[IO.File]::Move((Get-BundleIOPath $targetPath),(Get-BundleIOPath $partial))
            $entry.ArtifactPath='evidence/'+[IO.Path]::GetFileName($partial);$entry.Portable=$true
            $entry.CapturedEndOffset=[long]$entry.CapturedStartOffset+$entry.CapturedBytes
            $entry.SHA256=Get-BundleSHA256 $partial;$entry.HashScope='IncompleteCapturedByteRange'
        }
    }finally{
        if($OpenedSource -and $source -and $before){
            # The pathname may now refer to a different generation or disappear.
            # Post-read length belongs to the same opened identity as the bytes.
            $entry.SourceLengthAfter=$source.Length;$entry.SourceChanged=$source.Length -ne $before.Length
            if($entry.SourceChanged){Add-EntryError $entry 'SourceChanged' 'The opened source grew or shortened after its captured byte boundary.';$entry.Complete=$false;$entry.Status='SourceChanged'}
        }elseif($before){
            Set-AfterMetadata $entry $entry.SourcePath $before
            if($entry.SourceChanged){$entry.Complete=$false;$entry.Status='SourceChanged'}
        }
        if($source -and !$OpenedSource){$source.Dispose()};if($target){$target.Dispose()};if($hash){$hash.Dispose()};if($line){$line.Dispose()}
    }
}
function Copy-RetainedLogSnapshots([string]$Kind,[string]$Path,[long]$StartOffset=0,[bool]$JsonLines=$false,[string]$StartFileIdentity=''){
    $snapshot=$null
    try{
        $full=Assert-LogPath $Path
        $snapshot=Open-CaptureSourceSnapshot (Get-BundleIOPath $full)
        if(!$snapshot.Sources.Count){Copy-LogSnapshot $Kind $Path $StartOffset $JsonLines $StartFileIdentity;return}
        $sources=@($snapshot.Sources);$startIndex=0;$matched=$false;$gap=$false
        if($StartFileIdentity){
            for($index=0;$index -lt $sources.Count;$index++){
                if($sources[$index].Identity -ceq $StartFileIdentity){$startIndex=$index;$matched=$true;break}
            }
            if(!$matched){$gap=$true}
        }elseif($StartOffset -gt 0){$gap=$true}
        for($index=$startIndex;$index -lt $sources.Count;$index++){
            $offset=if($matched -and $index -eq $startIndex){$StartOffset}else{0L}
            if($offset -gt $sources[$index].Length){$offset=0L;$gap=$true}
            Copy-LogSnapshot $Kind $Path $offset $JsonLines $sources[$index].Identity $sources[$index] $gap
            $entry=$bundleEntries[$bundleEntries.Count-1]
            $entry['SessionRequestedStartOffset']=$StartOffset;$entry['SessionRequestedStartFileIdentity']=$StartFileIdentity
            $entry['HistoryScope']='Captured ranges of currently retained generations; not full runtime history'
            $entry['SkippedDuringOpen']=$snapshot.SkippedDuringOpen
            if($snapshot.SkippedDuringOpen.Count){$entry.RetentionGap=$true;$entry.Complete=$false;if($entry.Status -eq 'SnapshotCollected'){$entry.Status='SnapshotIncomplete'};Add-EntryError $entry 'RetainedSourceEvictedDuringOpen' 'A source discovered during enumeration was evicted before its read handle could be opened.'}
        }
    }catch{
        $entry=New-Entry $Kind $Path;$entry.Status='ReadFailed';Add-EntryError $entry (Get-ReadErrorCode $_.Exception) $_.Exception.Message
    }finally{if($snapshot){foreach($source in $snapshot.Sources){$source.Stream.Dispose()}}}
}
function Collect-IncidentArtifact($Artifact){
    $kind=[string](Get-Field $Artifact 'Kind' '');$path=[string](Get-Field $Artifact 'Path' (Get-Field $Artifact 'SourcePath' ''))
    if($kind -eq 'NativeClientLog'){
        $original=Get-Field $Artifact 'SourcePath'
        $originRecheck=@{State='NotRecorded';CheckedUtc=$null;Scope='CURRENT_PATH_METADATA_ONLY';Error=$null}
        if($original){
            try{
                $original=Get-FullSafePath ([string]$original);$knownOrigin=$false
                if($bundleClientDirectory){foreach($name in @('BugTrace.log','LagLog.txt')){if($original.Equals((Join-Path $bundleClientDirectory $name),$bundleComparison)){$knownOrigin=$true;break}}}
                if(!$knownOrigin){throw 'A native-client log source must be exactly BugTrace.log or LagLog.txt in the recorded client directory.'}
                # Check the original file and every existing ancestor before copying
                # its session snapshot. A lexical whitelist alone cannot reject links.
                Assert-NoReparse $original
                try{
                    $attributes=[IO.File]::GetAttributes((Get-BundleIOPath $original))
                    if(($attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw ('Reparse points are not accepted: '+$original)}
                    if(($attributes -band [IO.FileAttributes]::Directory) -ne 0){throw 'The native-client log origin must be a file.'}
                    $originRecheck.State='ExistsNoReparse'
                }catch{
                    $pathError=$_.Exception.GetBaseException()
                    if($pathError -isnot [IO.FileNotFoundException] -and $pathError -isnot [IO.DirectoryNotFoundException]){throw}
                    $originRecheck.State='MissingOriginalNotRechecked';$originRecheck.Error=$pathError.Message
                    Add-Missing ('NativeClientLog original source no longer exists; its saved snapshot is retained but the missing original file cannot be rechecked: '+$original)
                }
                $originRecheck.CheckedUtc=[DateTime]::UtcNow.ToString('o')
            }catch{
                $entry=New-Entry 'NativeClientLog' $path;$entry.Status='ReadFailed';$entry['OriginalSourcePath']=$original
                $originRecheck.State='Rejected';$originRecheck.CheckedUtc=[DateTime]::UtcNow.ToString('o');$originRecheck.Error=$_.Exception.Message
                $entry['OriginalSourceRecheck']=$originRecheck
                Add-EntryError $entry 'RejectedNativeOrigin' $_.Exception.Message
                Add-Missing ('NativeClientLog origin failed the path boundary check; this artifact was not copied and its incident/snapshot remain at their source: '+$path)
                return
            }
        }else{
            Add-Missing ('NativeClientLog original source path was not recorded; only the listed artifact path can be checked: '+$path)
        }
        Copy-LogSnapshot 'NativeClientLog' $path 0 $false
        $entry=$bundleEntries[$bundleEntries.Count-1]
        foreach($name in @('CreatedUtc','Association','SourceRoot','Correlation','SourceEncoding','ReportedException','ReportedNativeException','ReportedTimeUtc','WindowStartUtc','WindowEndUtc')){$entry[$name]=Get-Field $Artifact $name}
        $entry['OriginalSourcePath']=if($original){$original}else{$path}
        $entry['OriginalSourceRecheck']=$originRecheck
        $entry['OriginalSourceRange']=@{StartOffset=(Get-Field $Artifact 'StartOffset');EndOffset=(Get-Field $Artifact 'EndOffset')}
        $entry['SnapshotBytesComplete']=$entry.Complete
        $entry['OriginalSourceWindow']=@{
            Window=(Get-Field $Artifact 'Window');StartOffset=(Get-Field $Artifact 'StartOffset');EndOffset=(Get-Field $Artifact 'EndOffset');
            RequestedEndOffset=(Get-Field $Artifact 'RequestedEndOffset' (Get-Field $Artifact 'EndOffset'));ExcludedBaselinePrefixBytes=(Get-Field $Artifact 'ExcludedBaselinePrefixBytes' (Get-Field $Artifact 'StartOffset'));
            BaselineLength=(Get-Field $Artifact 'BaselineLength');BaselineModifiedUtc=(Get-Field $Artifact 'BaselineModifiedUtc');SourceModifiedUtc=(Get-Field $Artifact 'SourceModifiedUtc');
            SessionBaselineLength=(Get-Field $Artifact 'SessionBaselineLength');AppendVerification=(Get-Field $Artifact 'AppendVerification' 'NOT_RECORDED');SourceTimestampReliable=(Get-Field $Artifact 'SourceTimestampReliable');RewrittenExistingPath=(Get-Field $Artifact 'RewrittenExistingPath');
            SourceChanged=(Get-Field $Artifact 'SourceChanged');CompleteWithinWindow=(Get-Field $Artifact 'CompleteWithinWindow');
            OmittedPrefixBytes=(Get-Field $Artifact 'OmittedPrefixBytes' 0);OmittedTailBytes=(Get-Field $Artifact 'OmittedTailBytes' 0);
            ParserState=(Get-Field $Artifact 'ParserState' 'NOT_RECORDED');ParserOmittedBytes=(Get-Field $Artifact 'ParserOmittedBytes')
        }
        if($entry.OriginalSourceWindow.SourceChanged -eq $true -or $entry.OriginalSourceWindow.CompleteWithinWindow -eq $false -or $entry.OriginalSourceWindow.OmittedPrefixBytes -gt 0 -or $entry.OriginalSourceWindow.OmittedTailBytes -gt 0){
            $entry.Complete=$false
            if($entry.Status -eq 'NativeTextReference'){$entry.Status='NativeTextReferenceIncomplete'}
            Add-EntryError $entry 'NativeSourceWindowIncomplete' 'Monitor reports changed, omitted or incomplete original native-log window; a complete snapshot copy does not repair that evidence gap.'
        }
        $entry['ContentInterpretation']='Unvalidated native text reference. Reported exception/time/module/stack remain source claims; old log contents are not automatically attributed to this incident.'
        $recordedHash=Get-Field $Artifact 'SHA256';$entry['RecordedSHA256']=$recordedHash
        if($recordedHash -and $entry.SHA256){
            if($entry.OmittedPrefixBytes -gt 0 -or $entry.CapturedBytes -ne $entry.SnapshotEndOffset){$entry['RecordedHashComparison']='NOT_COMPARABLE_BOUNDED_RANGE'}
            elseif($entry.SHA256 -ne $recordedHash){$entry.Complete=$false;$entry['RecordedHashComparison']='MISMATCH';Add-EntryError $entry 'RecordedHashMismatch' 'Native-log snapshot bytes do not match the monitor hash.'}
            else{$entry['RecordedHashComparison']='MATCHED'}
        }
        return
    }
    $entry=New-Entry $kind $path;$entry['CreatedUtc']=Get-Field $Artifact 'CreatedUtc'
    $entry['Correlation']=Get-Field $Artifact 'Correlation'
    $entry['Association']=Get-Field $Artifact 'Association'
    $entry['SourceRoot']=Get-Field $Artifact 'SourceRoot'
    if($kind -eq 'NativeCrashReport'){$entry['ContentInterpretation']='Unknown native crash-report format; bytes are retained without claiming exception evidence.'}
    $source=$null;$target=$null;$hash=$null;$before=$null;$targetPath=''
    try{
        $full=Assert-ArtifactPath $path $kind;$entry.SourcePath=$full
        $before=Get-FileMetadata $full;$entry.SourceLengthBefore=$before.Length;$entry.SourceLastWriteUtcBefore=$before.LastWriteUtc
        $source=[IO.FileStream]::new((Get-BundleIOPath $full),'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete),131072)
        $length=$source.Length;$entry.SnapshotEndOffset=$length;$entry.CapturedStartOffset=0L
        $isDump=$kind -eq 'MiniDump';$copy=(!$isDump -or $IncludeDump -or $length -le $AutoCopyDumpBytes)
        if($isDump){
            $entry['CopyRequested']=$copy
            $entry['ReferenceReason']=if($copy){$null}else{'Larger than the automatic per-dump copy budget; use -IncludeDump to preserve a portable full copy.'}
            $entry['RetentionRisk']=if($copy){$null}else{'External WER DumpCount or manual cleanup may remove the referenced source; preserve a full copy before that happens.'}
        }
        if($isDump -and ($length -eq 0 -or $length -gt $MaxDumpBytes)){
            $entry.Status=if($length -eq 0){'EmptyDump'}else{'DumpAboveLimit'}
            Add-EntryError $entry $entry.Status 'Dump is retained at its source; no complete hash or copied dump was produced.';return
        }
        if(!$isDump -and $length -gt $bundleRemaining){
            $entry.Status='BudgetExceeded';$entry.OmittedSuffixBytes=$length
            Add-EntryError $entry 'LogBudgetExceeded' 'Non-dump incident evidence exceeds the remaining budget; source retained in place.';return
        }
        if($copy){
            if((Get-FreeBytes $bundleDirectory) -lt $length+16MB){
                Add-EntryError $entry 'InsufficientDiskSpace' 'No copy was started; full source is retained in place.'
                if($isDump){$copy=$false;$entry.ReferenceReason='Insufficient disk space to copy; source is referenced and hashed instead.';$entry.RetentionRisk='External WER retention can remove this unpreserved source.'}
                else{$entry.Status='InsufficientDiskSpace';return}
            }
            if($copy){
                $name=('{0:D3}-{1}{2}' -f $bundleEntries.Count,$kind,[IO.Path]::GetExtension($full))
                $targetPath=Join-Path $bundleDirectory ('evidence/'+$name)
                $target=[IO.FileStream]::new((Get-BundleIOPath $targetPath),'CreateNew','Write',[IO.FileShare]::Read,131072)
            }
        }
        $hash=[Security.Cryptography.SHA256]::Create();$buffer=New-Object byte[] 131072;$remaining=$length
        while($remaining -gt 0){
            $read=$source.Read($buffer,0,[int][Math]::Min($remaining,$buffer.Length));if(!$read){throw 'Evidence ended before its frozen length.'}
            [void]$hash.TransformBlock($buffer,0,$read,$buffer,0)
            if($target){$target.Write($buffer,0,$read)}
            $entry.CapturedBytes+=$read;$remaining-=$read
        }
        [void]$hash.TransformFinalBlock([byte[]]@(),0,0)
        if($target){$target.Flush();$target.Dispose();$target=$null}
        $entry.SHA256=([BitConverter]::ToString($hash.Hash)).Replace('-','')
        $entry.HashScope='FrozenSourceSnapshot';$entry.CapturedEndOffset=$length
        if($copy){$entry.ArtifactPath='evidence/'+$name;$entry.Portable=$true;if(!$isDump){$script:bundleRemaining-=$length}}
        $entry.Status=if($copy){'Copied'}else{'Referenced'};$entry.Complete=$true
        if($kind -in @('MiniDumpAnalysis','WindowsApplicationEventXml')){
            $reader=$null;$xmlStream=$null
            try{
                if($kind -eq 'MiniDumpAnalysis'){
                    if($length -gt 4MB){throw 'Analysis JSON validation is bounded to 4 MiB; raw bytes are retained.'}
                    $null=[IO.File]::ReadAllText((Get-BundleIOPath $targetPath),$bundleUtf8)|ConvertFrom-Json -ErrorAction Stop
                }else{
                    $settings=[Xml.XmlReaderSettings]::new();$settings.DtdProcessing=[Xml.DtdProcessing]::Prohibit
                    $settings.XmlResolver=$null;$settings.MaxCharactersInDocument=8MB
                    $xmlStream=[IO.FileStream]::new((Get-BundleIOPath $targetPath),'Open','Read',[IO.FileShare]::Read)
                    $settings.CloseInput=$true;$reader=[Xml.XmlReader]::Create($xmlStream,$settings)
                    if($reader.MoveToContent() -ne [Xml.XmlNodeType]::Element -or $reader.LocalName -ne 'Event'){throw 'Expected one matched Windows Event XML document.'}
                    while($reader.Read()){}
                }
                $entry['DocumentValidation']='Valid'
            }catch{
                $entry.Complete=$false;$entry.Status='InvalidEvidenceDocument';$entry['DocumentValidation']='InvalidOrBounded'
                Add-EntryError $entry 'InvalidOrUnverifiedEvidenceDocument' $_.Exception.Message
            }finally{if($reader){$reader.Dispose()};if($xmlStream){$xmlStream.Dispose()}}
        }
        $entry['RecordedSHA256']=Get-Field $Artifact 'SHA256'
        if($entry.RecordedSHA256 -and $entry.RecordedSHA256 -ne $entry.SHA256){$entry.Complete=$false;Add-EntryError $entry 'RecordedHashMismatch' 'Source bytes do not match the monitor hash.'}
    }catch{
        if($entry.Status -eq 'Pending'){$entry.Status='ReadFailed'}
        Add-EntryError $entry (Get-ReadErrorCode $_.Exception) $_.Exception.Message
        if($target){$target.Dispose();$target=$null}
        if($targetPath -and [IO.File]::Exists((Get-BundleIOPath $targetPath))){
            $partial=$targetPath+'.partial';[IO.File]::Move((Get-BundleIOPath $targetPath),(Get-BundleIOPath $partial))
            $entry.ArtifactPath='evidence/'+[IO.Path]::GetFileName($partial);$entry.Portable=$true
            $entry.SHA256=Get-BundleSHA256 $partial;$entry.HashScope='IncompleteSnapshot'
        }
    }finally{
        if($source){$source.Dispose()};if($target){$target.Dispose()};if($hash){$hash.Dispose()}
        if($before){
            Set-AfterMetadata $entry $entry.SourcePath $before
            if($entry.SourceChanged){
                $entry.Complete=$false;$entry.Status='SourceChanged'
                if($kind -eq 'MiniDump' -and $entry.ArtifactPath -and !$entry.ArtifactPath.EndsWith('.partial')){
                    $changedPath=Join-Path $bundleDirectory $entry.ArtifactPath
                    [IO.File]::Move((Get-BundleIOPath $changedPath),(Get-BundleIOPath ($changedPath+'.partial')));$entry.ArtifactPath+='.partial';$entry.HashScope='UnsealedSnapshot'
                }
            }
        }
    }
}
function Get-EnvironmentIdentity{
    $identity=[ordered]@{OS=$null;GPU=@();Runtime=@{PowerShell=$PSVersionTable.PSVersion.ToString();CLR=[Environment]::Version.ToString();DotNet=@()};Errors=@()}
    try{$os=Get-CimInstance Win32_OperatingSystem -ErrorAction Stop;$identity.OS=@{Caption=$os.Caption;Version=$os.Version;BuildNumber=$os.BuildNumber;Architecture=$os.OSArchitecture}}catch{$identity.Errors+=('OS: '+$_.Exception.Message)}
    try{$identity.GPU=@(Get-CimInstance Win32_VideoController -ErrorAction Stop|ForEach-Object{@{Name=$_.Name;DriverVersion=$_.DriverVersion;AdapterRAM=$_.AdapterRAM}})}catch{$identity.Errors+=('GPU: '+$_.Exception.Message)}
    foreach($architecture in @('x64','x86')){
        $registry='Registry::HKEY_LOCAL_MACHINE\SOFTWARE\dotnet\Setup\InstalledVersions\'+$architecture+'\sharedfx\Microsoft.NETCore.App'
        try{
            if(Test-Path -LiteralPath $registry){$versions=Get-ItemProperty -LiteralPath $registry;$identity.Runtime.DotNet+=@($versions.PSObject.Properties|Where-Object{$_.Name -match '^\d+\.\d+\.\d+'}|ForEach-Object{@{Architecture=$architecture;Version=$_.Name}})}
        }catch{$identity.Errors+=('DotNet '+$architecture+': '+$_.Exception.Message)}
    }
    return $identity
}
function Get-BuildIdentity{
    $server=Get-Field $bundleSession 'Server'
    $identity=[ordered]@{RecordedBuildId=(Get-Field $server 'BuildId');RecordedHostSHA256=(Get-Field $server 'HostSHA256');HostPath=(Get-Field $server 'HostPath');ActualHostSHA256=$null;HostHashMatches=$null;CurrentSourceCommit=$null;CurrentSourceDirty=$null;Errors=@()}
    try{
        $hostPath=Get-FullSafePath ([string]$identity.HostPath)
        if(!(Test-Within $hostPath $bundleServerRoot)){throw 'Host identity is outside the recorded server directory.'}
        Assert-NoReparse $hostPath
        $identity.ActualHostSHA256=Get-BundleSHA256 $hostPath
        if($identity.RecordedHostSHA256){$identity.HostHashMatches=$identity.ActualHostSHA256 -eq $identity.RecordedHostSHA256}
    }catch{$identity.Errors+=('Host identity: '+$_.Exception.Message)}
    try{
        if((Test-Path -LiteralPath (Join-Path $bundleProjectRoot '.git')) -and (Get-Command git -CommandType Application -ErrorAction SilentlyContinue)){
            $commit=& git -C $bundleProjectRoot rev-parse HEAD 2>$null
            if($LASTEXITCODE -ne 0 -or $commit -notmatch '^[0-9a-f]{40}$'){throw 'Current source commit unavailable.'}
            $identity.CurrentSourceCommit=[string]$commit
            $dirty=& git -C $bundleProjectRoot status --porcelain --untracked-files=no 2>$null
            if($LASTEXITCODE -ne 0){throw 'Source worktree status unavailable.'};$identity.CurrentSourceDirty=@($dirty).Count -gt 0
        }
    }catch{$identity.Errors+=('Source identity: '+$_.Exception.Message)}
    return $identity
}

try{
    # Roots are assertions in the receipt; anchor them to this checked-out tool.
    $toolProject=Get-FullSafePath (Split-Path -Parent $PSScriptRoot)
    $sessionPath=Get-FullSafePath $SessionFile;Assert-NoReparse $sessionPath
    if(([IO.FileInfo]::new((Get-BundleIOPath $sessionPath))).Length -gt 1MB){throw 'Session metadata exceeds the 1-MiB safety limit.'}
    $bundleSession=(Read-BundleSharedText $sessionPath)|ConvertFrom-Json
    if((Get-Field $bundleSession 'Schema') -ne 1){throw 'Unsupported diagnostic session schema.'}
    $bundleProjectRoot=Get-FullSafePath ([string]$bundleSession.ProjectRoot)
    if(!$bundleProjectRoot.Equals($toolProject,$bundleComparison)){throw 'Session ProjectRoot does not match this tool checkout.'}
    $bundleServerRoot=Get-FullSafePath ([string]$bundleSession.ServerRoot)
    if(!(Test-Within $bundleServerRoot $bundleProjectRoot)){throw 'Session ServerRoot is outside this project.'}
    $bundleRuntime=Join-Path $bundleServerRoot 'runtime';$bundleDiagnosticRoot=Join-Path $bundleRuntime 'diagnostics'
    if([string]$bundleSession.RunId -notmatch '^[0-9a-fA-F]{32}$'){throw 'Session RunId must be a GUID in N format.'}
    $bundleSessionDirectory=Join-Path $bundleDiagnosticRoot ('sessions/'+$bundleSession.RunId)
    if(!$sessionPath.Equals((Join-Path $bundleSessionDirectory 'session.json'),$bundleComparison)){throw 'Session file is outside its recorded run directory.'}
    $incidentPath=Get-FullSafePath $IncidentFile
    if(!(Test-Within $incidentPath $bundleSessionDirectory) -or [IO.Path]::GetExtension($incidentPath) -ne '.json'){throw 'Incident file must be a JSON receipt inside this session.'}
    Assert-NoReparse $incidentPath;$bundleSafeIncident=$incidentPath
    if(([IO.FileInfo]::new((Get-BundleIOPath $incidentPath))).Length -gt 16MB){throw 'Incident metadata exceeds the 16-MiB safety limit; original retained in place.'}
    $bundleIncident=(Read-BundleSharedText $incidentPath)|ConvertFrom-Json
    if((Get-Field $bundleIncident 'Schema') -ne 1 -or [string]$bundleIncident.Id -notmatch '^[0-9a-fA-F]{32}$'){throw 'Invalid incident schema or ID.'}
    $bundleClientDirectory=''
    if(Get-Field $bundleSession 'ClientDirectory'){$bundleClientDirectory=Get-FullSafePath ([string]$bundleSession.ClientDirectory);Assert-NoReparse $bundleClientDirectory}
    $bundleDumpDirectories=@(Get-AllowedDumpDirectories)
    $bundleDirectory=Get-FullSafePath $OutputDirectory
    if(!(Test-Within $bundleDirectory $bundleDiagnosticRoot) -or $bundleDirectory.Equals($bundleDiagnosticRoot,$bundleComparison)){throw 'Bundle output must remain inside the private runtime/diagnostics directory.'}
    Assert-NoReparse $bundleDirectory
    if([IO.Directory]::Exists((Get-BundleIOPath $bundleDirectory)) -or [IO.File]::Exists((Get-BundleIOPath $bundleDirectory))){throw 'An existing diagnostic bundle will not be overwritten.'}
    [IO.Directory]::CreateDirectory((Get-BundleIOPath $bundleDirectory))|Out-Null
    # Claim the target with CreateNew as well, closing the check/create race between collectors.
    $owner=[IO.FileStream]::new((Get-BundleIOPath (Join-Path $bundleDirectory '.bundle-owner')),'CreateNew','Write',[IO.FileShare]::None)
    $owner.Dispose()
    $bundleCreated=$true
    [IO.Directory]::CreateDirectory((Get-BundleIOPath (Join-Path $bundleDirectory 'evidence')))|Out-Null
    # Preserve the exact incident first, so a later collection failure cannot erase it.
    [IO.File]::Copy((Get-BundleIOPath $incidentPath),(Get-BundleIOPath (Join-Path $bundleDirectory 'incident.json')),$false)
    $safeSession=[ordered]@{Schema=1;ProjectRoot=$bundleProjectRoot;ServerRoot=$bundleServerRoot;RunId=$bundleSession.RunId;StartUtc=(Get-Field $bundleSession 'StartUtc');ClientDirectory=$bundleClientDirectory;DumpDirectories=$bundleDumpDirectories;Server=(Select-ProcessIdentity (Get-Field $bundleSession 'Server'));Launcher=(Select-ProcessIdentity (Get-Field $bundleSession 'Launcher'))}
    Write-BundleJson (Join-Path $bundleDirectory 'session.json') $safeSession

    $logs=@(
        @{Kind='Frames';Path=(Get-Field $bundleSession 'FrameLogPath');Offset=(Get-Field $bundleSession 'FrameStartOffset' 0);Identity=(Get-Field $bundleSession 'FrameStartFileIdentity' '');Json=$true},
        @{Kind='ServerStdout';Path=(Get-Field $bundleSession 'StandardOutPath');Offset=(Get-Field $bundleSession 'StandardOutStartOffset' 0);Identity=(Get-Field $bundleSession 'StandardOutStartFileIdentity' '');Json=$false},
        @{Kind='ServerStderr';Path=(Get-Field $bundleSession 'StandardErrPath');Offset=(Get-Field $bundleSession 'StandardErrStartOffset' 0);Identity=(Get-Field $bundleSession 'StandardErrStartFileIdentity' '');Json=$false},
        @{Kind='ServerEvents';Path=(Get-Field $bundleSession 'ServerEventsPath');Offset=(Get-Field $bundleSession 'ServerEventsStartOffset' 0);Json=$true},
        @{Kind='ClientMonitor';Path=(Get-Field $bundleSession 'ClientMonitorLogPath');Offset=(Get-Field $bundleSession 'ClientMonitorStartOffset' 0);Json=$true},
        @{Kind='Launcher';Path=(Get-Field $bundleSession 'LauncherLogPath');Offset=(Get-Field $bundleSession 'LauncherLogStartOffset' 0);Json=$false}
    )
    $capture=Get-Field $bundleSession 'Capture'
    foreach($item in @(@{Kind='CapturePackets';Field='PacketLogPath'},@{Kind='CaptureViewer';Field='ViewerLogPath'},@{Kind='CaptureStatus';Field='StatusPath'})){
        if(Get-Field $capture $item.Field){$logs+=@{Kind=$item.Kind;Path=(Get-Field $capture $item.Field);Offset=0;Json=$false}}
    }
    foreach($snapshot in @(Get-Field $bundleSession 'LauncherLogSnapshots' @())){
        if($null -ne $snapshot){$logs+=@{Kind='LauncherSnapshot';Path=(Get-Field $snapshot 'Path');Offset=0;Json=$false;Context=(Get-Field $snapshot 'Kind' 'UnclassifiedSnapshot')}}
    }
    foreach($log in $logs){
        if($log.Path){Copy-RetainedLogSnapshots $log.Kind ([string]$log.Path) ([long]$log.Offset) ([bool]$log.Json) ([string]$log.Identity);if($log.Context){$bundleEntries[$bundleEntries.Count-1]['Context']=$log.Context}}
        else{Add-Missing ($log.Kind+' path not recorded in session; this log could not be collected.')}
    }
    # One server run only: run.json and synchronous emergency fatal records.
    $serverRunDirectory=Join-Path $bundleRuntime ('logs/server/'+$bundleSession.RunId)
    Copy-LogSnapshot 'ServerRun' (Join-Path $serverRunDirectory 'run.json') 0 $false
    try{
        Assert-NoReparse $serverRunDirectory
        if([IO.Directory]::Exists((Get-BundleIOPath $serverRunDirectory))){
            foreach($fatal in @([IO.Directory]::EnumerateFiles((Get-BundleIOPath $serverRunDirectory),'fatal-*.json',[IO.SearchOption]::TopDirectoryOnly)|Sort-Object)){
                Copy-LogSnapshot 'ServerFatal' (Get-BundleNormalPath $fatal) 0 $false
            }
        }
    }catch{
        $entry=New-Entry 'ServerFatalDiscovery' $serverRunDirectory;$entry.Status='ReadFailed';Add-EntryError $entry (Get-ReadErrorCode $_.Exception) $_.Exception.Message
    }
    foreach($artifact in @(Get-Field $bundleIncident 'Artifacts' @())){if($null -ne $artifact){Collect-IncidentArtifact $artifact}}
    foreach($text in @(Get-Field $bundleIncident 'MissingEvidence' @())){if($text){Add-Missing ([string]$text)}}
    $completeDumps=@($bundleEntries|Where-Object{$_.Kind -eq 'MiniDump' -and $_.Complete})
    $eventXml=@($bundleEntries|Where-Object{$_.Kind -eq 'WindowsApplicationEventXml' -and $_.Complete})
    $dumpAnalysis=@($bundleEntries|Where-Object{$_.Kind -eq 'MiniDumpAnalysis' -and $_.Complete})
    if(!$completeDumps.Count){Add-Missing 'No complete, stable dump was obtained. Enable per-user WER LocalDumps and reproduce, then inspect the new dump.'}
    if(!$eventXml.Count){Add-Missing 'No exact client PID/path/time Windows Application event XML was obtained. Event correlation may be absent or delayed.'}
    if(!$dumpAnalysis.Count){Add-Missing 'No dump exception/module/RVA analysis was obtained. Run Read-MiniDump.ps1 -Path on a complete dump.'}
    Add-Missing 'Matching private symbols/source for the failing client modules are not collected; a module/RVA is an exception location, not a proven cause.'
    $build=Get-BuildIdentity;$environment=Get-EnvironmentIdentity
    foreach($errorText in @($build.Errors)+@($environment.Errors)){$bundleErrors.Add($errorText)}
    if($build.HostHashMatches -eq $false){$bundleErrors.Add('Host SHA256 differs from the session receipt; the recorded running build and current file identity must be reconciled.')}
    $collectIncomplete=$bundleErrors.Count -gt 0 -or $bundleMissing.Count -gt 0
    $manifest=[ordered]@{
        Schema=1;RunId=$bundleSession.RunId;IncidentId=$bundleIncident.Id;CollectedUtc=[DateTime]::UtcNow.ToString('o');
        LogBudgetBytes=$LogBudgetBytes;LogBytesUsed=$LogBudgetBytes-$bundleRemaining;AutoCopyDumpBytes=$AutoCopyDumpBytes;MaxDumpBytes=$MaxDumpBytes;IncludeDump=[bool]$IncludeDump;
        CollectIncomplete=$collectIncomplete;Entries=$bundleEntries.ToArray();MissingEvidence=$bundleMissing.ToArray();Errors=$bundleErrors.ToArray();
        Scope='Only recorded session ranges and listed incident artifacts, including exact BugTrace.log/LagLog.txt native text references. No configuration/key files, profile, database, full client directory or broad Windows event export; raw log/dump bytes can contain sensitive runtime data.'
    }
    Write-BundleJson (Join-Path $bundleDirectory 'manifest.json') $manifest
    $summary=[ordered]@{
        Schema=1;State=$(if($collectIncomplete){'CollectedIncomplete'}else{'Collected'});CollectIncomplete=$collectIncomplete;RootCause='UNKNOWN';
        RunId=$bundleSession.RunId;IncidentId=$bundleIncident.Id;TimeUtc=$bundleIncident.TimeUtc;Kind=$bundleIncident.Kind;Reason=$bundleIncident.Reason;
        Process=@{ProcessId=(Get-Field $bundleIncident 'ProcessId' (Get-Field $bundleIncident 'Pid'));ExecutablePath=(Get-Field $bundleIncident 'ExecutablePath' (Get-Field $bundleIncident 'Path'));StartedUtcTicks=(Get-Field $bundleIncident 'StartedUtcTicks');ExitCode=(Get-Field $bundleIncident 'ExitCode')};
        BuildId=$build.RecordedBuildId;Build=$build;Environment=$environment;Modules=(Get-Field $bundleIncident 'Modules' @());
        Evidence=(Get-Field $bundleIncident 'Evidence');Health=(Get-Field $bundleIncident 'Health');Timeline=(Get-Field $bundleIncident 'Timeline');
        ReportedNativeExceptions=@($bundleEntries|Where-Object{$_.Kind -eq 'NativeClientLog' -and ($_.ReportedException -or $_.ReportedNativeException)}|ForEach-Object{@{SourcePath=$_.OriginalSourcePath;ArtifactPath=$_.ArtifactPath;Association=$_.Association;ReportedTimeUtc=$_.ReportedTimeUtc;ReportedException=$_.ReportedException;ReportedNativeException=$_.ReportedNativeException;Assessment='Reported native-log location only; incident time/process correlation and cause require independent evidence.'}});
        MissingEvidence=$bundleMissing.ToArray();Errors=$bundleErrors.ToArray();CompleteDumpReferences=@($completeDumps|ForEach-Object{@{SourcePath=$_.SourcePath;SHA256=$_.SHA256;Length=$_.CapturedBytes;Portable=$_.Portable;ArtifactPath=$_.ArtifactPath}});
        Assessment='Evidence collection only. Last frame, last packet, exit code and exception module/RVA do not establish root cause.'
    }
    Write-BundleJson (Join-Path $bundleDirectory 'summary.json') $summary
    $readme=@'
# AI 诊断包读取说明

先读 summary.json，再读 manifest.json 核对身份、来源、SHA256、字节区间、预算、省略字节、完整性和错误；然后读 incident.json 与 session.json 的进程身份和时间线。

RootCause 固定为 UNKNOWN。这是自动证据包，不是已运行的 AI 根因分析。CollectedIncomplete、错误、缺失 dump、未完整 JSON 尾行、坏完整 JSON、来源变化、锁或读取失败都不能写成“已定位”。先列事实、假设、反证与缺口。模块+RVA/异常代码仅说明异常位置。最后一包、最后一行及退出码不能单独定罪。

按 manifest 的 ArtifactPath 读取本次 Frames、ServerEvents、ServerStdout/ServerStderr、ClientMonitor、Launcher 与 Capture 记录。只解释完整有效 JSONL；未完整尾部保留原字节。日志区间结束于打开文件时长度，进程缓冲、队列和此后追加的数据可能不在快照中。SourceChanged 表示收集期间元数据改变，不能保证源文件已封存。

NativeClientLog 是 BugTrace.log/LagLog.txt 的白名单原始文本参考，编码未知，按原字节保存，不强制 UTF-8/JSON 或假定完整行。SourcePath 指向此次读取的快照，OriginalSourcePath 保留客户端来源；Association、OriginalSourceRange 与 WindowStartUtc/WindowEndUtc 说明监视器记录的范围。静态旧日志只可作背景。ReportedNativeExceptions 中的异常代码、地址、模块基址及栈仅为原日志报告，不能自动算作本次新闪退或根因。

OriginalSourceRecheck 只检查当前来源路径及父链元数据；拒绝链接来源时不复制该项快照，原 incident 和快照仍保留。MissingOriginalNotRechecked 表示原来源已不存在，已保存快照仍可读取但缺少原路径重新检查。OriginalSourceWindow 保留请求与实际结束偏移、刻意排除的基线前缀、会话基线、追加验证、解析遗漏、时间戳可靠性及相对基线改写；null/NOT_RECORDED 不能当作验证成功。

MiniDump 默认自动复制不超过 128 MiB 的完整 dump；大 dump 引用 SourcePath，并提供完整稳定读取的 SHA256/Length 和 ReferenceReason。引用路径只在原机可用且可能被 WER 保留策略删除；分享或归档前用 -IncludeDump 重新生成到新目录，核对 Complete、Portable 和 SHA256。*.partial 始终是不完整证据，不能冒充完整 dump。不得删除原始 dump/Crash.cra/日志。包缺 dump、事件或符号时按 MissingEvidence 获取缺失证据后再判断。

本包仅导出监视器按客户端 PID/完整路径/启动时间/事故时间匹配的 Windows Application 事件，不导出整个 Application 日志。没有配置文件、profile、密钥、数据库或整个客户端。原始日志与 dump 可能包含玩家和运行数据；留在私有 runtime/diagnostics，分享前人工审查必要范围。
'@
    [IO.File]::WriteAllText((Get-BundleIOPath (Join-Path $bundleDirectory 'AI-README.md')),$readme,$bundleUtf8)
    # Metadata checksums are separate from manifest to avoid a circular hash.
    $index=@('incident.json','session.json','manifest.json','summary.json','AI-README.md')|ForEach-Object{@{Path=$_;SHA256=(Get-BundleSHA256 (Join-Path $bundleDirectory $_))}}
    Write-BundleJson (Join-Path $bundleDirectory 'metadata-hashes.json') @($index)
    Write-Host ('Diagnostic bundle: '+$bundleDirectory+'; RootCause=UNKNOWN; CollectIncomplete='+$collectIncomplete)
    exit 0
}catch{
    $failure=[DateTime]::UtcNow.ToString('o')+"`nDiagnostic bundle failed; RootCause=UNKNOWN; complete incident/source evidence must be retained.`n"+$_.Exception.ToString()
    if($bundleSafeIncident){
        try{[IO.File]::WriteAllText((Get-BundleIOPath ($bundleSafeIncident+'.bundle-error-'+[Guid]::NewGuid().ToString('N')+'.txt')),$failure,$bundleUtf8)}catch{[Console]::Error.WriteLine('Cannot write incident error sidecar: '+$_.Exception.Message)}
    }
    if($bundleCreated -and $bundleDirectory -and [IO.Directory]::Exists((Get-BundleIOPath $bundleDirectory)) -and [IO.File]::Exists((Get-BundleIOPath (Join-Path $bundleDirectory 'incident.json')))){
        try{[IO.File]::WriteAllText((Get-BundleIOPath (Join-Path $bundleDirectory ('bundle-error-'+[Guid]::NewGuid().ToString('N')+'.txt'))),$failure,$bundleUtf8)}catch{[Console]::Error.WriteLine('Cannot write bundle error: '+$_.Exception.Message)}
    }
    [Console]::Error.WriteLine($failure);exit 1
}
