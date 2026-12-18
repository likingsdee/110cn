[CmdletBinding()]
param(
    [string]$Root = '',
    [string]$ClientDirectory = '',
    [switch]$SelectClient,
    [switch]$CheckOnly,
    [switch]$NonInteractive,
    [switch]$Library,
    [string]$WatchRunId = '',
    [string]$ProgressFile = '',
    [ValidateRange(5,900)][int]$ReadyTimeoutSeconds = 900
)
$ErrorActionPreference = 'Stop'
if (!$Root) { $Root = $PSScriptRoot }
$script:releaseEntryPath = $PSCommandPath
$script:releaseStage='准备启动'
$script:releasePercent=0
$script:releaseStartupTimer=$null

function Set-ReleaseProgress([int]$Percent,[string]$Stage,[string]$Detail='',[string]$State='Running') {
    $script:releasePercent=$Percent;$script:releaseStage=$Stage
    if(!$ProgressFile){return}
    $elapsed=$null
    if($script:releaseStartupTimer){$elapsed=[Math]::Round($script:releaseStartupTimer.Elapsed.TotalSeconds,2)}
    try { Save-ReleaseJson $ProgressFile @{Schema=1;Percent=$Percent;Stage=$Stage;Detail=$Detail;State=$State;BuildReused=$true;StartupSeconds=$elapsed} }
    catch { Write-Warning ('进度写入失败：'+$_.Exception.Message) }
}

