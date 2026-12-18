using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using static Native;

internal sealed class VideoAbsolutePathRollbackException(Exception original,Exception rollback)
    : AggregateException("Video path entry rollback could not be verified",original,rollback);

// AF original movie reader CreateFileW; only Video/ relative paths gain a root.
// Playback, media decoding, input, duration and settlement remain native.
internal static class VideoAbsolutePathCompatibility
{
    internal const int Site=0x511C433, NativeIat=0x71554B0;
    internal const string Original="FF1577900302";
    internal static readonly (int Rva,string Bytes)[] Signatures=
    [
        (Site,Original+"4C8BE048898424800000004883F8FF0F84C0020000"),
        (0x511C340,"488BC45741544155415641574881EC10010000"),
        (0x511CB1E,"488B09488B014533C0FF5028")
    ];
    internal static void Validate(Func<int,int,byte[]?> read)
    {
        foreach(var signature in Signatures)
        {
            byte[] expected=Convert.FromHexString(signature.Bytes);
            if(read(signature.Rva,expected.Length)?.AsSpan().SequenceEqual(expected)!=true)
                throw new InvalidDataException("剧情视频路径入口版本不匹配。");
        }
    }
    internal static bool HasActiveFrame(long image,long ip,ReadOnlySpan<byte> stack)
    {
        bool Inside(long value)=>value>=image+0x511C340&&value<image+0x511CACB;
        if(Inside(ip))return true;
        for(int at=0;at+8<=stack.Length;at+=8)
            if(Inside(BinaryPrimitives.ReadInt64LittleEndian(stack[at..])))return true;
        return false;
    }
    internal static void ApplyPatch(byte[] patch,Action<byte[]> write,Func<byte[]?> read)
    {
        byte[] original=Convert.FromHexString(Original);
        if(patch.Length!=6||patch[0]!=0xE8||patch[5]!=0x90||read()?.SequenceEqual(original)!=true)
            throw new InvalidDataException("Video path call is not its complete original entry");
        try
        {
            write(patch);
            if(read()?.SequenceEqual(patch)!=true)throw new IOException("Video path call readback failed");
        }
        catch(Exception failure)
        {
            try
            {
                write(original);
                if(read()?.SequenceEqual(original)!=true)throw new IOException("Video path rollback readback failed");
            }
            catch(Exception rollback){throw new VideoAbsolutePathRollbackException(failure,rollback);}
            ExceptionDispatchInfo.Capture(failure).Throw();
            throw;
        }
    }
}

