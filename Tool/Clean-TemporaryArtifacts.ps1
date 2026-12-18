[CmdletBinding()]
param(
    [string]$Root='',
    [ValidateSet('Preview','Clean')][string]$Mode='Preview',
    [ValidateRange(0,876000)][double]$MinAgeHours=1,
    [ValidateRange(2,100)][int]$KeepRecent=3,
    [switch]$Interactive,
    [switch]$DefineOnly
)
$ErrorActionPreference='Stop'

# .NET Framework/Windows PowerShell 5.1: query allocated size rather than
# promising that the logical length of a compressed fixture is reclaimable.
if(!('TemporaryArtifactNative' -as [type])){
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
public static class TemporaryArtifactNative {
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern uint GetCompressedFileSizeW(string path, out uint high);
    [DllImport("kernel32.dll")] static extern void SetLastError(uint code);
    public static long AllocatedBytes(string path) {
        SetLastError(0); uint high; uint low=GetCompressedFileSizeW(path,out high);
        int error=Marshal.GetLastWin32Error();
        if(low==uint.MaxValue && error!=0) throw new Win32Exception(error,path);
        return checked((long)(((ulong)high<<32)|low));
    }
    // A bounded buffer, but the ENTIRE payload is verified before deletion.
    // Matching only a filename/header is insufficient if a file was changed.
    public static bool HasZeroTail(string path) {
        using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)) {
            input.Position=2048; byte[] buffer=new byte[1024*1024]; int count;
            while((count=input.Read(buffer,0,buffer.Length))>0)
                for(int i=0;i<count;i++) if(buffer[i]!=0) return false;
            return input.Length==536870912L;
        }
    }
}
'@
}

