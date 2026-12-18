[CmdletBinding()]
param([string]$ClientRoot='', [switch]$CheckOnly, [switch]$PrepareOnly)
$ErrorActionPreference='Stop'
if(!$ClientRoot){$ClientRoot=$PSScriptRoot}
$clientLog=$null
function Read-ClientSha256([string]$Path) {
    $clientHasher=[Security.Cryptography.SHA256]::Create()
    $clientInput=[IO.File]::OpenRead($Path)
    try {return [BitConverter]::ToString($clientHasher.ComputeHash($clientInput)).Replace('-','')}
    finally {$clientInput.Dispose();$clientHasher.Dispose()}
}
try {
    if($CheckOnly -and $PrepareOnly){throw 'Use either -CheckOnly or -PrepareOnly.'}
    $clientRootPath=[IO.Path]::GetFullPath($ClientRoot)
    if(!(Test-Path -LiteralPath (Join-Path $clientRootPath 'DNF.exe') -PathType Leaf)){
        throw 'Place START_CLIENT.bat and its companion files beside DNF.exe in the complete client directory.'
    }
    $clientConfigPath=Join-Path $clientRootPath 'client-launch.local.json'
    if(!(Test-Path -LiteralPath $clientConfigPath -PathType Leaf)){
        $clientExamplePath=Join-Path $clientRootPath 'client-launch.example.json'
        if(!(Test-Path -LiteralPath $clientExamplePath -PathType Leaf)){
            throw 'Missing companion file: client-launch.example.json.'
        }
        # The first START creates defaults; File.Copy without overwrite preserves an existing local configuration.
        [IO.File]::Copy($clientExamplePath,$clientConfigPath,$false)
        Write-Host 'Created client-launch.local.json beside DNF.exe; existing configurations are kept.'
    }
    $clientConfig=Get-Content -LiteralPath $clientConfigPath -Raw | ConvertFrom-Json
    $clientLocalGmCommands=$false
    $clientGmSetting=$clientConfig.PSObject.Properties['LocalGmCommands']
    if($clientGmSetting){
        if($clientGmSetting.Value -isnot [bool]){throw 'LocalGmCommands must be a JSON boolean.'}
        $clientLocalGmCommands=$clientGmSetting.Value
    }
    if($clientConfig.ServerAddress -ne '127.0.0.1' -or $clientConfig.ChannelPort -ne 7001 -or $clientConfig.GamePort -ne 10019){
        throw 'The existing matching launcher supports only 127.0.0.1:7001/10019. Remote addresses require a separately implemented and verified client launcher.'
    }
    if([string]::IsNullOrWhiteSpace([string]$clientConfig.Launcher)){throw 'Set Launcher in client-launch.local.json.'}
    $clientLauncher=[string]$clientConfig.Launcher
    if(![IO.Path]::IsPathRooted($clientLauncher)){$clientLauncher=Join-Path $clientRootPath $clientLauncher}
    $clientLauncher=[IO.Path]::GetFullPath($clientLauncher)
    . (Join-Path $PSScriptRoot 'Resource-Launcher.ps1')
    $clientSourcePackage=Get-ClientSourceBuildPackage -ClientRoot $clientRootPath
    if($clientSourcePackage){$clientLauncher=$clientSourcePackage.Launcher}
    if(!(Test-ClientDelegateLauncher -ClientRoot $clientRootPath -Launcher $clientLauncher)){
        throw 'Matching launcher is missing or mismatched. Build and install it with Tool/Commands/BUILD_CLIENT_TOOLS.bat -ClientDirectory <client directory>.'
    }
    foreach($clientName in @('DNF.exe','DNFBase.dll','TenProxy.dll','Script.pvf','sk.dat','dstr.dat','D3DX9_43.dll','fmodex64.dll')){
        if(!(Test-Path -LiteralPath (Join-Path $clientRootPath $clientName) -PathType Leaf)){throw 'Missing complete client file: '+$clientName}
    }
    if($CheckOnly){
        $clientPins=@{
            'DNF.exe'='C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B';
            'DNFBase.dll'='5A5CA2ED784EE7D6351DAECCFBC8DF91D0D8D58842AECF6B3CA6C7F335F5BBEA';
            'TenProxy.dll'='8E6C978EE255996FCBBE235EDFD502DEB5BAF3D5210A3130AEF98BA3D66E0FA3'
        }
        foreach($clientName in $clientPins.Keys){
            if((Read-ClientSha256 (Join-Path $clientRootPath $clientName)) -ne $clientPins[$clientName]){
                throw 'Client version mismatch: '+$clientName
            }
        }
    }
    $clientBridge=Join-Path $clientRootPath 'client-start'
    $clientResourceLauncher=Get-ClientResourceLauncher -ClientRoot $clientRootPath -DelegateLauncher $clientLauncher -Project $clientBridge
    $clientBridgeConfig=Join-Path $clientBridge 'runtime/config'
    [IO.Directory]::CreateDirectory($clientBridgeConfig) | Out-Null
    $clientInstance=@{
        server=@{channelListen='127.0.0.1:7001';advertiseIp='127.0.0.1'};
        protocol=@{showBootstrapChannel=$true;gameOuterToken='de509f65e9ccaae621cb7278fc2b8e6c';gameUpperHeader='server16';gameUpperBodyCodec='plaintext';gameUpperClientBodyCodec='plaintext'};
        client=@{directory=$clientRootPath;initialGamePort=0;localGmCommands=$clientLocalGmCommands;nativePartyNotices=$true}
    }
    [IO.File]::WriteAllText((Join-Path $clientBridgeConfig 'instance.json'),($clientInstance | ConvertTo-Json -Depth 5),[Text.UTF8Encoding]::new($false))
    if($CheckOnly -or $PrepareOnly){
        @{Outcome=$(if($CheckOnly){'ClientFilesChecked'}else{'ClientBridgePreparedOnly'});ServerFilesRead=$false;ServerStarted=$false;ClientStarted=$false;ClientUI='NOT_OBSERVED'} | ConvertTo-Json -Compress
        exit 0
    }
    $clientLogDirectory=Join-Path $clientBridge 'runtime/logs'
    [IO.Directory]::CreateDirectory($clientLogDirectory)|Out-Null
    $clientLog=Join-Path $clientLogDirectory 'start-client.log'
    [IO.File]::WriteAllText($clientLog,'Client-only startup; no server controller is used.'+"`r`n",[Text.UTF8Encoding]::new($false))
    $clientSocket=[Net.Sockets.TcpClient]::new()
    try {
        $clientConnect=$clientSocket.ConnectAsync('127.0.0.1',7001)
        if(!$clientConnect.Wait(3000)){throw 'Server connection timed out. Start the server first.'}
        if(!$clientSocket.Connected){throw 'Server channel port is not listening. Start the server first.'}
    } finally {$clientSocket.Dispose()}
    $clientServerRoot=''
    if($clientConfig.PSObject.Properties['ServerRoot']){
        if($null -ne $clientConfig.ServerRoot -and $clientConfig.ServerRoot -isnot [string]){throw 'ServerRoot must be a path string.'}
        $clientServerRoot=[string]$clientConfig.ServerRoot
    }
    $clientServerReady=Get-ClientNativeServerReady -ServerRoot $clientServerRoot
    $clientInstance.client.nativePartyServerReadyFile=$clientServerReady.Path
    [IO.File]::WriteAllText((Join-Path $clientBridgeConfig 'instance.json'),($clientInstance | ConvertTo-Json -Depth 5),[Text.UTF8Encoding]::new($false))
    Write-Host 'Connecting to the independently running server at 127.0.0.1:7001/10019.'
    Write-Host 'The external client launcher requires administrator permission; canceling that dialog cancels client startup.'
    # This flag skips the old launcher server controller; the channel connection above is the client-side readiness check.
    $clientArguments=$clientResourceLauncher.Arguments
    $clientLaunchStarted=[DateTime]::UtcNow.Ticks
    $clientPrincipal=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if($clientPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){
        $clientProcess=Start-Process -FilePath $clientResourceLauncher.Path -ArgumentList $clientArguments -WorkingDirectory $clientRootPath -WindowStyle Hidden -PassThru
    }else{
        $clientProcess=Start-Process -FilePath $clientResourceLauncher.Path -ArgumentList $clientArguments -WorkingDirectory $clientRootPath -Verb RunAs -WindowStyle Hidden -PassThru
    }
    try {
        # Start-Process -Wait includes the delegate and the whole running game
        # tree. WaitForExit waits only for this bounded compatibility process.
        if(!$clientProcess.WaitForExit(210000)){throw ('Resource compatibility timed out; see '+(Join-Path $clientLogDirectory 'texture-path-latest.log'))}
        $clientExit=$clientProcess.ExitCode
        if($clientExit -ne 0){throw ('Resource compatibility failed; see '+(Join-Path $clientLogDirectory 'texture-path-latest.log'))}
    } finally {$clientProcess.Dispose()}
    if(![string]::IsNullOrWhiteSpace([string]$clientConfig.QuickTestDirectory)){
        try{
            . (Join-Path $PSScriptRoot 'QuickTest-Plugin.ps1')
            Invoke-QuickTestPlugin -PluginRoot ([string]$clientConfig.QuickTestDirectory) -ClientRoot $clientRootPath -ResourceLog (Join-Path $clientLogDirectory 'texture-path-latest.log') -StartedAfterUtcTicks $clientLaunchStarted
        }catch{
            $pluginError='QuickTest auto-load failed: '+$_.Exception.Message
            [IO.File]::AppendAllText($clientLog,$pluginError+"`r`n")
            Write-Warning $pluginError
            # Keep the successfully started game/server; report the optional plugin failure.
            exit 2
        }
    }
    exit $clientExit
}catch{
    $clientError=$_.Exception.Message
    if($clientLog){[IO.File]::AppendAllText($clientLog,$clientError+"`r`n")}
    [Console]::Error.WriteLine($clientError)
    exit 1
}
