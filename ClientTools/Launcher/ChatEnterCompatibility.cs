using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using static Native;

internal sealed class ChatEnterRollbackException(IEnumerable<Exception> errors)
    : AggregateException("Chat Enter call rollback could not be verified", errors);

internal static class ChatEnterCompatibility
{
    internal const int NativeOpen=0x4075850, NativeSubmit=0x50DB4A0, InputManager=0xA5FF990;
    internal static readonly (int Rva,string Bytes)[] Calls=
    [ (0x4065F63,"E8E8F80000"), (0x4065F74,"E827550701"), (0x4069458,"E843200701") ];
    // AF original bytes, also checked with VM_READ against the matching C1 game.
    internal static readonly (int Rva,string Bytes)[] Signatures=
    [
        (0x4065F5E,"B201488BCBE8E8F80000E91C170000488B8B58020000E827550701"),
        (0x4069451,"488B8958020000E84320070184C00F84"),
        (NativeSubmit,"0FB68151040000C6815104000000C3"),
        (NativeOpen,"4055564883EC2880B940020000000FB6EA488BF10F84450500"),
        (0x407599A,"488B8E580200004084ED0F8405FFFFFFE8E17C000184C00F84E4030000488B862008000048898628"),
        (0x4063D40,"488B89B0030000488B89C0020000E9BD9B0101"),
        (0x507D910,"0FB68188000000C3"),
        (0x50DC673,"488B0D16335205"),
        (0x50B0A80,"83FA6D777580791400746F4863C28B94811803000081FA00010000735D80BC08180D00000075534183F80F74354585C0754B8B8134030000443884081501000075388B8140030000443884081501000075288B81280300004438840815010000")
    ];
    internal static void Validate(Func<int,int,byte[]?> read)
    {
        foreach(var (rva,hex) in Signatures.Concat(Calls))
        {
            byte[] expected=Convert.FromHexString(hex);
            if(read(rva,expected.Length)?.AsSpan().SequenceEqual(expected)!=true)
                throw new InvalidDataException("聊天回车入口版本不匹配。");
        }
    }
    internal static bool HasActiveFrame(long image,long ip,ReadOnlySpan<byte> stack)
    {
        bool Inside(long value)=>value>=image+0x4065D50&&value<image+0x40678FA
            ||value>=image+0x4069090&&value<image+0x406A04F
            ||value>=image+0x4075850&&value<image+0x4075DB0
            ||value>=image+0x50DB4A0&&value<image+0x50DB4AE;
        if(Inside(ip))return true;
        for(int at=0;at+8<=stack.Length;at+=8)
            if(Inside(BinaryPrimitives.ReadInt64LittleEndian(stack[at..])))return true;
        return false;
    }
    internal static void ApplyCalls(byte[][] patches,Action<int,byte[]> write,Func<int,byte[]?> read)
    {
        if(patches.Length!=Calls.Length)throw new InvalidDataException("Incomplete chat Enter patch set");
        for(int i=0;i<Calls.Length;i++)
            if(patches[i].Length!=5||patches[i][0]!=0xE8||read(i)?.SequenceEqual(Convert.FromHexString(Calls[i].Bytes))!=true)
                throw new InvalidDataException("Chat Enter call is not its complete original entry");
        int attempted=-1;
        try
        {
            for(int i=0;i<Calls.Length;i++)
            {
                attempted=i;write(i,patches[i]);
                if(read(i)?.SequenceEqual(patches[i])!=true)throw new IOException("Chat Enter call readback failed");
            }
        }
        catch(Exception failure)
        {
            List<Exception> failures=[failure];
            for(int i=attempted;i>=0;i--)
                try
                {
                    byte[] original=Convert.FromHexString(Calls[i].Bytes);write(i,original);
                    if(read(i)?.SequenceEqual(original)!=true)throw new IOException("Chat Enter rollback readback failed");
                }
                catch(Exception rollback){failures.Add(rollback);}
            if(failures.Count>1)throw new ChatEnterRollbackException(failures);
            ExceptionDispatchInfo.Capture(failure).Throw();throw;
        }
    }
}

