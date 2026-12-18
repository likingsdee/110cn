# Shared file validation and arguments only; dot-sourcing never accesses a process.
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
function Split-ClientServerCommandLine {
    param([Parameter(Mandatory=$true)][string]$CommandLine)
    if (!('Serve100.ClientStart.NativeArguments' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
namespace Serve100.ClientStart {
    public static class NativeArguments {
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern IntPtr CommandLineToArgvW(string commandLine,out int count);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr pointer);
        public static string[] Split(string text) {
            int count; IntPtr pointer=CommandLineToArgvW(text,out count);
            if(pointer==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
            try {
                if(count<1||count>128)throw new InvalidOperationException("Server command line exceeds its bound.");
                var result=new string[count];
                for(int i=0;i<count;i++)result[i]=Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer,i*IntPtr.Size));
                return result;
            } finally { LocalFree(pointer); }
        }
    }
}
'@
    }
    return [Serve100.ClientStart.NativeArguments]::Split($CommandLine)
}
function Resolve-ClientNativeServerReady {
    param([Parameter(Mandatory=$true)]$Process,[Parameter(Mandatory=$true)][long]$StartedUtcTicks,[string]$ServerRoot='')
    if (!$Process.ExecutablePath -or !$Process.CommandLine -or $Process.ProcessId -le 0 -or $StartedUtcTicks -le 0) {
        throw 'Cannot verify the running local server identity.'
    }
    $arguments=Split-ClientServerCommandLine -CommandLine $Process.CommandLine
    $image=[IO.Path]::GetFullPath([string]$Process.ExecutablePath)
    $hostPath=$null;$hostIndex=-1
    if ([IO.Path]::GetFileName($image) -ieq 'dotnet.exe') {
        for($index=1;$index -lt $arguments.Count;$index++) {
            if([IO.Path]::GetFileName($arguments[$index]) -ieq 'Serve100.Host.dll') {
                if($hostPath -or ![IO.Path]::IsPathRooted($arguments[$index])){throw 'Local server Host path is ambiguous or relative.'}
                $hostPath=[IO.Path]::GetFullPath($arguments[$index]);$hostIndex=$index
            }
        }
    } elseif ([IO.Path]::GetFileName($image) -ieq 'Serve100.Host.exe') {
        $hostPath=[IO.Path]::ChangeExtension($image,'.dll');$hostIndex=0
    }
    if(!$hostPath){throw 'The channel listener is not the matching Serve100.Host process.'}
    $argumentRoot=$null
    for($index=$hostIndex+1;$index -lt $arguments.Count;$index++) {
        if($arguments[$index] -ceq '--root') {
            if($index+1 -ge $arguments.Count -or ![IO.Path]::IsPathRooted($arguments[$index+1])){throw 'Local server root is absent or relative.'}
            $argumentRoot=[IO.Path]::GetFullPath($arguments[++$index]).TrimEnd('\','/')
        }
    }
    if($ServerRoot) {
        if(![IO.Path]::IsPathRooted($ServerRoot)){throw 'ServerRoot must be an absolute path.'}
        $ServerRoot=[IO.Path]::GetFullPath($ServerRoot).TrimEnd('\','/')
        if($argumentRoot -and ![string]::Equals($argumentRoot,$ServerRoot,[StringComparison]::OrdinalIgnoreCase)){throw 'ServerRoot differs from the actual channel listener.'}
    } else { $ServerRoot=$argumentRoot }
    if(!$ServerRoot){throw 'Cannot resolve the running server root; set ServerRoot in client-launch.local.json when starting Host without --root.'}
    $path=Join-Path $ServerRoot 'runtime/next-ready.json'
    if(![IO.File]::Exists($path) -or (Get-Item -LiteralPath $path).Length -gt 65536){throw 'The running server readiness receipt is absent or too large.'}
    $ready=[IO.File]::ReadAllText($path) | ConvertFrom-Json
    if($ready.Schema -ne 1 -or $ready.ProcessId -ne $Process.ProcessId -or $ready.StartedUtcTicks -ne $StartedUtcTicks -or
        $ready.LocalEntry -isnot [bool] -or !$ready.LocalEntry -or $ready.NativePartyNotices -isnot [bool] -or !$ready.NativePartyNotices -or
        $ready.ChannelPort -ne 7001 -or $ready.GamePort -ne 10019 -or !$ready.HostPath -or
        ![string]::Equals([IO.Path]::GetFullPath([string]$ready.HostPath),$hostPath,[StringComparison]::OrdinalIgnoreCase) -or
        ![IO.File]::Exists($hostPath) -or [string]$ready.HostSha256 -cnotmatch '^[A-F0-9]{64}$' -or
        (Get-FileHash -LiteralPath $hostPath -Algorithm SHA256).Hash -cne $ready.HostSha256) {
        throw 'The channel listener and native-party readiness receipt do not match; update and start the matching server.'
    }
    return [pscustomobject]@{Path=$path;ProcessId=[int]$Process.ProcessId;StartedUtcTicks=$StartedUtcTicks}
}
function Get-ClientNativeServerReady {
    param([string]$ServerRoot='')
    $listeners=@(Get-NetTCPConnection -State Listen -LocalPort 7001 -ErrorAction Stop |
        Where-Object { $_.LocalAddress -in @('127.0.0.1','::1','0.0.0.0','::') } |
        Select-Object -ExpandProperty OwningProcess -Unique)
    if($listeners.Count -ne 1){throw 'Cannot identify one local channel listener on port7001.'}
    $serverPid=[int]$listeners[0]
    $snapshot=Get-CimInstance Win32_Process -Filter ('ProcessId='+$serverPid) -ErrorAction Stop
    $process=Get-Process -Id $serverPid -ErrorAction Stop
    if(!$snapshot -or !$process.Path -or ![string]::Equals($process.Path,$snapshot.ExecutablePath,[StringComparison]::OrdinalIgnoreCase)) {
        throw 'The channel listener process path cannot be verified.'
    }
    $started=$process.StartTime.ToUniversalTime().Ticks
    $result=Resolve-ClientNativeServerReady -Process $snapshot -StartedUtcTicks $started -ServerRoot $ServerRoot
    $process.Refresh()
    $current=@(Get-NetTCPConnection -State Listen -LocalPort 7001 -ErrorAction Stop |
        Where-Object { $_.LocalAddress -in @('127.0.0.1','::1','0.0.0.0','::') } |
        Select-Object -ExpandProperty OwningProcess -Unique)
    if($process.HasExited -or $process.StartTime.ToUniversalTime().Ticks -ne $started -or $current.Count -ne 1 -or $current[0] -ne $serverPid) {
        throw 'The local server changed during client readiness verification.'
    }
    return $result
}
function Get-ClientSourceBuildPackage {
    param([Parameter(Mandatory=$true)][string]$ClientRoot)
    $tools=Join-Path ([IO.Path]::GetFullPath($ClientRoot)) 'LocalTools'
    $pointer=Join-Path $tools 'source-tools.local.json'
    if(![IO.File]::Exists($pointer)){return $null}
    $selection=Get-Content -LiteralPath $pointer -Raw -Encoding UTF8 | ConvertFrom-Json
    if($selection.Schema -ne 1 -or [string]$selection.BuildId -cnotmatch '^[a-f0-9]{32}$'){throw 'Invalid client source build selection.'}
    $package=Join-Path $tools ('SourceBuilds/'+$selection.BuildId)
    $manifest=Get-Content -LiteralPath (Join-Path $package 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if($manifest.Schema -ne 1 -or $manifest.Kind -cne 'DNF100ClientTools' -or $manifest.BuildId -cne $selection.BuildId -or
        [string]$manifest.SourceDigest -cnotmatch '^[A-F0-9]{64}$' -or [string]$manifest.DelegateLauncherSHA256 -cnotmatch '^[A-F0-9]{64}$'){
        throw 'Invalid client source build manifest.'
    }
    $files=@($manifest.Files)
    if($files.Count -lt 5 -or $files.Count -gt 64){throw 'Invalid client source build file count.'}
    $seen=New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach($file in $files){
        $relative=[string]$file.Path
        if($relative -cnotmatch '^(Launcher|ResourceCompatibility)/[A-Za-z0-9_.-]+$' -or !$seen.Add($relative) -or
            [string]$file.SHA256 -cnotmatch '^[A-F0-9]{64}$' -or [long]$file.Bytes -le 0){throw 'Invalid client source build file entry.'}
        $path=Join-Path $package $relative
        if(![IO.File]::Exists($path) -or (Get-Item -LiteralPath $path).Length -ne [long]$file.Bytes -or
            (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -cne $file.SHA256){throw ('Client source build file mismatch: '+$path)}
    }
    foreach($required in @('Launcher/DNF100Launcher.exe','ResourceCompatibility/DNF100ResourceLauncher.exe',
        'ResourceCompatibility/DNF100ResourceLauncher.dll','ResourceCompatibility/DNF100ResourceLauncher.deps.json',
        'ResourceCompatibility/DNF100ResourceLauncher.runtimeconfig.json')){
        if(!$seen.Contains($required)){throw ('Missing client source build entry: '+$required)}
    }
    $launcherFile=@($files | Where-Object { $_.Path -ceq 'Launcher/DNF100Launcher.exe' })
    if($launcherFile.Count -ne 1 -or $launcherFile[0].SHA256 -cne $manifest.DelegateLauncherSHA256){throw 'Client source build delegate pin mismatch.'}
    return [pscustomobject]@{Root=$package;Launcher=(Join-Path $package 'Launcher/DNF100Launcher.exe');
        ResourceLauncher=(Join-Path $package 'ResourceCompatibility/DNF100ResourceLauncher.exe');Manifest=$manifest}
}
function Test-ClientDelegateLauncher {
    param([Parameter(Mandatory=$true)][string]$ClientRoot,[Parameter(Mandatory=$true)][string]$Launcher)
    if(![IO.File]::Exists($Launcher)){return $false}
    $sourcePackage=Get-ClientSourceBuildPackage -ClientRoot $ClientRoot
    if($sourcePackage -and [string]::Equals([IO.Path]::GetFullPath($Launcher),$sourcePackage.Launcher,[StringComparison]::OrdinalIgnoreCase)){return $true}
    return (Get-FileHash -LiteralPath $Launcher -Algorithm SHA256).Hash -eq '82726B29688FE82D2476EF68854F8984040D7EF34B87BC53849FBA04BEFC9D31'
}
function Get-ClientResourceLauncherPath {
    param([Parameter(Mandatory=$true)][string]$ClientRoot)
    $sourcePackage=Get-ClientSourceBuildPackage -ClientRoot $ClientRoot
    if($sourcePackage){return $sourcePackage.ResourceLauncher}
    return (Join-Path ([IO.Path]::GetFullPath($ClientRoot)) 'LocalTools/ResourceCompatibility/sound-v1/DNF100ResourceLauncher.exe')
}
function Get-ClientResourceLauncher {
    param(
        [Parameter(Mandatory=$true)][string]$ClientRoot,
        [Parameter(Mandatory=$true)][string]$DelegateLauncher,
        [Parameter(Mandatory=$true)][string]$Project
    )
    $resourceRoot=[IO.Path]::GetFullPath($ClientRoot)
    $resourceFiles=[ordered]@{
        'DNF100ResourceLauncher.exe'='5C30A1A1E37E54E1B9C9CE818DDEB5C53D4D9968B0CBA325D5682B3E7271C695';
        'DNF100ResourceLauncher.dll'='C50A9B6DA5B1BDE34373BD9714F1B5B4F3EC9D245D64F39B821920372D58A063';
        'DNF100ResourceLauncher.deps.json'='A1EDEF64812467393DACEE523161A1E6C55C83F726EEAE7FE72AF9FDAEECB8C7';
        'DNF100ResourceLauncher.runtimeconfig.json'='C230A317A54DD960BCBEB5F347F52E18DC665A26F7EFDA2159FCED9A5AC7E097'
    }
    $resourceDirectory=[IO.Path]::GetDirectoryName((Get-ClientResourceLauncherPath -ClientRoot $resourceRoot))
    $sourcePackage=Get-ClientSourceBuildPackage -ClientRoot $resourceRoot
    if($sourcePackage -and ![string]::Equals([IO.Path]::GetFullPath($DelegateLauncher),$sourcePackage.Launcher,[StringComparison]::OrdinalIgnoreCase)){
        throw 'The selected source resource build requires its paired DNF100Launcher.exe. Rebuild or select the paired launcher.'
    }
    foreach($resourceName in $(if($sourcePackage){@()}else{$resourceFiles.Keys})){
        $resourceFile=Join-Path $resourceDirectory $resourceName
        if(![IO.File]::Exists($resourceFile)){throw ('Missing resource compatibility file: '+$resourceFile)}
        if((Get-FileHash -LiteralPath $resourceFile -Algorithm SHA256).Hash -ne $resourceFiles[$resourceName]){
            throw ('Resource compatibility version mismatch: '+$resourceFile)
        }
    }
    # Windows paths cannot contain quotes. Reject them before composing the
    # ArgumentList string consumed by Windows PowerShell 5.1 Start-Process.
    $resourceArguments=@('--client-dir', $resourceRoot, '--delegate-launcher', [IO.Path]::GetFullPath($DelegateLauncher), '--project', [IO.Path]::GetFullPath($Project), '--server-verified')
    $resourceCommand=foreach($resourceValue in $resourceArguments){
        if($resourceValue.Contains('"')){throw 'Invalid quote in resource launcher path.'}
        if($resourceValue.StartsWith('--')){$resourceValue}else{'"'+($resourceValue -replace '(\\+)$','$1$1')+'"'}
    }
    return [pscustomobject]@{Path=(Join-Path $resourceDirectory 'DNF100ResourceLauncher.exe');Arguments=@($resourceCommand)}
}
