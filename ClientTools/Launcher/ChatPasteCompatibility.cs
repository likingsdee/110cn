using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using static Native;

internal sealed class ChatPasteRollbackException(Exception original,Exception rollback)
    : AggregateException("Chat paste entry rollback could not be verified",original,rollback);

// Matched AF static image and C1 read-only live evidence: the focused chat edit
// has its native paste flag disabled. No clipboard or text data is read here.
internal static class ChatPasteCompatibility
{
    internal const int Site=0x3625160, NativePaste=0x50DC600;
    internal const string Original="E89B74AB01";
    internal static readonly (int Rva,string Bytes)[] Signatures=
    [
        (Site,Original+"90488B5C24404885DB7427"),
        (0x405BF87,"4C8B81B003000048890248894208498B8060020000"),
        (0x405BFA5,"498B8058020000488902498B806002000048894208"),
        (NativePaste,"488BC455574156488BEC4883EC7048C745B8FEFFFFFF"),
        (0x50DC656,"488BCFE86258FDFF84C00F840502000080BF89050000000F84F8010000"),
        (0x50DC673,"488B0D16335205488B01BA4C000000448D42B8FF502884C00F84DA010000"),
        (0x50B1EC0,"8B8160010000390580ACFD040F94C0C3"),
        (0x50DC70A,"E841F20400488BC8FF157097070283F801754C8D480CFF1552970702"),
        (0x50DC7D5,"488D55D848837DF008480F4355D8488D8FC0040000E861240500")
    ];
    internal static void Validate(Func<int,int,byte[]?> read)
    {
        foreach(var signature in Signatures)
        {
            byte[] expected=Convert.FromHexString(signature.Bytes);
            if(read(signature.Rva,expected.Length)?.AsSpan().SequenceEqual(expected)!=true)
                throw new InvalidDataException("聊天框粘贴入口版本不匹配。");
        }
    }
    internal static bool HasActiveFrame(long image,long ip,ReadOnlySpan<byte> stack)
    {
        bool Inside(long value)=>value>=image+0x36250B0&&value<image+0x36251A7
            ||value>=image+0x50DC600&&value<image+0x50DC8E0;
        if(Inside(ip))return true;
        for(int at=0;at+8<=stack.Length;at+=8)
            if(Inside(BinaryPrimitives.ReadInt64LittleEndian(stack[at..])))return true;
        return false;
    }
    internal static void ApplyPatch(byte[] patch,Action<byte[]> write,Func<byte[]?> read)
    {
        byte[] original=Convert.FromHexString(Original);
        if(patch.Length!=5||patch[0]!=0xE8||read()?.SequenceEqual(original)!=true)
            throw new InvalidDataException("Chat paste call is not its complete original entry");
        try
        {
            write(patch);
            if(read()?.SequenceEqual(patch)!=true)throw new IOException("Chat paste call readback failed");
        }
        catch(Exception failure)
        {
            try
            {
                write(original);
                if(read()?.SequenceEqual(original)!=true)throw new IOException("Chat paste rollback readback failed");
            }
            catch(Exception rollback){throw new ChatPasteRollbackException(failure,rollback);}
            ExceptionDispatchInfo.Capture(failure).Throw();
            throw;
        }
    }
}

