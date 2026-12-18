using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

internal static class CloudDirectBootstrap
{
    internal const int CodeOffset = 1024, ContextOffset = 64, ConfigOffset = 256, NameOffset = 608, PathOffset = 768;
    internal const string Hex = "534883EC204889CB8B0383F801740983F8037354F390EBF0B801000000BA02000000F00FB11375E0488B4B40FF5310488943084885C074244889C1488B5348FF53184885C07415488B4B38FFD089430485C0750EC70303000000EB0CFF5320894304C703040000004883C4205BC3";
    internal static byte[] Data(ulong page, ulong gatePage, ulong loader, ulong getProc, ulong getError, byte[] config, string library)
    {
        byte[] data = new byte[4096];
        byte[] path = Encoding.Unicode.GetBytes(library + "\0");
        if (path.Length > data.Length - PathOffset) throw new InvalidDataException("直连组件路径过长。");
        byte[] parameters = CloudDirectCallsites.Initializer(config, gatePage, page);
        try { parameters.CopyTo(data, ConfigOffset); }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(parameters); }
        void Put(int offset, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(ContextOffset + offset), value);
        Put(16, loader); Put(24, getProc); Put(32, getError);
        Put(56, page + ConfigOffset); Put(64, page + PathOffset); Put(72, page + NameOffset);
        Encoding.ASCII.GetBytes("DirectTransportInitializeCallsites\0").CopyTo(data, NameOffset);
        path.CopyTo(data, PathOffset);
        return data;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate nint One(nint value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate nint Two(nint first, nint second);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate uint Zero();
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool VirtualProtect(nint address, nuint size, uint protection, out uint old);

    internal static int SelfTest()
    {
        int checks=0;
        void Check(bool value, string name) { if(!value) throw new Exception(name); checks++; }
        foreach(int failure in new[]{0,1,2,3})
        {
            nint memory=Native.VirtualAllocEx(new(-1),0,8192,0x3000,4);
            if(memory==0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            using var entered=new ManualResetEventSlim(); using var release=new ManualResetEventSlim();
            Task[] tasks=[];
            int loads=0,initializations=0; nint context=memory+4096; const long module=0x123456789AB;
            One initialize = value => { Interlocked.Increment(ref initializations); return failure==3?87:0; };
            One load = value => { Interlocked.Increment(ref loads); entered.Set(); if(!release.Wait(5000)) return 0; return failure==1?0:unchecked((nint)module); };
            Two resolve = (handle,name) => handle==unchecked((nint)module) && failure!=2 ? Marshal.GetFunctionPointerForDelegate(initialize) : 0;
            Zero error = () => 126;
            try
            {
                byte[] code=Convert.FromHexString(Hex); Marshal.Copy(code,0,memory,code.Length);
                Check(VirtualProtect(memory,4096,0x20,out _),"Bootstrap RX page");
                Check(Native.FlushInstructionCache(new(-1),memory,(nuint)code.Length),"Bootstrap instruction cache");
                Marshal.WriteIntPtr(context,16,Marshal.GetFunctionPointerForDelegate(load));
                Marshal.WriteIntPtr(context,24,Marshal.GetFunctionPointerForDelegate(resolve));
                Marshal.WriteIntPtr(context,32,Marshal.GetFunctionPointerForDelegate(error));
                var run=Marshal.GetDelegateForFunctionPointer<One>(memory);
                tasks=Enumerable.Range(0,4).Select(_=>Task.Run(()=>run(context))).ToArray();
                Check(!entered.Wait(30),"No loading before Ready");
                Marshal.WriteInt32(context,1);
                Check(entered.Wait(3000),"Ready permits an existing caller to initialize");
                Check(Volatile.Read(ref loads)==1 && tasks.All(t=>!t.IsCompleted),"One initializer; callers wait");
                release.Set(); Check(Task.WaitAll(tasks,5000),"All callers return after result");
                Check(loads==1 && initializations==(failure<3 && failure!=0?0:1),"Once-only loader and initializer");
                Check(Marshal.ReadInt32(context)==(failure==0?3:4),"Explicit completion status");
                Check(Marshal.ReadInt32(context,4)==(failure==0?0:failure==3?87:126),"Native failure propagated");
                Check(Marshal.ReadInt64(context,8)==(failure==1?0:module),"Full 64-bit module identity retained");
                GC.KeepAlive(run); GC.KeepAlive(load); GC.KeepAlive(resolve); GC.KeepAlive(initialize); GC.KeepAlive(error);
            }
            finally
            {
                release.Set(); Marshal.WriteInt32(context,4);
                if(Task.WaitAll(tasks,5000)) Native.VirtualFreeEx(new(-1),memory,0,0x8000);
            }
        }
        Console.WriteLine($"PASS existing-thread bootstrap: {checks} real machine-code checks; no game started."); return 0;
    }
}
