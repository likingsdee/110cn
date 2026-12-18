[CmdletBinding()]
param(
    [ValidateSet('Status','Enable','Restore')][string]$Mode='Status',
    [ValidateSet('DNF.exe','DNF100Launcher.exe')][string[]]$Application=@('DNF.exe','DNF100Launcher.exe'),
    [string]$DumpFolder='', [ValidateRange(1,10)][int]$DumpCount=3,
    [ValidateSet(1,2)][int]$DumpType=1,
    [ValidateSet('Registry64','Registry32')][string]$RegistryView='Registry64',
    [string]$OwnerId='', [string]$BackupPath='',
    [switch]$ConfirmMachineChange, [switch]$ReplaceExistingAppSettings,
    [switch]$Library
)
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Management/Microsoft.PowerShell.Management.psd1')
[AppContext]::SetSwitch('Switch.System.IO.UseLegacyPathHandling',$false)
[AppContext]::SetSwitch('Switch.System.IO.BlockLongPaths',$false)
$werSubkey='SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps'
$werApplications=@('DNF.exe','DNF100Launcher.exe')
$normalizedApplications=@()
foreach($app in $Application){$normalizedApplications+=@($werApplications|Where-Object{$_ -ieq $app})}
$Application=@($normalizedApplications|Select-Object -Unique)

