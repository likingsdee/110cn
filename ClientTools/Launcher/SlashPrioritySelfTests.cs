using System.ComponentModel;
using System.Runtime.InteropServices;

internal static class SlashPrioritySelfTests
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate long NativeCall(IntPtr input,IntPtr command,long flag,long extra);
    internal static int Run()
    {
        int count=0;
        void Check(bool ok,string message){if(!ok)throw new InvalidDataException(message);count++;}
        try
        {
            Boundaries(Check);Transactions(Check);Execute(Check);
            Console.WriteLine($"Slash command order: {count}/{count}; synthetic Win64 default/mirrored/custom commands, registration, native forwarding and rollback; no game accessed");
            return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }
    static void Boundaries(Action<bool,string> check)
    {
        const long image=0x140000000;
        var rows=SlashPriorityCompatibility.Signatures.ToDictionary(x=>x.Rva,x=>Convert.FromHexString(x.Bytes));
        foreach(var (rva,target) in SlashPriorityCompatibility.Entries)rows.Add(rva,BitConverter.GetBytes(image+target));
        SlashPriorityCompatibility.Validate(image,(rva,size)=>rows[rva]);check(true,"matched native consumers and vtable accepted");
        foreach(var row in rows)
            foreach(byte[]? bad in new byte[]?[]{null,[],row.Value.Select((b,i)=>(byte)(i==0?b^1:b)).ToArray()})
            {
                bool refused=false;
                try{SlashPriorityCompatibility.Validate(image,(rva,size)=>rva==row.Key?bad:rows[rva]);}
                catch(InvalidDataException){refused=true;}
                check(refused,"missing/truncated/changed native consumer refuses installation");
            }
    }
    static void Transactions(Action<bool,string> check)
    {
        const long image=0x140000000,block=0x15B000000;
        byte[][] original=SlashPriorityCompatibility.Entries.Select(x=>BitConverter.GetBytes(image+x.Target)).ToArray();
        byte[][] memory=original.Select(x=>x.ToArray()).ToArray();
        SlashPriorityCompatibility.ApplyPointers(image,block,(n,b)=>memory[n]=b.ToArray(),n=>memory[n]);
        check(BitConverter.ToInt64(memory[0])==block&&BitConverter.ToInt64(memory[1])==block+0x100,"both inputs installed");
        for(int bad=0;bad<2;bad++)
            foreach(bool readback in new[]{false,true})
            {
                memory=original.Select(x=>x.ToArray()).ToArray();bool injected=false,failed=false;
                try
                {
                    SlashPriorityCompatibility.ApplyPointers(image,block,(n,b)=>
                    {
                        if(n==bad&&!injected){injected=true;if(!readback){b.AsSpan(0,4).CopyTo(memory[n]);throw new IOException();}memory[n]=new byte[8];}
                        else memory[n]=b.ToArray();
                    },n=>memory[n]);
                }
                catch(IOException){failed=true;}
                check(failed&&memory.Zip(original).All(x=>x.First.SequenceEqual(x.Second)),"partial write/readback restores every touched pointer");
            }
        memory=original.Select(x=>x.ToArray()).ToArray();memory[1][0]^=1;int writes=0;
        try{SlashPriorityCompatibility.ApplyPointers(image,block,(n,b)=>writes++,n=>memory[n]);}catch(InvalidDataException){}
        check(writes==0,"changed entry refuses entire set before writes");
        memory=original.Select(x=>x.ToArray()).ToArray();bool unsafeFailure=false;
        try{SlashPriorityCompatibility.ApplyPointers(image,block,(n,b)=>throw new IOException(),n=>memory[n]);}
        catch(SlashPriorityRollbackException){unsafeFailure=true;}
        check(unsafeFailure,"unverified rollback requests owned process stop");
    }
    static void Execute(Action<bool,string> check)
    {
        IntPtr process=new(-1),code=Native.VirtualAllocEx(process,0,0x2000,0x3000,4),data=IntPtr.Zero;
        if(code==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            data=Marshal.AllocHGlobal(0x20000);Marshal.Copy(new byte[0x20000],0,data,0x20000);
            IntPtr actor=data,skill=data+0xA000,upperSkill=data+0xC000,input=data+0x10000,manager=data+0xF000,global=data+0xF400;
            IntPtr first=data+0xE000,second=data+0xE080,upper=data+0xE100,registry=data+0x11000,actorVtable=data+0x14000;
            long[] unrelated=[(data+0x13000).ToInt64(),(data+0x13100).ToInt64(),(data+0x13200).ToInt64()];
            void Q(IntPtr p,int off,IntPtr v)=>Marshal.WriteIntPtr(p,off,v);
            void I(IntPtr p,int off,int v)=>Marshal.WriteInt32(p,off,v);
            void Command(IntPtr command,int index,int held)
            {
                IntPtr sequence=data+0xE200+index*0x40,keys=data+0xE300+index*0x10,heldKeys=data+0xE400+index*0x10;
                Q(command,8,sequence);Q(command,16,sequence+40);Q(sequence,8,keys);Q(sequence,16,keys+4);I(keys,0,4);I(sequence,32,0);
                Q(command,0x28,heldKeys);Q(command,0x30,heldKeys+(held==0?0:4));I(heldKeys,0,held);
            }
            void SetVector(params long[] entries)
            {
                for(int n=0;n<entries.Length;n++){Marshal.WriteInt64(registry,n*16,entries[n]);Marshal.WriteInt64(registry,n*16+8,entries[n]^0x12345678);}
                Q(input,0xA0,registry);Q(input,0xA8,registry+entries.Length*16);
            }
            byte[] Vector()
            {
                int length=checked((int)(Marshal.ReadIntPtr(input,0xA8).ToInt64()-registry.ToInt64()));
                var bytes=new byte[length];Marshal.Copy(registry,bytes,0,length);return bytes;
            }
            long[] Keys()=>Enumerable.Range(0,Vector().Length/16).Select(n=>Marshal.ReadInt64(registry,n*16)).ToArray();
            void Reset()
            {
                Q(actor,0,actorVtable);Q(actor,0x9838,manager);Q(global,0,manager);Q(manager,0x118,input);I(actor,0x8DE8,0);
                for(int page=0;page<3;page++){Q(actor,0x6DE8+page*0x1000+8*8,skill);Q(actor,0x6DE8+page*0x1000+46*8,upperSkill);}
                Q(skill,0x80,actor);Q(upperSkill,0x80,actor);
                Q(skill,0x1AB8,data+0xE600);Q(skill,0x1AC0,data+0xE620);Q(data+0xE600,0,first);Q(data+0xE600,16,second);
                Q(upperSkill,0x1AB8,data+0xE640);Q(upperSkill,0x1AC0,data+0xE650);Q(data+0xE640,0,upper);
                Command(first,0,3);Command(second,1,2);Command(upper,2,0);
                SetVector(unrelated[0],upper.ToInt64(),unrelated[1],first.ToInt64(),second.ToInt64(),unrelated[2]);
            }
            byte[] getter=[0x48,0xB8,..BitConverter.GetBytes(actor.ToInt64()),0xC3];
            byte[] order=SlashPriorityCompatibility.Bind(SlashPriorityStub.Order,(code+0x1000).ToInt64(),actorVtable.ToInt64(),global.ToInt64());
            byte[] match=SlashPriorityCompatibility.Bind(SlashPriorityStub.Match,(code+0x1100).ToInt64(),code.ToInt64());
            byte[] register=SlashPriorityCompatibility.Bind(SlashPriorityStub.Register,(code+0x1200).ToInt64(),code.ToInt64());
            Marshal.Copy(order,0,code,order.Length);Marshal.Copy(match,0,code+0xC00,match.Length);Marshal.Copy(register,0,code+0xD00,register.Length);Marshal.Copy(getter,0,code+0x1000,getter.Length);
            byte[] nativeMatch=Convert.FromHexString("488991800100004C8981880100004C8989900100008B81A0010000C3");
            byte[] nativeRegister=Convert.FromHexString("488991800100004C8981880100004C8B99A80000004C8B124D89134C8B52084D895308488381A800000010B878563412C3");
            Marshal.Copy(nativeMatch,0,code+0x1100,nativeMatch.Length);Marshal.Copy(nativeRegister,0,code+0x1200,nativeRegister.Length);
            if(!Native.VirtualProtectEx(process,code,0x2000,0x20,out _)||!Native.FlushInstructionCache(process,code,0x2000))throw new Win32Exception(Marshal.GetLastWin32Error());
            var fix=Marshal.GetDelegateForFunctionPointer<NativeCall>(code);var matchCall=Marshal.GetDelegateForFunctionPointer<NativeCall>(code+0xC00);var registerCall=Marshal.GetDelegateForFunctionPointer<NativeCall>(code+0xD00);
            void Apply()=>fix(input,0,0,0);
            void Unchanged(string message){byte[] before=Vector();Apply();check(Vector().SequenceEqual(before),message);}
            long[] expected=[unrelated[0],first.ToInt64(),second.ToInt64(),upper.ToInt64(),unrelated[1],unrelated[2]];
            Reset();Apply();check(Keys().SequenceEqual(expected),"mirrored held commands precede plain Z, preserving other relative order");
            check(Enumerable.Range(0,6).All(n=>Marshal.ReadInt64(registry,n*16+8)==(Marshal.ReadInt64(registry,n*16)^0x12345678)),"shared pointer control blocks move with data; no lifetime changes");
            Unchanged("ordering is idempotent");
            Reset();SetVector(second.ToInt64(),upper.ToInt64(),unrelated[0],first.ToInt64());Apply();check(Keys().SequenceEqual(new[]{second.ToInt64(),first.ToInt64(),upper.ToInt64(),unrelated[0]}),"existing mirror order retained when one command already precedes Upper");
            Reset();Q(actor,0x9838,0);Apply();check(Keys().SequenceEqual(expected),"native global manager fallback");
            foreach(int page in new[]{1,2}){Reset();I(actor,0x8DE8,page);Apply();check(Keys().SequenceEqual(expected),"current native skill page selected");}
            Reset();I(actor,0x8DE8,3);Unchanged("invalid page refused");
            Reset();Q(actor,0,actorVtable+8);Unchanged("other profession unchanged");
            Reset();Q(manager,0x118,input+8);Unchanged("foreign input owner unchanged");
            Reset();Q(skill,0x80,actor+8);Unchanged("foreign skill owner unchanged");
            Reset();Q(actor,0x6DE8+8*8,0);Unchanged("uninstantiated skill unchanged");
            Reset();I(data+0xE300,0,5);Unchanged("custom action key unchanged");
            Reset();I(data+0xE200,32,100);Unchanged("custom command timing unchanged");
            Reset();I(data+0xE400,0,0);Unchanged("non-direction held command unchanged");
            Reset();I(data+0xE410,0,3);Unchanged("duplicate mirror direction refused");
            Reset();Q(first,0x30,data+0xE408);Unchanged("multi-key held command unchanged");
            Reset();Q(upper,0x30,data+0xE424);Unchanged("custom Upper held requirement unchanged");
            Reset();Q(skill,0x1AC0,data+0xE610);Unchanged("single custom Triple command unchanged");
            Reset();Q(upperSkill,0x1AC0,data+0xE660);Unchanged("multiple Upper commands unchanged");
            Reset();SetVector(upper.ToInt64(),first.ToInt64());Unchanged("missing mirror refuses all changes");
            Reset();SetVector(upper.ToInt64(),first.ToInt64(),second.ToInt64(),first.ToInt64());Unchanged("duplicate pointer refuses all changes");
            Reset();SetVector(first.ToInt64(),second.ToInt64());Unchanged("missing Upper unchanged");
            Reset();Q(input,0xA0,0);byte[] beforeZero=new byte[64];Marshal.Copy(registry,beforeZero,0,64);Apply();var afterZero=new byte[64];Marshal.Copy(registry,afterZero,0,64);check(beforeZero.SequenceEqual(afterZero),"null registry refused");
            Reset();Q(input,0xA8,registry+0x4010);Apply();check(Marshal.ReadIntPtr(registry,16)==upper,"oversized registry refused without writes");
            Reset();I(input,0x1A0,7);long result=matchCall(input,data+0x15000,23,41);check(result==7&&Keys().SequenceEqual(expected),"native match return retained after ordering");
            check(Marshal.ReadIntPtr(input,0x180)==data+0x15000&&Marshal.ReadInt64(input,0x188)==23&&Marshal.ReadInt64(input,0x190)==41,"native match arguments forwarded unchanged");
            Reset();SetVector(unrelated[0],upper.ToInt64(),unrelated[1],first.ToInt64());Q(data+0x15000,0,second);Marshal.WriteInt64(data+0x15000,8,second.ToInt64()^0x12345678);
            result=registerCall(input,data+0x15000,23,41);
            check(result==0x12345678&&Keys().SequenceEqual(new[]{unrelated[0],first.ToInt64(),second.ToInt64(),upper.ToInt64(),unrelated[1]}),"new native registration completes before ordering, preserving return");
            check(Marshal.ReadIntPtr(input,0x180)==data+0x15000&&Marshal.ReadInt64(input,0x188)==23,"native registration arguments retained");
        }
        finally{if(data!=IntPtr.Zero)Marshal.FreeHGlobal(data);Native.VirtualFreeEx(process,code,0,0x8000);}
    }
}
