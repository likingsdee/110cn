# Optional local test plugin. Dot-sourcing does not inspect or start processes.
function Get-QuickTestPackage {
    param([Parameter(Mandatory=$true)][string]$PluginRoot)
    $root=[IO.Path]::GetFullPath($PluginRoot)
    $pointer=Get-Content -LiteralPath (Join-Path $root 'current.json') -Raw | ConvertFrom-Json
    if($pointer.Schema -ne 1 -or [string]$pointer.Release -notmatch '^[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}$'){throw 'Invalid QuickTest release pointer.'}
    $release=Join-Path (Join-Path $root 'releases') $pointer.Release
    $manifest=Get-Content -LiteralPath (Join-Path $release 'manifest.json') -Raw | ConvertFrom-Json
    $required=@('DNF100QuickTest.dll','QuickTestLoader.exe','QuickTestLoader.dll','QuickTestLoader.deps.json','QuickTestLoader.runtimeconfig.json')
    $names=$required
    if($manifest.Schema -eq 2 -and $manifest.Kind -ceq 'QuickTestSelfContained'){
        $names=@($manifest.Files|ForEach-Object{[string]$_.Name})
        if($names.Count -lt $required.Count -or $names.Count -gt 256){throw 'Invalid self-contained QuickTest file count.'}
        $unique=New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
        foreach($name in $names){
            if($name -cnotmatch '^[A-Za-z0-9][A-Za-z0-9_.-]*\.(exe|dll|json)$' -or !$unique.Add($name)){throw 'Invalid self-contained QuickTest file name.'}
        }
        foreach($name in @($required)+@('coreclr.dll','hostfxr.dll','hostpolicy.dll','System.Private.CoreLib.dll')){
            if(!$unique.Contains($name)){throw ('Missing self-contained QuickTest file: '+$name)}
        }
    }elseif($manifest.Schema -ne 1 -or @($manifest.Files).Count -ne $names.Count){throw 'Invalid QuickTest manifest.'}
    $files=@()
    foreach($name in $names){
        $row=@($manifest.Files|Where-Object{$_.Name -ceq $name})
        if($row.Count -ne 1 -or $row[0].SHA256 -notmatch '^[A-Fa-f0-9]{64}$'){throw ('Invalid QuickTest hash: '+$name)}
        $path=Join-Path $release $name
        if((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $row[0].SHA256){throw ('QuickTest version mismatch: '+$name)}
        $files+= [pscustomobject]@{Path=$path;Hash=$row[0].SHA256}
    }
    return [pscustomobject]@{Root=$root;Release=$release;Files=$files;Loader=(Join-Path $release 'QuickTestLoader.exe');Dll=(Join-Path $release 'DNF100QuickTest.dll')}
}

function Get-QuickTestLaunchRecords {
    param([string]$ClientRoot,[string]$ResourceLog,[long]$StartedAfterUtcTicks)
    $info=Get-Item -LiteralPath $ResourceLog -ErrorAction Stop
    if($info.Length -gt 1MB){throw 'Resource launcher log exceeds the expected bound.'}
    $text=[IO.File]::ReadAllText($info.FullName)
    if($text -notmatch '(?m)^\S+ RESOURCE_STARTUP_READY clients=1 '){throw 'Resource startup has not completed for exactly one client.'}
    $expected=[IO.Path]::GetFullPath((Join-Path $ClientRoot 'DNF.exe'))
    $records=@()
    foreach($match in [regex]::Matches($text,'(?m)^\S+ OWNED_CHILD pid=(\d+) parent=\d+ createdFileTime=(\d+) image=(.+) client=True\r?$')){
        $gameId=[int]$match.Groups[1].Value
        $created=[long]$match.Groups[2].Value
        $path=$match.Groups[3].Value.TrimEnd("`r")
        if(![string]::Equals($path,$expected,[StringComparison]::OrdinalIgnoreCase)){continue}
        if([DateTime]::FromFileTimeUtc($created).Ticks -lt $StartedAfterUtcTicks){continue}
        if($text -notmatch ('(?m)^\S+ MUSIC_ABSOLUTE_PATH_READY pid='+$gameId+' ') -or $text -notmatch ('(?m)^\S+ NPK_ABSOLUTE_PATH_READY pid='+$gameId+' ')){continue}
        $records+=[pscustomobject]@{ProcessId=$gameId;CreatedFileTime=$created;Path=$expected}
    }
    if($records.Count -ne 1){throw 'Cannot identify exactly one newly started, resource-ready game.'}
    return $records[0]
}

function ConvertTo-QuickTestArgument([string]$Value){
    if($Value.Contains('"') -or $Value.Contains([char]0)){throw 'Invalid QuickTest argument.'}
    return '"'+($Value -replace '(\\+)$','$1$1')+'"'
}

function Get-QuickTestInstallCode([string]$LoaderOutput){
    if(![IO.File]::Exists($LoaderOutput)){return $null}
    $info=Get-Item -LiteralPath $LoaderOutput -ErrorAction Stop
    if($info.Length -gt 1MB){return $null}
    $matches=[regex]::Matches([IO.File]::ReadAllText($info.FullName),'(?im)\binstall=(0x[0-9a-f]{8})\b')
    if($matches.Count){return $matches[$matches.Count-1].Groups[1].Value.ToUpperInvariant()}
    return $null
}

function Invoke-QuickTestPlugin {
    param([Parameter(Mandatory=$true)][string]$PluginRoot,[Parameter(Mandatory=$true)][string]$ClientRoot,
        [Parameter(Mandatory=$true)][string]$ResourceLog,[Parameter(Mandatory=$true)][long]$StartedAfterUtcTicks)
    $logDir=Join-Path ([IO.Path]::GetFullPath($PluginRoot)) 'Logs'
    [IO.Directory]::CreateDirectory($logDir)|Out-Null
    $run=[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')+'-'+[guid]::NewGuid().ToString('N').Substring(0,8)
    $statusPath=Join-Path $logDir ('autostart-'+$run+'.json')
    $status=[ordered]@{Schema=1;State='Starting';TimeUtc=[DateTime]::UtcNow.ToString('o');ClientRoot=$ClientRoot;ResourceLog=$ResourceLog;ClientUI='NOT_OBSERVED'}
    $pins=[Collections.Generic.List[IDisposable]]::new();$loader=$null;$game=$null
    try{
        $package=Get-QuickTestPackage $PluginRoot
        # Pin the whole managed/native release until the bounded loader exits.
        foreach($file in $package.Files){
            $pin=[IO.File]::Open($file.Path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
            $pins.Add($pin)
            if((Get-FileHash -LiteralPath $file.Path -Algorithm SHA256).Hash -ne $file.Hash){throw 'QuickTest release changed before launch.'}
        }
        $target=Get-QuickTestLaunchRecords $ClientRoot $ResourceLog $StartedAfterUtcTicks
        $game=Get-Process -Id $target.ProcessId -ErrorAction Stop
        if($game.HasExited -or $game.Path -ne $target.Path -or $game.StartTime.ToUniversalTime().ToFileTimeUtc() -ne $target.CreatedFileTime){throw 'New game identity changed before plugin load.'}
        $status['GameProcessId']=$target.ProcessId;$status['CreatedFileTime']=[string]$target.CreatedFileTime;$status['Release']=$package.Release
        $arguments=@('--client-dir',[IO.Path]::GetFullPath($ClientRoot),'--dll',$package.Dll,'--pid',[string]$target.ProcessId,'--created-filetime',[string]$target.CreatedFileTime,'--in-place','--no-follow')
        $line=($arguments|ForEach-Object{ConvertTo-QuickTestArgument $_}) -join ' '
        $principal=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
        if($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){
            $loader=Start-Process -FilePath $package.Loader -ArgumentList $line -WorkingDirectory $package.Release -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $logDir ($run+'.stdout.log')) -RedirectStandardError (Join-Path $logDir ($run+'.stderr.log'))
        }else{
            $loader=Start-Process -FilePath $package.Loader -ArgumentList $line -WorkingDirectory $package.Release -WindowStyle Hidden -PassThru -Verb RunAs
        }
        # Windows PowerShell 5.1 Start-Process can lose ExitCode after exit
        # unless this exact Process object retains its OS handle beforehand.
        $null=$loader.Handle
        $loaderStart=$loader.StartTime.ToUniversalTime().Ticks
        if(!$loader.WaitForExit(45000)){
            # Only stop the exact loader we created. Never terminate the game.
            $loader.Refresh()
            if(!$loader.HasExited -and $loader.Path -eq $package.Loader -and $loader.StartTime.ToUniversalTime().Ticks -eq $loaderStart){$loader.Kill();[void]$loader.WaitForExit(5000)}
            throw 'QuickTest loader timed out; do not retry in this game process. Restart the client.'
        }
        $status['ExitCode']=$loader.ExitCode
        if($loader.ExitCode -ne 0){
            $nativeCode=Get-QuickTestInstallCode (Join-Path $logDir ($run+'.stdout.log'))
            if($nativeCode){$status['NativeInstallCode']=$nativeCode}
            throw ('内辅自动加载失败：exit='+$loader.ExitCode+$(if($nativeCode){'，原生返回='+$nativeCode})+'。请查看 '+$logDir+' 及 '+(Join-Path $package.Release 'Logs')+'；退出游戏后从一键启动重新加载。')
        }
        if($game.HasExited){throw 'Game exited during plugin startup.'}
        $status.State='Loaded';$status['FeaturesInitiallyEnabled']=$false
        Write-Host ('QuickTest loaded. Insert: kill; backtick: speed. Both initially OFF. Logs: '+$package.Release)
    }catch{
        $status.State='Failed';$status['Error']=$_.Exception.Message
        throw
    }finally{
        if($loader){$loader.Dispose()};if($game){$game.Dispose()}
        foreach($pin in $pins){$pin.Dispose()}
        [IO.File]::WriteAllText($statusPath,($status|ConvertTo-Json -Depth 5),[Text.UTF8Encoding]::new($false))
    }
}