internal static partial class Program
{
    static void TryPatchChatEnter(Target target)
    {
        const string ready="CHAT_ENTER_RELEASE_GUARD";
        if(target.Seen.Contains(ready)||!ChatEnterCompatibility.Signatures.All(s=>
            Read(target.Handle,target.Base+s.Rva,s.Bytes.Length/2)?.SequenceEqual(Convert.FromHexString(s.Bytes))==true))return;
        Suspend(target);
        long block=0;bool installed=false,resume=true,safeToFree=true;
        try
        {
            ChatEnterCompatibility.Validate((rva,size)=>Read(target.Handle,target.Base+rva,size));
            if(!IsChatCompatibilityIdle(target,(image,ip,stack)=>ChatEnterCompatibility.HasActiveFrame(image,ip,stack)))return;
            for(long near=target.Base+0x1B000000;near<target.Base+0x70000000;near+=0x10000)
            {
                block=VirtualAllocEx(target.Handle,(nint)near,0x2000,0x3000,0x04).ToInt64();
                if(block!=0)break;
            }
            if(block==0)throw new Win32Exception(Marshal.GetLastWin32Error(),"Allocate chat Enter bridge");
            // Code and the per-process one-byte latch occupy separate RX/RW pages.
            byte[] open=Bind(Bind(Convert.FromHexString(ChatEnterStub.Open),0x1111111111111111,target.Base+ChatEnterCompatibility.NativeOpen),
                0x2222222222222222,block+0x1000);
            byte[] submit=Bind(Bind(Bind(Convert.FromHexString(ChatEnterStub.Submit),0x1111111111111111,target.Base+ChatEnterCompatibility.NativeSubmit),
                0x2222222222222222,block+0x1000),0x3333333333333333,target.Base+ChatEnterCompatibility.InputManager);
            if(open.Length>0x100||submit.Length>0xF00)throw new InvalidDataException("Chat Enter bridge layout exceeds code page");
            Write(target.Handle,block,open);Write(target.Handle,block+0x100,submit);Write(target.Handle,block+0x1000,[0]);
            Protect(target.Handle,block,0x1000,0x20);
            if(!FlushInstructionCache(target.Handle,(nint)block,0x1000)||
                Read(target.Handle,block,open.Length)?.SequenceEqual(open)!=true||
                Read(target.Handle,block+0x100,submit.Length)?.SequenceEqual(submit)!=true)
                throw new IOException("聊天回车桥复验失败。");
            Dictionary<int,uint> protections=[];
            void WriteEntry(int index,byte[] bytes)
            {
                long site=target.Base+ChatEnterCompatibility.Calls[index].Rva;
                uint old=Protect(target.Handle,site,bytes.Length,0x40);
                protections.TryAdd(index,old);
                try
                {
                    Write(target.Handle,site,bytes);
                    if(!FlushInstructionCache(target.Handle,(nint)site,(nuint)bytes.Length))throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                finally{Protect(target.Handle,site,bytes.Length,protections[index]);}
            }
            byte[][] patches=ChatEnterCompatibility.Calls.Select((call,index)=>RelativeCall(target.Base+call.Rva,block+(index==0?0:0x100))).ToArray();
            try
            {
                ChatEnterCompatibility.ApplyCalls(patches,WriteEntry,index=>Read(target.Handle,target.Base+ChatEnterCompatibility.Calls[index].Rva,5));
            }
            catch(ChatEnterRollbackException failure)
            {
                safeToFree=false;resume=false;
                if(!TerminateProcess(target.Handle,1))throw new AggregateException(failure,new Win32Exception(Marshal.GetLastWin32Error()));
                throw;
            }
            installed=true;target.Seen.Add(ready);
            Log(ready+"; opening Enter is drained until release; later native chat submit and key mappings retained");
        }
        finally
        {
            if(!installed&&safeToFree&&block!=0)VirtualFreeEx(target.Handle,(nint)block,0,0x8000);
            if(resume)Resume(target);
        }
    }
}
