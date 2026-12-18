using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;

internal static class ChatEnterSelfTests
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate void Probe(IntPtr widget,IntPtr state,IntPtr other);
    internal static int Run()
    {
        int count=0;
        void Check(bool value,string name){if(!value)throw new InvalidDataException("Chat Enter self-test: "+name);count++;}
        try
        {
            Boundaries(Check);Transactions(Check);Execute(Check);
            Console.WriteLine($"Chat Enter self-test: {count}/{count}; synthetic Win64 opening/held/released/submitting keys and rollback; no game accessed");
            return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }
    static void Boundaries(Action<bool,string> check)
    {
        var signatures=ChatEnterCompatibility.Signatures.Concat(ChatEnterCompatibility.Calls).ToDictionary(s=>s.Rva,s=>Convert.FromHexString(s.Bytes));
        ChatEnterCompatibility.Validate((rva,size)=>signatures[rva]);
        check(true,"matched signatures accepted");
        foreach(var entry in signatures)
            for(int index=0;index<entry.Value.Length;index++)
            {
                byte[] changed=entry.Value.ToArray();changed[index]^=1;bool refused=false;
                try{ChatEnterCompatibility.Validate((rva,size)=>rva==entry.Key?changed:signatures[rva]);}
                catch(InvalidDataException){refused=true;}
                check(refused,"each mismatched signature byte refuses installation");
            }
        foreach(byte[]? absent in new byte[]?[]{null,[],[0xE8]})
        {
            bool refused=false;
            try{ChatEnterCompatibility.Validate((rva,size)=>absent);}catch(InvalidDataException){refused=true;}
            check(refused,"unreadable and truncated signatures refused");
        }
        for(int i=0;i<3;i++)
        {
            var call=ChatEnterCompatibility.Calls[i];byte[] bytes=Convert.FromHexString(call.Bytes);
            check(bytes.Length==5&&bytes[0]==0xE8&&call.Rva+5+BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(1))==
                (i==0?0x4075850:0x50DB4A0),"complete original CALL targets");
        }
        const long image=0x140000000;
        foreach(var (start,end) in new(int,int)[]{(0x4065D50,0x40678FA),(0x4069090,0x406A04F),(0x4075850,0x4075DB0),(0x50DB4A0,0x50DB4AE)})
            foreach(var (address,active) in new(int,bool)[]{(start-1,false),(start,true),(end-1,true),(end,false)})
            {
                byte[] stack=new byte[24];BinaryPrimitives.WriteInt64LittleEndian(stack.AsSpan(8),image+address);
                check(ChatEnterCompatibility.HasActiveFrame(image,image+address,[])==active&&
                    ChatEnterCompatibility.HasActiveFrame(image,image+0x1000,stack)==active,"active instruction and return frame boundaries");
            }
    }
    static void Transactions(Action<bool,string> check)
    {
        byte[][] originals=ChatEnterCompatibility.Calls.Select(s=>Convert.FromHexString(s.Bytes)).ToArray();
        byte[][] patches=[[0xE8,1,2,3,4],[0xE8,5,6,7,8],[0xE8,9,10,11,12]];
        byte[][] memory=originals.Select(x=>x.ToArray()).ToArray();
        ChatEnterCompatibility.ApplyCalls(patches,(i,b)=>memory[i]=b.ToArray(),i=>memory[i]);
        check(memory.Zip(patches).All(p=>p.First.SequenceEqual(p.Second)),"all three calls installed");
        for(int bad=0;bad<3;bad++)
        {
            memory=originals.Select(x=>x.ToArray()).ToArray();memory[bad][0]^=1;int writes=0;bool refused=false;
            try{ChatEnterCompatibility.ApplyCalls(patches,(i,b)=>writes++,i=>memory[i]);}catch(InvalidDataException){refused=true;}
            check(refused&&writes==0,"any initial mismatch refuses the entire set before writing");
        }
        for(int bad=0;bad<3;bad++)
            foreach(bool readback in new[]{false,true})
            {
                memory=originals.Select(x=>x.ToArray()).ToArray();bool injected=false;Exception? observed=null;
                var failure=new IOException("partial write");
                try
                {
                    ChatEnterCompatibility.ApplyCalls(patches,(i,b)=>
                    {
                        if(i==bad&&!injected&&!readback){injected=true;b.AsSpan(0,2).CopyTo(memory[i]);throw failure;}
                        memory[i]=b.ToArray();
                    },i=>
                    {
                        if(i==bad&&!injected&&readback&&memory[i].SequenceEqual(patches[i])){injected=true;return new byte[5];}
                        return memory[i];
                    });
                }
                catch(Exception error){observed=error;}
                check(observed is IOException&&(readback||ReferenceEquals(observed,failure))&&
                    memory.Zip(originals).All(p=>p.First.SequenceEqual(p.Second)),"every partial write/readback failure restores the entire touched set");
            }
        memory=originals.Select(x=>x.ToArray()).ToArray();bool failed=false;Exception? unsafeFailure=null;List<int> restored=[];
        try
        {
            ChatEnterCompatibility.ApplyCalls(patches,(i,b)=>
            {
                if(!failed&&i==2){failed=true;throw new IOException("installation");}
                if(failed){restored.Add(i);if(i==1)throw new IOException("rollback");}
                memory[i]=b.ToArray();
            },i=>memory[i]);
        }
        catch(Exception error){unsafeFailure=error;}
        check(unsafeFailure is ChatEnterRollbackException aggregate&&aggregate.InnerExceptions.Count==2&&restored.SequenceEqual(new[]{2,1,0}),
            "unverified rollback retains failures and still attempts every earlier restoration");
    }
    static void Execute(Action<bool,string> check)
    {
        // Independent Win64 probe freezes caller registers/locals and lets the
        // native substitutes overwrite every shadow slot and volatile register.
        const string probeHex="5355565741544155415641574883EC584889D6488974244048892648894E084C89461049B9EFCDAB89674523014C894E1848B8E0AC6824DF9B571348894424204889442428488944243048BB887766554433221148BD998877665544332248BFAA9988776655443349BCBBAA99887766554449BDCCBBAA998877665549BEDDCCBBAA9988776649BFEEDDCCBBAA998877E86B0300004889742438488B742440488946204889562848894E304C8946384C894E404C8956484C895E504889665848895E6048896E6848897E704C8966784C89AE800000004C89B6880000004C89BE90000000488B44242048898698000000488B442428488986A0000000F30F7F86A8000000488B442438488986F8000000488B442430488986000100004883C458415F415E415D415C5F5E5D5BC3";
        const string nativeOpen="4989D249898AB80000004989A2C800000041FF82D00000004D8982D80000004D898AE0000000498992E80000004C8B99C00200008A41084188838800000048B8EFCDAB8967452301488944240848894424104889442418488944242048B9121212121212121248BA232323232323232349B8343434343434343449B9454545454545454549BB676767676767676748B808F7E6D5C4B3A271C3";
        const string nativeSubmit="4989D249898AB80000004989A2C800000041FF82D00000004D8982D80000004D898AE0000000498992E80000000FB68151040000C6815104000000498982C000000048B8EFCDAB8967452301488944240848894424104889442418488944242048B9121212121212121248BA232323232323232349B8343434343434343449B9454545454545454549BB6767676767676767498B82C0000000C3";
        IntPtr process=new(-1),code=Native.VirtualAllocEx(process,IntPtr.Zero,0x2000,0x3000,4),data=IntPtr.Zero;
        if(code==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            data=Marshal.AllocHGlobal(0x3000);Marshal.Copy(new byte[0x3000],0,data,0x3000);
            IntPtr input=data,inner=data+0x1000,edit=data+0x1400,panel=data+0x1A00,inputGlobal=data+0x1B00,state=data+0x1C00,latch=data+0x1E00,other=data+0x1F00;
            Marshal.WriteIntPtr(inner,0x2C0,panel);Marshal.WriteIntPtr(inputGlobal,input);Marshal.WriteInt32(input,0x358,0x1C);
            byte[] Bind(string hex,long native)
            {
                byte[] bytes=Convert.FromHexString(hex);
                foreach(var (needle,value) in new(long,long)[]{(0x1111111111111111,native),(0x2222222222222222,latch.ToInt64()),(0x3333333333333333,inputGlobal.ToInt64())})
                    for(int i=0;i+8<=bytes.Length;i++)
                        if(bytes.AsSpan(i,8).SequenceEqual(BitConverter.GetBytes(needle)))BitConverter.GetBytes(value).CopyTo(bytes,i);
                return bytes;
            }
            for(int i=0;i<2;i++)
            {
                IntPtr region=code+i*0x1000;
                byte[] probe=Convert.FromHexString(probeHex),stub=Bind(i==0?ChatEnterStub.Open:ChatEnterStub.Submit,(region+0x800).ToInt64()),native=Convert.FromHexString(i==0?nativeOpen:nativeSubmit);
                Marshal.Copy(probe,0,region,probe.Length);Marshal.Copy(stub,0,region+0x400,stub.Length);Marshal.Copy(native,0,region+0x800,native.Length);
            }
            if(!Native.VirtualProtectEx(process,code,0x2000,0x20,out _)||!Native.FlushInstructionCache(process,code,0x2000))throw new Win32Exception(Marshal.GetLastWin32Error());
            Probe open=Marshal.GetDelegateForFunctionPointer<Probe>(code),submit=Marshal.GetDelegateForFunctionPointer<Probe>(code+0x1000);
            long Call(Probe invoke,IntPtr obj)
            {
                Marshal.Copy(new byte[0x110],0,state,0x110);invoke(obj,state,other);
                check(Marshal.ReadInt32(state,0xD0)==1&&Marshal.ReadIntPtr(state,0xB8)==obj&&Marshal.ReadIntPtr(state,0xE8)==state&&
                    Marshal.ReadIntPtr(state,0xD8)==other&&Marshal.ReadInt64(state,0xE0)==0x0123456789ABCDEF,"native called exactly once with original arguments");
                check((Marshal.ReadInt64(state,0xC8)&15)==8&&Marshal.ReadInt64(state)==Marshal.ReadInt64(state,0x58)&&
                    Marshal.ReadInt64(state,0x98)==0x13579BDF2468ACE0&&Marshal.ReadInt64(state,0xA0)==0x13579BDF2468ACE0&&
                    Marshal.ReadInt64(state,0x100)==0x13579BDF2468ACE0,"Win64 stack alignment, shadow space and caller locals retained");
                check(Marshal.ReadInt64(state,0x60)==0x1122334455667788&&Marshal.ReadInt64(state,0x68)==0x2233445566778899&&
                    Marshal.ReadInt64(state,0x70)==0x33445566778899AA&&Marshal.ReadInt64(state,0x78)==0x445566778899AABB&&
                    Marshal.ReadInt64(state,0x80)==0x5566778899AABBCC&&Marshal.ReadInt64(state,0x88)==0x66778899AABBCCDD&&
                    Marshal.ReadInt64(state,0x90)==0x778899AABBCCDDEE&&Marshal.ReadIntPtr(state,0xF8)==state,"all nonvolatile registers retained");
                return Marshal.ReadInt64(state,0x20);
            }
            long Submit(byte pending)
            {
                Marshal.WriteByte(edit,0x451,pending);long result=Call(submit,edit);
                check(Marshal.ReadByte(edit,0x451)==0,"original getter always drains submit flag");return result;
            }
            void Open(byte visible)
            {
                Marshal.WriteByte(inner,8,visible);
                check(Call(open,inner)==0x71A2B3C4D5E6F708&&Marshal.ReadByte(panel,0x88)==visible&&Marshal.ReadByte(latch)==visible,
                    "original opening result and actual panel visibility determine latch");
            }
            Open(0);check(Submit(1)==1,"rejected opening leaves native submit behavior");
            foreach(int mapping in new[]{0x1C,0x30,0x9C})
            {
                Marshal.WriteInt32(input,0x358,mapping);Marshal.WriteByte(input,0x115+mapping,0x80);Open(1);
                for(int frame=0;frame<4;frame++)check(Submit(1)==0&&Marshal.ReadByte(latch)==1,"opening Enter and held repeats do not submit");
                check(Submit(0)==0&&Marshal.ReadByte(latch)==1,"empty poll while held keeps latch");
                Marshal.WriteByte(input,0x115+mapping,0);
                check(Submit(1)==0&&Marshal.ReadByte(latch)==0,"release drains delayed opening event and clears latch");
                Marshal.WriteByte(input,0x115+mapping,0x80);
                check(Submit(1)==1&&Submit(0)==0,"next press retains native submit and one-shot consumption");
                Marshal.WriteByte(input,0x115+mapping,0);
            }
            Marshal.WriteInt32(input,0x358,0x1C);Marshal.WriteByte(input,0x1B1,0x80);Open(1);
            check(Submit(1)==0&&Marshal.ReadByte(latch)==1,"numpad Enter remains held with normal Enter released");
            Marshal.WriteByte(input,0x1B1,0);check(Submit(1)==0&&Marshal.ReadByte(latch)==0,"numpad release clears latch");
            Open(1);Marshal.WriteInt32(input,0x358,0x100);check(Submit(1)==0&&Marshal.ReadByte(latch)==0,"invalid mapping does not read beyond input array");
            Open(1);Marshal.WriteIntPtr(inputGlobal,IntPtr.Zero);check(Submit(1)==0&&Marshal.ReadByte(latch)==0,"missing input manager clears latch safely");
            check(Submit(1)==1,"cleared latch resumes original native behavior");
        }
        finally{if(data!=IntPtr.Zero)Marshal.FreeHGlobal(data);Native.VirtualFreeEx(process,code,0,0x8000);}
    }
}
