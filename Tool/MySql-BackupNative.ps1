function Get-Hex([byte[]]$Bytes) {
    return [BitConverter]::ToString($Bytes).Replace('-', '')
}

function Convert-MySqlPortableDump([string]$Path) {
    # v2 removes only the producer's standard trigger DEFINER clause and uses
    # LF line endings. Import assigns the exact restricted target account.
    if (-not ('S9A1.PortableMySqlDump' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
namespace S9A1 {
    public static class PortableMySqlDump {
        private static readonly Regex Definer = new Regex(@"\A/\*!50003 CREATE\*/ /\*!50017 DEFINER=`(?:[^`]|``)+`@`(?:[^`]|``)+`\*/ (?=/\*!50003 TRIGGER )", RegexOptions.CultureInvariant);
        public static void Convert(string path, string pending) {
            try {
                using (var reader = new StreamReader(path, new UTF8Encoding(false, true)))
                using (var writer = new StreamWriter(pending, false, new UTF8Encoding(false))) {
                    writer.NewLine = "\n";
                    string line;
                    while ((line = reader.ReadLine()) != null) {
                        if (line.StartsWith("/*!50003 CREATE*/ /*!50017 DEFINER=", StringComparison.Ordinal)) {
                            if (!Definer.IsMatch(line)) throw new InvalidDataException("Unsupported mysqldump trigger definer syntax.");
                            line = Definer.Replace(line, "/*!50003 CREATE*/ ", 1);
                        }
                        writer.WriteLine(line);
                    }
                }
                File.Delete(path);
                File.Move(pending, path);
            } finally { if (File.Exists(pending)) File.Delete(pending); }
        }
    }
}
'@
    }
    $pending=$Path+'.portable-'+[Guid]::NewGuid().ToString('N')
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    try {$owner=$identity.User} finally {$identity.Dispose()}
    $security=[Security.AccessControl.FileSecurity]::new()
    $security.SetOwner($owner);$security.SetAccessRuleProtection($true,$false)
    $security.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($owner,[Security.AccessControl.FileSystemRights]::FullControl,[Security.AccessControl.AccessControlType]::Allow))
    $stream=$null
    try {
        if($PSVersionTable.PSEdition -eq 'Desktop'){
            $stream=[IO.FileStream]::new($pending,[IO.FileMode]::CreateNew,[Security.AccessControl.FileSystemRights]::Write,[IO.FileShare]::None,4096,[IO.FileOptions]::None,$security)
        }else{
            $stream=[IO.FileSystemAclExtensions]::Create([IO.FileInfo]::new($pending),[IO.FileMode]::CreateNew,[Security.AccessControl.FileSystemRights]::Write,[IO.FileShare]::None,4096,[IO.FileOptions]::None,$security)
        }
        $stream.Dispose();$stream=$null
        [S9A1.PortableMySqlDump]::Convert($Path,$pending)
    }finally{if($stream){$stream.Dispose()};if([IO.File]::Exists($pending)){[IO.File]::Delete($pending)}}
}

function Start-MySqlProcess([string]$Path, [string[]]$Arguments, [bool]$Interactive) {
    $quoted = foreach ($argument in $Arguments) {
        if ($argument -match '["\r\n]') { throw 'Invalid MySQL process argument.' }
        '"' + ($argument -replace '(\\+)$', '$1$1') + '"'
    }
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = $Path
    $start.Arguments = $quoted -join ' '
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $Interactive
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.EnvironmentVariables.Remove('MYSQL_PWD')
    $process = [Diagnostics.Process]::Start($start)
    if ($null -eq $process) { throw 'Could not start the MySQL client.' }
    return $process
}

function Read-MySqlLine([Diagnostics.Process]$Process, [string]$Sql) {
    if ($Process.HasExited) { throw 'The MySQL maintenance connection closed.' }
    $Process.StandardInput.WriteLine($Sql)
    $Process.StandardInput.Flush()
    $read = $Process.StandardOutput.ReadLineAsync()
    if (!$read.Wait(12000) -or $null -eq $read.Result) { throw 'The MySQL maintenance query did not complete.' }
    return $read.Result
}

function Stop-OwnedProcess([Diagnostics.Process]$Process) {
    if ($null -eq $Process) { return }
    try {
        if (!$Process.HasExited) {
            $Process.Kill()
            $Process.WaitForExit()
        }
    }
    finally { $Process.Dispose() }
}
