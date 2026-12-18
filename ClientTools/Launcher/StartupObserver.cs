using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

// Low-rate, read-only counters cover the previously invisible black-window
// interval. Optional thread sampling is for an explicit diagnostic run only.
internal static class StartupObserver
{
    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters { public ulong ReadOps,WriteOps,OtherOps,ReadBytes,WriteBytes,OtherBytes; }
    [DllImport("kernel32.dll")] private static extern bool GetProcessIoCounters(IntPtr process,out IoCounters counters);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenThread(uint rights,bool inherit,int id);
    [DllImport("kernel32.dll")] private static extern uint SuspendThread(IntPtr thread);
    [DllImport("kernel32.dll")] private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll")] private static extern bool GetThreadContext(IntPtr thread,IntPtr context);

    internal static void Observe(string root,Process client,IntPtr handle,long imageBase,bool profile,Action<string> log)
    {
        string directory=Path.Combine(root,"runtime","logs");
        using var output=new StreamWriter(Path.Combine(directory,$"startup-{DateTime.Now:yyyyMMdd-HHmmss}-{client.Id}.jsonl"),false) { AutoFlush=true };
        using var input=new FileStream(Path.Combine(directory,"server.log"),FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        // A warm server retains its history. Only recent lines can describe
        // this new client, so do not replay a whole day's log on every reopen.
        bool partialLine=input.Length>262144;
        if(partialLine)input.Seek(-262144,SeekOrigin.End);
        using var reader=new StreamReader(input);
        if(partialLine)reader.ReadLine();
        var timer=Stopwatch.StartNew(); var threadCpu=new Dictionary<int,double>();
        DateTime started=client.StartTime;
        bool channelSeen=false,loginSeen=false;
        log($"STARTUP_OBSERVE pid={client.Id} profile={profile}");
        while(timer.Elapsed<TimeSpan.FromMinutes(3))
        {
            client.Refresh();
            if(client.HasExited){log("STARTUP_CLIENT_EXIT before-roster");return;}
            while(reader.ReadLine() is { } line)
            {
                if(line.Length<33 || !DateTimeOffset.TryParse(line[..33],out var time) || time.LocalDateTime<started)continue;
                string? stage=null;
                if(!channelSeen && line.Contains("CHANNEL request=")){channelSeen=true;stage="channel-connected";}
                if(!loginSeen && line.Contains(" LOGIN session=")){loginSeen=true;stage="game-connected";}
                if(line.Contains(" op=2 ") && line.Contains(" SEND ") && line.Contains("phase=CharacterList"))stage="roster-delivered";
                if(stage!=null)
                {
                    double elapsed=(time.LocalDateTime-started).TotalMilliseconds;
                    output.WriteLine(JsonSerializer.Serialize(new {Time=time,Stage=stage,ClientElapsedMs=elapsed}));
                    log($"STARTUP_STAGE {stage} client_ms={elapsed:F0}");
                    if(stage=="roster-delivered")return;
                }
            }
            GetProcessIoCounters(handle,out var io);
            object? sample=profile?SampleThread(client,handle,imageBase,threadCpu):null;
            output.WriteLine(JsonSerializer.Serialize(new {Time=DateTimeOffset.Now,Stage="initializing",ClientElapsedMs=(DateTime.Now-started).TotalMilliseconds,
                CpuMs=client.TotalProcessorTime.TotalMilliseconds,ReadBytes=io.ReadBytes,ReadOps=io.ReadOps,MemoryBytes=client.PrivateMemorySize64,Handles=client.HandleCount,ThreadSample=sample}));
            Thread.Sleep(1000);
        }
        log("STARTUP_OBSERVE_TIMEOUT client-left-running");
    }
    private static object? SampleThread(Process client,IntPtr process,long imageBase,Dictionary<int,double> previous)
    {
        int selected=0; double greatest=-1;
        foreach(ProcessThread thread in client.Threads)
        {
            using(thread)
            {
                try { double cpu=thread.TotalProcessorTime.TotalMilliseconds,delta=cpu-previous.GetValueOrDefault(thread.Id);previous[thread.Id]=cpu;
                    if(delta>greatest){greatest=delta;selected=thread.Id;} }
                catch(System.ComponentModel.Win32Exception){ }
            }
        }
        IntPtr handle=OpenThread(0x4A,false,selected);
        if(handle==IntPtr.Zero)return null;
        IntPtr allocation=Marshal.AllocHGlobal(0x4E0);
        IntPtr context=(IntPtr)((allocation.ToInt64()+15)&~15L);
        byte[] buffer=new byte[0x4D0]; Marshal.Copy(buffer,0,context,buffer.Length);
        Marshal.WriteInt32(context,48,0x100001); // AMD64 CONTEXT_CONTROL, 16-byte aligned.
        bool suspended=false;
        try
        {
            suspended=SuspendThread(handle)!=uint.MaxValue;
            if(!suspended || !GetThreadContext(handle,context))return null;
            long ip=Marshal.ReadInt64(context,248),sp=Marshal.ReadInt64(context,152);
            var stack=new byte[4096];
            bool read=Native.ReadProcessMemory(process,(IntPtr)sp,stack,(nuint)stack.Length,out var count);
            ResumeThread(handle); suspended=false;
            var candidates=new List<string>();
            if(read)for(int at=0;at+8<=(int)count;at+=8){long value=BitConverter.ToInt64(stack,at)-imageBase;if(value>=0 && value<0x6000000)candidates.Add(value.ToString("X"));}
            // These are raw candidate return addresses, not an unwound stack.
            return new {Thread=selected,CpuDeltaMs=greatest,Ip=ip.ToString("X"),ImageRva=(ip-imageBase).ToString("X"),StackCandidates=candidates.Distinct().Take(50)};
        }
        finally {if(suspended)ResumeThread(handle);Marshal.FreeHGlobal(allocation);Native.CloseHandle(handle);}
    }
}