internal static partial class Program
{
    static void TryPatchVideoAbsolutePath(Target target)
    {
        const string ready="VIDEO_ABSOLUTE_PATH_READY";
        if(target.Seen.Contains(ready)||!VideoAbsolutePathCompatibility.Signatures.All(s=>
            Read(target.Handle,target.Base+s.Rva,s.Bytes.Length/2)?.SequenceEqual(Convert.FromHexString(s.Bytes))==true))return;
        string root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(Client))+Path.DirectorySeparatorChar;
        if(root.Length>512)throw new InvalidDataException("客户端资源目录过长，无法固定视频路径。");
        byte[] rootText=System.Text.Encoding.Unicode.GetBytes(root+"\0");
        Suspend(target);
        long block=0;bool installed=false,resume=true,safeToFree=true;
        try
        {
            VideoAbsolutePathCompatibility.Validate((rva,size)=>Read(target.Handle,target.Base+rva,size));
            if(!IsVideoAbsolutePathIdle(target))return;
            byte[] code=Convert.FromHexString(VideoAbsolutePathStub.Code);
            int dataOffset=(code.Length+15)&~15;
            int payloadLength=dataOffset+4+rootText.Length;
            for(long near=target.Base+0x1B000000;near<target.Base+0x70000000;near+=0x10000)
            {
                block=VirtualAllocEx(target.Handle,(nint)near,(nuint)payloadLength,0x3000,0x04).ToInt64();
                if(block!=0)break;
            }
            if(block==0)throw new Win32Exception(Marshal.GetLastWin32Error(),"Allocate video path bridge");
            code=Bind(code,0x1111111111111111,target.Base+VideoAbsolutePathCompatibility.NativeIat);
            code=Bind(code,0x2222222222222222,block+dataOffset);
            byte[] payload=new byte[payloadLength];code.CopyTo(payload,0);
            BitConverter.GetBytes(root.Length).CopyTo(payload,dataOffset);rootText.CopyTo(payload,dataOffset+4);
            Write(target.Handle,block,payload);Protect(target.Handle,block,payloadLength,0x20);
            if(!FlushInstructionCache(target.Handle,(nint)block,(nuint)code.Length)||Read(target.Handle,block,code.Length)?.SequenceEqual(code)!=true)
                throw new IOException("剧情视频路径桥复验失败。");
            long site=target.Base+VideoAbsolutePathCompatibility.Site;byte[] patch=new byte[6];RelativeCall(site,block).CopyTo(patch,0);patch[5]=0x90;
            uint? protection=null;
            void WriteEntry(byte[] bytes)
            {
                Write(target.Handle,site,bytes);
                if(!FlushInstructionCache(target.Handle,(nint)site,(nuint)bytes.Length))throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            try
            {
                protection=Protect(target.Handle,site,patch.Length,0x40);
                VideoAbsolutePathCompatibility.ApplyPatch(patch,WriteEntry,()=>Read(target.Handle,site,patch.Length));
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
                        WriteEntry(Convert.FromHexString(VideoAbsolutePathCompatibility.Original));
                        if(Read(target.Handle,site,patch.Length)?.SequenceEqual(Convert.FromHexString(VideoAbsolutePathCompatibility.Original))!=true)
                            throw new IOException("剧情视频路径入口回滚复验失败。");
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
            installed=true;target.Seen.Add(ready);target.VideoAbsolutePath=true;
            Log(ready+" pid="+target.Process.Id+" root="+root+" site=511C433; native movie reader and player retained");
        }
        finally
        {
            if(!installed&&safeToFree&&block!=0)VirtualFreeEx(target.Handle,(nint)block,0,0x8000);
            if(resume)Resume(target);
        }
    }

    static bool IsVideoAbsolutePathIdle(Target target)
        =>IsOwnedCompatibilityIdle(target,(image,ip,stack)=>VideoAbsolutePathCompatibility.HasActiveFrame(image,ip,stack));

    static bool IsOwnedCompatibilityIdle(Target target,Func<long,long,byte[],bool> hasActiveFrame)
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
                    if(GetProcessIdOfThread(handle)!=target.Process.Id)throw new InvalidDataException("剧情视频路径线程不属于当前客户端。");
                    IntPtr context=(IntPtr)((allocation.ToInt64()+15)&~15L);
                    Marshal.Copy(new byte[0x4D0],0,context,0x4D0);Marshal.WriteInt32(context,0x30,0x100001);
                    if(!GetThreadContext(handle,context))throw new Win32Exception(Marshal.GetLastWin32Error());
                    long ip=Marshal.ReadInt64(context,0xF8),sp=Marshal.ReadInt64(context,0x98);
                    byte[] basic=new byte[48];
                    if(NtQueryInformationThread(handle,0,basic,basic.Length,out int returned)!=0||returned!=basic.Length)
                        throw new InvalidDataException("无法核对剧情视频路径线程的栈边界。");
                    byte[] bounds=Read(target.Handle,checked(BitConverter.ToInt64(basic,8)+8),16)
                        ??throw new InvalidDataException("无法读取剧情视频路径线程的栈边界。");
                    long top=BitConverter.ToInt64(bounds),bottom=BitConverter.ToInt64(bounds,8);
                    int stackBytes=OwnedThreadInspection.StackByteCount(bottom,top,sp);
                    byte[] stack=Read(target.Handle,sp,stackBytes)??throw new InvalidDataException("无法读取剧情视频路径活动帧。");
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