function Get-CrashDumpKeyState([Microsoft.Win32.RegistryKey]$Base,[string]$Subkey){
    $key=$Base.OpenSubKey($Subkey,$false)
    try{
        $values=@()
        if($key){foreach($name in @($key.GetValueNames()|Sort-Object)){$values+=@{Name=$name;Kind=$key.GetValueKind($name).ToString();Data=$key.GetValue($name,$null,[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)}}}
        return [pscustomobject]@{Exists=($null -ne $key);Values=$values;SubkeyNames=$(if($key){@($key.GetSubKeyNames()|Sort-Object)}else{@()})}
    }finally{if($key){$key.Dispose()}}
}
function Test-CrashDumpStateEqual($Left,$Right){
    # Canonicalizing fields avoids a false match caused by omitted properties.
    $canonical={param($State)
        [ordered]@{Exists=[bool]$State.Exists;Values=@($State.Values|Sort-Object Name|ForEach-Object{[ordered]@{Name=[string]$_.Name;Kind=[string]$_.Kind;Data=$_.Data}});SubkeyNames=@($State.SubkeyNames|Sort-Object)}|ConvertTo-Json -Depth 8 -Compress
    }
    return ((& $canonical $Left) -ceq (& $canonical $Right))
}
function Set-CrashDumpKeyState([Microsoft.Win32.RegistryKey]$Base,[string]$Subkey,$State){
    if(!$State.Exists){$Base.DeleteSubKey($Subkey,$false);return}
    $key=$Base.CreateSubKey($Subkey)
    try{
        foreach($name in @($key.GetValueNames())){$key.DeleteValue($name,$false)}
        foreach($value in @($State.Values)){
            $kind=[Microsoft.Win32.RegistryValueKind][Enum]::Parse([Microsoft.Win32.RegistryValueKind],[string]$value.Kind)
            $data=$value.Data
            switch($kind){DWord{$data=[int]$data}QWord{$data=[long]$data}Binary{$data=[byte[]]$data}MultiString{$data=[string[]]$data}default{$data=[string]$data}}
            $key.SetValue([string]$value.Name,$data,$kind)
        }
    }finally{$key.Dispose()}
}

if(!$Library){
    $base=$null
    try{
        $base=[Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine,[Microsoft.Win32.RegistryView][Enum]::Parse([Microsoft.Win32.RegistryView],$RegistryView))
        $scope='HKLM\'+$werSubkey
        if($Mode -eq 'Status'){
            $apps=@();foreach($app in $Application){$apps+=@{Application=$app;RegistryPath=$scope+'\'+$app;State=(Get-CrashDumpKeyState $base ($werSubkey+'\'+$app))}}
            [pscustomobject]@{Schema=1;Mode='Status';RegistryView=$RegistryView;MachineModified=$false;GlobalState=(Get-CrashDumpKeyState $base $werSubkey);Applications=$apps;ScopeWarning='Per-application WER settings match executable filename and affect every directory with that filename.';Limitations=@('Administrator required for changes.','Custom crash reporters may prevent WER local dumps.','Automatic postmortem debugging prevents WER local dump collection.','DumpFolder ACL must permit the crashing identity to write.');Documentation='https://learn.microsoft.com/en-us/windows/win32/wer/collecting-user-mode-dumps'}
            return
        }
        if(!$ConfirmMachineChange){throw 'Enable/Restore require explicit -ConfirmMachineChange; default Status never modifies this machine.'}
        if([string]::IsNullOrWhiteSpace($OwnerId) -or !$BackupPath){throw 'Enable/Restore require -OwnerId and a private -BackupPath.'}
        $identity=[Security.Principal.WindowsIdentity]::GetCurrent();$principal=[Security.Principal.WindowsPrincipal]::new($identity)
        if(!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'WER LocalDumps changes require an administrator PowerShell.'}
        $backupFull=[IO.Path]::GetFullPath($BackupPath)
        if($Mode -eq 'Enable'){
            if(!$DumpFolder -or ![IO.Path]::IsPathRooted($DumpFolder)){throw 'Enable requires an absolute private -DumpFolder.'}
            $folder=[IO.Path]::GetFullPath($DumpFolder)
            if($folder -match '[%]'){throw 'Use a resolved absolute DumpFolder without environment-variable substitution.'}
            if(!(Test-Path -LiteralPath $folder -PathType Container)){throw 'Create the private dump directory with suitable ACLs before enabling WER.'}
            if(Test-Path -LiteralPath $backupFull){throw 'Refusing to overwrite an existing WER backup.'}
            $entries=@()
            foreach($app in @($Application|Select-Object -Unique)){
                $before=Get-CrashDumpKeyState $base ($werSubkey+'\'+$app)
                if($before.Exists -and !$ReplaceExistingAppSettings){throw ('Existing settings for '+$app+' require explicit -ReplaceExistingAppSettings.')}
                if(@($before.SubkeyNames).Count){throw ('Unexpected nested WER settings for '+$app+'; refusing ownership.')}
                $after=[pscustomobject]@{Exists=$true;SubkeyNames=@();Values=@(@{Name='DumpCount';Kind='DWord';Data=$DumpCount},@{Name='DumpFolder';Kind='ExpandString';Data=$folder},@{Name='DumpType';Kind='DWord';Data=$DumpType})}
                $entries+=@{Application=$app;Before=$before;ExpectedOwned=$after}
            }
            $backup=[ordered]@{Schema=1;OwnerId=$OwnerId;CreatedUtc=[DateTime]::UtcNow.ToString('o');RegistryView=$RegistryView;RegistryPath=$scope;ScopeWarning='All same-named executables on this machine are affected.';Entries=$entries}
            $backupIOPath=if($backupFull.StartsWith('\\')){'\\?\UNC\'+$backupFull.Substring(2)}else{'\\?\'+$backupFull}
            $backupStream=[IO.FileStream]::new($backupIOPath,'CreateNew','Write',[IO.FileShare]::None)
            try{$bytes=[Text.UTF8Encoding]::new($false).GetBytes(($backup|ConvertTo-Json -Depth 10));$backupStream.Write($bytes,0,$bytes.Length);$backupStream.Flush($true)}finally{$backupStream.Dispose()}
            $applied=@()
            try{
                foreach($entry in $entries){
                    if(!(Test-CrashDumpStateEqual (Get-CrashDumpKeyState $base ($werSubkey+'\'+$entry.Application)) $entry.Before)){throw 'WER settings changed after backup; refusing to overwrite.'}
                    Set-CrashDumpKeyState $base ($werSubkey+'\'+$entry.Application) $entry.ExpectedOwned
                    $applied+=,$entry
                }
            }catch{
                $failure=$_.Exception.Message
                foreach($entry in $applied){
                    if(Test-CrashDumpStateEqual (Get-CrashDumpKeyState $base ($werSubkey+'\'+$entry.Application)) $entry.ExpectedOwned){Set-CrashDumpKeyState $base ($werSubkey+'\'+$entry.Application) $entry.Before}
                }
                throw ('WER enable failed; backup retained at '+$backupFull+'; '+$failure)
            }
            [pscustomobject]@{Schema=1;Mode='Enable';OwnerId=$OwnerId;BackupPath=$backupFull;Applications=@($entries.Application);DumpFolder=$folder;RegistryView=$RegistryView;MachineModified=$true;ScopeWarning=$backup.ScopeWarning}
        }else{
            $backupIOPath=if($backupFull.StartsWith('\\')){'\\?\UNC\'+$backupFull.Substring(2)}else{'\\?\'+$backupFull}
            $backup=[IO.File]::ReadAllText($backupIOPath)|ConvertFrom-Json
            if($backup.Schema -ne 1 -or $backup.OwnerId -cne $OwnerId -or $backup.RegistryView -cne $RegistryView -or $backup.RegistryPath -cne $scope){throw 'WER backup owner, registry view or scope does not match.'}
            if(!@($backup.Entries).Count){throw 'Empty WER backup.'}
            foreach($entry in $backup.Entries){
                if($entry.Application -cnotin $werApplications -or @($entry.Before.SubkeyNames).Count -or @($entry.ExpectedOwned.SubkeyNames).Count){throw 'WER backup is outside the exact application whitelist.'}
                if(!(Test-CrashDumpStateEqual (Get-CrashDumpKeyState $base ($werSubkey+'\'+$entry.Application)) $entry.ExpectedOwned)){throw ('Refusing restore: '+$entry.Application+' was changed by another owner after enable.')}
            }
            foreach($entry in $backup.Entries){Set-CrashDumpKeyState $base ($werSubkey+'\'+$entry.Application) $entry.Before}
            [pscustomobject]@{Schema=1;Mode='Restore';OwnerId=$OwnerId;BackupPath=$backupFull;RegistryView=$RegistryView;MachineModified=$true;Applications=@($backup.Entries.Application)}
        }
    }finally{if($base){$base.Dispose()}}
}
