# The server and Windows PowerShell compile the same bounded writer source.
if(!('Serve100.Infrastructure.Diagnostics.BoundedLogFile' -as [type])){
    $boundedSource=Join-Path (Split-Path -Parent $PSScriptRoot) 'Server/src/Serve100.Infrastructure/Diagnostics/BoundedLogFile.cs'
    Add-Type -Path $boundedSource
}
function New-BoundedLogWriter([string]$OwnedRoot,[string]$Path,[string]$Pool,[long]$QuotaBytes=0){
    if($QuotaBytes){return [Serve100.Infrastructure.Diagnostics.BoundedLogFile]::new($OwnedRoot,$Path,$Pool,$QuotaBytes)}
    return [Serve100.Infrastructure.Diagnostics.BoundedLogFile]::new($OwnedRoot,$Path,$Pool)
}
function Write-BoundedLogText($Writer,[string]$Text){
    $Writer.AppendRecord([Text.UTF8Encoding]::new($false,$true).GetBytes($Text+"`n"))
    $Writer.Flush()
}
function Open-BoundedMetadataReader([string]$Path){
    $stream=[IO.FileStream]::new($Path,'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    try{return [IO.StreamReader]::new($stream,[Text.UTF8Encoding]::new($false,$true))}
    catch{$stream.Dispose();throw}
}
function Get-BoundedProtectedPaths([string]$OwnedRoot,[string[]]$AdditionalPaths=@()){
    $root=[IO.Path]::GetFullPath($OwnedRoot).TrimEnd('\','/')
    $boundary=$root+[IO.Path]::DirectorySeparatorChar
    $paths=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $receiptPath=Join-Path $root 'runtime/local-run.json';[void]$paths.Add($receiptPath)
    foreach($path in $AdditionalPaths){
        if(!$path){continue};$full=[IO.Path]::GetFullPath($path)
        if(!$full.StartsWith($boundary,[StringComparison]::OrdinalIgnoreCase)){throw 'Protected log paths must belong to the bounded owner root.'}
        [void]$paths.Add($full)
    }
    if([IO.File]::Exists($receiptPath)){
        $receiptReader=$null
        try{$receiptReader=Open-BoundedMetadataReader $receiptPath;$receipt=$receiptReader.ReadToEnd()|ConvertFrom-Json}
        catch{throw ('Cannot read the current runtime receipt before metadata retention: '+$_.Exception.Message)}
        finally{if($receiptReader){$receiptReader.Dispose()}}
        if($receipt.Capture -and $receipt.Capture.Directory){
            $directory=[IO.Path]::GetFullPath([string]$receipt.Capture.Directory).TrimEnd('\','/')
            if(!$directory.StartsWith($boundary,[StringComparison]::OrdinalIgnoreCase) -or
                $directory.Substring($boundary.Length).Replace('\','/') -notmatch '^runtime/logs/captures/[0-9a-f]{32}$'){throw 'Current capture receipt has an invalid metadata directory.'}
            [void]$paths.Add((Join-Path $directory 'session.json'));[void]$paths.Add((Join-Path $directory 'status.json'))
        }
        if($receipt.DiagnosticSessionFile){
            $session=[IO.Path]::GetFullPath([string]$receipt.DiagnosticSessionFile)
            if(!$session.StartsWith($boundary,[StringComparison]::OrdinalIgnoreCase) -or
                $session.Substring($boundary.Length).Replace('\','/') -notmatch '^runtime/diagnostics/sessions/[0-9a-f]{32}/session\.json$'){throw 'Current diagnostic receipt has an invalid session path.'}
            [void]$paths.Add($session);[void]$paths.Add((Join-Path ([IO.Path]::GetDirectoryName($session)) 'status.json'))
        }
    }
    return @($paths)
}
function Write-BoundedMetadataText([string]$OwnedRoot,[string]$Path,[string]$Text,[bool]$Append=$false,[string[]]$ProtectedPaths=@()){
    if($Append -and !$Text.EndsWith("`n")){$Text+="`n"}
    $protected=Get-BoundedProtectedPaths $OwnedRoot (@($ProtectedPaths)+$Path)
    [Serve100.Infrastructure.Diagnostics.BoundedLogFile]::WriteMetadata($OwnedRoot,$Path,[Text.UTF8Encoding]::new($false,$true).GetBytes($Text),$Append,[string[]]$protected)
}
function Write-BoundedMetadataJson([string]$OwnedRoot,[string]$Path,$Value,[int]$Depth=16,[string[]]$ProtectedPaths=@()){
    Write-BoundedMetadataText $OwnedRoot $Path (ConvertTo-Json -InputObject $Value -Depth $Depth) $false $ProtectedPaths
}
