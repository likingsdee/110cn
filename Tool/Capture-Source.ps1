# Read handles survive bounded-log renames. Offsets belong to file identities,
# never to a pathname, timestamp or length which a new generation can reuse.
if(!('Serve100.CaptureFileIdentity' -as [type])){
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace Serve100 {
    public static class CaptureFileIdentity {
        [StructLayout(LayoutKind.Sequential)] private struct Information {
            public uint Attributes,CreationLow,CreationHigh,AccessLow,AccessHigh,
                WriteLow,WriteHigh,VolumeSerial,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle,out Information information);
        public static string Get(SafeFileHandle handle) {
            Information value;
            if(!GetFileInformationByHandle(handle,out value))throw new Win32Exception(Marshal.GetLastWin32Error());
            return value.VolumeSerial.ToString("X8")+":"+value.IndexHigh.ToString("X8")+value.IndexLow.ToString("X8");
        }
    }
}
'@
}
function Get-CaptureFileIdentity([IO.FileStream]$Stream){
    return [Serve100.CaptureFileIdentity]::Get($Stream.SafeFileHandle)
}
function Open-CaptureReadFile([string]$Path){
    $stream=[IO.FileStream]::new($Path,'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    try{return [pscustomobject]@{Path=$Path;Name=[IO.Path]::GetFileName($Path);Identity=(Get-CaptureFileIdentity $stream);Length=$stream.Length;Stream=$stream}}
    catch{$stream.Dispose();throw}
}
function Get-CaptureRetainedFiles([string]$Path){
    $name=[IO.Path]::GetFileName($Path)
    $directory=[IO.Path]::GetDirectoryName($Path)
    if(![IO.Directory]::Exists($directory)){return @()}
    $pattern='^'+[regex]::Escape($name)+'\.(?:[0-9]{20}-[0-9a-f]{32}\.retained|[0-9]+)$'
    # New archives carry a stable ordered generation. Legacy .N archives are
    # also readable, oldest first, to keep already-retained evidence accessible.
    return @([IO.Directory]::EnumerateFiles($directory)|ForEach-Object {[IO.FileInfo]::new($_)}|Where-Object {$_.Name -eq $name -or $_.Name -match $pattern} |
        Sort-Object @{Expression={if($_.Name -eq $name){2}elseif($_.Name -match '\.retained$'){1}else{0}}},
            @{Expression={if($_.Name -match '\.([0-9]+)$'){- [long]$Matches[1]}else{$_.Name}}})
}
function Open-CaptureSourceSnapshot([string]$Path){
    $sources=@();$skipped=@();$identities=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    try{
        foreach($file in @(Get-CaptureRetainedFiles $Path)){
            try{$source=Open-CaptureReadFile $file.FullName}
            catch [IO.FileNotFoundException]{$skipped+=$file.Name;continue}
            catch [IO.DirectoryNotFoundException]{$skipped+=$file.Name;continue}
            if($identities.Add($source.Identity)){$sources+=$source}else{$source.Stream.Dispose()}
        }
        return [pscustomobject]@{Sources=$sources;SkippedDuringOpen=$skipped;CapturedUtc=[DateTime]::UtcNow.ToString('o')}
    }catch{foreach($source in $sources){$source.Stream.Dispose()};throw}
}
function Copy-CaptureCompleteLines($Source,[string]$Target){
    $utf8=[Text.UTF8Encoding]::new($false,$true);$latin=[Text.Encoding]::GetEncoding(28591)
    $writer=[IO.StreamWriter]::new($Target,$false,$utf8);$writer.NewLine="`n"
    $pending=[Text.StringBuilder]::new();$buffer=New-Object byte[] 65536
    $records=0L;$rawRecords=0L;$remaining=[long]$Source.Length
    try{
        [void]$Source.Stream.Seek(0,[IO.SeekOrigin]::Begin)
        while($remaining -gt 0){
            $count=$Source.Stream.Read($buffer,0,[int][Math]::Min($buffer.Length,$remaining))
            if(!$count){throw ('Source shortened inside captured boundary: '+$Source.Name)}
            $remaining-=$count;[void]$pending.Append($latin.GetString($buffer,0,$count))
            $text=$pending.ToString();$begin=0
            while(($end=$text.IndexOf("`n",$begin)) -ge 0){
                $bytes=$latin.GetBytes($text.Substring($begin,$end-$begin).TrimEnd("`r"));$begin=$end+1
                if(!$bytes.Length){continue}
                try{$line=$utf8.GetString($bytes);$record=$line|ConvertFrom-Json}
                catch{throw ('Invalid complete JSON/UTF-8 record in frame log '+$Source.Name+': '+$_.Exception.Message)}
                if(!$record.PSObject.Properties['Outcome'] -or !$record.PSObject.Properties['Length']){throw 'File is not a frame diagnostic log'}
                $writer.WriteLine($line);$records++
                if($record.RawHex){$rawRecords++}
            }
            [void]$pending.Clear();[void]$pending.Append($text.Substring($begin))
            if($pending.Length -gt 8MB){throw 'An unfinished frame-log line exceeds 8 MiB.'}
        }
        return [pscustomobject]@{Records=$records;RawRecords=$rawRecords;DroppedPartialTailBytes=$pending.Length;DroppedPartialTailLines=$(if($pending.Length){1}else{0})}
    }finally{$writer.Dispose()}
}
