[CmdletBinding()]
param([string]$Report='')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.IO.Compression
$work=Join-Path ([IO.Path]::GetTempPath()) ('release-archive-'+[Guid]::NewGuid().ToString('N'))
$root=Join-Path $work 'input'
[IO.Directory]::CreateDirectory((Join-Path $root 'ClientTools/Launcher'))|Out-Null
[IO.File]::WriteAllText((Join-Path $root 'ClientTools/Launcher/example.txt'),'nested payload',[Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText((Join-Path $root '说明.txt'),'中文内容',[Text.UTF8Encoding]::new($false))
$destination=Join-Path $work 'release.zip'
try {
    & (Join-Path $PSScriptRoot 'Write-ReleaseArchive.ps1') -Directory $root -Destination $destination
    $archive=[IO.Compression.ZipFile]::OpenRead($destination)
    try {
        if($archive.Entries.Count -ne 2 -or @($archive.Entries|Where-Object{$_.FullName.Contains('\')}).Count){throw 'ZIP paths are not canonical.'}
        foreach($pair in @(@('ClientTools/Launcher/example.txt','nested payload'),@('说明.txt','中文内容'))) {
            $entry=$archive.GetEntry($pair[0]);if(!$entry){throw ('Missing ZIP lookup: '+$pair[0])}
            $reader=[IO.StreamReader]::new($entry.Open())
            try{if($reader.ReadToEnd() -cne $pair[1]){throw 'ZIP payload changed.'}}finally{$reader.Dispose()}
        }
    }finally{$archive.Dispose()}
    $before=(Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash
    $refused=$false;try{& (Join-Path $PSScriptRoot 'Write-ReleaseArchive.ps1') -Directory $root -Destination $destination}catch{$refused=$true}
    if(!$refused -or (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash -ne $before){throw 'Existing archive was not preserved.'}
    $refused=$false;try{& (Join-Path $PSScriptRoot 'Write-ReleaseArchive.ps1') -Directory $root -Destination (Join-Path $root 'self.zip')}catch{$refused=$true}
    if(!$refused){throw 'Archive inside source directory was accepted.'}
    if($Report){[IO.File]::WriteAllText([IO.Path]::GetFullPath($Report),(@{Passed=$true;Checks=6;PowerShell=$PSVersionTable.PSVersion.ToString();RealGameLaunched=$false}|ConvertTo-Json),[Text.UTF8Encoding]::new($false))}
    'Release archive checks passed: 6'
}finally{
    $full=[IO.Path]::GetFullPath($work)
    if($full.StartsWith([IO.Path]::GetFullPath([IO.Path]::GetTempPath()),[StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($full).StartsWith('release-archive-')){Remove-Item -LiteralPath $full -Recurse -Force}
}
