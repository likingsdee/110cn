using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;

internal static class LocalTelemetrySelfTests
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate void Consumer(IntPtr emitted, IntPtr released);

    internal static int Run()
    {
        int count = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidDataException("后台上报自测失败：" + name);
            count++;
        }
        try
        {
            int reads=0,inspections=0;
            Check(!OwnedThreadInspection.HasActiveFrame(()=>0,()=>{inspections++;return true;}) && inspections==0,
                "terminated snapshot thread has no active frame and no context read");
            Check(!OwnedThreadInspection.HasActiveFrame(()=>0xC000004B,()=>{inspections++;return true;}) && inspections==0,
                "abnormally terminated thread is also excluded before context inspection");
            var queryFailure=new Win32Exception(5);Exception? queryActual=null;
            try { OwnedThreadInspection.HasActiveFrame(()=>throw queryFailure,()=>{inspections++;return true;}); }
            catch(Exception e){queryActual=e;}
            Check(ReferenceEquals(queryActual,queryFailure)&&inspections==0,
                "unavailable exit status is preserved and cannot authorize installation");
            Check(!OwnedThreadInspection.HasActiveFrame(()=>++reads==1?259u:0u,()=>throw new Win32Exception(31)),
                "thread exits during GetThreadContext without failing startup");
            reads=0;
            Check(!OwnedThreadInspection.HasActiveFrame(()=>++reads==1?259u:0u,()=>throw new InvalidDataException("teb unavailable")),
                "thread exit during stack inspection is confirmed on the retained handle");
            int retryInspections=0;
            bool InspectAfterTransientFailure()
            {
                if(retryInspections++==0)throw new Win32Exception(31);
                return false;
            }
            Check(OwnedThreadInspection.HasActiveFrame(()=>259,InspectAfterTransientFailure)&&retryInspections==1,
                "unavailable live context defers installation without authorizing writes");
            Check(!OwnedThreadInspection.HasActiveFrame(()=>259,InspectAfterTransientFailure)&&retryInspections==2,
                "next fresh idle snapshot can complete installation after error 31");
            Check(Enumerable.Range(0,3).All(_=>OwnedThreadInspection.HasActiveFrame(()=>259,()=>throw new Win32Exception(31))),
                "persistent error 31 keeps installation deferred for the existing startup deadline");
            reads=0;queryActual=null;
            try { OwnedThreadInspection.HasActiveFrame(()=>++reads==1?259u:throw queryFailure,()=>throw new Win32Exception(31)); }
            catch(Exception e){queryActual=e;}
            Check(ReferenceEquals(queryActual,queryFailure),
                "error 31 cannot hide an unavailable retained-handle exit status");
            foreach(Exception failure in new Exception[]{new Win32Exception(5),new InvalidDataException("live stack unavailable")})
            {
                Exception? actual=null;
                try { OwnedThreadInspection.HasActiveFrame(()=>259,()=>throw failure); } catch(Exception e){actual=e;}
                Check(ReferenceEquals(actual,failure),"live thread inspection failure is preserved");
            }
            Check(OwnedThreadInspection.HasActiveFrame(()=>259,()=>true),"live active consumer still defers installation");
            Check(!OwnedThreadInspection.HasActiveFrame(()=>259,()=>false),"live idle consumer allows installation");
            int stackReads=0,patchWrites=0,deferrals=0;
            bool CanInstall(long bottom,long top,long sp) => !OwnedThreadInspection.HasActiveFrame(()=>259,()=>{
                int size=OwnedThreadInspection.StackByteCount(bottom,top,sp);
                stackReads++;
                Check(size==8,"recovered snapshot reads exactly the valid stack suffix");
                return false;
            },error=>{Check(error is OwnedStackSnapshotUnavailableException,"only classified stack snapshots defer");deferrals++;});
            foreach(var bounds in new(long Bottom,long Top,long Sp)[]{
                (0x1000,0x2000,0xFFF),(0x1000,0x2000,0x2001),
                (0,0,0),(0x2000,0x1000,0x1800),(-2,-1,-1),(1,(long)int.MaxValue+2,1)})
                Check(!CanInstall(bounds.Bottom,bounds.Top,bounds.Sp),"out-of-range or incomplete live snapshot defers without a patch");
            Check(stackReads==0&&deferrals==6,"unavailable stack does not read invalid remote addresses");
            if(CanInstall(0x1000,0x2000,0x2001))patchWrites++;
            if(CanInstall(0x1000,0x2000,0x1FF8))patchWrites++;
            Check(patchWrites==1&&stackReads==1,"fresh valid idle snapshot alone authorizes installation");
            Check(OwnedThreadInspection.StackByteCount(0x1000,0x2000,0x2000)==0,"valid empty suffix retains instruction-address inspection");
            reads=0;
            Check(!OwnedThreadInspection.HasActiveFrame(()=>++reads==1?259u:0u,()=>{
                OwnedThreadInspection.StackByteCount(0x1000,0x2000,0x2001);return true;
            }),"confirmed thread exit during incomplete stack read has no active frame");
            var originals = LocalTelemetrySuppression.Sites.ToDictionary(s => s.Rva, s => Convert.FromHexString(s.Original));
            LocalTelemetrySuppression.Validate(rva => originals[rva]);
            Check(true, "three original sites accepted");
            foreach (var site in LocalTelemetrySuppression.Sites)
            {
                bool refused = false;
                byte[] corrupt = originals[site.Rva].ToArray(); corrupt[4] ^= 1;
                try { LocalTelemetrySuppression.Validate(rva => rva == site.Rva ? corrupt : originals[rva]); }
                catch (InvalidDataException) { refused = true; }
                Check(refused, "whole group rejects one mismatched site");
            }
            long image = 0x140000000;
            Check(LocalTelemetrySuppression.HasActiveFrame(image, image + 0x3A49691, []), "active instruction defers patch");
            byte[] stack = new byte[24];
            BinaryPrimitives.WriteInt64LittleEndian(stack.AsSpan(8), image + 0x3A496F7);
            Check(LocalTelemetrySuppression.HasActiveFrame(image, image + 0x4FB1C00, stack), "callee with pending commit return defers patch");
            BinaryPrimitives.WriteInt64LittleEndian(stack.AsSpan(8), image + 0x3A496F8);
            Check(!LocalTelemetrySuppression.HasActiveFrame(image, image + 0x3A49700, stack), "completed consumer does not block patch");
            int[] destinations = [0x3A496A1, 0x3A496CD, 0x3A496F7];
            for (int i = 0; i < LocalTelemetrySuppression.Sites.Length; i++)
            {
                var site = LocalTelemetrySuppression.Sites[i];
                byte[] original = Convert.FromHexString(site.Original), patch = Convert.FromHexString(site.Replacement);
                Check(site.Rva + 5 + BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(1)) == 0x4FB0260, "original getter target");
                Check(patch[0] == 0xE9 && site.Rva + 5 + BinaryPrimitives.ReadInt32LittleEndian(patch.AsSpan(1)) == destinations[i], "independent skip destination");
                ExecuteSynthetic(original, patch, Check);
            }
            Console.WriteLine($"Local telemetry self-test: {count}/{count}; synthetic Win64 code; no game launched");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    // Execute the real relative CALL/JMP bytes on Windows x64. The synthetic
    // skipped block counts frame construction; the destination counts release.
    // Two committed pages suffice for the original distant getter target.
    static void ExecuteSynthetic(byte[] original, byte[] patch, Action<bool, string> check)
    {
        var process = new IntPtr(-1);
        int getterOffset = 9 + BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(1));
        int releaseOffset = 9 + BinaryPrimitives.ReadInt32LittleEndian(patch.AsSpan(1));
        int getterPage = getterOffset & ~0xFFF;
        IntPtr memory = Native.VirtualAllocEx(process, IntPtr.Zero, checked((nuint)(getterPage + 4096)), 0x2000, 1);
        if (memory == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        IntPtr counters = Marshal.AllocHGlobal(8);
        try
        {
            if (Native.VirtualAllocEx(process, memory, 4096, 0x1000, 4) != memory ||
                Native.VirtualAllocEx(process, memory + getterPage, 4096, 0x1000, 4) != memory + getterPage)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            byte[] code = Enumerable.Repeat((byte)0x90, releaseOffset + 7).ToArray();
            Convert.FromHexString("4883EC28").CopyTo(code, 0);
            original.CopyTo(code, 4);
            Convert.FromHexString("FF01").CopyTo(code, 9); // synthetic frame constructed
            Convert.FromHexString("FF024883C428C3").CopyTo(code, releaseOffset); // release then return
            Marshal.Copy(code, 0, memory, code.Length);
            Marshal.WriteByte(memory + getterOffset, 0xC3); // side-effect-free getter
            if (!Native.VirtualProtectEx(process, memory, 4096, 0x20, out _) ||
                !Native.VirtualProtectEx(process, memory + getterPage, 4096, 0x20, out _) ||
                !Native.FlushInstructionCache(process, memory, checked((nuint)(getterPage + 4096))))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var consume = Marshal.GetDelegateForFunctionPointer<Consumer>(memory);
            Marshal.WriteInt64(counters, 0);
            consume(counters, counters + 4);
            check(Marshal.ReadInt32(counters) == 1 && Marshal.ReadInt32(counters, 4) == 1, "original flow constructs and releases");
            if (!Native.VirtualProtectEx(process, memory, 4096, 4, out uint protection)) throw new Win32Exception();
            Marshal.Copy(patch, 0, memory + 4, patch.Length);
            if (!Native.VirtualProtectEx(process, memory, 4096, protection, out _) ||
                !Native.FlushInstructionCache(process, memory, 4096)) throw new Win32Exception();
            Marshal.WriteInt64(counters, 0);
            consume(counters, counters + 4);
            check(Marshal.ReadInt32(counters) == 0 && Marshal.ReadInt32(counters, 4) == 1, "patched flow skips frame and retains release");
        }
        finally { Marshal.FreeHGlobal(counters); Native.VirtualFreeEx(process, memory, 0, 0x8000); }
    }
}