internal static partial class Program
{
    static void TryPatchChatPaste(Target target)
    {
        const string ready="CHAT_PASTE_ENABLED";
        if(target.Seen.Contains(ready)||!ChatPasteCompatibility.Signatures.All(s=>
            Read(target.Handle,target.Base+s.Rva,s.Bytes.Length/2)?.SequenceEqual(Convert.FromHexString(s.Bytes))==true))return;
        Suspend(target);
        long block=0;bool installed=false,resume=true,safeToFree=true;
        try
        {
            ChatPasteCompatibility.Validate((rva,size)=>Read(target.Handle,target.Base+rva,size));
            if(!IsChatCompatibilityIdle(target,(image,ip,stack)=>ChatPasteCompatibility.HasActiveFrame(image,ip,stack)))return;
            byte[] code=Bind(Convert.FromHexString(ChatPasteStub.Code),0x1111111111111111,target.Base+ChatPasteCompatibility.NativePaste);
            for(long near=target.Base+0x1B000000;near<target.Base+0x70000000;near+=0x10000)
            {
                block=VirtualAllocEx(target.Handle,(nint)near,(nuint)code.Length,0x3000,0x04).ToInt64();
                if(block!=0)break;
            }
            if(block==0)throw new Win32Exception(Marshal.GetLastWin32Error(),"Allocate chat paste bridge");
            Write(target.Handle,block,code);Protect(target.Handle,block,code.Length,0x20);
            if(!FlushInstructionCache(target.Handle,(nint)block,(nuint)code.Length)||Read(target.Handle,block,code.Length)?.SequenceEqual(code)!=true)
                throw new IOException("聊天粘贴桥复验失败。");
            long site=target.Base+ChatPasteCompatibility.Site;byte[] patch=RelativeCall(site,block);
            uint? protection=null;
            void WriteEntry(byte[] bytes)
            {
                Write(target.Handle,site,bytes);
                if(!FlushInstructionCache(target.Handle,(nint)site,(nuint)bytes.Length))throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            try
            {
                protection=Protect(target.Handle,site,patch.Length,0x40);
                ChatPasteCompatibility.ApplyPatch(patch,WriteEntry,()=>Read(target.Handle,site,patch.Length));
                Protect(target.Handle,site,patch.Length,protection.Value);protection=null;
            }
            catch(Exception failure)
            {
                try
                {
                    if(protection is {} originalProtection)
                    {
                        // Restore both bytes and the first captured page protection,
                        // including failure of the initial protection restoration.
                        Protect(target.Handle,site,patch.Length,0x40);
                        WriteEntry(Convert.FromHexString(ChatPasteCompatibility.Original));
                        if(Read(target.Handle,site,patch.Length)?.SequenceEqual(Convert.FromHexString(ChatPasteCompatibility.Original))!=true)
                            throw new IOException("聊天粘贴入口回滚复验失败。");
                        Protect(target.Handle,site,patch.Length,originalProtection);
                    }
                }
                catch(Exception rollback)
                {
                    safeToFree=false;resume=false;
                    if(!TerminateProcess(target.Handle,1))throw new AggregateException(failure,rollback,new Win32Exception(Marshal.GetLastWin32Error()));
                    throw new AggregateException(failure,rollback);
                }
                throw;
            }
            installed=true;target.Seen.Add(ready);
            Log(ready+"; only focused chat native paste temporarily enables its existing flag; Unicode, key mapping, validation and insertion retained");
        }
        finally
        {
            if(!installed&&safeToFree&&block!=0)VirtualFreeEx(target.Handle,(nint)block,0,0x8000);
            if(resume)Resume(target);
        }
    }

    static bool IsChatCompatibilityIdle(Target target,Func<long,long,byte[],bool> hasActiveFrame)
    {
        foreach(ProcessThread thread in target.Process.Threads)
        {
            using(thread)
            {
                IntPtr handle=OpenThread(0x48,false,checked((uint)thread.Id));
                if(handle==IntPtr.Zero)
                {
                    int error=Marshal.GetLastWin32Error();
                    if(error==87)return false;
                    throw new Win32Exception(error);
                }
                IntPtr allocation=Marshal.AllocHGlobal(0x4E0);
                try
                {
                    bool active=OwnedThreadInspection.HasActiveFrame(
                        () => ReadOwnedThreadExitCode(handle,thread.Id), () => {
                    if(GetProcessIdOfThread(handle)!=target.Process.Id)throw new InvalidDataException("聊天粘贴线程不属于当前客户端。");
                    IntPtr context=(IntPtr)((allocation.ToInt64()+15)&~15L);
                    Marshal.Copy(new byte[0x4D0],0,context,0x4D0);Marshal.WriteInt32(context,0x30,0x100001);
                    if(!GetThreadContext(handle,context))throw new Win32Exception(Marshal.GetLastWin32Error());
                    long ip=Marshal.ReadInt64(context,0xF8),sp=Marshal.ReadInt64(context,0x98);
                    byte[] basic=new byte[48];
                    if(NtQueryInformationThread(handle,0,basic,basic.Length,out int returned)!=0||returned!=basic.Length)
                        throw new InvalidDataException("无法核对聊天粘贴线程的栈边界。");
                    byte[] bounds=Read(target.Handle,checked(BitConverter.ToInt64(basic,8)+8),16)
                        ??throw new InvalidDataException("无法读取聊天粘贴线程的栈边界。");
                    long top=BitConverter.ToInt64(bounds),bottom=BitConverter.ToInt64(bounds,8);
                    int stackBytes=OwnedThreadInspection.StackByteCount(bottom,top,sp);
                    byte[] stack=Read(target.Handle,sp,stackBytes)??throw new InvalidDataException("无法读取聊天粘贴活动帧。");
                    return hasActiveFrame(target.Base,ip,stack);
                    },error=>ReportDeferredThreadSnapshot(target,thread.Id,error));
                    if(active)return false;
                }
                finally{Marshal.FreeHGlobal(allocation);Native.CloseHandle(handle);}
            }
        }
        return true;
    }
}