function Get-CleanupPath([string]$Path){return [IO.Path]::GetFullPath($Path).TrimEnd('\','/')}
function Test-CleanupInside([string]$Path,[string]$Parent){
    return (Get-CleanupPath $Path).StartsWith((Get-CleanupPath $Parent)+'\',[StringComparison]::OrdinalIgnoreCase)
}
function Assert-CleanupPath([string]$Path,[string]$RepositoryRoot){
    $full=Get-CleanupPath $Path
    if(!(Test-CleanupInside $full $RepositoryRoot)){throw ('清理路径不在主仓库内：'+$full)}
    # Check ancestors as well as the leaf; never recurse through junctions.
    for($part=$full;$part;$part=[IO.Path]::GetDirectoryName($part)){
        if((Test-Path -LiteralPath $part) -and ((Get-Item -LiteralPath $part -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){
            throw ('清理拒绝重解析点：'+$part)
        }
    }
    return $full
}
function Read-CleanupJson([string]$Path,[string]$RepositoryRoot){
    if(!(Test-Path -LiteralPath $Path -PathType Leaf)){return $null}
    [void](Assert-CleanupPath $Path $RepositoryRoot)
    return [IO.File]::ReadAllText($Path,[Text.Encoding]::UTF8)|ConvertFrom-Json
}
function Test-CleanupPreserved([string]$Path,[switch]$ContainsProtected){
    foreach($protected in $script:cleanupPreserve){
        if([string]::Equals($Path,$protected,[StringComparison]::OrdinalIgnoreCase) -or
            (Test-CleanupInside $Path $protected) -or ($ContainsProtected -and (Test-CleanupInside $protected $Path))){return $true}
    }
    return $false
}
function Test-CleanupGitTracked([string]$Path,[string]$IndexRoot){
    if(!(Test-Path -LiteralPath (Join-Path $IndexRoot '.git'))){return $false}
    $relative=$Path.Substring($IndexRoot.Length+1).Replace('\','/')
    # Only the existence of output matters: no decoding of quoted/non-ASCII
    # names, and no wildcard interpretation of a directory or filename.
    $matches=@(& git -C $IndexRoot ls-files -- (':(literal)'+$relative))
    if($LASTEXITCODE -ne 0){throw '无法核对 Git 索引，保留'}
    return $matches.Count -gt 0
}
function Get-CleanupTreeFiles([string]$Path,[string]$RepositoryRoot){
    [void](Assert-CleanupPath $Path $RepositoryRoot)
    $pending=[Collections.Generic.Stack[string]]::new();$pending.Push($Path)
    while($pending.Count){
        $current=$pending.Pop();$directory=[IO.DirectoryInfo]::new($current)
        if($directory.Attributes -band [IO.FileAttributes]::ReparsePoint){throw '缓存包含重解析点，保留'}
        foreach($child in $directory.EnumerateFileSystemInfos()){
            if($child.Attributes -band [IO.FileAttributes]::ReparsePoint){throw '缓存包含重解析点，保留'}
            if($child.Attributes -band [IO.FileAttributes]::Directory){$pending.Push($child.FullName)}else{$child}
        }
    }
}
function Test-CleanupFixture([string]$Path,[string]$RepositoryRoot){
    [void](Assert-CleanupPath $Path $RepositoryRoot)
    $info=Get-Item -LiteralPath $Path
    $run=$info.Directory
    if($info.Name -cne 'fixture-x64.dmp' -or $info.Length -ne 512MB -or
       $run.Name -cnotmatch '^[a-f0-9]{32}$' -or $run.Parent.Name -cne 'ClientDiagnosticsTests' -or
       $run.Parent.Parent.Name -cne 'Work'){return $false}
    $sourceRoot=$run.Parent.Parent.Parent.FullName
    # Work can contain independent Git worktrees. Check their own index too,
    # rather than treating every ignored main-repository Work file as disposable.
    if(Test-CleanupGitTracked $Path $sourceRoot){return $false}
    $resultPath=Join-Path $run.FullName 'result.json'
    $result=Read-CleanupJson $resultPath $RepositoryRoot
    if(!$result -or $result.Schema -ne 1 -or $result.State -cne 'Passed' -or $result.Failure -or
       $result.ActualDNF -cne 'NOT_RUN' -or $result.RealPVF -cne 'NOT_READ' -or $result.MachineWER -cne 'NOT_MODIFIED' -or
       !$result.Work -or !$result.Root -or
       ![string]::Equals((Get-CleanupPath $result.Work),$run.FullName,[StringComparison]::OrdinalIgnoreCase) -or
       ![string]::Equals((Get-CleanupPath $result.Root),$sourceRoot,[StringComparison]::OrdinalIgnoreCase) -or
       $info.LastWriteTimeUtc -gt (Get-Item -LiteralPath $resultPath).LastWriteTimeUtc){return $false}
    $input=[IO.File]::Open($Path,'Open','Read','Read');$algorithm=[Security.Cryptography.SHA256]::Create()
    try{
        $header=New-Object byte[] 2048
        if($input.Read($header,0,2048) -ne 2048){return $false}
        $hash=[BitConverter]::ToString($algorithm.ComputeHash($header)).Replace('-','')
        if($hash -cne 'D3A8D26C6C17AF492C2A2A92348DD4C8093F1472D0CA9DD3F6FCDD5370E923C0'){return $false}
        $input.Position=$input.Length-64;$tail=New-Object byte[] 64
        if($input.Read($tail,0,64) -ne 64 -or @($tail|Where-Object{$_ -ne 0}).Count){return $false}
    }finally{$algorithm.Dispose();$input.Dispose()}
    return $true
}
function Get-CleanupActiveBuilders([string]$RepositoryRoot){
    $ownId=$PID
    foreach($record in Get-CimInstance Win32_Process -Filter "Name='dotnet.exe' OR Name='MSBuild.exe' OR Name='csc.exe' OR Name='powershell.exe' OR Name='pwsh.exe' OR Name='zig.exe' OR Name='cl.exe'"){
        if($record.ProcessId -eq $ownId -or !$record.CommandLine){continue}
        $command=[string]$record.CommandLine
        $isBuild=if($record.Name -in @('powershell.exe','pwsh.exe')){
            $command -match '(?i)-File\s+"?[^"\r\n]*(?:Build-LocalCandidate|Build-ClientTools|Build-Source|BUILD|Test-ClientDiagnostics)\.ps1(?:["\s]|$)'
        }else{$command -match '(?i)(?:\s|/)(?:build|publish|msbuild|csc)(?:\s|\.|$)' -or $record.Name -in @('MSBuild.exe','csc.exe','zig.exe','cl.exe')}
        if($isBuild -and $command.IndexOf($RepositoryRoot,[StringComparison]::OrdinalIgnoreCase) -ge 0){
            [pscustomobject]@{ProcessId=$record.ProcessId;Path=$record.ExecutablePath;Started=$record.CreationDate}
        }
    }
}
function Add-CleanupTarget([string]$Path,[string]$Kind,[string]$RepositoryRoot,[datetime]$Cutoff,$Targets,$Skipped){
    if(!(Test-Path -LiteralPath $Path)){return}
    try{
        [void](Assert-CleanupPath $Path $RepositoryRoot)
        if(Test-CleanupPreserved $Path -ContainsProtected){throw '命中显式保留路径'}
        if(Test-CleanupGitTracked $Path $RepositoryRoot){throw '含 Git 跟踪文件'}
        $item=Get-Item -LiteralPath $Path -Force
        $files=if($item.PSIsContainer){@(Get-CleanupTreeFiles $Path $RepositoryRoot)}else{@($item)}
        if($item.LastWriteTimeUtc -gt $Cutoff -or @($files|Where-Object{$_.LastWriteTimeUtc -gt $Cutoff}).Count){throw '最近仍有写入，保留'}
        $logical=0L;$allocated=0L;$rows=[Collections.Generic.List[object]]::new()
        foreach($file in $files){
            if(Test-CleanupPreserved $file.FullName){throw '含显式保留文件'}
            if($Kind -ne 'SyntheticDump' -and
                ($file.FullName -match '(?i)\\(?:runtime|data|\.git|private-evidence|handoff)\\' -or
                 $file.Name -match '(?i)(?:\.dmp|\.dump|\.pvf|\.npk|\.dat|\.db(?:-.*)?|\.db3(?:-.*)?|\.sqlite3?(?:-.*)?|\.pcapng?|\.etl|\.cra|\.log|\.local\.json)$' -or
                 $file.Name -ieq 'local.json')){throw '含资源、配置、数据或诊断证据'}
            $bytes=[TemporaryArtifactNative]::AllocatedBytes($file.FullName)
            $logical+=$file.Length;$allocated+=$bytes
            $rows.Add([pscustomobject]@{Path=$file.FullName;Length=$file.Length;WrittenUtcTicks=$file.LastWriteTimeUtc.Ticks})
        }
        $Targets.Add([pscustomobject]@{Path=$Path;Kind=$Kind;LogicalBytes=$logical;AllocatedBytes=$allocated;WrittenUtcTicks=$item.LastWriteTimeUtc.Ticks;Files=$rows.ToArray()})
    }catch{$Skipped.Add([pscustomobject]@{Path=$Path;Reason=$_.Exception.Message})}
}
function Get-TemporaryCleanupPlan([string]$RepositoryRoot,[double]$AgeHours,[int]$Recent){
    $targets=[Collections.Generic.List[object]]::new();$skipped=[Collections.Generic.List[object]]::new()
    $cutoff=[DateTime]::UtcNow.AddHours(-$AgeHours)
    foreach($relative in @('Server/artifacts/obj','ClientTools/Launcher/bin','ClientTools/Launcher/obj','ClientTools/ResourceCompatibility/bin','ClientTools/ResourceCompatibility/obj','Plugins/QuickTest100/.zig-cache')){
        Add-CleanupTarget (Join-Path $RepositoryRoot $relative) 'RebuildCache' $RepositoryRoot $cutoff $targets $skipped
    }
    $buildRoot=Join-Path $RepositoryRoot 'Work/ClientToolsBuild'
    if(Test-Path -LiteralPath $buildRoot){
        [void](Assert-CleanupPath $buildRoot $RepositoryRoot)
        $runs=@(Get-ChildItem -LiteralPath $buildRoot -Directory|Where-Object{$_.Name -cmatch '^[a-f0-9]{32}$'}|Sort-Object LastWriteTimeUtc -Descending)
        foreach($run in @($runs|Select-Object -Skip $Recent)){
            try{
                $result=Read-CleanupJson (Join-Path $run.FullName 'build-result.json') $RepositoryRoot
                if(!$result -or $result.Schema -ne 1 -or $result.Outcome -cne 'Passed' -or $result.Failure -or $result.BuildId -cne $run.Name -or
                   !$result.Candidate -or ![string]::Equals((Get-CleanupPath $result.Candidate),(Join-Path $run.FullName 'candidate'),[StringComparison]::OrdinalIgnoreCase)){
                    throw '缺少匹配的成功构建回执，保留'
                }
                foreach($part in @('candidate','bin','obj')){Add-CleanupTarget (Join-Path $run.FullName $part) 'SuccessfulClientBuildCache' $RepositoryRoot $cutoff $targets $skipped}
            }catch{$skipped.Add([pscustomobject]@{Path=$run.FullName;Reason=$_.Exception.Message})}
        }
    }
    # Search only Work for the exact diagnostic fixture; never scan the client,
    # external worktrees, research directory or system temporary directories.
    $work=Join-Path $RepositoryRoot 'Work';$pending=[Collections.Generic.Stack[string]]::new()
    if(Test-Path -LiteralPath $work){[void](Assert-CleanupPath $work $RepositoryRoot);$pending.Push($work)}
    $visited=0
    while($pending.Count){
        $directory=$pending.Pop()
        try{
            $info=[IO.DirectoryInfo]::new($directory)
            if($info.Attributes -band [IO.FileAttributes]::ReparsePoint){throw '目录是重解析点，跳过'}
            if(Test-CleanupPreserved $directory){continue}
            # A metadata-only walk; avoid repeatedly querying every ancestor
            # of thousands of unrelated files. Matching fixtures still undergo
            # the complete ancestor check before any bytes are read/deleted.
            $visited++
            if($visited%2000 -eq 0){Write-Host ('正在查找已完成的合成夹具；已检查 '+$visited+' 个目录……')}
            foreach($child in $info.EnumerateFileSystemInfos()){
                if($child.Attributes -band [IO.FileAttributes]::ReparsePoint){$skipped.Add([pscustomobject]@{Path=$child.FullName;Reason='重解析点，跳过'});continue}
                if($child.Attributes -band [IO.FileAttributes]::Directory){
                    if($child.Name -notin @('.git','runtime','Data','Handoff','private-evidence','analysis','Toolchain','CleanupReports','LocalBuilds','ClientToolsBuild')){$pending.Push($child.FullName)}
                }elseif($child.Name -ceq 'fixture-x64.dmp'){
                    if(Test-CleanupFixture $child.FullName $RepositoryRoot){Add-CleanupTarget $child.FullName 'SyntheticDump' $RepositoryRoot $cutoff $targets $skipped}
                    else{$skipped.Add([pscustomobject]@{Path=$child.FullName;Reason='不是有成功回执的固定合成 dump，保留'})}
                }
            }
        }catch{$skipped.Add([pscustomobject]@{Path=$directory;Reason=$_.Exception.Message})}
    }
    return [pscustomobject]@{Targets=@($targets|Sort-Object AllocatedBytes -Descending);Skipped=$skipped.ToArray()}
}
function Invoke-TemporaryCleanup([string]$RepositoryRoot,[string]$Action,[double]$AgeHours,[int]$Recent,[bool]$Prompt){
    $RepositoryRoot=Get-CleanupPath $RepositoryRoot
    if(!(Test-Path -LiteralPath (Join-Path $RepositoryRoot 'AGENTS.md')) -or
       !(Test-Path -LiteralPath (Join-Path $RepositoryRoot 'Server/Serve100.Next.slnx'))){throw '请选择包含 AGENTS.md 和 Server/Serve100.Next.slnx 的 S9A1 仓库。'}
    [void](Assert-CleanupPath (Join-Path $RepositoryRoot 'Work') $RepositoryRoot)
    $script:cleanupPreserve=[Collections.Generic.List[string]]::new()
    $registry=Read-CleanupJson (Join-Path $RepositoryRoot 'Server/runtime/project-storage-roots.json') $RepositoryRoot
    if($registry){
        if(!$registry.OwnerRoot -or ![string]::Equals((Get-CleanupPath $registry.OwnerRoot),$RepositoryRoot,[StringComparison]::OrdinalIgnoreCase)){throw '存储保留清单的仓库身份不匹配。'}
        foreach($path in $registry.PreservePaths){if(Test-CleanupInside $path $RepositoryRoot){$script:cleanupPreserve.Add((Get-CleanupPath $path))}}
    }
    # Candidate copies for the selected and previous launcher package remain
    # protected even when those package IDs are older than KeepRecent.
    $configuration=Read-CleanupJson (Join-Path $RepositoryRoot 'Server/config/local.json') $RepositoryRoot
    if($configuration -and $configuration.Gameplay.ClientDirectory){
        $clientValue=[string]$configuration.Gameplay.ClientDirectory
        $client=Get-CleanupPath $(if([IO.Path]::IsPathRooted($clientValue)){$clientValue}else{Join-Path (Join-Path $RepositoryRoot 'Server') $clientValue})
        foreach($name in @('source-tools.local.json','source-tools.previous.local.json')){
            $pointer=Join-Path $client ('LocalTools/'+$name)
            if(Test-Path -LiteralPath $pointer -PathType Leaf){
                for($part=$pointer;$part;$part=[IO.Path]::GetDirectoryName($part)){
                    if((Get-Item -LiteralPath $part -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw '客户端工具登记路径存在重解析点，未清理。'}
                }
                $selection=[IO.File]::ReadAllText($pointer,[Text.Encoding]::UTF8)|ConvertFrom-Json
                if($selection.BuildId -cnotmatch '^[a-f0-9]{32}$'){throw '客户端工具登记身份无效，未清理。'}
                $script:cleanupPreserve.Add((Join-Path $RepositoryRoot ('Work/ClientToolsBuild/'+$selection.BuildId)))
            }
        }
    }
    if(Test-Path -LiteralPath (Join-Path $RepositoryRoot '.git')){
        $null=& git -C $RepositoryRoot rev-parse --show-toplevel
        if($LASTEXITCODE -ne 0){throw '无法核对 Git 跟踪文件，未清理。'}
    }
    $plan=Get-TemporaryCleanupPlan $RepositoryRoot $AgeHours $Recent
    $logical=0L;$allocated=0L
    foreach($target in $plan.Targets){$logical+=$target.LogicalBytes;$allocated+=$target.AllocatedBytes}
    Write-Host ('候选 '+$plan.Targets.Count+' 项；逻辑大小 '+[Math]::Round($logical/1GB,3)+' GiB；磁盘分配 '+[Math]::Round($allocated/1GB,3)+' GiB。')
    Write-Host '保留源码、PVF、数据库、日志、真实 dump、失败/未知候选、服务端产物和 LocalBuilds 回滚；不结束进程。'
    foreach($target in $plan.Targets){Write-Host ('  '+[Math]::Round($target.AllocatedBytes/1MB,2)+' MiB  '+$target.Path.Substring($RepositoryRoot.Length+1))}
    if($Prompt){$Action=if((Read-Host '输入 Y 清理这些候选；直接回车仅预览') -ieq 'Y'){'Clean'}else{'Preview'}}
    $reportRoot=Join-Path $RepositoryRoot 'Work/CleanupReports'
    [void](Assert-CleanupPath $reportRoot $RepositoryRoot);[void][IO.Directory]::CreateDirectory($reportRoot)
    $reportPath=Join-Path $reportRoot ((Get-Date -Format 'yyyyMMdd-HHmmss-fff')+'-'+[Guid]::NewGuid().ToString('N')+'.json')
    $drive=[IO.DriveInfo]::new([IO.Path]::GetPathRoot($RepositoryRoot))
    $report=[ordered]@{Schema=1;Root=$RepositoryRoot;Mode=$Action;StartedUtc=[DateTime]::UtcNow.ToString('o');LogicalBytes=$logical;AllocatedBytes=$allocated;FreeBytesBefore=$drive.AvailableFreeSpace;Targets=$plan.Targets;Preserved=$plan.Skipped;Deleted=@();Failures=@();MinAgeHours=$AgeHours;KeepRecent=$Recent;Outcome='Preview'}
    $leases=[Collections.Generic.List[IDisposable]]::new();$deleted=[Collections.Generic.List[string]]::new();$failures=[Collections.Generic.List[object]]::new()
    try{
        if($Action -eq 'Clean'){
            foreach($lock in @('Work/LocalBuilds/build.lock','Work/ClientToolsBuild/build.lock')){
                $lockPath=Join-Path $RepositoryRoot $lock
                [void](Assert-CleanupPath $lockPath $RepositoryRoot)
                if(Test-Path -LiteralPath ([IO.Path]::GetDirectoryName($lockPath))){$leases.Add([IO.File]::Open($lockPath,'OpenOrCreate','ReadWrite','None'))}
            }
            $active=@(Get-CleanupActiveBuilders $RepositoryRoot)
            if($active.Count){throw ('本仓库构建或诊断测试正在运行，未删除；PID：'+($active.ProcessId -join ','))}
            # Persist the plan before touching any candidate.
            [IO.File]::WriteAllText($reportPath,($report|ConvertTo-Json -Depth 10),[Text.UTF8Encoding]::new($false))
            foreach($target in $plan.Targets){
                try{
                    if(@(Get-CleanupActiveBuilders $RepositoryRoot).Count){throw '发现新的构建或诊断测试进程，停止本次清理'}
                    [void](Assert-CleanupPath $target.Path $RepositoryRoot)
                    if(Test-CleanupGitTracked $target.Path $RepositoryRoot){throw '预览后被 Git 跟踪，保留'}
                    if((Get-Item -LiteralPath $target.Path -Force).LastWriteTimeUtc.Ticks -ne $target.WrittenUtcTicks){throw '预览后目标变化，保留'}
                    if($target.Kind -eq 'SyntheticDump'){
                        if(!(Test-CleanupFixture $target.Path $RepositoryRoot) -or ![TemporaryArtifactNative]::HasZeroTail($target.Path)){throw '合成身份或完整零填充复验不通过，保留文件'}
                    }
                    $currentFiles=if(Test-Path -LiteralPath $target.Path -PathType Container){@(Get-CleanupTreeFiles $target.Path $RepositoryRoot)}else{@(Get-Item -LiteralPath $target.Path)}
                    if($currentFiles.Count -ne $target.Files.Count){throw '预览后目录内容变化，保留'}
                    foreach($saved in $target.Files){
                        [void](Assert-CleanupPath $saved.Path $RepositoryRoot)
                        $actual=Get-Item -LiteralPath $saved.Path -Force
                        if($actual.Length -ne $saved.Length -or $actual.LastWriteTimeUtc.Ticks -ne $saved.WrittenUtcTicks){throw '预览后文件变化，保留'}
                    }
                    # Native PowerShell only, with a checked absolute LiteralPath.
                    Remove-Item -LiteralPath $target.Path -Recurse -Force -ErrorAction Stop
                    $deleted.Add($target.Path);Write-Host ('已清理：'+$target.Path.Substring($RepositoryRoot.Length+1))
                }catch{
                    $failures.Add([pscustomobject]@{Path=$target.Path;Error=$_.Exception.Message});Write-Warning $_.Exception.Message
                    if($_.Exception.Message -like '*进程*'){break}
                }
            }
            $report.Outcome=if($failures.Count){'PartialFailure'}else{'Cleaned'}
        }
    }catch{$failures.Add([pscustomobject]@{Path=$RepositoryRoot;Error=$_.Exception.Message});$report.Outcome='Failed';Write-Warning $_.Exception.Message}
    finally{
        foreach($lease in $leases){$lease.Dispose()}
        $report.Deleted=$deleted.ToArray();$report.Failures=$failures.ToArray();$report.FreeBytesAfter=$drive.AvailableFreeSpace
        $report.FinishedUtc=[DateTime]::UtcNow.ToString('o')
        [IO.File]::WriteAllText($reportPath,($report|ConvertTo-Json -Depth 10),[Text.UTF8Encoding]::new($false))
    }
    Write-Host ('报告：'+$reportPath)
    return [pscustomobject]@{ReportPath=$reportPath;Outcome=$report.Outcome;CandidateCount=$plan.Targets.Count;DeletedCount=$deleted.Count;Failures=$failures.Count;AllocatedBytes=$allocated}
}

if($DefineOnly){return}
try{
    if($env:OS -ne 'Windows_NT'){throw '此入口需要 Windows。'}
    if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
    $result=Invoke-TemporaryCleanup $Root $Mode $MinAgeHours $KeepRecent ([bool]$Interactive)
    if($result.Failures){exit 1}
    exit 0
}catch{[Console]::Error.WriteLine($_.Exception.Message);exit 1}
