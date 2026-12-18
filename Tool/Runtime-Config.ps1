function Get-RuntimeValue([string]$Root,[string]$Section,[string]$Key) {
    $taskValue=$null
    foreach($taskName in @('server.json','local.json')) {
        $taskFile=Join-Path $Root ('config/'+$taskName)
        if(Test-Path -LiteralPath $taskFile -PathType Leaf) {
            $taskConfig=Get-Content -LiteralPath $taskFile -Raw | ConvertFrom-Json
            $taskGroup=$taskConfig.PSObject.Properties[$Section]
            if($taskGroup -and $taskGroup.Value.PSObject.Properties[$Key]){$taskValue=$taskGroup.Value.PSObject.Properties[$Key].Value}
        }
    }
    $taskEnvironment=[Environment]::GetEnvironmentVariable('SERVE100_NEXT_'+$Section+'__'+$Key)
    if($null -ne $taskEnvironment){$taskValue=$taskEnvironment}
    return $taskValue
}
function Get-FramePath([string]$Root) {
    $taskRelative=Get-RuntimeValue $Root 'Diagnostics' 'Frames'
    if([string]::IsNullOrWhiteSpace($taskRelative)){throw 'Diagnostics:Frames is missing'}
    $taskAbsolute=[IO.Path]::GetFullPath($(if([IO.Path]::IsPathRooted($taskRelative)){$taskRelative}else{Join-Path $Root $taskRelative}))
    $taskRuntime=[IO.Path]::GetFullPath((Join-Path $Root 'runtime'))+[IO.Path]::DirectorySeparatorChar
    if(!$taskAbsolute.StartsWith($taskRuntime,[StringComparison]::OrdinalIgnoreCase)){throw 'Frame file must be under this Next/runtime'}
    return $taskAbsolute
}
