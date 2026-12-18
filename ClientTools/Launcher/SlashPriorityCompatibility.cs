using System.ComponentModel;
using System.Runtime.InteropServices;
using static Native;

internal static class SlashPriorityCompatibility
{
    internal const int InputVtable=0x872D358, NativeMatch=0x4FC4B20, NativeRegister=0x4FC36A0;
    internal const int ActorVtable=0x838F190, CurrentActor=0x3F7C580, DefaultManager=0xA237660;
    internal static readonly (int Rva,int Target)[] Entries=[(InputVtable+0x88,NativeMatch),(InputVtable+0xA0,NativeRegister)];
    internal static readonly (int Rva,string Bytes)[] Signatures=
    [
        (NativeMatch,"488BC4488950105557415441564157488D68A14881ECA000000048C7450FFEFF"),
        (NativeRegister,"44884424184889542410555356574154415541564157488DAC2458FFFFFF4881ECA801000048C745"),
        (CurrentActor,"488B0D89775606488B05327756064885C9480F45C1C3"),
        (0x3D596C0,"4883EC3848C7442420FEFFFFFF488B81389800004885C07535488B0580DF4D06")
    ];
    internal static void Validate(long image,Func<int,int,byte[]?> read)
    {
        foreach(var (rva,hex) in Signatures)
            if(read(rva,hex.Length/2)?.SequenceEqual(Convert.FromHexString(hex))!=true)
                throw new InvalidDataException("技能指令表消费者版本不匹配。");
        foreach(var (rva,target) in Entries)
            if(read(rva,8)?.SequenceEqual(BitConverter.GetBytes(image+target))!=true)
                throw new InvalidDataException("原生输入入口已经变化。");
    }
    internal static byte[] Bind(string hex,params long[] values)
    {
        byte[] bytes=Convert.FromHexString(hex);
        for(int n=0;n<values.Length;n++)
        {
            long marker=0x1111111111111111L*(n+1);int count=0;
            for(int at=0;at+8<=bytes.Length;at++)
                if(bytes.AsSpan(at,8).SequenceEqual(BitConverter.GetBytes(marker)))
                {BitConverter.GetBytes(values[n]).CopyTo(bytes,at);count++;at+=7;}
            if(count!=1)throw new InvalidDataException("技能指令桥绑定数量错误。");
        }
        return bytes;
    }
    internal static void ApplyPointers(long image,long block,Action<int,byte[]> write,Func<int,byte[]?> read)
    {
        byte[][] originals=Entries.Select(x=>BitConverter.GetBytes(image+x.Target)).ToArray();
        for(int n=0;n<originals.Length;n++)
            if(read(n)?.SequenceEqual(originals[n])!=true)throw new InvalidDataException("技能输入入口安装前已变化。");
        int attempted=-1;
        try
        {
            for(int n=0;n<originals.Length;n++)
            {
                attempted=n;byte[] patch=BitConverter.GetBytes(block+n*0x100);write(n,patch);
                if(read(n)?.SequenceEqual(patch)!=true)throw new IOException("技能输入入口复验失败。");
            }
        }
        catch(Exception failure)
        {
            List<Exception> errors=[failure];
            for(int n=attempted;n>=0;n--)
                try
                {
                    write(n,originals[n]);
                    if(read(n)?.SequenceEqual(originals[n])!=true)throw new IOException("技能输入入口回滚复验失败。");
                }
                catch(Exception rollback){errors.Add(rollback);}
            if(errors.Count>1)throw new SlashPriorityRollbackException(errors);
            throw;
        }
    }
}
internal sealed class SlashPriorityRollbackException(IEnumerable<Exception> errors)
    : AggregateException("技能输入入口回滚失败。",errors);

internal static partial class Program
{
    static void TryPatchSlashPriority(Target target)
    {
        const string ready="SLASH_COMMAND_ORDER";
        if(target.Seen.Contains(ready)||!SlashPriorityCompatibility.Signatures.All(s=>
            Read(target.Handle,target.Base+s.Rva,s.Bytes.Length/2)?.SequenceEqual(Convert.FromHexString(s.Bytes))==true))return;
        Suspend(target);
        long block=0;bool installed=false,resume=true,safeToFree=true;
        try
        {
            SlashPriorityCompatibility.Validate(target.Base,(rva,size)=>Read(target.Handle,target.Base+rva,size));
            block=VirtualAllocEx(target.Handle,0,0x1000,0x3000,0x04).ToInt64();
            if(block==0)throw new Win32Exception(Marshal.GetLastWin32Error(),"Allocate native command ordering bridge");
            byte[][] code=
            [
                SlashPriorityCompatibility.Bind(SlashPriorityStub.Match,target.Base+SlashPriorityCompatibility.NativeMatch,block+0x200),
                SlashPriorityCompatibility.Bind(SlashPriorityStub.Register,target.Base+SlashPriorityCompatibility.NativeRegister,block+0x200),
                SlashPriorityCompatibility.Bind(SlashPriorityStub.Order,target.Base+SlashPriorityCompatibility.CurrentActor,
                    target.Base+SlashPriorityCompatibility.ActorVtable,target.Base+SlashPriorityCompatibility.DefaultManager)
            ];
            if(code[0].Length>0x100||code[1].Length>0x100||code[2].Length>0xE00)throw new InvalidDataException("技能指令桥布局越界。");
            for(int n=0;n<code.Length;n++)Write(target.Handle,block+n*0x100,code[n]);
            Protect(target.Handle,block,0x1000,0x20);
            if(!FlushInstructionCache(target.Handle,(nint)block,0x1000)||code.Where((bytes,n)=>
                Read(target.Handle,block+n*0x100,bytes.Length)?.SequenceEqual(bytes)!=true).Any())
                throw new IOException("技能指令桥代码复验失败。");
            Dictionary<int,uint> protections=[];
            void WriteEntry(int n,byte[] bytes)
            {
                long site=target.Base+SlashPriorityCompatibility.Entries[n].Rva;
                uint old=Protect(target.Handle,site,8,0x04);protections.TryAdd(n,old);
                try{Write(target.Handle,site,bytes);}
                finally{Protect(target.Handle,site,8,protections[n]);}
            }
            try
            {
                SlashPriorityCompatibility.ApplyPointers(target.Base,block,WriteEntry,
                    n=>Read(target.Handle,target.Base+SlashPriorityCompatibility.Entries[n].Rva,8));
            }
            catch(SlashPriorityRollbackException failure)
            {
                safeToFree=false;resume=false;
                if(!TerminateProcess(target.Handle,1))throw new AggregateException(failure,new Win32Exception(Marshal.GetLastWin32Error()));
                throw;
            }
            installed=true;target.Seen.Add(ready);
            Log(ready+"; default held-direction Z entries precede plain Z; native registration, input matching and skill eligibility retained");
        }
        finally
        {
            if(!installed&&safeToFree&&block!=0)VirtualFreeEx(target.Handle,(nint)block,0,0x8000);
            if(resume)Resume(target);
        }
    }
}
