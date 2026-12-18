[CmdletBinding()]
param([ValidateSet('win-x64')][string]$Rid='win-x64',
    [string]$Root='',[string]$Output='',[string]$PluginCompiler=$env:QUICKTEST100_COMPILER)
$ErrorActionPreference='Stop'
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
$taskRoot=[IO.Path]::GetFullPath($Root);$taskNext=Join-Path $taskRoot 'Server'
$taskShell=if($env:OS -eq 'Windows_NT'){Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'}else{'pwsh'}
try {
    $PluginCompiler=& (Join-Path $taskRoot 'Tool/Publish-QuickTest.ps1') -Root $taskRoot -Compiler $PluginCompiler -ResolveOnly
    & (Join-Path $taskRoot 'Tool/Check-Resources.ps1') -Root $taskRoot
    if($LASTEXITCODE -ne 0){throw 'Bundled resource verification failed'}
    $taskCommit=$null
    if((Test-Path -LiteralPath (Join-Path $taskRoot '.git')) -and (Get-Command git -CommandType Application -ErrorAction SilentlyContinue)){
        $taskGitCommit=(@(& git -C $taskRoot rev-parse HEAD 2>$null)[0])
        if($LASTEXITCODE -eq 0 -and $taskGitCommit -match '^[0-9a-fA-F]{40}([0-9a-fA-F]{24})?$'){$taskCommit=$taskGitCommit}
    }
    if(!$Output){$Output=Join-Path $taskRoot ('dist/'+$Rid+'-'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff'))}
    $taskOutput=[IO.Path]::GetFullPath($Output)
    $taskDist=[IO.Path]::GetFullPath((Join-Path $taskRoot 'dist'))+[IO.Path]::DirectorySeparatorChar
    if(!$taskOutput.StartsWith($taskDist,[StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $taskOutput)){throw 'Publish needs a new directory under this repository/dist'}
    & $taskShell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $taskNext 'BUILD.ps1') -Root $taskNext
    if($LASTEXITCODE -ne 0){throw 'Source build failed'}
    $taskAssets=Get-Content -LiteralPath (Join-Path $taskNext 'artifacts/obj/Serve100.Host/project.assets.json') -Raw|ConvertFrom-Json
    if($taskAssets.libraries.PSObject.Properties.Name -match '^(Microsoft\.Data\.Sqlite|SQLitePCLRaw)([./]|$)'){
        throw 'The release dependency graph still contains SQLite.'
    }
    & dotnet publish (Join-Path $taskNext 'src/Serve100.Host/Serve100.Host.csproj') -c Release -r $Rid --self-contained true --nologo -o $taskOutput
    if($LASTEXITCODE -ne 0){throw 'Self-contained publish failed'}
    [IO.Directory]::CreateDirectory((Join-Path $taskOutput 'config'))|Out-Null
    $taskConfig=Get-Content -LiteralPath (Join-Path $taskNext 'config/server.json') -Raw|ConvertFrom-Json
    $taskConfig.Gameplay.ChannelScript='Data/channel_info.etc';$taskConfig.Resources.Pvf='Data/Pvf/Script.pvf'
    [IO.File]::WriteAllText((Join-Path $taskOutput 'config/server.json'),($taskConfig|ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))
    $taskExample=@{Storage=@{MySql=@{Database='';ServerUuid='';DatabaseId='';
            ConnectionStringEnvironmentVariable='S9A1_MYSQL_RUNTIME_CONNECTION';
            MaintenanceConnectionStringEnvironmentVariable='S9A1_MYSQL_MAINTENANCE_CONNECTION'}};
        Resources=@{Pvf='Data/Pvf/Script.pvf';ClientProfile='Data/Pvf/Client100Profile.json'};
        Gameplay=@{ChannelScript='Data/channel_info.etc';LocalAccountEnabled=$true;GmAccounts=@('local')}}
    [IO.File]::WriteAllText((Join-Path $taskOutput 'config/local.example.json'),($taskExample|ConvertTo-Json -Depth 5),[Text.UTF8Encoding]::new($false))
    $taskInit="@echo off`r`nsetlocal`r`nif exist `"%~dp0config\local.json`" exit /b 0`r`ncopy /b `"%~dp0config\local.example.json`" `"%~dp0config\local.json`" >nul`r`nexit /b %errorlevel%`r`n"
    [IO.File]::WriteAllText((Join-Path $taskOutput 'init-config.bat'),$taskInit,[Text.UTF8Encoding]::new($false))
    foreach($taskName in @('start-server','stop-server','prepare-database','initialize-database')) {
        $taskFlag=switch($taskName){
            'stop-server' {'--request-stop'}
            'prepare-database' {'--prepare-release-database'}
            'initialize-database' {'--initialize-release-database'}
            default {''}
        }
        $taskBat="@echo off`r`nsetlocal`r`n`"%~dp0Serve100.Host.exe`" --root `"%~dp0.`" $taskFlag %*`r`nexit /b %errorlevel%`r`n"
        [IO.File]::WriteAllText((Join-Path $taskOutput ($taskName+'.bat')),$taskBat,[Text.UTF8Encoding]::new($false))
        $taskSh='#!/usr/bin/env bash'+"`n"+'set -euo pipefail'+"`n"+'task_root="$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)"'+"`n"+'exec "$task_root/Serve100.Host" --root "$task_root" '+$taskFlag+' "$@"'+"`n"
        [IO.File]::WriteAllText((Join-Path $taskOutput ($taskName+'.sh')),$taskSh,[Text.UTF8Encoding]::new($false))
    }
    # Ship the paired client tools as self-contained programs: recipients need no SDK/runtime.
    $taskLauncherOutput=Join-Path $taskOutput 'ClientTools/Launcher'
    $taskResourceOutput=Join-Path $taskOutput 'ClientTools/ResourceCompatibility'
    $taskLauncherUiOutput=Join-Path $taskOutput 'LauncherUI'
    & dotnet publish (Join-Path $taskRoot 'ClientTools/Launcher/DNF100Launcher.csproj') -c Release -r $Rid --self-contained true --nologo -o $taskLauncherOutput
    if($LASTEXITCODE -ne 0){throw 'Release client launcher publish failed'}
    $taskLauncherHash=(Get-FileHash -LiteralPath (Join-Path $taskLauncherOutput 'DNF100Launcher.exe') -Algorithm SHA256).Hash
    & dotnet publish (Join-Path $taskRoot 'ClientTools/ResourceCompatibility/DNF100ResourceLauncher.csproj') -c Release -r $Rid --self-contained true --nologo -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true "-p:DelegateLauncherSHA256=$taskLauncherHash" -p:DelegateResourcePathsExternal=true -o $taskResourceOutput
    if($LASTEXITCODE -ne 0){throw 'Release resource compatibility publish failed'}
    & dotnet publish (Join-Path $taskRoot 'ClientTools/LauncherUI/LauncherUI.csproj') -c Release -r $Rid --self-contained true --nologo -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $taskLauncherUiOutput
    if($LASTEXITCODE -ne 0){throw 'Release launcher UI publish failed'}
    & (Join-Path $taskRoot 'Tool/Publish-QuickTest.ps1') -Root $taskRoot -Output (Join-Path $taskOutput 'Plugins/QuickTest100') -Compiler $PluginCompiler
    Copy-Item -LiteralPath (Join-Path $taskRoot 'ClientTools/QuickTest-Plugin.ps1') -Destination (Join-Path $taskOutput 'ClientTools/QuickTest-Plugin.ps1')
    Copy-Item -LiteralPath (Join-Path $taskRoot 'Tool/Release/Start-Game.ps1') -Destination $taskOutput
    Copy-Item -LiteralPath (Join-Path $taskRoot 'Tool/Release/Start-Game.bat') -Destination (Join-Path $taskOutput '一键启动.bat')
    [IO.File]::WriteAllText((Join-Path $taskOutput '!启动登录器.bat'),("@echo off`r`nsetlocal`r`nstart `"`" `"%~dp0LauncherUI\S9A1LauncherUI.exe`" --root `"%~dp0.`"`r`nexit /b 0`r`n"),[Text.UTF8Encoding]::new($true))
    Copy-Item -LiteralPath (Join-Path $taskRoot 'Docs/PublishedReadme.md') -Destination (Join-Path $taskOutput 'README.md')
    Copy-Item -LiteralPath (Join-Path $taskRoot 'LICENSE_STATUS.md') -Destination $taskOutput
    [IO.Directory]::CreateDirectory((Join-Path $taskOutput 'Licenses'))|Out-Null
    Copy-Item -LiteralPath (Join-Path $taskNext 'src/Serve100.Infrastructure/Resources/NativePvf100/LICENSE') -Destination (Join-Path $taskOutput 'Licenses/NativePvf100-LICENSE')
    Copy-Item -LiteralPath (Join-Path $taskRoot 'Licenses/Apache-2.0.txt') -Destination (Join-Path $taskOutput 'Licenses/Apache-2.0.txt')
    Copy-Item -LiteralPath (Join-Path $taskRoot 'Licenses/MySqlConnector-MIT.txt') -Destination (Join-Path $taskOutput 'Licenses/MySqlConnector-MIT.txt')
    $taskFolders=@($taskAssets.packageFolders.PSObject.Properties|ForEach-Object{$_.Name})
    foreach($taskDependency in $taskAssets.project.frameworks.'net10.0'.downloadDependencies) {
        if($taskDependency.name -notmatch '^Microsoft\.(NETCore|AspNetCore)\.App\.Runtime\.'){continue}
        $taskVersion=$taskDependency.version.Trim('[',']').Split(',')[0].Trim()
        $taskPackage=$null
        foreach($taskFolder in $taskFolders){$taskCandidate=Join-Path $taskFolder ($taskDependency.name.ToLowerInvariant()+'/'+$taskVersion);if(Test-Path -LiteralPath $taskCandidate){$taskPackage=$taskCandidate;break}}
        if(!$taskPackage){throw 'Restored runtime package license directory is missing'}
        foreach($taskLicense in @('LICENSE.TXT','THIRD-PARTY-NOTICES.TXT')) {
            $taskInput=Join-Path $taskPackage $taskLicense
            if(!(Test-Path -LiteralPath $taskInput -PathType Leaf)){throw 'Restored runtime license is missing'}
            Copy-Item -LiteralPath $taskInput -Destination (Join-Path $taskOutput ('Licenses/'+$taskDependency.name+'-'+$taskLicense))
        }
    }
    foreach($taskLibrary in $taskAssets.libraries.PSObject.Properties) {
        if($taskLibrary.Value.type -ne 'package'){continue}
        $taskPackage=$null
        foreach($taskFolder in $taskFolders){$taskCandidate=Join-Path $taskFolder $taskLibrary.Value.path;if(Test-Path -LiteralPath $taskCandidate){$taskPackage=$taskCandidate;break}}
        if(!$taskPackage){throw 'Restored dependency metadata is missing'}
        Get-ChildItem -LiteralPath $taskPackage -File|Where-Object{$_.Extension -eq '.nuspec' -or $_.Name -match '^(LICENSE|NOTICE|THIRD-PARTY-NOTICES)(\..*)?$'}|ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $taskOutput ('Licenses/'+$taskLibrary.Name.Replace('/','-')+'-'+$_.Name))
        }
    }
    $taskNotices=Get-Content -LiteralPath (Join-Path $taskRoot 'THIRD_PARTY_NOTICES.md') -Raw
    $taskNotices=$taskNotices.Replace('Server/src/Serve100.Infrastructure/Resources/NativePvf100/LICENSE','Licenses/NativePvf100-LICENSE').Replace('[SourceOrigin](Docs/SourceOrigin.json)','source repository Docs/SourceOrigin.json')
    $taskNotices=$taskNotices.Replace('(Licenses/Apache-2.0.txt)','(Licenses/Apache-2.0.txt)')
    [IO.File]::WriteAllText((Join-Path $taskOutput 'THIRD_PARTY_NOTICES.md'),$taskNotices,[Text.UTF8Encoding]::new($false))
    $taskResourceManifest=Get-Content -LiteralPath (Join-Path $taskNext 'Data/resource-manifest.json') -Raw|ConvertFrom-Json
    [IO.Directory]::CreateDirectory((Join-Path $taskOutput 'Data/Pvf'))|Out-Null
    foreach($taskResource in $taskResourceManifest.Files) {
        $taskRelativeResource=[string]$taskResource.Path
        if($taskRelativeResource -notin @('channel_info.etc','Pvf/Script.pvf','Pvf/sk.dat','Pvf/Client100Profile.json')){throw 'Unexpected resource manifest path'}
        $taskBundledInput=Join-Path $taskNext ('Data/'+$taskRelativeResource)
        if($taskRelativeResource -eq 'Pvf/Script.pvf') {
            if(!(Test-Path -LiteralPath $taskBundledInput -PathType Leaf) -or (Get-Item -LiteralPath $taskBundledInput).Length -le 0){throw 'Local publish PVF is missing or empty'}
        } elseif((Get-Item -LiteralPath $taskBundledInput).Length -ne [long]$taskResource.Bytes -or (Get-FileHash -LiteralPath $taskBundledInput -Algorithm SHA256).Hash -ne [string]$taskResource.SHA256){throw 'Bundled publish resource size/SHA256 mismatch'}
        Copy-Item -LiteralPath (Join-Path $taskNext ('Data/'+$taskRelativeResource)) -Destination (Join-Path $taskOutput ('Data/'+$taskRelativeResource))
    }
    Copy-Item -LiteralPath (Join-Path $taskNext 'Data/resource-manifest.json') -Destination (Join-Path $taskOutput 'Data/resource-manifest.json')
    $taskResourcePaths=@($taskResourceManifest.Files|ForEach-Object{'Data/'+[string]$_.Path})
    $taskFiles=@(Get-ChildItem -LiteralPath $taskOutput -Recurse -File|ForEach-Object {
        $taskRelative=$_.FullName.Substring($taskOutput.Length+1).Replace('\','/')
        if($_.Name -match '^(Microsoft\.Data\.Sqlite|SQLitePCLRaw|e_sqlite3|libsqlite3)([.\-]|$)'){
            throw 'A SQLite component appeared in the release folder.'
        }
        if(($taskRelative -match '(^|/)(runtime|private-inputs|local.json)(/|$)' -or $_.Name -match '\.(db|db3|sqlite|sqlite3)(-.*)?$' -or
            $_.Extension -in @('.pvf','.npk','.pcap','.pcapng','.dmp')) -and $taskRelative -notin $taskResourcePaths){
            throw 'Private input/output appeared in release folder.'
        }
        @{Path=$taskRelative;Bytes=$_.Length;SHA256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}
    })
    $taskIdentity=Get-Content -LiteralPath (Join-Path $taskNext 'artifacts/build/identity.json') -Raw|ConvertFrom-Json
    $taskManifest=@{Schema=1;Rid=$Rid;SelfContained=$true;SourceCommit=$taskCommit;SourceDigest=$taskIdentity.SourceDigest;BuildId=$taskIdentity.BuildId;
        SourceDirty=$taskIdentity.RepoDirty;TopLevelLicense='PENDING';ActualResourceStartup='NOT_RUN_BY_PUBLISH';ClientUI='NOT_OBSERVED';
        StorageProvider='MySql';InitialAccountPolicy='release-local-account/v1';Files=$taskFiles}
    [IO.File]::WriteAllText((Join-Path $taskOutput 'release-manifest.json'),($taskManifest|ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))
    & (Join-Path $taskRoot 'Tool/Write-ReleaseArchive.ps1') -Directory $taskOutput -Destination ($taskOutput+'.zip')
    $taskHash=(Get-FileHash -LiteralPath ($taskOutput+'.zip') -Algorithm SHA256).Hash
    [IO.File]::WriteAllText(($taskOutput+'.zip.sha256'),$taskHash+'  '+[IO.Path]::GetFileName($taskOutput)+'.zip'+"`n",[Text.UTF8Encoding]::new($false))
    Write-Host "Release candidate: $taskOutput.zip";exit 0
}catch{[Console]::Error.WriteLine($_.Exception.Message);exit 1}
