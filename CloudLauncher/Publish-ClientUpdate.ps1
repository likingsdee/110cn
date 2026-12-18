[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$ClientDirectory,
    [Parameter(Mandatory=$true)][string]$LauncherDirectory,
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [Parameter(Mandatory=$true)][string]$Version,
    [string[]]$ExtraFiles=@(),
    [string[]]$PvfBaseFiles=@()
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if($PvfBaseFiles.Count -gt 8){throw 'PVF 差分最多支持八个基线文件。'}

function Assert-NoLinks([string]$Path){
    $current=[IO.Path]::GetFullPath($Path)
    while($current){
        if(Test-Path -LiteralPath $current){
            if(([IO.File]::GetAttributes($current) -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw ('更新路径包含链接：'+$current)}
        }
        $parent=[IO.Path]::GetDirectoryName($current)
        if($parent -eq $current){break}
        $current=$parent
    }
}
function Assert-UpdatePath([string]$Path){
    if(!$Path -or $Path.Length -gt 180 -or $Path.Contains('\')){throw ('无效更新路径：'+$Path)}
    foreach($part in $Path.Split('/')){
        if($part -notmatch '^[A-Za-z0-9_-][A-Za-z0-9_.-]*$' -or $part.EndsWith('.') -or
            $part -match '^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])($|\.)'){throw ('无效更新路径：'+$Path)}
    }
    $lower=$Path.ToLowerInvariant()
    $extension=[IO.Path]::GetExtension($lower)
    $allowed=$lower -in @('script.pvf','sk.dat','dstr.dat','clienttools/cloud-tools.json') -or
        (!$lower.Contains('/') -and $extension -eq '.dll') -or
        ($lower.StartsWith('imagepacks2/') -and $extension -eq '.npk') -or
        (($lower.StartsWith('clienttools/launcher/') -or $lower.StartsWith('clienttools/resourcecompatibility/')) -and
            $extension -in @('.dll','.exe','.json','.dat','.bin'))
    if(!$allowed){throw ('此路径不属于可更新资源：'+$Path)}
}
function Test-Within([string]$Child,[string]$Parent){
    return $Child.Equals($Parent,[StringComparison]::OrdinalIgnoreCase) -or
        $Child.StartsWith($Parent.TrimEnd('\','/')+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)
}
if($Version -cnotmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$'){throw 'Version 需为1至80位字母、数字、点、下划线或连字符。'}
$clientRoot=[IO.Path]::GetFullPath($ClientDirectory).TrimEnd('\','/')
$launcherRoot=[IO.Path]::GetFullPath($LauncherDirectory).TrimEnd('\','/')
$outputRoot=[IO.Path]::GetFullPath($OutputDirectory).TrimEnd('\','/')
foreach($source in @($clientRoot,$launcherRoot)){
    if(!(Test-Path -LiteralPath $source -PathType Container)){throw ('源目录不存在：'+$source)}
    Assert-NoLinks $source
    if((Test-Within $source $outputRoot) -or (Test-Within $outputRoot $source)){throw '发布输出目录不能与客户端或登录器源目录重叠。'}
}
Assert-NoLinks $outputRoot
$sources=New-Object 'System.Collections.Generic.Dictionary[string,string]' ([StringComparer]::OrdinalIgnoreCase)
function Add-Source([string]$Relative,[string]$Source){
    Assert-UpdatePath $Relative
    Assert-NoLinks $Source
    if(!(Test-Path -LiteralPath $Source -PathType Leaf)){throw ('缺少更新文件：'+$Relative)}
    if($sources.ContainsKey($Relative)){throw ('更新路径重复（不区分大小写）：'+$Relative)}
    $sources.Add($Relative,$Source)
}
foreach($relative in @('Script.pvf','sk.dat','dstr.dat')+$ExtraFiles){
    Assert-UpdatePath $relative
    if($relative.StartsWith('ClientTools/',[StringComparison]::OrdinalIgnoreCase)){throw 'ClientTools 必须来自 LauncherDirectory 的成对发布产物。'}
    Add-Source $relative (Join-Path $clientRoot $relative)
}
$toolsRoot=Join-Path $launcherRoot 'ClientTools'
foreach($directory in @('Launcher','ResourceCompatibility')){
    $start=Join-Path $toolsRoot $directory
    if(!(Test-Path -LiteralPath $start -PathType Container)){throw ('缺少配套组件目录：'+$directory)}
    $pending=New-Object 'System.Collections.Generic.Queue[string]'
    $pending.Enqueue($start)
    while($pending.Count -gt 0){
        $current=$pending.Dequeue()
        Assert-NoLinks $current
        foreach($item in Get-ChildItem -LiteralPath $current -Force){
            Assert-NoLinks $item.FullName
            if($item.PSIsContainer){$pending.Enqueue($item.FullName);continue}
            $relative='ClientTools/'+$item.FullName.Substring($toolsRoot.Length+1).Replace('\','/')
            Add-Source $relative $item.FullName
        }
    }
}
Add-Source 'ClientTools/cloud-tools.json' (Join-Path $toolsRoot 'cloud-tools.json')
if($sources.Count -gt 4096){throw '更新文件超过4096项。'}
foreach($required in @('ClientTools/Launcher/DNF100Launcher.exe','ClientTools/Launcher/DNF100DirectTransport.dll','ClientTools/ResourceCompatibility/DNF100ResourceLauncher.exe',
    'ClientTools/ResourceCompatibility/DNF100ResourceLauncher.dll','ClientTools/ResourceCompatibility/DNF100ResourceLauncher.deps.json',
    'ClientTools/ResourceCompatibility/DNF100ResourceLauncher.runtimeconfig.json')){
    if(!$sources.ContainsKey($required)){throw ('缺少配套组件：'+$required)}
}

[IO.Directory]::CreateDirectory($outputRoot)|Out-Null
$stage=Join-Path $outputRoot ('.staging-'+[Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory((Join-Path $stage 'files'))|Out-Null
try{
    $entries=New-Object 'System.Collections.Generic.List[object]'
    $total=0L
    foreach($relative in ($sources.Keys|Sort-Object)){
        $source=$sources[$relative]
        $temporary=Join-Path $stage ([Guid]::NewGuid().ToString('N')+'.part')
        # Copy first, hash the frozen staged bytes; never execute content from the package.
        Copy-Item -LiteralPath $source -Destination $temporary
        $length=(Get-Item -LiteralPath $temporary).Length
        if($length -le 0 -or $length -gt 4GB){throw ('更新文件大小无效：'+$relative)}
        $total+=$length
        if($total -gt 16GB){throw '本次客户端更新超过16GiB。'}
        $hash=(Get-FileHash -LiteralPath $temporary -Algorithm SHA256).Hash.ToUpperInvariant()
        $pin=switch($relative.ToLowerInvariant()){
            'dnfbase.dll' {'5A5CA2ED784EE7D6351DAECCFBC8DF91D0D8D58842AECF6B3CA6C7F335F5BBEA'}
            'tenproxy.dll' {'8E6C978EE255996FCBBE235EDFD502DEB5BAF3D5210A3130AEF98BA3D66E0FA3'}
            default {''}
        }
        if($pin -and $hash -ne $pin){throw ('原生客户端文件摘要不匹配：'+$relative)}
        $blob=Join-Path (Join-Path $stage 'files') $hash
        if(Test-Path -LiteralPath $blob){Remove-Item -LiteralPath $temporary}else{Move-Item -LiteralPath $temporary -Destination $blob}
        $entries.Add([ordered]@{path=$relative;size=$length;sha256=$hash})
    }
    if($PvfBaseFiles.Count -gt 0){
        $pvf=@($entries|Where-Object {$_.path -eq 'Script.pvf'})[0]
        $deltaBuild=Join-Path $stage '.delta-build'
        & dotnet build (Join-Path $PSScriptRoot 'DeltaBuilder\DeltaBuilder.csproj') --configuration Release --artifacts-path $deltaBuild -p:NuGetAudit=false
        if($LASTEXITCODE -ne 0){throw 'PVF 差分生成器构建失败，旧清单保持不变。'}
        $builder=Join-Path $deltaBuild 'bin\DeltaBuilder\release\DeltaBuilder.dll'
        $deltas=New-Object 'System.Collections.Generic.List[object]'
        $bases=New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
        foreach($base in $PvfBaseFiles){
            $basePath=[IO.Path]::GetFullPath($base)
            Assert-NoLinks $basePath
            if(!(Test-Path -LiteralPath $basePath -PathType Leaf)){throw ('PVF 差分基线不存在：'+$basePath)}
            $baseHash=(Get-FileHash -LiteralPath $basePath -Algorithm SHA256).Hash
            if($baseHash -eq $pvf.sha256 -or !$bases.Add($baseHash)){continue}
            $patch=Join-Path $stage ('delta-'+[Guid]::NewGuid().ToString('N'))
            $metadata=$patch+'.json'
            & dotnet $builder $basePath (Join-Path (Join-Path $stage 'files') $pvf.sha256) $patch $metadata
            if($LASTEXITCODE -eq 3){continue} # Full transfer is smaller.
            if($LASTEXITCODE -ne 0){throw 'PVF 差分生成或独立重建校验失败，旧清单保持不变。'}
            $delta=Get-Content -LiteralPath $metadata -Raw|ConvertFrom-Json
            $blob=Join-Path (Join-Path $stage 'files') $delta.sha256
            if(Test-Path -LiteralPath $blob){Remove-Item -LiteralPath $patch}else{Move-Item -LiteralPath $patch -Destination $blob}
            $deltas.Add($delta)
        }
        if($deltas.Count -gt 0){$pvf['deltas']=@($deltas.ToArray())}
    }
    # cloud-tools.json must describe exactly the staged tool pair, including every dependent DLL.
    $toolManifestEntry=@($entries|Where-Object {$_.path -eq 'ClientTools/cloud-tools.json'})[0]
    if($toolManifestEntry.size -gt 1MB){throw 'cloud-tools.json 超过1MiB。'}
    $toolManifest=Get-Content -LiteralPath (Join-Path (Join-Path $stage 'files') $toolManifestEntry.sha256) -Raw|ConvertFrom-Json
    if($toolManifest.schema -ne 1 -or @($toolManifest.files).Count -lt 1){throw 'cloud-tools.json 格式无效。'}
    $toolPaths=New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach($tool in $toolManifest.files){
        $path='ClientTools/'+[string]$tool.path
        Assert-UpdatePath $path
        if($path -eq 'ClientTools/cloud-tools.json' -or !$toolPaths.Add($path) -or $tool.sha256 -notmatch '^[A-Fa-f0-9]{64}$'){throw 'cloud-tools.json 含无效或重复条目。'}
        $matching=@($entries|Where-Object {$_.path -eq $path})
        if($matching.Count -ne 1 -or $matching[0].sha256 -ne $tool.sha256){throw ('配套清单与文件不匹配：'+$path)}
    }
    if($toolPaths.Count -ne @($entries|Where-Object {$_.path -like 'ClientTools/*' -and $_.path -ne 'ClientTools/cloud-tools.json'}).Count){throw 'cloud-tools.json 未覆盖完整配套组件。'}
    $json=[ordered]@{schema=1;profile='s9a1-100cn-v1';version=$Version;files=@($entries.ToArray())}|ConvertTo-Json -Depth 6
    if([Text.Encoding]::UTF8.GetByteCount($json) -gt 1MB){throw '更新清单超过1MiB。'}
    $manifest=Join-Path $stage 'manifest.json'
    [IO.File]::WriteAllText($manifest,$json,[Text.UTF8Encoding]::new($false))
    $filesRoot=Join-Path $outputRoot 'files'
    Assert-NoLinks $filesRoot
    [IO.Directory]::CreateDirectory($filesRoot)|Out-Null
    foreach($blob in Get-ChildItem -LiteralPath (Join-Path $stage 'files') -File){
        $target=Join-Path $filesRoot $blob.Name
        Assert-NoLinks $target
        if(Test-Path -LiteralPath $target){
            if((Get-Item -LiteralPath $target).Length -ne $blob.Length -or (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $blob.Name){throw '已有内容寻址文件损坏；发布已停止，旧清单保持不变。'}
        }else{Move-Item -LiteralPath $blob.FullName -Destination $target}
    }
    $manifestTarget=Join-Path $outputRoot 'manifest.json'
    Assert-NoLinks $manifestTarget
    if(Test-Path -LiteralPath $manifestTarget){[IO.File]::Replace($manifest,$manifestTarget,[NullString]::Value)}else{[IO.File]::Move($manifest,$manifestTarget)}
    Write-Output ('客户端更新包已生成：'+$outputRoot+'（'+$entries.Count+'项，'+$total+'字节）')
}
finally{
    $resolvedStage=[IO.Path]::GetFullPath($stage)
    if(!(Test-Within $resolvedStage $outputRoot) -or $resolvedStage -eq $outputRoot){throw '拒绝清理不属于本次发布的目录。'}
    if(Test-Path -LiteralPath $resolvedStage){Remove-Item -LiteralPath $resolvedStage -Recurse -Force}
}
