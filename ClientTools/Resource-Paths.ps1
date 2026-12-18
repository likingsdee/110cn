# Resource-directory aliases only; no process, memory, or executable changes.
function Ensure-ClientResourcePaths {
    [CmdletBinding()]
    param([Parameter(Mandatory=$true)][string]$ClientRoot, [switch]$CheckOnly)

    $root=[IO.Path]::GetFullPath($ClientRoot).TrimEnd('\')
    if(![IO.File]::Exists((Join-Path $root 'DNF.exe'))){throw 'Missing DNF.exe in the selected client directory.'}
    $relativeBase='AntiCheatExpert\InGame\x64'
    $aliasBase=Join-Path $root $relativeBase
    if(![IO.Directory]::Exists($aliasBase)){
        return [pscustomobject]@{Outcome='ResourceAliasNotRequired';Created=@();Existing=@();Missing=@()}
    }
    # Never follow a parent or source junction to an unrelated client.
    foreach($part in @('', 'AntiCheatExpert', 'AntiCheatExpert\InGame', $relativeBase, 'ImagePacks2', 'SoundPacks')){
        $path=if($part){Join-Path $root $part}else{$root}
        $item=Get-Item -LiteralPath $path -Force -ErrorAction Stop
        if(!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){
            throw ('Resource alias parent/source must be an ordinary directory: '+$path)
        }
    }
    $plan=@(); $existing=@(); $missing=@(); $created=@()
    foreach($name in @('ImagePacks2','SoundPacks')){
        $source=Join-Path $root $name
        $alias=Join-Path $aliasBase $name
        $item=Get-Item -LiteralPath $alias -Force -ErrorAction SilentlyContinue
        if($null -ne $item){
            $targets=@($item.Target)
            if(!$item.PSIsContainer -or $item.LinkType -ne 'Junction' -or $targets.Count -ne 1){
                throw ('Resource alias path already exists and will not be replaced: '+$alias)
            }
            $target=[IO.Path]::GetFullPath([string]$targets[0]).TrimEnd('\')
            if(![string]::Equals($target,$source,[StringComparison]::OrdinalIgnoreCase)){
                throw ('Resource junction belongs to another location and will not be replaced: '+$alias)
            }
            $existing+=$alias
        }else{
            $missing+=$alias
            $plan+=[pscustomobject]@{Path=$alias;Target=$source}
        }
    }
    # Preflight both aliases before creating either one; preserve all existing files.
    if(!$CheckOnly){
        foreach($entry in $plan){
            $null=New-Item -ItemType Junction -Path $entry.Path -Target $entry.Target -ErrorAction Stop
            $created+=$entry.Path
        }
    }
    return [pscustomobject]@{
        Outcome=$(if($CheckOnly){'ResourceAliasesChecked'}else{'ResourceAliasesReady'})
        Created=$created;Existing=$existing;Missing=$(if($CheckOnly){$missing}else{@()})
    }
}
