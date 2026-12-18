[CmdletBinding()]
param([string]$Root='')
$ErrorActionPreference='Stop'
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
. (Join-Path $Root 'Tool/Release/Start-Game.ps1') -Root $Root -Library
function Assert($Condition,[string]$Message){if(!$Condition){throw $Message}}
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Threading;
public sealed class ReleaseJsonReadLease : IDisposable {
    FileStream stream;
    Timer timer;
    public ReleaseJsonReadLease(string path, int milliseconds) {
        stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        timer=new Timer(_=>Release(),null,milliseconds,Timeout.Infinite);
    }
    void Release(){var current=Interlocked.Exchange(ref stream,null);if(current!=null)current.Dispose();}
    public void Dispose(){timer.Dispose();Release();}
}
'@
$testRoot=Join-Path $Root ('Work/ReleaseJsonTests/'+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($testRoot)|Out-Null
$path=Join-Path $testRoot '启动 记录.json'
try {
    Save-ReleaseJson $path @{Version=1;Text='中文记录'}
    Assert ((Read-ReleaseJson $path).Text -eq '中文记录') 'Initial JSON creation lost Unicode'
    Save-ReleaseJson $path @{Version=2}
    Assert ((Read-ReleaseJson $path).Version -eq 2) 'Normal replacement failed'
    $lease=[ReleaseJsonReadLease]::new($path,400)
    try {
        $clock=[Diagnostics.Stopwatch]::StartNew()
        Save-ReleaseJson $path @{Version=3}
        Assert ($clock.ElapsedMilliseconds -ge 250) 'Transient read lease was not exercised'
        Assert ((Read-ReleaseJson $path).Version -eq 3) 'Did not recover after transient reader closed'
    } finally {$lease.Dispose()}
    $before=[IO.File]::ReadAllBytes($path)
    $lease=[ReleaseJsonReadLease]::new($path,10000)
    try {
        $failure=$null;$clock=[Diagnostics.Stopwatch]::StartNew()
        try {Save-ReleaseJson $path @{Version=4}} catch {$failure=$_}
        Assert ($null -ne $failure) 'Permanent sharing conflict was silently accepted'
        Assert ($clock.Elapsed.TotalSeconds -lt 5) 'Sharing conflict did not stop within its bound'
        Assert ($failure.Exception.Message.Contains($path)) 'Failure omitted the actual record path'
        Assert ($failure.Exception.Message -match 'Windows错误=(32|33|1175)') 'Failure omitted the actual Windows sharing error'
        Assert ([Convert]::ToBase64String([IO.File]::ReadAllBytes($path)) -eq [Convert]::ToBase64String($before)) 'Conflict damaged original bytes'
    } finally {$lease.Dispose()}
    [IO.File]::SetAttributes($path,[IO.FileAttributes]::ReadOnly)
    try {
        $failure=$null
        try {Save-ReleaseJson $path @{Version=5}} catch {$failure=$_}
        Assert ($null -ne $failure) 'Read-only destination was overwritten'
        Assert ($failure.Exception.Message.Contains($path)) 'Read-only failure omitted record path'
    } finally {[IO.File]::SetAttributes($path,[IO.FileAttributes]::Normal)}
    Assert ((Read-ReleaseJson $path).Version -eq 3) 'Failed saves changed last valid JSON'
    Assert (@(Get-ChildItem -LiteralPath $testRoot -Filter '*.tmp').Count -eq 0) 'Temporary JSON files leaked'
    Write-Output 'PASS: UTF-8 creation, replacement, real transient read lease, bounded permanent conflict, original preservation, read-only refusal, actionable error and temporary cleanup.'
} finally {
    if($lease){$lease.Dispose()}
    $resolved=[IO.Path]::GetFullPath($testRoot)
    $boundary=[IO.Path]::GetFullPath((Join-Path $Root 'Work/ReleaseJsonTests'))+[IO.Path]::DirectorySeparatorChar
    if(!$resolved.StartsWith($boundary,[StringComparison]::OrdinalIgnoreCase)){throw 'Unsafe isolated fixture path'}
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
