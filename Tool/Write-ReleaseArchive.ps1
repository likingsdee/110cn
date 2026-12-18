[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$Directory,
    [Parameter(Mandatory=$true)][string]$Destination)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.IO.Compression
$root=[IO.Path]::GetFullPath($Directory).TrimEnd('\','/')
$target=[IO.Path]::GetFullPath($Destination)
if(![IO.Directory]::Exists($root) -or [IO.File]::Exists($target) -or [IO.Directory]::Exists($target)) {throw 'Release archive requires an existing directory and a new destination.'}
if($target.StartsWith($root+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Release archive must be outside the input directory.'}
$archive=[IO.Compression.ZipFile]::Open($target,[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach($file in Get-ChildItem -LiteralPath $root -Recurse -File) {
        $name=$file.FullName.Substring($root.Length+1).Replace('\','/')
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$file.FullName,$name,[IO.Compression.CompressionLevel]::Optimal)
    }
}finally{$archive.Dispose()}