function Open-ReleaseStartLease([string]$PackageRoot) {
    # Delete through the owning handle, without an unlock/delete race with the next launch.
    return [IO.FileStream]::new((Join-Path $PackageRoot 'runtime/game-start.lock'),
        [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None,
        1, [IO.FileOptions]::DeleteOnClose)
}

function Read-ReleaseJson([string]$Path) {
    if (![IO.File]::Exists($Path)) { return $null }
    $stream=[IO.FileStream]::new($Path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
    $reader=[IO.StreamReader]::new($stream)
    try { return ($reader.ReadToEnd() | ConvertFrom-Json) } finally { $reader.Dispose() }
}
function Save-ReleaseJson([string]$Path, $Value) {
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path)) | Out-Null
    $temporary = $Path + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.File]::WriteAllText($temporary, ($Value | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false))
        $deadline=[DateTime]::UtcNow.AddSeconds(2)
        do {
            try {
                if ([IO.File]::Exists($Path)) { [IO.File]::Replace($temporary, $Path, [NullString]::Value) }
                else { [IO.File]::Move($temporary, $Path) }
                return
            } catch {
                $cause=$_.Exception
                while($cause.InnerException){$cause=$cause.InnerException}
                $code=$cause.HResult -band 0xffff
                # Readers without FILE_SHARE_DELETE can transiently block ReplaceFile.
                # Only these errors guarantee the original names remain intact.
                if($cause -isnot [IO.IOException] -or $code -notin @(32,33,1175) -or
                    [DateTime]::UtcNow -ge $deadline){
                    throw [IO.IOException]::new(('无法原子保存启动记录：'+$Path+'；Windows错误='+$code+'；'+$cause.Message),$cause)
                }
                Start-Sleep -Milliseconds 50
            }
        } while($true)
    } finally { if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) } }
}
function Test-ReleasePath([string]$Left, [string]$Right) {
    if (!$Left -or !$Right) { return $false }
    return [string]::Equals([IO.Path]::GetFullPath($Left).TrimEnd('\','/'), [IO.Path]::GetFullPath($Right).TrimEnd('\','/'), [StringComparison]::OrdinalIgnoreCase)
}
function Quote-ReleaseArgument([string]$Value) {
    if ($Value.Contains('"')) { throw '路径中不能包含双引号。' }
    return '"' + ($Value -replace '(\\+)$','$1$1') + '"'
}
function Test-ReleaseClient([string]$Directory) {
    if (!$Directory -or ![IO.Path]::IsPathRooted($Directory)) { return $false }
    foreach ($name in @('DNF.exe','DNFBase.dll','TenProxy.dll','Script.pvf','sk.dat','dstr.dat','D3DX9_43.dll','fmodex64.dll')) {
        if (![IO.File]::Exists((Join-Path $Directory $name))) { return $false }
    }
    foreach ($name in @('ImagePacks2','Music','SoundPacks')) {
        if (![IO.Directory]::Exists((Join-Path $Directory $name))) { return $false }
    }
    return $true
}
function Select-ReleaseClient {
    Add-Type -AssemblyName System.Windows.Forms
    $dialog = New-Object Windows.Forms.FolderBrowserDialog
    $dialog.Description = '请选择完整客户端目录（包含 DNF.exe、Script.pvf 和 ImagePacks2）'
    $dialog.ShowNewFolderButton = $false
    try {
        if ($dialog.ShowDialog() -ne [Windows.Forms.DialogResult]::OK) { throw '已取消选择；未启动服务端或客户端。' }
        return $dialog.SelectedPath
    } finally { $dialog.Dispose() }
}
function Resolve-ReleaseClient([string]$Config, [string]$Explicit, [bool]$Select, [bool]$Quiet) {
    if ($Explicit) {
        $selected = [IO.Path]::GetFullPath($Explicit)
        if (!(Test-ReleaseClient $selected)) { throw '指定目录不是完整客户端目录。' }
        return $selected
    }
    $saved = Read-ReleaseJson $Config
    if (!$Select -and $saved -and (Test-ReleaseClient ([string]$saved.ClientDirectory))) { return [string]$saved.ClientDirectory }
    if ($Quiet) { throw '尚未选择有效客户端目录；请双击一键启动，或传入 -ClientDirectory。' }
    while ($true) {
        $selected = Select-ReleaseClient
        if (Test-ReleaseClient $selected) { return [IO.Path]::GetFullPath($selected) }
        [Windows.Forms.MessageBox]::Show('所选目录缺少客户端或资源文件，请选择包含 DNF.exe 的完整客户端目录。','客户端目录无效') | Out-Null
    }
}
function Assert-ReleaseClientIdle([string]$Client) {
    foreach ($record in @(Get-CimInstance Win32_Process -Filter "Name='DNF.exe'")) {
        $live = Get-Process -Id $record.ProcessId -ErrorAction SilentlyContinue
        if (!$live) { continue }
        try {
            if ($live.HasExited) { continue }
            $livePath = $live.MainModule.FileName
            if (!$livePath) { throw '无法核对正在运行的 DNF.exe 路径，请先退出游戏后重试。' }
            if (Test-ReleasePath $livePath (Join-Path $Client 'DNF.exe')) { throw '旧客户端仍在运行，停止本次启动。' }
        } finally { $live.Dispose() }
    }
}
function Stop-ReleaseClient([string]$Client) {
    $boundary = [IO.Path]::GetFullPath($Client).TrimEnd('\','/') + '\'
    foreach ($record in @(Get-CimInstance Win32_Process | Sort-Object @{Expression={if($_.Name -eq 'DNF.exe'){1}else{0}}})) {
        if ($record.Name -notin @('DNF.exe','GameLoader.exe','TP3Helper.exe','Noop.exe','DNF100Launcher.exe','DNF100ResourceLauncher.exe')) { continue }
        if (!$record.ExecutablePath) { continue }
        $belongs = $record.ExecutablePath.StartsWith($boundary,[StringComparison]::OrdinalIgnoreCase)
        if (!$belongs -and $record.Name -in @('DNF100Launcher.exe','DNF100ResourceLauncher.exe')) {
            $clientMatch = [regex]::Match([string]$record.CommandLine,'(?:^|\s)--client-dir\s+(?:"([^"]+)"|(\S+))')
            if ($clientMatch.Success) {
                $argumentClient = $clientMatch.Groups[1].Value
                if (!$argumentClient) { $argumentClient = $clientMatch.Groups[2].Value }
                $belongs = Test-ReleasePath $argumentClient $Client
            }
        }
        if (!$belongs) { continue }
        $process = Get-Process -Id $record.ProcessId -ErrorAction SilentlyContinue
        if (!$process) { continue }
        try {
            $null = $process.Handle
            if ($process.HasExited -or !(Test-ReleasePath $process.MainModule.FileName $record.ExecutablePath) -or
                [Math]::Abs($process.StartTime.ToUniversalTime().Ticks - $record.CreationDate.ToUniversalTime().Ticks) -gt 10) { throw '客户端进程身份发生变化，停止本次启动。' }
            Write-Host ('正在关闭所选客户端的旧进程：' + $record.ExecutablePath + '，PID=' + $process.Id)
            if (!$process.CloseMainWindow() -or !$process.WaitForExit(5000)) { $process.Kill() }
            if (!$process.WaitForExit(10000)) { throw '旧客户端未退出，停止本次启动。' }
        } finally { $process.Dispose() }
    }
    Assert-ReleaseClientIdle $Client
}
function Get-ReleasePortOwners([int[]]$Ports = @(7001,10019)) {
    # The release server binds IPv4 loopback. An IPv6-only :: listener can
    # coexist on the same port and must never be treated as an owned conflict.
    # After these IPv4 owners drain, Assert-ReleasePortsAvailable performs the
    # authoritative IPv4 bind check; a real dual-stack conflict is still refused.
    @(Get-NetTCPConnection -State Listen -ErrorAction Stop | Where-Object {
        $_.LocalPort -in $Ports -and $_.LocalAddress -in @('127.0.0.1','0.0.0.0')
    })
}
function Stop-ReleaseBlockingServers {
    foreach ($ownerId in @(Get-ReleasePortOwners | Select-Object -ExpandProperty OwningProcess -Unique)) {
        $record = Get-CimInstance Win32_Process -Filter ('ProcessId=' + $ownerId)
        if (!$record) { continue }
        $rootMatch = [regex]::Match([string]$record.CommandLine,'(?:^|\s)--root\s+(?:"([^"]+)"|(\S+))')
        if (!$record.ExecutablePath -or [IO.Path]::GetFileName($record.ExecutablePath) -notin @('Serve100.Host.exe','dotnet.exe') -or !$rootMatch.Success) {
            throw ('端口被无法确认归属的进程占用，未自动关闭：PID=' + $ownerId + '，程序=' + $record.ExecutablePath)
        }
        $serverRoot = $rootMatch.Groups[1].Value
        if (!$serverRoot) { $serverRoot = $rootMatch.Groups[2].Value }
        $ready = Read-ReleaseJson (Join-Path $serverRoot 'runtime/next-ready.json')
        $process = Get-Process -Id $ownerId -ErrorAction SilentlyContinue
        if (!$process) { continue }
        try {
            $null = $process.Handle
            if (!$ready -or $ready.ProcessId -ne $ownerId -or $ready.StartedUtcTicks -ne $process.StartTime.ToUniversalTime().Ticks -or
                !(Test-ReleasePath $process.MainModule.FileName $record.ExecutablePath) -or
                [IO.Path]::GetFileName([string]$ready.HostPath) -ne 'Serve100.Host.dll' -or
                !(Test-Path -LiteralPath $ready.HostPath -PathType Leaf) -or
                (Get-FileHash -LiteralPath $ready.HostPath -Algorithm SHA256).Hash -ne $ready.HostSha256) { throw '端口占用服务端的就绪身份无法核对，未自动关闭。' }
            $isDotnet = [IO.Path]::GetFileName($record.ExecutablePath) -eq 'dotnet.exe'
            if ($isDotnet) {
                if ($record.CommandLine.IndexOf((Quote-ReleaseArgument $ready.HostPath),[StringComparison]::OrdinalIgnoreCase) -lt 0) { throw '端口占用服务端 DLL 参数不匹配。' }
            } elseif (!(Test-ReleasePath $record.ExecutablePath ([IO.Path]::ChangeExtension($ready.HostPath,'.exe')))) { throw '端口占用服务端 EXE 路径不匹配。' }
            Write-Host ('正在正常关闭占用端口的旧服务端：' + $serverRoot + '，PID=' + $ownerId)
            if ($isDotnet) { & $record.ExecutablePath $ready.HostPath --root $serverRoot --request-stop }
            else { & $record.ExecutablePath --root $serverRoot --request-stop }
            if ($LASTEXITCODE -ne 0 -or !$process.WaitForExit(30000)) { throw '旧服务端未完成保存和关闭，停止本次启动。' }
        } finally { $process.Dispose() }
    }
}
function Get-ReleaseServer($Receipt, [string]$PackageRoot) {
    if (!$Receipt -or !(Test-ReleasePath ([string]$Receipt.HostPath) (Join-Path $PackageRoot 'Serve100.Host.dll'))) { return $null }
    $process = Get-Process -Id ([int]$Receipt.ProcessId) -ErrorAction SilentlyContinue
    if (!$process) { return $null }
    try {
        if ($process.HasExited -or $process.StartTime.ToUniversalTime().Ticks -ne [long]$Receipt.StartedUtcTicks -or
            !(Test-ReleasePath $process.MainModule.FileName (Join-Path $PackageRoot 'Serve100.Host.exe'))) { $process.Dispose(); return $null }
        $record = Get-CimInstance Win32_Process -Filter ('ProcessId=' + $process.Id)
        # Exact executable, creation time and quoted root must all belong to this package.
        $rootArgument = '--root ' + (Quote-ReleaseArgument $PackageRoot)
        if (!$record -or ([string]$record.CommandLine).IndexOf($rootArgument, [StringComparison]::OrdinalIgnoreCase) -lt 0) {
            $process.Dispose(); return $null
        }
        return $process
    } catch { $process.Dispose(); throw }
}
function Stop-ReleaseServer([string]$PackageRoot, $Receipt) {
    $process = Get-ReleaseServer $Receipt $PackageRoot
    if (!$process) { return }
    try {
        & (Join-Path $PackageRoot 'Serve100.Host.exe') --root $PackageRoot --request-stop
        if ($LASTEXITCODE -ne 0) { throw '请求旧服务端正常关闭失败。' }
        if (!$process.WaitForExit(30000)) { throw '旧服务端尚未完成保存和关闭；停止本次启动，请查看 runtime/logs。' }
    } finally { $process.Dispose() }
}
function Assert-ReleasePortsAvailable([int[]]$Ports = @(7001,10019)) {
    $probes = [Collections.Generic.List[IDisposable]]::new()
    try {
        foreach ($port in $Ports) {
            $probe = [Net.Sockets.Socket]::new([Net.Sockets.AddressFamily]::InterNetwork,[Net.Sockets.SocketType]::Stream,[Net.Sockets.ProtocolType]::Tcp)
            $probes.Add($probe)
            $probe.ExclusiveAddressUse = $true
            try { $probe.Bind([Net.IPEndPoint]::new([Net.IPAddress]::Loopback,$port)) }
            catch {
                $detail = ''
                try {
                    $owners = @(Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction Stop | Where-Object { $_.LocalAddress -in @('127.0.0.1','0.0.0.0','::') })
                    foreach ($ownerId in @($owners.OwningProcess | Sort-Object -Unique)) {
                        $owner = Get-CimInstance Win32_Process -Filter ('ProcessId=' + $ownerId)
                        $detail += (' PID=' + $ownerId + '，程序=' + $owner.ExecutablePath + '；')
                    }
                } catch { } # Ownership details are optional; binding failure still prevents startup.
                throw ('无法使用服务端端口 127.0.0.1:' + $port + '，可能已被旧服务端占用。' + $detail + '请先在占用程序所属目录运行 stop-server.bat（仓库版运行一键关闭.bat），再重试；不会自动关闭其他目录的进程。')
            }
        }
    } finally { foreach ($probe in $probes) { $probe.Dispose() } }
}
function Invoke-ReleaseExitWatch([string]$PackageRoot, [string]$ExpectedRunId) {
    $sessionPath = Join-Path $PackageRoot 'runtime/game-session.json'
    $session = Read-ReleaseJson $sessionPath
    if (!$session -or $session.Server.RunId -ne $ExpectedRunId) { throw '退出监视的会话身份已失效。' }
    $server = $null; $game = $null; $lease = $null
    try {
        $server = Get-ReleaseServer $session.Server $PackageRoot
        if (!$server) { throw '退出监视无法核对本次服务端。' }
        $null = $server.Handle
        $game = Get-Process -Id ([int]$session.Game.ProcessId) -ErrorAction SilentlyContinue
        if ($game) {
            $null = $game.Handle
            if (!$game.HasExited -and ($game.StartTime.ToUniversalTime().ToFileTimeUtc() -ne [long]$session.Game.CreatedFileTime -or
                !(Test-ReleasePath $game.MainModule.FileName ([string]$session.Game.Path)))) {
                throw '退出监视的游戏进程身份不匹配。'
            }
        }
        $session.State = 'Watching'
        $session | Add-Member -NotePropertyName WatcherProcessId -NotePropertyValue $PID
        $session | Add-Member -NotePropertyName WatcherStartedUtcTicks -NotePropertyValue ([Diagnostics.Process]::GetCurrentProcess().StartTime.ToUniversalTime().Ticks)
        Save-ReleaseJson $sessionPath $session
        while (!$server.HasExited -and $game -and !$game.WaitForExit(500)) { }
        if($game -and $game.HasExited){
            $session | Add-Member -NotePropertyName GameExit -NotePropertyValue @{
                ExitCode=$game.ExitCode;Hex=$game.ExitCode.ToString('X8');ObservedUtc=[DateTime]::UtcNow.ToString('o')
            } -Force
        }
        if ($server.HasExited) { return }
        # Serialize stop requests with replacement starts: an old watcher must never stop a new run.
        while (!$server.HasExited -and !$lease) {
            try { $lease = Open-ReleaseStartLease $PackageRoot }
            catch [IO.IOException] { Start-Sleep -Milliseconds 200 }
        }
        if ($server.HasExited) { return }
        $ready = Read-ReleaseJson (Join-Path $PackageRoot 'runtime/next-ready.json')
        if (!$ready -or $ready.RunId -ne $ExpectedRunId -or $ready.ProcessId -ne $session.Server.ProcessId -or
            $ready.StartedUtcTicks -ne $session.Server.StartedUtcTicks) { return }
        Stop-ReleaseServer $PackageRoot $session.Server
        $session.State = 'Stopped'
        Save-ReleaseJson $sessionPath $session
    } catch {
        $current = Read-ReleaseJson $sessionPath
        if ($current -and $current.Server.RunId -eq $ExpectedRunId) {
            $session.State = 'Failed'
            $session | Add-Member -NotePropertyName Error -NotePropertyValue $_.Exception.Message -Force
            Save-ReleaseJson $sessionPath $session
        }
        throw
    } finally {
        if ($lease) { $lease.Dispose() }
        if ($game) { $game.Dispose() }
        if ($server) { $server.Dispose() }
    }
}
function Start-ReleaseExitWatch([string]$PackageRoot, $Ready, $Game) {
    $sessionPath = Join-Path $PackageRoot 'runtime/game-session.json'
    Save-ReleaseJson $sessionPath @{Schema=1;State='Starting';Server=$Ready;Game=$Game}
    $shell = Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
    $line = '-NoProfile -ExecutionPolicy Bypass -File ' + (Quote-ReleaseArgument $script:releaseEntryPath) +
        ' -Root ' + (Quote-ReleaseArgument $PackageRoot) + ' -WatchRunId ' + (Quote-ReleaseArgument $Ready.RunId)
    $watcher = Start-Process -FilePath $shell -ArgumentList $line -WindowStyle Hidden -PassThru
    try {
        $null = $watcher.Handle
        $deadline = [DateTime]::UtcNow.AddSeconds(15)
        $readError = $null
        do {
            $session = $null
            try { $session = Read-ReleaseJson $sessionPath; $readError = $null }
            catch {
                $cause=$_.Exception
                while($cause.InnerException){$cause=$cause.InnerException}
                if($cause -isnot [IO.IOException] -and $cause -isnot [ArgumentException]){throw}
                $readError=$cause # An overlapping atomic update is retried only within this deadline.
            }
            if ($session -and $session.Server.RunId -eq $Ready.RunId -and $session.State -eq 'Watching' -and !$watcher.HasExited) { return }
            if ($watcher.HasExited) {
                if($readError){throw [IO.IOException]::new(('游戏退出监视启动失败，无法读取记录：'+$sessionPath),$readError)}
                throw ('游戏退出监视启动失败，请查看 '+$sessionPath+'；可用 stop-server.bat 停服。')
            }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $deadline)
        if($readError){throw [IO.IOException]::new(('读取游戏退出监视记录持续失败：'+$sessionPath),$readError)}
        throw ('游戏退出监视启动超时，请查看 '+$sessionPath+'；可用 stop-server.bat 停服。')
    } catch {
        # Retained handle identifies only the helper created by this call.
        if (!$watcher.HasExited) { $watcher.Kill(); [void]$watcher.WaitForExit(5000) }
        throw
    } finally { $watcher.Dispose() }
}
function Wait-ReleaseReady([string]$PackageRoot, $Process, [string]$RunId, [int]$Seconds) {
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    $startupLogs = Join-Path $PackageRoot ('runtime/logs/startup/' + $RunId)
    $hostHash = (Get-FileHash -LiteralPath (Join-Path $PackageRoot 'Serve100.Host.dll') -Algorithm SHA256).Hash
    do {
        if ($Process.HasExited) { throw ('服务端启动失败，退出码：' + $Process.ExitCode + '；启动日志目录：' + $startupLogs) }
        $ready = $null
        try { $ready = Read-ReleaseJson (Join-Path $PackageRoot 'runtime/next-ready.json') } catch { } # Writer may still be completing the receipt.
        if ($ready -and $ready.RunId -eq $RunId -and $ready.ProcessId -eq $Process.Id -and
            $ready.StartedUtcTicks -eq $Process.StartTime.ToUniversalTime().Ticks -and
            (Test-ReleasePath $ready.HostPath (Join-Path $PackageRoot 'Serve100.Host.dll')) -and
            $ready.HostSha256 -eq $hostHash -and $ready.LocalEntry -and $ready.ChannelPort -eq 7001 -and $ready.GamePort -eq 10019) {
            if ($ready.NativePartyNotices -isnot [bool] -or !$ready.NativePartyNotices) {
                throw '当前服务端未启用原生队伍通知；无法为配套启动器准备桥接配置。'
            }
            return $ready
        }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    throw ('等待当前服务端就绪超时；未启动客户端。启动日志目录：' + $startupLogs)
}
function Invoke-ReleaseStart {
    $packageRoot = [IO.Path]::GetFullPath($Root).TrimEnd('\','/')
    $runtime = Join-Path $packageRoot 'runtime'
    [IO.Directory]::CreateDirectory($runtime) | Out-Null
    $lease = $null
    $server = $null
    try {
        Set-ReleaseProgress 5 '检查发布包及客户端' '使用已编译的 Release，无需重新编译。'
        try { $lease = Open-ReleaseStartLease $packageRoot }
        catch { throw '本发布包的启动操作正在进行，请勿重复点击。' }
        $clientConfig = Join-Path $packageRoot 'config/client.local.json'
        $client = Resolve-ReleaseClient $clientConfig $ClientDirectory $SelectClient.IsPresent $NonInteractive.IsPresent
        $launcher = Join-Path $packageRoot 'ClientTools/Launcher/DNF100Launcher.exe'
        $resource = Join-Path $packageRoot 'ClientTools/ResourceCompatibility/DNF100ResourceLauncher.exe'
        $pluginScript = Join-Path $packageRoot 'ClientTools/QuickTest-Plugin.ps1'
        $pluginRoot = Join-Path $packageRoot 'Plugins/QuickTest100'
        foreach ($file in @($launcher,$resource,$pluginScript,(Join-Path $packageRoot 'Serve100.Host.exe'))) {
            if (![IO.File]::Exists($file)) { throw ('发布包不完整，缺少：' + $file) }
        }
        $plugin = $null
        if ([IO.File]::Exists((Join-Path $pluginRoot 'current.json'))) {
            . $pluginScript
            $plugin = Get-QuickTestPackage $pluginRoot
        }
        $bridge = Join-Path $runtime 'client-launch'
        Save-ReleaseJson (Join-Path $bridge 'runtime/config/instance.json') @{
            server=@{channelListen='127.0.0.1:7001';advertiseIp='127.0.0.1'}
            protocol=@{showBootstrapChannel=$true;gameOuterToken='de509f65e9ccaae621cb7278fc2b8e6c';gameUpperHeader='server16';gameUpperBodyCodec='plaintext';gameUpperClientBodyCodec='plaintext'}
            client=@{directory=$client;initialGamePort=0;localGmCommands=$false;nativePartyNotices=$false}
        }
        $arguments = @('--client-dir',$client,'--delegate-launcher',$launcher,'--project',$bridge,'--server-verified')
        Set-ReleaseProgress 15 '校验客户端资源' '正在检查客户端与配套启动工具。'
        & $resource @arguments --check-only
        if ($LASTEXITCODE -ne 0) { throw '客户端兼容检查失败；未保存新目录、未启动服务端，请查看 runtime/client-launch/runtime/logs。' }
        if ($plugin) {
            & $plugin.Loader --verify-only --dll $plugin.Dll --client-dir $client
            if ($LASTEXITCODE -ne 0) { throw '测试插件静态检查失败；未启动游戏或服务端。' }
        }
        # Commit the selection only after the paired tools and matching client pass validation.
        Save-ReleaseJson $clientConfig @{Schema=1;ClientDirectory=$client}
        if ($CheckOnly) { Set-ReleaseProgress 100 '客户端检查完成' '' 'Complete'; Write-Host '检查通过，客户端目录已保存；未启动游戏或服务端。'; return }
        Set-ReleaseProgress 30 '关闭旧会话并检查端口' '等待已确认归属的旧服务端保存退出。'
        Stop-ReleaseClient $client
        $local = Join-Path $packageRoot 'config/local.json'
        if (![IO.File]::Exists($local)) { [IO.File]::Copy((Join-Path $packageRoot 'config/local.example.json'), $local, $false) }
        Stop-ReleaseServer $packageRoot (Read-ReleaseJson (Join-Path $runtime 'next-ready.json'))
        Stop-ReleaseBlockingServers
        Assert-ReleasePortsAvailable
        $runId = [guid]::NewGuid().ToString('N')
        $startupLogs = Join-Path $runtime ('logs/startup/' + $runId)
        [IO.Directory]::CreateDirectory($startupLogs) | Out-Null
        Write-Host ('正在启动服务端，请稍候……启动日志目录：' + $startupLogs)
        $script:releaseStartupTimer=[Diagnostics.Stopwatch]::StartNew()
        $cachePresent=[IO.File]::Exists((Join-Path $runtime 'cache/pvf-prepared-v1.bin'))
        Set-ReleaseProgress 50 '初始化服务端资源' $(if($cachePresent){'正在校验并加载 PVF 缓存；百分比表示启动阶段。'}else{'本发布目录首次启动，需要构建 PVF 缓存，可能需要一两分钟；后续启动会复用。'})
        # Windows PowerShell Start-Process passes file handles to the child;
        # output continues to the files after this short-lived launcher exits.
        $server = Start-Process -FilePath (Join-Path $packageRoot 'Serve100.Host.exe') -ArgumentList ('--root ' + (Quote-ReleaseArgument $packageRoot) + ' --run-id ' + $runId + ' --bounded-console') -WorkingDirectory $packageRoot -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $startupLogs 'server.stdout.log') -RedirectStandardError (Join-Path $startupLogs 'server.stderr.log')
        try { $ready = Wait-ReleaseReady $packageRoot $server $runId $ReadyTimeoutSeconds; $script:releaseStartupTimer.Stop() }
        catch {
            $original = $_
            try {
                # A failed Host may already be gone before StartTime can be read.
                # Cleanup must never replace the original startup error or logs.
                if (!$server.HasExited) {
                    $owned = @{HostPath=(Join-Path $packageRoot 'Serve100.Host.dll');ProcessId=$server.Id;StartedUtcTicks=$server.StartTime.ToUniversalTime().Ticks}
                    Stop-ReleaseServer $packageRoot $owned
                }
            } catch { Write-Warning $_.Exception.Message }
            throw $original
        }
        $bridgeConfig = Read-ReleaseJson (Join-Path $bridge 'runtime/config/instance.json')
        $bridgeConfig.client.localGmCommands = ($ready.LocalGmCommands -eq $true)
        $bridgeConfig.client.nativePartyNotices = $ready.NativePartyNotices
        $bridgeConfig.client | Add-Member -NotePropertyName nativeTownProfile140 -NotePropertyValue ($ready.PSObject.Properties.Name -contains 'NativeTownProfile140' -and $ready.NativeTownProfile140 -eq $true) -Force
        Save-ReleaseJson (Join-Path $bridge 'runtime/config/instance.json') $bridgeConfig
        Write-Host '服务端已就绪，正在启动游戏；如出现管理员权限提示，请允许。'
        Set-ReleaseProgress 85 '服务端已就绪，启动游戏' '正在等待客户端兼容检查完成。'
        $start = @{FilePath=$resource;ArgumentList=(($arguments | ForEach-Object { Quote-ReleaseArgument $_ }) -join ' ');WorkingDirectory=$client;WindowStyle='Hidden';PassThru=$true}
        $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
        if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { $start.Verb = 'RunAs' }
        $clientStarted = [DateTime]::UtcNow.Ticks
        $clientProcess = Start-Process @start
        try {
            $null = $clientProcess.Handle
            # Wait only for the bounded compatibility helper, not its running game descendants.
            if (!$clientProcess.WaitForExit(210000)) {
                # This is the retained handle returned by Start-Process, never a name-based kill.
                $clientProcess.Kill()
                $clientProcess.WaitForExit()
                throw '客户端兼容程序超时，已停止该启动程序；服务端保留运行，请退出可能已打开的游戏后重试。'
            }
            if ($clientProcess.ExitCode -ne 0) { throw '客户端启动失败；服务端保留运行，请查看 runtime/client-launch/runtime/logs。' }
        } finally { $clientProcess.Dispose() }
        $resourceLog = Join-Path $bridge 'runtime/logs/texture-path-latest.log'
        $game = Get-QuickTestLaunchRecords $client $resourceLog $clientStarted
        Set-ReleaseProgress 95 '完成游戏启动交接' '正在建立退出监视并加载插件。'
        Start-ReleaseExitWatch $packageRoot $ready $game
        if ($plugin) { Invoke-QuickTestPlugin -PluginRoot $pluginRoot -ClientRoot $client -ResourceLog $resourceLog -StartedAfterUtcTicks $clientStarted }
        Write-Host '启动完成。退出游戏后将自动保存并关闭本次服务端。'
        Set-ReleaseProgress 100 '游戏启动完成' '' 'Complete'
    } finally {
        if ($server) { $server.Dispose() }
        if ($lease) { $lease.Dispose() }
    }
}
if (!$Library) {
    try {
        if ($WatchRunId) { Invoke-ReleaseExitWatch ([IO.Path]::GetFullPath($Root).TrimEnd('\','/')) $WatchRunId }
        else { Invoke-ReleaseStart }
        exit 0
    }
    catch { Set-ReleaseProgress $script:releasePercent $script:releaseStage $_.Exception.Message 'Failed'; [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
}
