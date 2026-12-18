function Test-OriginPathEqual([string]$A,[string]$B){
    return $A -and $B -and [IO.Path]::GetFullPath($A).TrimEnd('\','/') -ieq [IO.Path]::GetFullPath($B).TrimEnd('\','/')
}
function Set-OriginProgress([string]$Path,[string]$State,[string]$Stage,[string]$Detail=''){
    if(!$Path){return}
    $progress=Read-LauncherUIJson $Path
    $progress.State=$State;$progress.Stage=$Stage;$progress.Detail=$Detail
    Write-LauncherUIJson $Path $progress
}
function Get-OriginCommits([string]$Root,[string]$Revision,[switch]$Single){
    $arguments=@('log','-z','--no-decorate','--format=%H%x00%h%x00%an%x00%aI%x00%B')
    if($Single){$arguments+='-1'}
    $raw=Invoke-OriginGit $Root ($arguments+@($Revision,'--'))
    if(!$raw){return}
    $fields=$raw.Split([char]0)
    for($at=0;$at+4 -lt $fields.Length;$at+=5){
        $message=$fields[$at+4].TrimEnd()
        [pscustomobject]@{Hash=$fields[$at];Short=$fields[$at+1];Author=$fields[$at+2];Date=$fields[$at+3];Subject=($message -split "\r?\n")[0];Message=$message}
    }
}
function Get-OriginLocalChanges([string]$Root){
    # NUL delimiters preserve spaces, Chinese and newlines in file names. Disable
    # rename detection so every source/destination remains an independent path.
    $raw=Invoke-OriginGit $Root @('status','--porcelain=v1','-z','--no-renames','--untracked-files=all')
    if(!$raw){return}
    foreach($entry in $raw.Split([char]0)){
        if($entry.Length -ge 4){[pscustomobject]@{Status=$entry.Substring(0,2);Path=$entry.Substring(3)}}
    }
}
function Get-OriginChangedFiles([string]$Root,[string]$Before,[string]$Target){
    $raw=Invoke-OriginGit $Root @('diff','--name-status','-z','--no-renames',$Before,$Target,'--')
    if(!$raw){return}
    $fields=$raw.Split([char]0)
    for($at=0;$at+1 -lt $fields.Length;$at+=2){
        [pscustomobject]@{Status=$fields[$at];Path=$fields[$at+1]}
    }
}
function Get-OriginRepository([string]$Root){
        $top=Invoke-OriginGit $Root @('rev-parse','--show-toplevel')
        if(!(Test-OriginPathEqual $top $Root)){throw '同步服务端最新代码要求在源码仓库根目录运行。'}
        $branch=Invoke-OriginGit $Root @('symbolic-ref','--quiet','--short','HEAD')
        $before=Invoke-OriginGit $Root @('rev-parse','HEAD')
        foreach($state in @('MERGE_HEAD','CHERRY_PICK_HEAD','REVERT_HEAD','rebase-merge','rebase-apply')){
            $statePath=Invoke-OriginGit $Root @('rev-parse','--git-path',$state)
            if(![IO.Path]::IsPathRooted($statePath)){$statePath=Join-Path $Root $statePath}
            if(Test-Path -LiteralPath $statePath){throw '仓库正在合并或变基，不能执行同步服务端最新代码。'}
        }
        # Respect an origin tracking branch; otherwise use the current branch name.
        $config=Invoke-OriginGit $Root @('config','--local','--list')
        $remote=@($config -split "\r?\n" | Where-Object {$_ -like ('branch.'+$branch+'.remote=*')})
        $merge=@($config -split "\r?\n" | Where-Object {$_ -like ('branch.'+$branch+'.merge=*')})
        $remoteBranch=if($remote.Count -eq 1 -and $remote[0].EndsWith('=origin') -and $merge.Count -eq 1){
            $merge[0].Substring($merge[0].IndexOf('=')+1)
        }else{'refs/heads/'+$branch}
        if(!$remoteBranch.StartsWith('refs/heads/')){throw 'origin 跟踪目标必须是分支。'}
        [void](Invoke-OriginGit $Root @('check-ref-format',$remoteBranch))
        $tracking='refs/remotes/origin/'+$remoteBranch.Substring(11)

    return [pscustomobject]@{Before=$before;Branch=$remoteBranch;Tracking=$tracking;LocalBranch=$branch}
}
function New-OriginReport([string]$Root){
    return [ordered]@{Schema=2;Root=$Root;State='Inspecting';Stage='读取当前 HEAD';Detail='';StartedUtc=[DateTime]::UtcNow.ToString('o');
        Branch='';LocalBranch='';Before='';Target='';Current=$null;TargetCommit=$null;Files=@();LocalChanges=@();LocalChangesRead=$false;Incoming=@();Outgoing=@();CodeUpdated=$false;Checked=$false;
        BackupRef='';WorktreeRef='';Error=''}
}
function Assert-OriginReportPath([string]$Root,[string]$Path){
    $prefix=[IO.Path]::GetFullPath((Join-Path $Root 'Work/OriginSync')).TrimEnd('\')+'\'
    if(![IO.Path]::GetFullPath($Path).StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($Path) -ne 'sync.json'){
        throw '更新记录必须位于本项目 Work/OriginSync 中。'
    }
    Assert-LocalCandidateNoReparse $Root $Path
}
function Get-OriginUpdatePlan([string]$Root,[string]$Path,[switch]$Fetch){
    Assert-OriginReportPath $Root $Path
    $report=New-OriginReport $Root
    Write-LauncherUIJson $Path $report
    try{
        # Local HEAD is available even if origin cannot be reached.
        $report.Before=Invoke-OriginGit $Root @('rev-parse','HEAD')
        $report.Current=@(Get-OriginCommits $Root $report.Before -Single)[0]
        Write-LauncherUIJson $Path $report
        $repository=Get-OriginRepository $Root
        $report.Branch=$repository.Branch;$report.LocalBranch=$repository.LocalBranch
        $report.LocalChanges=@(Get-OriginLocalChanges $Root);$report.LocalChangesRead=$true
        if($Fetch){
            $report.State='Fetching';$report.Stage='连接 origin，检查最新提交'
            Write-LauncherUIJson $Path $report
            [void](Invoke-OriginGit $Root @('fetch','--progress','--no-tags','origin',('+'+$repository.Branch+':'+$repository.Tracking)) $Path)
            $report.Target=Invoke-OriginGit $Root @('rev-parse',($repository.Tracking+'^{commit}'))
            $report.TargetCommit=@(Get-OriginCommits $Root $report.Target -Single)[0]
            $report.Files=@(Get-OriginChangedFiles $Root $report.Before $report.Target)
            $report.Incoming=@(Get-OriginCommits $Root ($report.Before+'..'+$report.Target))
            $report.Outgoing=@(Get-OriginCommits $Root ($report.Target+'..'+$report.Before))
            $report.State='Ready';$report.Stage='检查完成';$report.Checked=$true
        }else{$report.State='Local';$report.Stage='点击“检查更新”查看待更新提交'}
        Write-LauncherUIJson $Path $report
    }catch{
        $report.State='Failed';$report.Stage='检查失败';$report.Error=$_.Exception.Message
        Write-LauncherUIJson $Path $report
        throw
    }
    return $Path
}

# Called only while Local-Run owns the repository lifecycle lock and has stopped
# its game/server. This module never cleans ignored inputs or player data.
function Invoke-OriginGit([string]$Root,[string[]]$Arguments,[string]$ProgressPath='') {
    $info=New-Object Diagnostics.ProcessStartInfo
    $info.FileName=(Get-Command git -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $info.Arguments=(@('-C',$Root,'-c','core.quotepath=false','-c','credential.interactive=false')+$Arguments |
        ForEach-Object {ConvertTo-LocalCandidateArgument $_}) -join ' '
    $info.WorkingDirectory=$Root
    $info.UseShellExecute=$false;$info.CreateNoWindow=$true
    $info.RedirectStandardOutput=$true;$info.RedirectStandardError=$true
    $info.StandardOutputEncoding=[Text.UTF8Encoding]::new($false)
    $info.StandardErrorEncoding=[Text.UTF8Encoding]::new($false)
    $info.EnvironmentVariables['GIT_TERMINAL_PROMPT']='0'
    $process=[Diagnostics.Process]::Start($info)
    try {
        $stdout=$process.StandardOutput.ReadToEndAsync()
        $lineTask=$process.StandardError.ReadLineAsync()
        $errors=[Text.StringBuilder]::new()
        $deadline=[DateTime]::UtcNow.AddSeconds(180)
        $lastWrite=[DateTime]::MinValue
        while(!$process.HasExited -or $lineTask){
            if($lineTask -and $lineTask.IsCompleted){
                $line=$lineTask.GetAwaiter().GetResult()
                if($null -eq $line){$lineTask=$null}
                else{
                    [void]$errors.AppendLine($line)
                    if($errors.Length -gt 32768){[void]$errors.Remove(0,$errors.Length-32768)}
                    if($ProgressPath -and $line -match '(Receiving objects|Resolving deltas|Counting objects|Compressing objects|remote: Total)' -and
                        ([DateTime]::UtcNow-$lastWrite).TotalMilliseconds -ge 500){
                        Set-OriginProgress $ProgressPath 'Fetching' '获取远端提交' $line
                        $lastWrite=[DateTime]::UtcNow
                    }
                    $lineTask=$process.StandardError.ReadLineAsync()
                }
            }else{Start-Sleep -Milliseconds 50}
            if([DateTime]::UtcNow -ge $deadline){
                if(!$process.HasExited){
                    & (Join-Path $env:SystemRoot 'System32/taskkill.exe') /PID $process.Id /T /F 2>&1 | Out-Null
                    if(!$process.WaitForExit(10000)){throw 'Git timeout; process tree did not exit.'}
                }
                throw 'Git 操作超过三分钟。请检查网络或代理/VPN，确认 Git 可以访问 origin 后重试。'
            }
        }
        $result=$stdout.GetAwaiter().GetResult();$errorText=$errors.ToString()
        if($process.ExitCode -ne 0){
            $hint=if($Arguments[0] -eq 'fetch'){' 请检查网络、仓库权限及 Git 代理；部分地区可能需要代理/VPN。'}else{''}
            throw ('Git '+$Arguments[0]+' 失败：'+$hint+$errorText.Trim())
        }
        return $result.TrimEnd([char]13,[char]10)
    }finally{
        if(!$process.HasExited){
            & (Join-Path $env:SystemRoot 'System32/taskkill.exe') /PID $process.Id /T /F 2>&1 | Out-Null
            if(!$process.WaitForExit(10000)){Write-Warning 'Git cleanup did not finish; preserve the update receipt.'}
        }
        $process.Dispose()
    }
}

function Invoke-OriginSourceSync([string]$Root,[string]$PlanPath='') {
    $id=[DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ')+'-'+[guid]::NewGuid().ToString('N')
    $directory=Join-Path $Root ('Work/OriginSync/'+$id)
    Assert-LocalCandidateNoReparse $Root $directory
    $receipt=New-OriginReport $Root
    $receiptPath=Join-Path $directory 'sync.json'
    $plan=$null
    if($PlanPath){
        Assert-OriginReportPath $Root $PlanPath
        $plan=Read-LauncherUIJson $PlanPath
        if(!$plan -or $plan.State -ne 'Ready' -or !$plan.Checked -or !(Test-OriginPathEqual $plan.Root $Root)){throw '请先检查更新并查看提交列表。'}
        $receiptPath=$PlanPath
        $receipt.Current=$plan.Current;$receipt.Incoming=$plan.Incoming;$receipt.Outgoing=$plan.Outgoing
    }
    try {
        $repository=Get-OriginRepository $Root
        $before=$repository.Before;$remoteBranch=$repository.Branch;$tracking=$repository.Tracking
        $receipt.Branch=$remoteBranch;$receipt.LocalBranch=$repository.LocalBranch;$receipt.Before=$before
        $receipt.LocalChanges=@(Get-OriginLocalChanges $Root);$receipt.LocalChangesRead=$true
        $receipt.Current=@(Get-OriginCommits $Root $before -Single)[0]
        if($plan -and ($plan.Before -cne $before -or $plan.Branch -cne $remoteBranch)){throw '本地 HEAD 或分支已变化，请重新检查更新。'}
        $receipt.State='Fetching';$receipt.Stage='再次核对 origin'
        Write-LauncherUIJson $receiptPath $receipt
        Write-Host ('正在获取 origin/'+$remoteBranch.Substring(11)+' 最新代码…')
        [void](Invoke-OriginGit $Root @('fetch','--progress','--no-tags','origin',('+'+$remoteBranch+':'+$tracking)) $receiptPath)
        $target=Invoke-OriginGit $Root @('rev-parse',($tracking+'^{commit}'))
        $receipt.Target=$target
        $receipt.TargetCommit=@(Get-OriginCommits $Root $target -Single)[0]
        $receipt.Files=@(Get-OriginChangedFiles $Root $before $target)
        $receipt.Incoming=@(Get-OriginCommits $Root ($before+'..'+$target))
        $receipt.Outgoing=@(Get-OriginCommits $Root ($target+'..'+$before))
        if($plan -and $plan.Target -cne $target){throw '远端已有新提交，请重新检查更新后再同步。'}
        $receipt.State='Validating';$receipt.Stage='校验源码与本地文件';Write-LauncherUIJson $receiptPath $receipt
        $tree=Invoke-OriginGit $Root @('ls-tree','-r','-z',$target)
        $trackedText=Invoke-OriginGit $Root @('ls-files','-z')
        $tracked=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach($relative in $trackedText.Split([char]0)){
            if(!$relative){continue}
            $path=Get-LocalCandidateChildPath $Root $relative
            if([IO.Directory]::Exists($path)){throw ('已跟踪文件被本地目录替换，不能同步：'+$relative)}
            [void]$tracked.Add($relative)
        }
        $targetPaths=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach($entry in $tree.Split([char]0)){
            if(!$entry){continue}
            $tab=$entry.IndexOf([char]9);$relative=$entry.Substring($tab+1)
            if($entry.Substring(0,6) -notin @('100644','100755')){throw ('同步目标包含链接或子模块：'+$relative)}
            if($relative -match '(^|/)(Work|runtime|artifacts)/|(^|/)config/local\.json$|\.(pvf|db|db3|sqlite|sqlite3)(-|$)'){
                throw ('同步目标试图覆盖本地运行数据：'+$relative)
            }
            $path=Get-LocalCandidateChildPath $Root $relative
            Assert-LocalCandidateNoReparse $Root $path
            if([IO.Directory]::Exists($path)){throw ('同步目标与本地目录冲突：'+$relative)}
            $parent=[IO.Path]::GetDirectoryName($path)
            while(!(Test-OriginPathEqual $parent $Root)){
                if([IO.File]::Exists($parent)){throw ('本地文件阻挡源码目录：'+$relative)}
                $parent=[IO.Path]::GetDirectoryName($parent)
            }
            # A new tracked file may not replace an ignored resource or a directory.
            if(!$tracked.Contains($relative) -and (Test-Path -LiteralPath $path)){
                $ignored=Invoke-OriginGit $Root @('ls-files','--others','--ignored','--exclude-standard','--',$relative)
                if($ignored){throw ('同步目标与本地保留文件冲突：'+$relative)}
            }
            [void]$targetPaths.Add($relative)
        }
        foreach($required in @('Tool/Build-LocalCandidate.ps1','Tool/Local-Run.ps1','ClientTools/LauncherUI/LauncherUI.csproj')){
            if(!$targetPaths.Contains($required)){throw ('origin 缺少必要源码入口：'+$required)}
        }
        if((Invoke-OriginGit $Root @('rev-parse','HEAD')) -cne $before){throw '同步期间本地提交发生变化，请重试。'}
        $backup='refs/launcher-backups/'+$id
        [void](Invoke-OriginGit $Root @('update-ref',($backup+'/head'),$before))
        $receipt.BackupRef=$backup+'/head'
        $receipt.State='BackingUp';$receipt.Stage='备份本地改动';Write-LauncherUIJson $receiptPath $receipt
        $status=Invoke-OriginGit $Root @('status','--porcelain','--untracked-files=all')
        if($status){
            # Include untracked source so compilation uses origin's code, while
            # ignored configuration, PVF and runtime data stay in place.
            [void](Invoke-OriginGit $Root @('stash','push','--include-untracked','-m',('launcher-origin-sync '+$id)))
            $stash=Invoke-OriginGit $Root @('rev-parse','refs/stash')
            [void](Invoke-OriginGit $Root @('update-ref',($backup+'/worktree'),$stash))
            $receipt.WorktreeRef=$backup+'/worktree'
        }
        $receipt.State='BackedUp';$receipt.Stage='应用已确认的提交';Write-LauncherUIJson $receiptPath $receipt
        [void](Invoke-OriginGit $Root @('reset','--hard',$target))
        if((Invoke-OriginGit $Root @('rev-parse','HEAD')) -cne $target){throw '同步后的提交身份不匹配。'}
        $receipt.Current=@(Get-OriginCommits $Root $target -Single)[0]
        $receipt.CodeUpdated=$true;$receipt.State='Synced';$receipt.Stage='源码同步完成';Write-LauncherUIJson $receiptPath $receipt
        Write-Host ('已同步到 '+$target+'；恢复记录：'+$receiptPath)
        return $receiptPath
    }catch{
        $receipt.State='Failed';$receipt.Stage='同步失败';$receipt.Error=$_.Exception.Message
        Write-LauncherUIJson $receiptPath $receipt
        throw
    }
}
