# Shared local startup configuration. Dot-source to load; never starts a process.
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
function Resolve-StartupPath([string]$Path,[string]$Base){
    if([string]::IsNullOrWhiteSpace($Path)){return ''}
    return [IO.Path]::GetFullPath($(if([IO.Path]::IsPathRooted($Path)){$Path}else{Join-Path $Base $Path}))
}
function Select-StartupFile([string]$Title,[string]$Name,[string]$InitialDirectory){
    if([Threading.Thread]::CurrentThread.GetApartmentState() -ne [Threading.ApartmentState]::STA){throw '文件选择需要 STA 模式，请使用一键启动.bat 或编译并启动.bat。'}
    Add-Type -AssemblyName System.Windows.Forms
    $dialog=New-Object Windows.Forms.OpenFileDialog
    try{
        $dialog.Title=$Title
        $dialog.Filter=$Name+'|'+$Name
        $dialog.FileName=$Name
        $dialog.CheckFileExists=$true
        $dialog.CheckPathExists=$true
        $dialog.Multiselect=$false
        $dialog.RestoreDirectory=$true
        if($InitialDirectory -and [IO.Directory]::Exists($InitialDirectory)){$dialog.InitialDirectory=$InitialDirectory}
        # Give the picker a foreground owner even when the entry console was hidden.
        $owner=New-Object Windows.Forms.Form
        try{
            $owner.ShowInTaskbar=$false;$owner.TopMost=$true;$owner.Opacity=0
            [void]$owner.Handle
            if($dialog.ShowDialog($owner) -ne [Windows.Forms.DialogResult]::OK){throw [OperationCanceledException]::new('已取消选择，未启动游戏。')}
            return $dialog.FileName
        }finally{$owner.Dispose()}
    }finally{$dialog.Dispose()}
}
function Test-StartupPvfFile([string]$Path){
    return [IO.File]::Exists($Path) -and ([IO.FileInfo]::new($Path)).Length -gt 0
}
function Get-StartupPvfPlan([string]$Root,$Config,[string]$Client,[switch]$NonInteractive){
    $framework=Join-Path $Root 'Server'
    . (Join-Path $Root 'Tool/Runtime-Config.ps1')
    $value=Get-RuntimeValue $framework 'Resources' 'Pvf'
    if($null -eq $value){$value=$Config.Resources.Pvf}
    if([string]::IsNullOrWhiteSpace([string]$value)){throw 'Resources.Pvf 未配置，请按 Docs/Setup.md 补齐配置。'}
    $destination=Resolve-StartupPath ([string]$value) $framework
    if([IO.File]::Exists($destination)){return $null}
    if($Client){
        $source=Join-Path $Client 'Script.pvf'
        if(!(Test-StartupPvfFile $source)){throw [IO.InvalidDataException]::new('客户端同目录的 Script.pvf 缺失或为空，请选择完整客户端')}
    }else{
        if($NonInteractive){throw ('缺少服务端 PVF：'+$destination+'。请提供匹配的 Script.pvf 后重试。')}
        do{
            $source=Select-StartupFile '请选择要使用的 Script.pvf' 'Script.pvf' ([IO.Path]::GetDirectoryName($destination))
            $valid=Test-StartupPvfFile $source
            if(!$valid){Write-Host '选择的 PVF 缺失或为空，请重新选择。'}
        }while(!$valid)
    }
    $sourceInfo=[IO.FileInfo]::new($source)
    return [pscustomobject]@{Source=$source;Destination=$destination;Bytes=$sourceInfo.Length;ModifiedUtcTicks=$sourceInfo.LastWriteTimeUtc.Ticks}
}
function Save-StartupPvf($Plan){
    if(!$Plan){return}
    $destination=[IO.Path]::GetFullPath($Plan.Destination)
    for($current=$destination;$current;$current=[IO.Path]::GetDirectoryName($current)){
        if(([IO.File]::Exists($current) -or [IO.Directory]::Exists($current)) -and
            ([IO.File]::GetAttributes($current) -band [IO.FileAttributes]::ReparsePoint)){throw ('PVF 目标不能经过链接：'+$current)}
    }
    if([IO.File]::Exists($destination)){throw 'PVF 目标在准备期间已出现；保留原文件，请重新启动。'}
    $drive=[IO.DriveInfo]::new([IO.Path]::GetPathRoot($destination))
    if($drive.AvailableFreeSpace -lt ([long]$Plan.Bytes+64MB)){throw '磁盘空间不足，无法准备完整 PVF 副本。'}
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))
    $pending=Join-Path ([IO.Path]::GetDirectoryName($destination)) ('.startup-'+[Guid]::NewGuid().ToString('N')+'.pvf')
    try{
        $pvfInput=[IO.File]::Open($Plan.Source,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
        try{
            if($pvfInput.Length -le 0 -or $pvfInput.Length -ne [long]$Plan.Bytes -or
                [IO.File]::GetLastWriteTimeUtc($Plan.Source).Ticks -ne [long]$Plan.ModifiedUtcTicks){throw 'PVF 在准备期间发生变化；请重新启动以读取修改后的文件。'}
            $pvfOutput=[IO.File]::Open($pending,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
            try{$pvfInput.CopyTo($pvfOutput)}finally{$pvfOutput.Dispose()}
        }finally{$pvfInput.Dispose()}
        if(([IO.FileInfo]::new($pending)).Length -ne [long]$Plan.Bytes){throw 'PVF 副本不完整；未安装该副本。'}
        [IO.File]::Move($pending,$destination)
        Write-Host ('已准备服务端 PVF 副本：'+$destination)
    }finally{if([IO.File]::Exists($pending)){[IO.File]::Delete($pending)}}
}
function Invoke-StartupClientToolsBuild([string]$Root,[string]$Client){
    $builder=Join-Path $Root 'Tool/Build-ClientTools.ps1'
    if(![IO.File]::Exists($builder)){throw '缺少客户端工具构建入口，请下载完整源码。'}
    if(!(Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue)){throw '缺少 .NET 10 SDK。请安装后重新打开一键启动。'}
    Write-Host '正在编译并安装客户端启动器和资源兼容工具……'
    $shell=Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
    & $shell -NoProfile -ExecutionPolicy Bypass -File $builder -Root $Root -ClientDirectory $Client -BuildOnly | ForEach-Object {Write-Host $_}
    if($LASTEXITCODE -ne 0){throw '客户端工具构建或安装失败，未启动服务端。请检查上面的错误及 .NET 10 SDK。'}
}
function Get-StartupClientConfig{
    [CmdletBinding()]
    param(
        [Parameter(Mandatory=$true)][string]$Root,
        [string]$ClientDirectory='',
        [switch]$ServerOnly,
        [switch]$NonInteractive,
        [switch]$PrepareRuntimeInputs,
        [switch]$ReadOnly,
        [switch]$ForceClientToolsBuild
    )
    if($ReadOnly -and (!$NonInteractive -or $PrepareRuntimeInputs -or $ServerOnly -or $ForceClientToolsBuild)){throw 'ReadOnly requires noninteractive client selection without preparation.'}
    $framework=Join-Path $Root 'Server'
    $localFile=Join-Path $framework 'config/local.json'
    if([IO.File]::Exists($localFile)){$config=[IO.File]::ReadAllText($localFile)|ConvertFrom-Json}
    else{$config=[IO.File]::ReadAllText((Join-Path $framework 'config/local.example.json'))|ConvertFrom-Json}
    if(!$config){throw '无法读取服务端本地配置。'}
    if($ServerOnly){
        if($PrepareRuntimeInputs){Save-StartupPvf (Get-StartupPvfPlan -Root $Root -Config $config -Client '' -NonInteractive:$NonInteractive)}
        if(![IO.File]::Exists($localFile)){[IO.File]::Copy((Join-Path $framework 'config/local.example.json'),$localFile,$false)}
        return
    }
    if(!$config.Gameplay){$config|Add-Member Gameplay ([pscustomobject]@{})}
    $previous=Resolve-StartupPath ([string]$config.Gameplay.ClientDirectory) $framework
    $firstSelection=!$NonInteractive -and !$ClientDirectory -and (![IO.File]::Exists($localFile) -or !$previous)
    $client=if($ClientDirectory){Resolve-StartupPath $ClientDirectory $Root}elseif($previous){$previous}else{
        # Support both S9A1/ and S9A1/Repository/ without a machine-specific drive.
        $parent=Split-Path -Parent ([IO.Path]::GetFullPath($Root).TrimEnd('\','/'))
        $candidates=@((Join-Path $parent 'DNF100'))
        $grandparent=Split-Path -Parent $parent
        if($grandparent){$candidates+=(Join-Path $grandparent 'DNF100')}
        $found=@($candidates|Where-Object{[IO.File]::Exists((Join-Path $_ 'DNF.exe'))})
        if($found.Count){$found[0]}else{$candidates[0]}
    }
    $pvfPlan=$null
    while($true){
        $required=if($PrepareRuntimeInputs){@('DNF.exe','DNFBase.dll','TenProxy.dll','Script.pvf','sk.dat','dstr.dat','D3DX9_43.dll','fmodex64.dll')}else{@('DNF.exe')}
        $missing=@($required|Where-Object {![IO.File]::Exists((Join-Path $client $_))})
        $problem=if($firstSelection){'首次启动尚未选择客户端'}elseif($missing.Count){'客户端目录缺少：'+($missing -join '、')}else{''}
        if(!$problem -and $PrepareRuntimeInputs){
            try{$pvfPlan=Get-StartupPvfPlan -Root $Root -Config $config -Client $client -NonInteractive:$NonInteractive}
            catch [IO.InvalidDataException]{$problem=$_.Exception.Message}
        }
        if(!$problem){break}
        if($NonInteractive){throw ($problem+'。非交互启动不弹窗，请指定匹配的完整客户端 -ClientDirectory。')}
        Write-Host ($problem+'。请重新选择完整客户端目录中的 DNF.exe。')
        $title=if($firstSelection){'首次启动：请选择客户端目录中的 DNF.exe'}else{'未找到客户端，请重新选择 DNF.exe'}
        $selected=Select-StartupFile $title 'DNF.exe' $client
        if(![IO.File]::Exists($selected) -or ![string]::Equals([IO.Path]::GetFileName($selected),'DNF.exe',[StringComparison]::OrdinalIgnoreCase)){
            Write-Host '请选择客户端目录中的 DNF.exe。';continue
        }
        $client=[IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($selected))
        $firstSelection=$false
    }
    . (Join-Path $Root 'ClientTools/Resource-Launcher.ps1')
    $toolProblem=''
    try{$sourcePackage=Get-ClientSourceBuildPackage -ClientRoot $client}
    catch{if(!$PrepareRuntimeInputs){throw};$sourcePackage=$null;$toolProblem=$_.Exception.Message}
    $launcher=if($sourcePackage){$sourcePackage.Launcher}else{Join-Path $client 'LocalTools/DNF100Launcher.exe'}
    $configured=Resolve-StartupPath ([string]$config.Gameplay.Launcher) $framework
    if(!$sourcePackage -and $configured -and [string]::Equals($client,$previous,[StringComparison]::OrdinalIgnoreCase)){$launcher=$configured}
    if($PrepareRuntimeInputs){
        if(!$toolProblem){
            try{
                if(!(Test-ClientDelegateLauncher -ClientRoot $client -Launcher $launcher)){throw '配套启动器缺失或版本不匹配。'}
                $null=Get-ClientResourceLauncher -ClientRoot $client -DelegateLauncher $launcher -Project (Join-Path $framework 'runtime/client-launch')
            }catch{$toolProblem=$_.Exception.Message}
        }
        if($toolProblem -or $ForceClientToolsBuild){
            if($toolProblem){Write-Host ('需要准备客户端工具：'+$toolProblem)}
            Invoke-StartupClientToolsBuild -Root $Root -Client $client
            $sourcePackage=Get-ClientSourceBuildPackage -ClientRoot $client
            if(!$sourcePackage){throw '构建入口没有安装完整的源码工具包，未保存客户端配置。'}
            $launcher=$sourcePackage.Launcher
            $null=Get-ClientResourceLauncher -ClientRoot $client -DelegateLauncher $launcher -Project (Join-Path $framework 'runtime/client-launch')
        }
    }
    while(!$PrepareRuntimeInputs -and !(Test-ClientDelegateLauncher -ClientRoot $client -Launcher $launcher)){
        if($NonInteractive){throw '未找到匹配的 DNF100Launcher.exe；请先运行 Tool/Commands/BUILD_CLIENT_TOOLS.bat -ClientDirectory <客户端目录>，或配置 Gameplay.Launcher。'}
        Write-Host '配套启动器缺失或版本不匹配，请选择 DNF100Launcher.exe。'
        $launcher=Select-StartupFile '请选择配套的 DNF100Launcher.exe' 'DNF100Launcher.exe' $client
    }
    if($ReadOnly){return [pscustomobject]@{Client=$client;Launcher=$launcher}}
    Save-StartupPvf $pvfPlan
    $config.Gameplay|Add-Member ClientDirectory ([IO.Path]::GetFullPath($client)) -Force
    $config.Gameplay|Add-Member Launcher ([IO.Path]::GetFullPath($launcher)) -Force
    # Commit both paths only after both files have been validated. Cancellation
    # leaves the original configuration byte-for-byte intact.
    $temporary=Join-Path $Root 'Work/LocalRun'
    [void][IO.Directory]::CreateDirectory($temporary)
    $token=[Guid]::NewGuid().ToString('N')
    $pending=Join-Path $temporary ('client-'+$token+'.pending')
    $backup=Join-Path $temporary ('client-'+$token+'.backup')
    try{
        [IO.File]::WriteAllText($pending,($config|ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))
        if([IO.File]::Exists($localFile)){[IO.File]::Replace($pending,$localFile,$backup)}else{[IO.File]::Move($pending,$localFile)}
    }finally{
        if([IO.File]::Exists($pending)){[IO.File]::Delete($pending)}
        if([IO.File]::Exists($backup)){[IO.File]::Delete($backup)}
    }
    return [pscustomobject]@{Client=$config.Gameplay.ClientDirectory;Launcher=$config.Gameplay.Launcher}
}
