[CmdletBinding()]
param([string]$Root='')
$ErrorActionPreference='Stop'
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
. (Join-Path $Root 'Tool/Build-LocalCandidate.ps1') -Root $Root
. (Join-Path $Root 'Tool/Launcher-UI.ps1')
. (Join-Path $Root 'Tool/Sync-Origin.ps1')
$tokens=$null;$errors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile((Join-Path $Root 'Tool/Local-Run.ps1'),[ref]$tokens,[ref]$errors)
$same=$ast.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Same-Path'},$true)
Invoke-Expression $same.Extent.Text
$run=Join-Path $Root ('Work/OriginSyncTests/'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($run)
$checks=0
function Assert($Value,[string]$Reason){if(!$Value){throw $Reason};$script:checks++}
function Reject([scriptblock]$Body,[string]$Reason){
    $errorText='';try{& $Body | Out-Null}catch{$errorText=$_.Exception.Message}
    Assert ($errorText -match $Reason) ('Expected rejection '+$Reason+'; actual: '+$errorText)
}
function Put([string]$Base,[string]$Name,[string]$Value){
    $path=Join-Path $Base $Name
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
    [IO.File]::WriteAllText($path,$Value)
}
function Git([string]$Base,[string[]]$Arguments){return (Invoke-OriginGit $Base $Arguments)}
function Configure([string]$Base){
    [void](Git $Base @('config','user.name','Launcher fixture'))
    [void](Git $Base @('config','user.email','fixture@example.invalid'))
}
$remote=Join-Path $run 'origin.git';$seed=Join-Path $run 'seed'
[void](Git $run @('init','--bare',$remote))
[void](Git $run @('init','-b','main',$seed));Configure $seed
Put $seed '.gitignore' (@('Work/','runtime/','**/runtime/','**/config/local.json','*.pvf','*.ignored','') -join [Environment]::NewLine)
foreach($path in @('Tool/Build-LocalCandidate.ps1','Tool/Local-Run.ps1','ClientTools/LauncherUI/LauncherUI.csproj','code.txt')){Put $seed $path 'base'}
[void](Git $seed @('add','.'));[void](Git $seed @('commit','-m','base'))
[void](Git $seed @('remote','add','origin',$remote));[void](Git $seed @('push','origin','main'))
function Clone([string]$Name){
    $path=Join-Path $run $Name
    [void](Git $run @('clone','--branch','main',$remote,$path));Configure $path
    return $path
}
$local=Clone 'local 中文 space'
[void](Git $local @('checkout','-b','local-play'))
[void](Git $local @('branch','--set-upstream-to=origin/main','local-play'))
Put $local 'local-commit.txt' 'local commit preserved'
[void](Git $local @('add','.'));[void](Git $local @('commit','-m','local only'))
$before=Git $local @('rev-parse','HEAD')
Put $local 'code.txt' 'staged';[void](Git $local @('add','code.txt'))
Put $local 'code.txt' 'unstaged';Put $local 'draft 中文.txt' 'untracked'
Put $local 'Server/runtime/data/player.ignored' 'player progress'
Put $local 'Server/config/local.json' '{"fixture":"local config"}'
Put $local 'Server/Data/Pvf/Script.pvf' 'local pvf'
Put $seed 'code.txt' 'origin latest';[void](Git $seed @('add','.'));[void](Git $seed @('commit','-m','remote latest'))
[void](Git $seed @('push','origin','main'))
$expected=Git $seed @('rev-parse','HEAD')
$localPlanPath=Join-Path $local 'Work/OriginSync/local-preview/sync.json'
[void](Get-OriginUpdatePlan $local $localPlanPath -Fetch)
$localPlan=Read-LauncherUIJson $localPlanPath
Assert ($localPlan.LocalBranch -ceq 'local-play' -and $localPlan.Branch -ceq 'refs/heads/main') 'Local and tracked branches were confused'
Assert ($localPlan.LocalChangesRead -and @($localPlan.LocalChanges).Count -eq 2) 'Local preview included ignored data or lost changes'
Assert (@($localPlan.LocalChanges | Where-Object {$_.Path -ceq 'code.txt' -and $_.Status -ceq 'MM'}).Count -eq 1) 'Staged and unstaged status was not preserved'
Assert (@($localPlan.LocalChanges | Where-Object {$_.Path -ceq 'draft 中文.txt' -and $_.Status -ceq '??'}).Count -eq 1) 'UTF-8 untracked path was not preserved'
Assert ($localPlan.TargetCommit.Hash -ceq $expected -and @($localPlan.Files | Where-Object {$_.Path -ceq 'local-commit.txt' -and $_.Status -ceq 'D'}).Count -eq 1) 'Target metadata or divergent deletion missing'
$receiptPath=Invoke-OriginSourceSync $local;$receipt=Read-LauncherUIJson $receiptPath
Assert ((Git $local @('rev-parse','HEAD')) -ceq $expected) 'Did not force current tracked origin branch'
Assert ((Git $local @('branch','--show-current')) -ceq 'local-play') 'Changed local branch name'
Assert ([IO.File]::ReadAllText((Join-Path $local 'code.txt')) -ceq 'origin latest') 'Did not install origin source'
Assert (!(Test-Path -LiteralPath (Join-Path $local 'draft 中文.txt'))) 'Untracked source polluted origin build'
Assert ((Git $local @('rev-parse',$receipt.BackupRef)) -ceq $before) 'Local commit was lost'
Assert ((Git $local @('show',($receipt.WorktreeRef+':code.txt'))) -ceq 'unstaged') 'Unstaged source was lost'
Assert ((Git $local @('show',($receipt.WorktreeRef+'^2:code.txt'))) -ceq 'staged') 'Staged source was lost'
Assert ((Git $local @('show',($receipt.WorktreeRef+'^3:draft 中文.txt'))) -ceq 'untracked') 'Untracked source was lost'
Assert ([IO.File]::ReadAllText((Join-Path $local 'Server/runtime/data/player.ignored')) -ceq 'player progress') 'Player data changed'
Assert ([IO.File]::ReadAllText((Join-Path $local 'Server/config/local.json')) -ceq '{"fixture":"local config"}') 'Local config changed'
Assert ([IO.File]::ReadAllText((Join-Path $local 'Server/Data/Pvf/Script.pvf')) -ceq 'local pvf') 'Local PVF changed'
Assert (@($receipt.LocalChanges).Count -eq 2 -and @($receipt.Files).Count -eq 2 -and $receipt.TargetCommit.Hash -ceq $expected) 'Sync lost preview and recovery metadata'
Assert ($receipt.State -eq 'Synced') 'Missing committed sync receipt'
$repeat=Read-LauncherUIJson (Invoke-OriginSourceSync $local)
Assert ($repeat.Target -ceq $expected -and !$repeat.WorktreeRef) 'Clean repeat incorrectly stashed'
# A fetch failure must leave local changes and HEAD untouched.
[void](Git $local @('remote','set-url','origin',(Join-Path $run 'missing.git')))
Put $local 'code.txt' 'keep on failure'
Reject {Invoke-OriginSourceSync $local} 'fetch 失败'
Assert ((Git $local @('rev-parse','HEAD')) -ceq $expected -and [IO.File]::ReadAllText((Join-Path $local 'code.txt')) -ceq 'keep on failure') 'Fetch failure changed source'
$failedPreview=Join-Path $local 'Work/OriginSync/network-check/sync.json'
Reject {Get-OriginUpdatePlan $local $failedPreview -Fetch} 'Git 代理'
$failure=Read-LauncherUIJson $failedPreview
Assert ($failure.State -eq 'Failed' -and !$failure.Checked -and $failure.Current.Hash -ceq $expected) 'Network failure lost local HEAD or allowed update'
# Review is read-only, includes every full commit message, and cannot authorize
# an unseen newer remote HEAD.
$review=Clone 'review'
$planPath=Join-Path $review 'Work/OriginSync/review/sync.json'
[void](Get-OriginUpdatePlan $review $planPath)
$plan=Read-LauncherUIJson $planPath
Assert ($plan.State -eq 'Local' -and !$plan.Checked -and $plan.Current.Hash -ceq $expected) 'Local HEAD read required network or allowed sync'
[void](Get-OriginUpdatePlan $review $planPath -Fetch)
$plan=Read-LauncherUIJson $planPath
Assert ($plan.Checked -and @($plan.Incoming).Count -eq 0) 'Identical HEAD review incorrect'
Put $seed 'review-a.txt' 'first';[void](Git $seed @('add','.'))
[void](Git $seed @('commit','-m','更新一：中文标题','-m','完整正文 <script> & special characters'))
Put $seed 'review-b.txt' 'second';[void](Git $seed @('add','.'));[void](Git $seed @('commit','-m','更新二'))
[void](Git $seed @('push','origin','main'))
Reject {Invoke-OriginSourceSync $review $planPath} '远端已有新提交'
Assert ((Git $review @('rev-parse','HEAD')) -ceq $expected) 'Stale review changed local source'
[void](Get-OriginUpdatePlan $review $planPath -Fetch)
$plan=Read-LauncherUIJson $planPath
Assert (@($plan.Files | Where-Object {$_.Status -ceq 'A'}).Count -eq 2 -and $plan.TargetCommit.Subject -ceq '更新二') 'Incoming files or target commit missing'
Assert (@($plan.Incoming).Count -eq 2 -and $plan.Incoming[1].Message.Contains('完整正文 <script> & special characters') -and $plan.Incoming[1].Author -eq 'Launcher fixture') 'Commit list or multiline UTF-8 metadata lost'
[void](Invoke-OriginSourceSync $review $planPath)
$applied=Read-LauncherUIJson $planPath
$expected=Git $seed @('rev-parse','HEAD')
Assert ($applied.CodeUpdated -and $applied.Current.Hash -ceq $expected -and @($applied.Incoming).Count -eq 2) 'Applied history not tied to actual HEAD'
Set-OriginProgress $planPath 'Building' '编译服务端' 'fixture detail'
$progress=Read-LauncherUIJson $planPath
Assert ($progress.Stage -ceq '编译服务端' -and $progress.Detail -ceq 'fixture detail' -and @($progress.Incoming).Count -eq 2) 'Progress erased update history'
[void](Get-OriginUpdatePlan $review $planPath -Fetch)
Put $review 'local-new.txt' 'new local HEAD';[void](Git $review @('add','.'));[void](Git $review @('commit','-m','new local'))
$changedHead=Git $review @('rev-parse','HEAD')
Reject {Invoke-OriginSourceSync $review $planPath} '本地 HEAD 或分支已变化'
$rejected=Read-LauncherUIJson $planPath
Assert ($rejected.Current.Hash -ceq $changedHead -and (Git $review @('rev-parse','HEAD')) -ceq $changedHead) 'Changed local HEAD was hidden or overwritten'
# Remote commits may not turn ignored local data into tracked replacements.
$protected=Clone 'protected'
Put $protected 'Server/config/local.json' 'private'
Put $seed 'Server/config/local.json' 'remote replacement'
[void](Git $seed @('add','-f','Server/config/local.json'));[void](Git $seed @('commit','-m','invalid data path'))
[void](Git $seed @('push','origin','main'))
Reject {Invoke-OriginSourceSync $protected} '试图覆盖本地运行数据'
Assert ((Git $protected @('rev-parse','HEAD')) -ceq $expected -and [IO.File]::ReadAllText((Join-Path $protected 'Server/config/local.json')) -ceq 'private') 'Protected file changed'
# An arbitrary ignored file is protected too, even outside known data paths.
[void](Git $seed @('rm','Server/config/local.json'))
Put $seed 'custom.ignored' 'remote'
[void](Git $seed @('add','-f','custom.ignored'));[void](Git $seed @('commit','-m','ignored collision'))
[void](Git $seed @('push','origin','main'))
Put $protected 'custom.ignored' 'keep'
Reject {Invoke-OriginSourceSync $protected} '本地保留文件冲突'
Assert ([IO.File]::ReadAllText((Join-Path $protected 'custom.ignored')) -ceq 'keep') 'Ignored collision was overwritten'
[void](Git $protected @('checkout','--detach'))
Reject {Invoke-OriginSourceSync $protected} 'symbolic-ref 失败'
# Restore both the old local commit and the original index/worktree from receipts.
[void](Git $local @('reset','--hard',$receipt.BackupRef))
[void](Git $local @('stash','apply','--index',$receipt.WorktreeRef))
Assert ((Git $local @('rev-parse','HEAD')) -ceq $before) 'Recovery lost the original commit'
Assert ([IO.File]::ReadAllText((Join-Path $local 'code.txt')) -ceq 'unstaged' -and (Git $local @('show',':code.txt')) -ceq 'staged') 'Recovery lost index/worktree separation'
Assert ([IO.File]::ReadAllText((Join-Path $local 'draft 中文.txt')) -ceq 'untracked') 'Recovery lost untracked files'
$directoryConflict=Clone 'directory-conflict'
[IO.File]::Delete((Join-Path $directoryConflict 'code.txt'))
Put $directoryConflict 'code.txt/keep.ignored' 'keep nested data'
Reject {Invoke-OriginSourceSync $directoryConflict} '已跟踪文件被本地目录替换'
Assert ([IO.File]::ReadAllText((Join-Path $directoryConflict 'code.txt/keep.ignored')) -ceq 'keep nested data') 'Directory replacement erased nested data'
$ancestorConflict=Clone 'ancestor-conflict'
Put $ancestorConflict 'blocked.ignored' 'keep ancestor'
Put $seed 'blocked.ignored/new.cs' 'remote nested source'
[void](Git $seed @('add','-f','blocked.ignored/new.cs'));[void](Git $seed @('commit','-m','ancestor collision'))
[void](Git $seed @('push','origin','main'))
Reject {Invoke-OriginSourceSync $ancestorConflict} '本地文件阻挡源码目录'
Assert ([IO.File]::ReadAllText((Join-Path $ancestorConflict 'blocked.ignored')) -ceq 'keep ancestor') 'Ancestor file was overwritten'
foreach($relative in @('Tool/Sync-Origin.ps1','Tool/Check-OriginUpdate.ps1','Tool/Local-Run.ps1','Tool/Test-OriginSync.ps1')){
    $tokens=$null;$errors=$null;$path=Join-Path $Root $relative
    [void][Management.Automation.Language.Parser]::ParseFile($path,[ref]$tokens,[ref]$errors)
    Assert (!$errors.Count) ('ParseFile failed: '+$relative)
    $bytes=[IO.File]::ReadAllBytes($path)
    Assert ($bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191) ('UTF-8 BOM missing: '+$relative)
}
Write-Output "PASS Windows PowerShell $($PSVersionTable.PSVersion): $checks origin sync and recovery checks. Only synthetic local repositories used: $run"
