[CmdletBinding()]
param([ValidateSet('Menu','Build','BuildRun','Test','Start','Stop','Status','Client','Capture','Network','Check','Resources','Publish','Docs','Config','Server','Diagnostics')][string]$Action='Menu')
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
$taskRoot=Split-Path -Parent $PSScriptRoot
$taskShell=Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
function Invoke-Choice([string]$Choice){
    if($Choice -in @('Start','BuildRun','Stop','Status')){
        & $taskShell -NoProfile -STA -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Local-Run.ps1') -Mode $Choice | Out-Host
        return $LASTEXITCODE
    }
    if($Choice -eq 'Docs'){Write-Host (Join-Path $taskRoot '开始使用.md');Write-Host (Join-Path $taskRoot 'README.md');return 0}
    if($Choice -eq 'Diagnostics'){& $taskShell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Configure-CrashDumps.ps1') -Mode Status | Out-Host;Write-Host (Join-Path $taskRoot 'Docs/Diagnostics.md');return $LASTEXITCODE}
    if($Choice -eq 'Capture'){& (Join-Path $PSScriptRoot 'Commands/CAPTURE.bat') -Mode Snapshot | Out-Host;return $LASTEXITCODE}
    $commands=@{Build='BUILD.bat';Test='TEST.bat';Client='LAUNCH_CLIENT.bat';Capture='CAPTURE.bat';Network='CAPTURE_NETWORK.bat';Check='CHECK.bat';Resources='CHECK_RESOURCES.bat';Publish='PUBLISH.bat';Config='INIT_CONFIG.bat';Server='START_SERVER.bat'}
    & (Join-Path $PSScriptRoot ('Commands/'+$commands[$Choice])) | Out-Host
    return $LASTEXITCODE
}
try{
    if($Action -ne 'Menu'){exit (Invoke-Choice $Action)}
    $choices=@{'1'='Start';'2'='BuildRun';'3'='Stop';'4'='Status';'5'='Build';'6'='Test';'7'='Resources';'8'='Config';'9'='Capture';'10'='Network';'11'='Publish';'12'='Docs';'13'='Check';'14'='Server';'15'='Client';'16'='Diagnostics'}
    while($true){
        Write-Host "`n1 一键启动  2 编译并启动（不测试）  3 一键关闭  4 运行状态"
        Write-Host '5 仅编译  6 手动基本测试  7 资源检查  8 创建本地配置'
        Write-Host '9 日志快照  10 网络抓包  11 发布  12 使用文档'
        Write-Host '13 源码检查  14 单独前台服务端  15 单独客户端  16 崩溃收集状态  0 退出'
        $choice=Read-Host '选择'
        if($choice -eq '0'){exit 0}
        if(!$choices.ContainsKey($choice)){Write-Host '请选择列表中的编号';continue}
        $result=Invoke-Choice $choices[$choice];Write-Host ('退出码='+$result)
        [void](Read-Host '按回车返回菜单')
    }
}catch{[Console]::Error.WriteLine($_.Exception.Message);exit 1}
