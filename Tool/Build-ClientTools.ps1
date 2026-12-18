[CmdletBinding()]
param(
    [string]$Root = '',
    [string]$ClientDirectory = '',
    [string]$OutputRoot = '',
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [switch]$BuildOnly
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
if ($env:OS -ne 'Windows_NT' -or ![Environment]::Is64BitOperatingSystem -or ![Environment]::Is64BitProcess) {
    throw 'Client tools require Windows x64.'
}
if (!$Root) { $Root = Split-Path -Parent $PSScriptRoot }
$Root = [IO.Path]::GetFullPath($Root).TrimEnd('\','/')
if (!$OutputRoot) { $OutputRoot = Join-Path $Root 'Work/ClientToolsBuild' }
$OutputRoot = [IO.Path]::GetFullPath($(if ([IO.Path]::IsPathRooted($OutputRoot)) { $OutputRoot } else { Join-Path $Root $OutputRoot })).TrimEnd('\','/')
$utf8 = [Text.UTF8Encoding]::new($false)
$clock = [Diagnostics.Stopwatch]::StartNew()
$buildId = [guid]::NewGuid().ToString('N')
$runDirectory = Join-Path $OutputRoot $buildId
$candidate = Join-Path $runDirectory 'candidate'
$logs = Join-Path $runDirectory 'logs'
$operations = [Collections.Generic.List[object]]::new()
$failure = $null
$deployed = ''
$selfTest='NOT_RUN'

function Assert-ClientToolsNoReparse([string]$Path) {
    for ($current = [IO.Path]::GetFullPath($Path); $current; $current = [IO.Path]::GetDirectoryName($current)) {
        if ((Test-Path -LiteralPath $current) -and ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw ('Build and deployment paths cannot contain reparse points: ' + $current)
        }
    }
}
function Write-ClientToolsJson([string]$Path, $Value) {
    [IO.File]::WriteAllText($Path, ($Value | ConvertTo-Json -Depth 10), $utf8)
}
function Get-ClientToolsSourceDigest {
    $paths = [Collections.Generic.List[string]]::new()
    foreach ($relative in @('ClientTools/Launcher','ClientTools/ResourceCompatibility')) {
        $directory = Join-Path $Root $relative
        if (![IO.Directory]::Exists($directory)) { throw ('Missing client source directory: ' + $directory) }
        Assert-ClientToolsNoReparse $directory
        foreach ($file in Get-ChildItem -LiteralPath $directory -File) {
            if ($file.Extension -in @('.cs','.csproj','.manifest','.py')) { $paths.Add($relative + '/' + $file.Name) }
        }
    }
    $paths.Add('ClientTools/Resource-Launcher.ps1')
    $paths.Sort([StringComparer]::Ordinal)
    $text = [Text.StringBuilder]::new()
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try {
    foreach ($relative in $paths) {
        $file = Join-Path $Root $relative
        Assert-ClientToolsNoReparse $file
        $sourceText = [IO.File]::ReadAllText($file,[Text.Encoding]::UTF8).Replace("`r`n","`n").Replace("`r","`n")
        $sourceHash = [BitConverter]::ToString($algorithm.ComputeHash($utf8.GetBytes($sourceText))).Replace('-','')
        [void]$text.Append($relative).Append('=').Append($sourceHash).Append("`n")
    }
    return [BitConverter]::ToString($algorithm.ComputeHash($utf8.GetBytes($text.ToString()))).Replace('-','')
    }
    finally { $algorithm.Dispose() }
}
function Assert-ClientToolsDeadline {
    if ($clock.Elapsed.TotalSeconds -ge 600) { throw 'Client tools build exceeded the 600-second total budget.' }
}
function Assert-ClientToolsClientIdle([string]$Client) {
    Assert-ClientToolsNoReparse $Client
    $clientImage = Join-Path $Client 'DNF.exe'
    if (![IO.File]::Exists($clientImage)) { throw ('Client directory must contain DNF.exe: ' + $Client) }
    $localBoundary = (Join-Path $Client 'LocalTools').TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    foreach ($record in Get-CimInstance Win32_Process -Filter "Name='DNF.exe' OR Name='DNF100Launcher.exe' OR Name='DNF100ResourceLauncher.exe'") {
        if (!$record.ExecutablePath) { throw ('Cannot verify the full path of a running client tool, PID ' + $record.ProcessId + '; close it before deployment.') }
        $image = [IO.Path]::GetFullPath([string]$record.ExecutablePath)
        if ([string]::Equals($image,$clientImage,[StringComparison]::OrdinalIgnoreCase) -or
            ($record.Name -ne 'DNF.exe' -and $image.StartsWith($localBoundary,[StringComparison]::OrdinalIgnoreCase))) {
            throw ('Client tools cannot be deployed while the selected client or its launcher is running: ' + $image + ' (PID ' + $record.ProcessId + ').')
        }
    }
}

# A suspended process is placed in an exclusively owned Windows Job before it
# can create descendants. Closing/terminating this job never touches other builds.
# Native file handles stream stdout/stderr directly to disk without buffering it.
if (!('ClientToolsBuildJob' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
public static class ClientToolsBuildJob {
    [StructLayout(LayoutKind.Sequential)] struct Security { public int Length; public IntPtr Descriptor; public int Inherit; }
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct Startup {
        public int Size; public string Reserved, Desktop, Title;
        public uint X,Y,XSize,YSize,XCount,YCount,Fill,Flags; public short Show,ReservedSize;
        public IntPtr ReservedBytes,Input,Output,Error;
    }
    [StructLayout(LayoutKind.Sequential)] struct ProcessInfo { public IntPtr Process,Thread; public uint Pid,Tid; }
    [StructLayout(LayoutKind.Sequential)] struct BasicLimits {
        public long ProcessTime,JobTime; public uint Flags;
        public UIntPtr MinWorking,MaxWorking; public uint ActiveProcesses; public UIntPtr Affinity; public uint Priority,Scheduling;
    }
    [StructLayout(LayoutKind.Sequential)] struct IoCounters { public ulong ReadOperations,WriteOperations,OtherOperations,ReadBytes,WriteBytes,OtherBytes; }
    [StructLayout(LayoutKind.Sequential)] struct ExtendedLimits {
        public BasicLimits Basic; public IoCounters Io; public UIntPtr ProcessMemory,JobMemory,PeakProcessMemory,PeakJobMemory;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateJobObjectW(IntPtr security,string name);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetInformationJobObject(IntPtr job,int kind,ref ExtendedLimits value,uint length);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool QueryInformationJobObject(IntPtr job,int kind,IntPtr value,uint length,out uint returned);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool TerminateJobObject(IntPtr job,uint code);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool CreateProcessW(string application,StringBuilder command,IntPtr processSecurity,IntPtr threadSecurity,bool inherit,uint flags,IntPtr environment,string directory,ref Startup startup,out ProcessInfo info);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateFileW(string path,uint access,uint share,ref Security security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)] static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool TerminateProcess(IntPtr process,uint code);
    [DllImport("kernel32.dll",SetLastError=true)] static extern uint WaitForSingleObject(IntPtr handle,uint milliseconds);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetExitCodeProcess(IntPtr process,out uint code);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool IsProcessInJob(IntPtr process,IntPtr job,out bool belongs);
    [DllImport("kernel32.dll",SetLastError=true)] static extern uint GetProcessId(IntPtr process);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetProcessTimes(IntPtr process,out long created,out long exited,out long kernel,out long user);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool QueryFullProcessImageNameW(IntPtr process,uint flags,StringBuilder name,ref uint length);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    static Exception Error(string name) { return new Win32Exception(Marshal.GetLastWin32Error(),name); }
    static string Quote(string value) {
        var text=new StringBuilder("\""); int slashes=0;
        foreach(char ch in value) {
            if(ch=='\\') { slashes++; continue; }
            if(ch=='\"') { text.Append('\\',slashes*2+1).Append(ch); }
            else { text.Append('\\',slashes).Append(ch); }
            slashes=0;
        }
        return text.Append('\\',slashes*2).Append('"').ToString();
    }
    static IntPtr File(string path,uint access,uint disposition) {
        var security=new Security { Length=Marshal.SizeOf(typeof(Security)),Inherit=1 };
        var file=CreateFileW(path,access,3,ref security,disposition,0x80,IntPtr.Zero);
        if(file==new IntPtr(-1)) throw Error("Cannot open build log/input: "+path);
        return file;
    }
    public sealed class Result {
        public int ExitCode; public uint ProcessId; public string ExecutablePath;
        public long CreatedUtcTicks,PeakWorkingSetBytes,PeakPrivateBytes,PeakJobCommitBytes;
        public long PeakDriverWorkingSetBytes,PeakDriverPrivateBytes;
        public int PeakProcessCount,Samples; public double ElapsedSeconds;
    }
    static int Sample(IntPtr job,ref IntPtr buffer,ref int bufferBytes,Result result) {
        uint returned;
        while(!QueryInformationJobObject(job,3,buffer,(uint)bufferBytes,out returned)) {
            if(Marshal.GetLastWin32Error()!=234) throw Error("Cannot sample owned build job");
            // ERROR_MORE_DATA: grow the snapshot for the actual owned process tree.
            int nextBytes=checked(bufferBytes*2);
            buffer=Marshal.ReAllocHGlobal(buffer,new IntPtr(nextBytes)); bufferBytes=nextBytes;
        }
        int count=Marshal.ReadInt32(buffer,4);
        long working=0,priv=0;
        for(int i=0;i<count;i++) {
            int id=checked((int)Marshal.ReadIntPtr(buffer,8+i*IntPtr.Size).ToInt64());
            try { using(var p=Process.GetProcessById(id)) {
                bool belongs; if(!IsProcessInJob(p.Handle,job,out belongs)) throw Error("Cannot verify sampled job child identity");
                if(!belongs) continue; // PID reuse after a child exited.
                p.Refresh(); working+=p.WorkingSet64; priv+=p.PrivateMemorySize64;
            } }
            catch(ArgumentException) { /* Child exited after the job snapshot. */ }
            catch(InvalidOperationException) { /* Child exited during refresh. */ }
        }
        result.Samples++;
        result.PeakProcessCount=Math.Max(result.PeakProcessCount,count);
        result.PeakWorkingSetBytes=Math.Max(result.PeakWorkingSetBytes,working);
        result.PeakPrivateBytes=Math.Max(result.PeakPrivateBytes,priv);
        if(!QueryInformationJobObject(job,9,buffer,(uint)Marshal.SizeOf(typeof(ExtendedLimits)),out returned)) throw Error("Cannot sample owned job commit");
        var limits=(ExtendedLimits)Marshal.PtrToStructure(buffer,typeof(ExtendedLimits));
        result.PeakJobCommitBytes=Math.Max(result.PeakJobCommitBytes,checked((long)limits.PeakJobMemory.ToUInt64()));
        if(working>2L*1024*1024*1024) throw new InvalidOperationException("Owned build tree exceeded 2 GiB working set.");
        using(var driver=Process.GetCurrentProcess()) {
            result.PeakDriverWorkingSetBytes=Math.Max(result.PeakDriverWorkingSetBytes,driver.WorkingSet64);
            result.PeakDriverPrivateBytes=Math.Max(result.PeakDriverPrivateBytes,driver.PrivateMemorySize64);
            if(driver.WorkingSet64>512L*1024*1024 || driver.PrivateMemorySize64>512L*1024*1024) throw new InvalidOperationException("Build driver exceeded its 512 MiB budget.");
        }
        return count;
    }
    public static Result Run(string file,string[] arguments,string directory,string stdout,string stderr,int timeoutMilliseconds) {
        IntPtr job=IntPtr.Zero,output=IntPtr.Zero,error=IntPtr.Zero,input=IntPtr.Zero,buffer=IntPtr.Zero;
        ProcessInfo child=new ProcessInfo(); bool assigned=false,completed=false; int bufferBytes=1024;
        var result=new Result { ExecutablePath=Path.GetFullPath(file) }; var clock=Stopwatch.StartNew();
        try {
            job=CreateJobObjectW(IntPtr.Zero,null); if(job==IntPtr.Zero) throw Error("Cannot create owned build job");
            var limits=new ExtendedLimits();
            limits.Basic.Flags=0x2000|0x200; // kill on close, job memory limit
            limits.JobMemory=new UIntPtr(2UL*1024*1024*1024);
            if(!SetInformationJobObject(job,9,ref limits,(uint)Marshal.SizeOf(typeof(ExtendedLimits)))) throw Error("Cannot apply build job budget");
            output=File(stdout,0x40000000,1); error=File(stderr,0x40000000,1); input=File("NUL",0x80000000,3);
            var startup=new Startup { Size=Marshal.SizeOf(typeof(Startup)),Flags=0x101,Show=0,Input=input,Output=output,Error=error };
            var command=new StringBuilder(Quote(file)); foreach(string argument in arguments) command.Append(' ').Append(Quote(argument));
            if(!CreateProcessW(file,command,IntPtr.Zero,IntPtr.Zero,true,0x08000004,IntPtr.Zero,directory,ref startup,out child)) throw Error("Cannot create suspended build process");
            result.ProcessId=child.Pid;
            var image=new StringBuilder(32768); uint imageLength=(uint)image.Capacity;
            if(!QueryFullProcessImageNameW(child.Process,0,image,ref imageLength)) throw Error("Cannot verify suspended build executable");
            if(GetProcessId(child.Process)!=child.Pid || !string.Equals(image.ToString(),result.ExecutablePath,StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("New build process PID/full path differs from its retained identity.");
            long created,exited,kernel,user;
            if(!GetProcessTimes(child.Process,out created,out exited,out kernel,out user)) throw Error("Cannot verify suspended build creation time");
            if(created<=0 || exited!=0) throw new InvalidOperationException("Suspended build process has no valid live creation identity.");
            result.CreatedUtcTicks=DateTime.FromFileTimeUtc(created).Ticks;
            if(!AssignProcessToJobObject(job,child.Process)) throw Error("Cannot assign suspended process to owned job");
            assigned=true; buffer=Marshal.AllocHGlobal(bufferBytes);
            if(ResumeThread(child.Thread)==uint.MaxValue) throw Error("Cannot resume owned build process");
            while(true) {
                Sample(job,ref buffer,ref bufferBytes,result);
                uint wait=WaitForSingleObject(child.Process,100);
                if(wait==0) break;
                if(wait!=258) throw Error("Cannot wait for owned build process");
                if(clock.ElapsedMilliseconds>=timeoutMilliseconds) throw new TimeoutException("Build operation exceeded its time budget.");
            }
            uint code; if(!GetExitCodeProcess(child.Process,out code)) throw Error("Cannot read build exit code");
            result.ExitCode=unchecked((int)code);
            // Build servers are disabled. Give terminating children a bounded
            // drain interval; a live child afterward is an incomplete build.
            var drain=Stopwatch.StartNew();
            while(Sample(job,ref buffer,ref bufferBytes,result)!=0) {
                if(drain.ElapsedMilliseconds>=5000 || clock.ElapsedMilliseconds>=timeoutMilliseconds) throw new InvalidOperationException("Build root exited while an owned child remained alive.");
                Thread.Sleep(50);
            }
            completed=true; result.ElapsedSeconds=clock.Elapsed.TotalSeconds; return result;
        } finally {
            try { if(child.Process!=IntPtr.Zero && !completed) {
                if(assigned) { if(!TerminateJobObject(job,1)) throw Error("Cannot stop owned build job"); }
                else { if(!TerminateProcess(child.Process,1)) throw Error("Cannot stop unresumed build process"); }
                if(WaitForSingleObject(child.Process,10000)!=0) throw new TimeoutException("Owned build process did not exit after cancellation.");
                if(assigned && buffer!=IntPtr.Zero) {
                    var stop=Stopwatch.StartNew();
                    while(Sample(job,ref buffer,ref bufferBytes,new Result())!=0) { if(stop.ElapsedMilliseconds>=10000) throw new TimeoutException("Owned build children did not exit after cancellation."); Thread.Sleep(50); }
                }
            } } finally {
            if(buffer!=IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            if(child.Thread!=IntPtr.Zero) CloseHandle(child.Thread);
            if(child.Process!=IntPtr.Zero) CloseHandle(child.Process);
            if(job!=IntPtr.Zero) CloseHandle(job);
            if(input!=IntPtr.Zero) CloseHandle(input);
            if(error!=IntPtr.Zero) CloseHandle(error);
            if(output!=IntPtr.Zero) CloseHandle(output);
            }
        }
    }
}
'@
}
function Invoke-ClientToolsOperation([string]$Name,[string]$File,[string[]]$Arguments) {
    Assert-ClientToolsDeadline
    $milliseconds = [int][Math]::Min(180000,600000-$clock.ElapsedMilliseconds)
    $stdout = Join-Path $logs ($Name + '.stdout.log')
    $stderr = Join-Path $logs ($Name + '.stderr.log')
    Write-Host ('Client tools: ' + $Name)
    $result = [ClientToolsBuildJob]::Run($File,$Arguments,$Root,$stdout,$stderr,$milliseconds)
    $operations.Add([ordered]@{Name=$Name;ProcessId=$result.ProcessId;ExecutablePath=$result.ExecutablePath;CreatedUtcTicks=[string]$result.CreatedUtcTicks;ExitCode=$result.ExitCode;ElapsedSeconds=$result.ElapsedSeconds;PeakWorkingSetBytes=$result.PeakWorkingSetBytes;PeakPrivateBytes=$result.PeakPrivateBytes;PeakJobCommitBytes=$result.PeakJobCommitBytes;PeakDriverWorkingSetBytes=$result.PeakDriverWorkingSetBytes;PeakDriverPrivateBytes=$result.PeakDriverPrivateBytes;PeakProcessCount=$result.PeakProcessCount;Samples=$result.Samples;SamplingMilliseconds=100;Stdout=$stdout;Stderr=$stderr})
    if ($result.ExitCode -ne 0) { throw ($Name + ' failed (exit ' + $result.ExitCode + '); see ' + $stderr) }
}
function Get-ClientToolsFileRows([string]$Package) {
    $rows = [Collections.Generic.List[object]]::new()
    foreach ($directory in @('Launcher','ResourceCompatibility')) {
        foreach ($file in Get-ChildItem -LiteralPath (Join-Path $Package $directory)) {
            Assert-ClientToolsNoReparse $file.FullName
            if ($file.PSIsContainer) { throw ('Published client tools must contain only top-level files: ' + $file.FullName) }
            $relative = $file.FullName.Substring($Package.TrimEnd('\','/').Length+1).Replace('\','/')
            $rows.Add([ordered]@{Path=$relative;Bytes=$file.Length;SHA256=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash})
        }
    }
    return @($rows | Sort-Object Path)
}
function Assert-ClientToolsPackage([string]$Package,$Manifest) {
    Assert-ClientToolsNoReparse $Package
    $actual = @(Get-ClientToolsFileRows $Package)
    if ($actual.Count -ne @($Manifest.Files).Count) { throw 'Client tools package file count changed.' }
    foreach ($expected in $Manifest.Files) {
        $matches = @($actual | Where-Object { $_.Path -ceq $expected.Path })
        if ($matches.Count -ne 1 -or $matches[0].Bytes -ne $expected.Bytes -or $matches[0].SHA256 -cne $expected.SHA256) { throw ('Client tools package validation failed: ' + $expected.Path) }
    }
}

try {
    Assert-ClientToolsNoReparse $Root
    Assert-ClientToolsNoReparse $OutputRoot
    $outputDrive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($OutputRoot))
    if ($outputDrive.AvailableFreeSpace -lt 256MB) { throw 'Client tools build requires at least 256 MiB of free output space.' }
    # Free physical memory is a transient snapshot; Windows can reclaim cache
    # and page committed memory. Let the owned build report actual allocation
    # failures instead of rejecting a build before the compiler has run.
    if ($ClientDirectory) {
        $ClientDirectory = [IO.Path]::GetFullPath($(if ([IO.Path]::IsPathRooted($ClientDirectory)) { $ClientDirectory } else { Join-Path $Root $ClientDirectory })).TrimEnd('\','/')
        Assert-ClientToolsClientIdle $ClientDirectory
    }
    if (Test-Path -LiteralPath $runDirectory) { throw 'The unique client build output already exists.' }
    [void][IO.Directory]::CreateDirectory($candidate)
    [void][IO.Directory]::CreateDirectory($logs)
    $sourceDigest = Get-ClientToolsSourceDigest
    $dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $launcher = Join-Path $candidate 'Launcher'
    $resource = Join-Path $candidate 'ResourceCompatibility'
    $common = @('-c',$Configuration,'-r','win-x64','--self-contained','false','--disable-build-servers','-p:UseSharedCompilation=false','-maxcpucount:1')
    Invoke-ClientToolsOperation 'publish-launcher' $dotnet (@('publish',(Join-Path $Root 'ClientTools/Launcher/DNF100Launcher.csproj')) + $common + @('-o',$launcher))
    $delegateHash = (Get-FileHash -LiteralPath (Join-Path $launcher 'DNF100Launcher.exe') -Algorithm SHA256).Hash
    Invoke-ClientToolsOperation 'publish-resource' $dotnet (@('publish',(Join-Path $Root 'ClientTools/ResourceCompatibility/DNF100ResourceLauncher.csproj')) + $common + @('-o',$resource,('-p:DelegateLauncherSHA256='+$delegateHash),'-p:DelegateResourcePathsExternal=true'))
    if(!$BuildOnly){
        $selfTest='Failed'
        Invoke-ClientToolsOperation 'resource-self-test' (Join-Path $resource 'DNF100ResourceLauncher.exe') @('--self-test')
        $selfTest='Passed'
    }
    if ((Get-ClientToolsSourceDigest) -cne $sourceDigest) { throw 'Client tools source changed during the build; the candidate remains unselected.' }
    foreach ($required in @('Launcher/DNF100Launcher.exe','ResourceCompatibility/DNF100ResourceLauncher.exe','ResourceCompatibility/DNF100ResourceLauncher.dll','ResourceCompatibility/DNF100ResourceLauncher.deps.json','ResourceCompatibility/DNF100ResourceLauncher.runtimeconfig.json')) {
        if (![IO.File]::Exists((Join-Path $candidate $required))) { throw ('Published client package is incomplete: ' + $required) }
    }
    $manifest = [ordered]@{Schema=1;Kind='DNF100ClientTools';BuildId=$buildId;SourceDigest=$sourceDigest;DelegateLauncherSHA256=$delegateHash;Files=@(Get-ClientToolsFileRows $candidate)}
    if ($manifest.Files.Count -lt 5 -or $manifest.Files.Count -gt 64) { throw 'Client tools package must contain 5 to 64 files.' }
    Write-ClientToolsJson (Join-Path $candidate 'manifest.json') $manifest
    Assert-ClientToolsPackage $candidate $manifest
    if ($ClientDirectory) {
        Assert-ClientToolsDeadline
        Assert-ClientToolsClientIdle $ClientDirectory
        $localTools = Join-Path $ClientDirectory 'LocalTools'
        $deployDirectory = Join-Path $localTools ('SourceBuilds/'+$buildId)
        Assert-ClientToolsNoReparse $deployDirectory
        if (Test-Path -LiteralPath $deployDirectory) { throw 'Deployment will not replace an existing source build.' }
        [void][IO.Directory]::CreateDirectory($deployDirectory)
        foreach ($file in Get-ChildItem -LiteralPath $candidate -File -Recurse) {
            Assert-ClientToolsDeadline
            $relative = $file.FullName.Substring($candidate.Length+1)
            $destination = Join-Path $deployDirectory $relative
            Assert-ClientToolsNoReparse $destination
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))
            [IO.File]::Copy($file.FullName,$destination,$false)
        }
        Assert-ClientToolsPackage $deployDirectory $manifest
        Assert-ClientToolsClientIdle $ClientDirectory
        Assert-ClientToolsDeadline
        $pointer = Join-Path $localTools 'source-tools.local.json'
        $previous = Join-Path $localTools 'source-tools.previous.local.json'
        $pending = Join-Path $localTools ('source-tools.'+$buildId+'.pending.local.json')
        Assert-ClientToolsNoReparse $pointer
        Assert-ClientToolsNoReparse $previous
        Assert-ClientToolsNoReparse $pending
        Write-ClientToolsJson $pending ([ordered]@{Schema=1;BuildId=$buildId})
        if ([IO.File]::Exists($pointer)) { [IO.File]::Replace($pending,$pointer,$previous) }
        else { [IO.File]::Move($pending,$pointer) }
        $deployed = $deployDirectory
    }
    Write-Host ('Client tools candidate: ' + $candidate)
    if ($deployed) { Write-Host ('Client tools selected: ' + $deployed) }
} catch {
    $failure = $_.Exception.Message
    [Console]::Error.WriteLine($failure)
} finally {
    if ([IO.Directory]::Exists($runDirectory)) {
        Write-ClientToolsJson (Join-Path $runDirectory 'build-result.json') ([ordered]@{Schema=1;BuildId=$buildId;Outcome=$(if($failure){'Failed'}else{'Passed'});SourceDigest=$sourceDigest;Candidate=$candidate;Deployed=$deployed;SelfTest=$selfTest;ElapsedSeconds=$clock.Elapsed.TotalSeconds;Budget=@{TotalSeconds=600;OperationSeconds=180;OwnedProcessCount=$null;OwnedWorkingSetMiB=2048;OwnedCommitMiB=2048;DriverReserveMiB=512};Operations=@($operations);ClientUI='NOT_OBSERVED';Failure=$failure})
    }
}
if ($failure) { exit 1 }
exit 0
