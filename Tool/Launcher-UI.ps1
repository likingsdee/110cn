# Source-entry UI handoff. Local-Run owns the lifecycle lock and process helpers.
function Get-LauncherUISourceDigest([string]$Root) {
    $source=Join-Path $Root 'ClientTools/LauncherUI'
    $rows=@(Get-ChildItem -LiteralPath $source -File -Recurse | Where-Object {
        $_.FullName.Substring($source.Length+1) -notmatch '^(bin|obj)[\\/]'
    } | Sort-Object FullName | ForEach-Object {
        $_.FullName.Substring($source.Length+1).Replace('\','/')+' '+(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
    })
    foreach($name in @('global.json','NuGet.Config','Directory.Build.props','Directory.Build.targets','Directory.Packages.props')) {
        $path=Join-Path $Root $name
        if([IO.File]::Exists($path)){$rows+=@($name+' '+(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash)}
    }
    $hash=[Security.Cryptography.SHA256]::Create()
    try{return [BitConverter]::ToString($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes(($rows -join "`n")))).Replace('-','')}
    finally{$hash.Dispose()}
}
function Read-LauncherUIJson([string]$Path) {
    if([IO.File]::Exists($Path)){return [IO.File]::ReadAllText($Path)|ConvertFrom-Json}
    return $null
}
function Write-LauncherUIJson([string]$Path,$Value) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path))
    $temporary=$Path+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
    try {
        [IO.File]::WriteAllText($temporary,($Value|ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))
        if([IO.File]::Exists($Path)){[IO.File]::Replace($temporary,$Path,[NullString]::Value)}else{[IO.File]::Move($temporary,$Path)}
    }finally{if([IO.File]::Exists($temporary)){[IO.File]::Delete($temporary)}}
}
function Test-LauncherUIPackage([string]$Directory,$Manifest) {
    if(!$Manifest -or $Manifest.Schema -ne 1 -or @($Manifest.Files).Count -eq 0){return $false}
    $prefix=[IO.Path]::GetFullPath($Directory).TrimEnd('\')+'\'
    foreach($file in $Manifest.Files) {
        $path=[IO.Path]::GetFullPath((Join-Path $Directory $file.Path))
        if(!$path.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase) -or ![IO.File]::Exists($path) -or
            (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $file.SHA256){return $false}
    }
    foreach($required in @('S9A1LauncherUI.exe','S9A1LauncherUI.dll','S9A1LauncherUI.deps.json','S9A1LauncherUI.runtimeconfig.json','wwwroot/index.html','Updater.ps1')) {
        if(!@($Manifest.Files | Where-Object {$_.Path -ceq $required}).Count){return $false}
    }
    return $true
}
function Publish-LauncherUI([string]$Root,[string]$Directory,[string]$Artifacts) {
    $sdk=(Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    & $sdk publish (Join-Path $Root 'ClientTools/LauncherUI/LauncherUI.csproj') -c Release -r win-x64 --self-contained false --nologo --artifacts-path $Artifacts -o $Directory | Out-Host
    if($LASTEXITCODE -ne 0){throw '新版登录器编译失败；已保留此前可用版本。'}
}
function Get-LauncherUIPackage([string]$Root,[switch]$Force) {
    $work=Join-Path $Root 'Work/LauncherUI'
    [void][IO.Directory]::CreateDirectory($work)
    $lease=[IO.File]::Open((Join-Path $work 'build.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    try {
        $digest=Get-LauncherUISourceDigest $Root
        $pointer=Join-Path $work 'current.json'
        try{$current=Read-LauncherUIJson $pointer}catch{$current=$null}
        if(!$Force -and $current -and $current.BuildId -cmatch '^[0-9a-f]{32}$' -and $current.SourceDigest -eq $digest) {
            $directory=Join-Path $work ($current.BuildId+'/publish')
            if(Test-LauncherUIPackage $directory $current){return (Join-Path $directory 'S9A1LauncherUI.exe')}
        }
        $id=[guid]::NewGuid().ToString('N');$run=Join-Path $work $id;$output=Join-Path $run 'publish'
        [void][IO.Directory]::CreateDirectory($output)
        Publish-LauncherUI $Root $output (Join-Path $run 'artifacts')
        if((Get-LauncherUISourceDigest $Root) -ne $digest){throw '登录器源码在编译期间发生变化；保留原版本，请重新启动。'}
        $files=@(Get-ChildItem -LiteralPath $output -File -Recurse | Sort-Object FullName | ForEach-Object {
            [pscustomobject]@{Path=$_.FullName.Substring($output.Length+1).Replace('\','/');SHA256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}
        })
        $manifest=[ordered]@{Schema=1;BuildId=$id;SourceDigest=$digest;Files=$files}
        if(!(Test-LauncherUIPackage $output $manifest)){throw '新版登录器产物不完整；未更新当前版本。'}
        Write-LauncherUIJson $pointer $manifest
        return (Join-Path $output 'S9A1LauncherUI.exe')
    }finally{$lease.Dispose()}
}
function Get-LauncherUIArguments([string]$Root,[string]$Mode,[string]$ClientDirectory,[bool]$NoCapture,[int]$ReadyTimeoutSeconds,[string]$StoppedDataBackup) {
    $arguments=@('--root',$Root,'--source-mode',$Mode,'--ready-timeout-seconds',[string]$ReadyTimeoutSeconds)
    if($ClientDirectory){$arguments+=@('--client-directory',$ClientDirectory)}
    if($NoCapture){$arguments+='--no-capture'}
    if($StoppedDataBackup){$arguments+=@('--stopped-data-backup',$StoppedDataBackup)}
    return $arguments
}
function Stop-LauncherUI([string]$Root) {
    $path=Join-Path $Root 'Work/LauncherUI/process.json'
    $receipt=Read-LauncherUIJson $path
    if(!$receipt){return}
    $prefix=[IO.Path]::GetFullPath((Join-Path $Root 'Work/LauncherUI')).TrimEnd('\')+'\'
    if(!(Same-Path $receipt.Root $Root) -or !$receipt.Process -or
        !$receipt.Process.ExecutablePath.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetFileName($receipt.Process.ExecutablePath) -cne 'S9A1LauncherUI.exe'){throw '登录器进程收据不属于当前仓库。'}
    $live=Match-Identity $receipt.Process
    if($live) {
        if($live.CommandLine -cne $receipt.Process.CommandLine){throw '登录器启动参数发生变化；未关闭进程。'}
        Stop-Verified $receipt.Process
    }
    [IO.File]::Delete($path)
}
function Start-LauncherUI([string]$Root,[string]$Mode,[string]$ClientDirectory,[bool]$NoCapture,[int]$ReadyTimeoutSeconds,[string]$StoppedDataBackup) {
    $executable=Get-LauncherUIPackage $Root -Force:($Mode -eq 'BuildRun')
    if(!$ClientDirectory){$ClientDirectory=[string](Get-RuntimeValue (Join-Path $Root 'Server') 'Gameplay' 'ClientDirectory')}
    $arguments=Get-LauncherUIArguments $Root $Mode $ClientDirectory $NoCapture $ReadyTimeoutSeconds $StoppedDataBackup
    $line=($arguments|ForEach-Object {ConvertTo-LocalCandidateArgument ([string]$_)}) -join ' '
    # This is the interactive login window requested by the daily entry, not a background helper.
    $process=Start-Process -FilePath $executable -ArgumentList $line -WorkingDirectory $Root -PassThru
    $identity=Process-Identity $process.Id
    if(!$identity -or !(Same-Path $identity.ExecutablePath $executable)){throw '新版登录器未能启动；请检查 .NET Desktop Runtime 和 WebView2 Runtime。'}
    Write-LauncherUIJson (Join-Path $Root 'Work/LauncherUI/process.json') @{Schema=1;Root=$Root;Process=$identity}
    Write-Host '新版登录器已打开；请点击“启动游戏”继续。'
}
