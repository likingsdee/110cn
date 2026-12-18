[CmdletBinding()]
param([string]$Path='', [string]$OutputPath='', [switch]$Library)
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
[AppContext]::SetSwitch('Switch.System.IO.UseLegacyPathHandling',$false)
[AppContext]::SetSwitch('Switch.System.IO.BlockLongPaths',$false)
function Convert-DiagnosticIOPath([string]$Path){
    if($Path.StartsWith('\\?\')){return $Path}
    $full=[IO.Path]::GetFullPath($Path)
    if($full.StartsWith('\\')){return '\\?\UNC\'+$full.Substring(2)}
    return '\\?\'+$full
}
if(!('DiagnosticAtomicFile' -as [type])){
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class DiagnosticAtomicFile {
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern bool MoveFileEx(string existing, string destination, uint flags);
    public static void Replace(string source,string destination) {
        // Same-directory rename, REPLACE_EXISTING | WRITE_THROUGH. No optional
        // backup-string parameter is passed through PowerShell's null binding.
        if(!MoveFileEx(source,destination,0x1|0x8))throw new Win32Exception(Marshal.GetLastWin32Error());
    }
}
'@
}
function Move-DiagnosticAtomicFile([string]$Source,[string]$Destination){
    $sourceIO=Convert-DiagnosticIOPath $Source;$destinationIO=Convert-DiagnosticIOPath $Destination
    for($attempt=0;$attempt -lt 10;$attempt++){
        try{[DiagnosticAtomicFile]::Replace($sourceIO,$destinationIO);return}
        catch{if($attempt -eq 9){throw};Start-Sleep -Milliseconds 20}
    }
}
function Get-DiagnosticFileSHA256([string]$Path){
    $stream=[IO.FileStream]::new((Convert-DiagnosticIOPath $Path),'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete));$sha=[Security.Cryptography.SHA256]::Create()
    try{return ([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-','')}finally{$sha.Dispose();$stream.Dispose()}
}

# Only selected metadata streams are read. MemoryList/Memory64List and payloads
# are never materialized; even a full dump remains a seekable read-only file.
function Read-DiagnosticMiniDump {
    [CmdletBinding()]
    param([Parameter(Mandatory=$true)][string]$Path)
    $dumpPath=[IO.Path]::GetFullPath($Path)
    $result=[ordered]@{Schema=1;Path=$dumpPath;State='Failed';RootCause='UNKNOWN';Conclusion='UNKNOWN';SymbolStatus='NOT_AVAILABLE';BytesRead=0L;FileLength=0L;Architecture=$null;SystemInfo=$null;ProcessId=$null;Exception=$null;Context=$null;Modules=@();MissingEvidence=@();Error=$null}
    $stream=$null
    try {
        $stream=[IO.FileStream]::new((Convert-DiagnosticIOPath $dumpPath),'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
        $result.FileLength=$stream.Length
        $read={param([long]$Offset,[int]$Count)
            if($Count -lt 0 -or $Count -gt 1MB -or $Offset -lt 0 -or $Offset -gt $result.FileLength -or $Count -gt $result.FileLength-$Offset){throw 'Truncated or invalid minidump RVA/length.'}
            if($result.BytesRead+$Count -gt 8MB){throw 'Minidump metadata exceeds the 8-MiB read budget.'}
            [void]$stream.Seek($Offset,[IO.SeekOrigin]::Begin)
            $buffer=New-Object byte[] $Count;$position=0
            while($position -lt $Count){$got=$stream.Read($buffer,$position,$Count-$position);if(!$got){throw 'Truncated minidump metadata.'};$position+=$got}
            $result.BytesRead+=$Count
            return ,$buffer
        }
        $u32={param([byte[]]$Bytes,[int]$Offset) [BitConverter]::ToUInt32($Bytes,$Offset)}
        $u64={param([byte[]]$Bytes,[int]$Offset) [BitConverter]::ToUInt64($Bytes,$Offset)}
        $name={param([long]$Rva)
            $length=& $u32 (& $read $Rva 4) 0
            if($length -gt 65536 -or ($length%2)){throw 'Invalid or over-budget MINIDUMP_STRING.'}
            $text=[Text.UnicodeEncoding]::new($false,$false,$true).GetString((& $read ($Rva+4) ([int]$length)))
            return $text.TrimEnd([char]0)
        }
        $header=& $read 0 32
        if([Text.Encoding]::ASCII.GetString($header,0,4) -cne 'MDMP'){throw 'Not an MDMP minidump.'}
        if(([BitConverter]::ToUInt32($header,4) -band 65535) -ne 42899){throw 'Unsupported minidump version.'}
        $count=& $u32 $header 8;$directoryRva=& $u32 $header 12
        if($count -gt 4096){throw 'Minidump stream count exceeds 4096.'}
        $directories=& $read $directoryRva ([int]$count*12)
        $streams=@{}
        for($index=0;$index -lt $count;$index++){
            $type=& $u32 $directories ($index*12);$size=& $u32 $directories ($index*12+4);$rva=& $u32 $directories ($index*12+8)
            if([long]$rva -gt $result.FileLength -or [long]$size -gt $result.FileLength-[long]$rva){throw 'Stream directory points outside the dump.'}
            if($streams.ContainsKey($type)){throw ('Duplicate minidump stream type '+$type)}
            $streams[$type]=@{Size=$size;Rva=$rva}
        }
        if(!$streams.ContainsKey([uint32]7)){throw 'Missing SystemInfoStream; architecture cannot be verified.'}
        $entry=$streams[[uint32]7];if($entry.Size -lt 56){throw 'Truncated SystemInfoStream.'}
        $system=& $read $entry.Rva 56;$arch=[BitConverter]::ToUInt16($system,0)
        $result.Architecture=switch($arch){0{'x86'}9{'x64'}default{throw ('Unsupported processor architecture '+$arch)}}
        $result.SystemInfo=[ordered]@{ProcessorArchitecture=$arch;ProcessorLevel=[BitConverter]::ToUInt16($system,2);NumberOfProcessors=$system[6];MajorVersion=(& $u32 $system 8);MinorVersion=(& $u32 $system 12);BuildNumber=(& $u32 $system 16);PlatformId=(& $u32 $system 20)}
        if($streams.ContainsKey([uint32]15)){
            $entry=$streams[[uint32]15];if($entry.Size -lt 12){throw 'Truncated MiscInfoStream.'}
            $misc=& $read $entry.Rva 12
            if((& $u32 $misc 0) -gt $entry.Size -or (& $u32 $misc 0) -lt 12){throw 'Invalid MiscInfoStream size.'}
            if((& $u32 $misc 4) -band 1){$result.ProcessId=& $u32 $misc 8}
        }else{$result.MissingEvidence+='DUMP_PROCESS_ID_UNAVAILABLE'}
        if($streams.ContainsKey([uint32]4)){
            $entry=$streams[[uint32]4];if($entry.Size -lt 4){throw 'Truncated ModuleListStream.'}
            $moduleCount=& $u32 (& $read $entry.Rva 4) 0
            if($moduleCount -gt 8192 -or 4L+108L*$moduleCount -gt $entry.Size){throw 'Invalid or over-budget ModuleListStream.'}
            $modules=[Collections.Generic.List[object]]::new()
            for($index=0;$index -lt $moduleCount;$index++){
                $record=& $read ($entry.Rva+4L+$index*108L) 108
                $base=& $u64 $record 0;$size=& $u32 $record 8
                if([uint64]$size -gt [uint64]::MaxValue-$base){throw 'Module address range overflow.'}
                $versionMS=& $u32 $record 32;$versionLS=& $u32 $record 36
                $pdb=$null;$cvSize=& $u32 $record 76;$cvRva=& $u32 $record 80
                if($cvSize){
                    if($cvSize -gt 65536){throw 'CodeView record exceeds 64 KiB.'}
                    $cv=& $read $cvRva ([int]$cvSize)
                    if($cvSize -ge 24 -and [Text.Encoding]::ASCII.GetString($cv,0,4) -ceq 'RSDS'){
                        $guidBytes=New-Object byte[] 16;[Array]::Copy($cv,4,$guidBytes,0,16)
                        $pdb=[ordered]@{Format='RSDS';Guid=([Guid]::new($guidBytes)).ToString('D');Age=(& $u32 $cv 20);Path=[Text.UTF8Encoding]::new($false,$true).GetString($cv,24,$cv.Length-24).TrimEnd([char]0)}
                    }else{$pdb=[ordered]@{Format='UNSUPPORTED_CODEVIEW';Signature=$(if($cv.Length -ge 4){[Text.Encoding]::ASCII.GetString($cv,0,4)}else{''})}}
                }
                $modules.Add([ordered]@{Path=(& $name (& $u32 $record 20));BaseAddress=('0x{0:X16}' -f $base);BaseAddressValue=$base;Size=$size;Checksum=(& $u32 $record 12);TimeDateStamp=(& $u32 $record 16);Version=('{0}.{1}.{2}.{3}' -f ($versionMS -shr 16),($versionMS -band 65535),($versionLS -shr 16),($versionLS -band 65535));Pdb=$pdb})
            }
            $result.Modules=$modules.ToArray()
        }else{$result.MissingEvidence+='MODULE_LIST_UNAVAILABLE'}
        if($streams.ContainsKey([uint32]6)){
            $entry=$streams[[uint32]6];if($entry.Size -lt 168){throw 'Truncated ExceptionStream.'}
            $exception=& $read $entry.Rva 168;$code=& $u32 $exception 8;$address=& $u64 $exception 24;$parameters=& $u32 $exception 32
            if($parameters -gt 15){throw 'Invalid exception parameter count.'}
            $values=@();for($index=0;$index -lt $parameters;$index++){$values+=(& $u64 $exception (40+$index*8))}
            $access=$null
            if($code -eq 3221225477 -and $parameters -ge 2){$access=[ordered]@{Operation=$(switch($values[0]){0{'READ'}1{'WRITE'}8{'EXECUTE'}default{'UNKNOWN'}});Address=('0x{0:X16}' -f $values[1])}}
            $matches=@($result.Modules|Where-Object{$address -ge $_.BaseAddressValue -and $address-$_.BaseAddressValue -lt $_.Size})
            $location=if($matches.Count -eq 1){[ordered]@{ModulePath=$matches[0].Path;Rva=('0x{0:X}' -f ($address-$matches[0].BaseAddressValue));Version=$matches[0].Version;Pdb=$matches[0].Pdb}}else{$null}
            $result.Exception=[ordered]@{ThreadId=(& $u32 $exception 0);Code=('0x{0:X8}' -f $code);Flags=(& $u32 $exception 12);Address=('0x{0:X16}' -f $address);Parameters=$values;AccessViolation=$access;Location=$location}
            $contextSize=& $u32 $exception 160;$contextRva=& $u32 $exception 164
            if($contextSize){
                if([long]$contextRva -gt $result.FileLength -or [long]$contextSize -gt $result.FileLength-[long]$contextRva){throw 'Exception context descriptor points outside the dump.'}
                $required=if($arch -eq 9){256}else{204};if($contextSize -lt $required){throw 'Truncated exception thread context.'}
                $context=& $read $contextRva $required
                $flags=& $u32 $context $(if($arch -eq 9){48}else{0})
                $expected=if($arch -eq 9){1048576}else{65536}
                if(($flags -band 16711680) -ne $expected){throw 'Context architecture does not match SystemInfoStream.'}
                if(($flags -band 1) -eq 0){$result.MissingEvidence+='CONTEXT_CONTROL_REGISTERS_UNAVAILABLE'}
                else{
                    $ip=if($arch -eq 9){& $u64 $context 248}else{& $u32 $context 184};$sp=if($arch -eq 9){& $u64 $context 152}else{& $u32 $context 196}
                    $result.Context=[ordered]@{Flags=('0x{0:X8}' -f $flags);InstructionPointer=('0x{0:X16}' -f $ip);StackPointer=('0x{0:X16}' -f $sp);InstructionRegister=$(if($arch -eq 9){'RIP'}else{'EIP'});StackRegister=$(if($arch -eq 9){'RSP'}else{'ESP'});RawContextRva=$contextRva;RawContextBytes=$contextSize}
                }
            }else{$result.MissingEvidence+='EXCEPTION_CONTEXT_UNAVAILABLE'}
            $result.Conclusion='CONFIRMED_EXCEPTION_LOCATION'
            if(!$location){$result.MissingEvidence+='EXCEPTION_ADDRESS_MODULE_UNRESOLVED'}
        }else{$result.MissingEvidence+='EXCEPTION_STREAM_UNAVAILABLE'}
        $result.State='Parsed'
    }catch{$result.Error=$_.Exception.Message;$result.Conclusion='UNKNOWN';$result.State='Failed'}
    finally{if($stream){$stream.Dispose()}}
    [pscustomobject]$result
}

if(!$Library){
    if(!$Path){throw 'Specify -Path to a local minidump.'}
    $analysis=Read-DiagnosticMiniDump -Path $Path
    if($OutputPath){[IO.File]::WriteAllText((Convert-DiagnosticIOPath $OutputPath),($analysis|ConvertTo-Json -Depth 12),[Text.UTF8Encoding]::new($false))}
    $analysis
    if($analysis.State -eq 'Failed'){exit 1}
}
