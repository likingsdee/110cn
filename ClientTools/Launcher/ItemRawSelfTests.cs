using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;

internal static class ItemRawSelfTests
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int Reader(IntPtr destination,int length);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int Classifier(uint template);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int Reject(int length);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate void Probe(IntPtr destination,IntPtr observations);
    // Save RBX/RSI/RDI, reserve32B shadow space, record RSP/RBX/RSI around the actual production stub.
    const string ProbeCode="5356574883EC204889D748BB887766554433221148BE9988776655443322488927BA9900000048B86666666666666666FFD04889670848895F10488977188947204883C4205F5E5BC3";

    internal static int Run()
    {
        int count=0;
        void Check(bool value,string label){if(!value)throw new InvalidDataException("Item raw self-test: "+label);count++;}
        try
        {
            Execute(Check);Installation(Check);Readiness(Check);
            Console.WriteLine($"ITEM_RAW_SELF_TEST_OK {count}/{count}; synthetic Win64 decode, no game launched");return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }

    static void Readiness(Action<bool,string> check)
    {
        var original=ItemRawCompatibility.Signatures.ToDictionary(row=>row.Rva,row=>Convert.FromHexString(row.Bytes));
        var logs=new List<string>();var wait=new ItemRawReadiness();
        check(!wait.Check((_,_)=>null,100,120000,7,logs.Add),"unreadable initialization waits instead of aborting");
        check(wait.NextPoll==150,"retry is paced without blocking initialization");
        check(!wait.Check((rva,_)=>rva==ItemRawCompatibility.ClassifierRva?new byte[3]:original[rva],150,120000,7,logs.Add),"partial initialization still waits");
        check(logs.Count==1,"wait logs are rate limited");
        check(wait.Check((rva,_)=>original[rva],200,120000,7,logs.Add),"later matching bytes recover");
        check(logs[^1].Contains("READY pid=7")&&logs[^1].Contains("attempts=3"),"recovery logs process and attempts");
        foreach(bool unreadable in new[]{true,false})
        {
            logs.Clear();wait=new();
            byte[]? ReadBad(int rva,int size)=>unreadable?null:new byte[size];
            check(!wait.Check(ReadBad,0,120000,8,logs.Add),"persistent mismatch initially waits");
            check(!wait.Check(ReadBad,14999,120000,8,logs.Add),"mismatch cannot authorize installation before timeout");
            bool rejected=false;
            try{wait.Check(ReadBad,15000,120000,8,logs.Add);}
            catch(InvalidDataException error){rejected=error.Message.Contains("rva=5078CC0")&&error.Message.Contains("expected=")&&error.Message.Contains("actual=");}
            check(rejected&&logs[^1].StartsWith("ITEM_RAW_NATIVE_TIMEOUT"),"persistent mismatch times out with full evidence");
        }
        wait=new();logs.Clear();wait.Check((_,_)=>null,119950,120000,9,logs.Add);
        bool deadline=false;try{wait.Check((_,_)=>null,120000,120000,9,logs.Add);}catch(InvalidDataException){deadline=true;}
        check(deadline,"retry does not extend the overall startup deadline");
        var independent=new ItemRawReadiness();
        check(independent.Check((rva,_)=>original[rva],120001,130000,10,logs.Add),"new process has independent readiness state");
    }

    static void Execute(Action<bool,string> check)
    {
        IntPtr process=new(-1),code=VirtualAllocEx(process,IntPtr.Zero,4096,0x3000,4);
        if(code==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
        IntPtr state=Marshal.AllocHGlobal(16),input=Marshal.AllocHGlobal(2048),output=Marshal.AllocHGlobal(169),observations=Marshal.AllocHGlobal(40);
        int readerCalls=0,classifierCalls=0,rejectCalls=0,lastLength=0,space=47;uint classified=0;bool readerOverrun=false;
        Reader reader=(destination,length)=>
        {
            readerCalls++;lastLength=length;int remaining=Marshal.ReadInt32(state);
            if(length<0||length>remaining){readerOverrun=true;return 0;}
            var bytes=new byte[length];IntPtr cursor=Marshal.ReadIntPtr(state,8);Marshal.Copy(cursor,bytes,0,length);
            Marshal.Copy(bytes,0,destination,length);Marshal.WriteIntPtr(state,8,cursor+length);Marshal.WriteInt32(state,remaining-length);return 1;
        };
        Classifier classifier=template=>{classifierCalls++;classified=template;return space;};
        Reject reject=length=>{rejectCalls++;lastLength=length;int remaining=Marshal.ReadInt32(state)-length;Marshal.WriteInt32(state,remaining);return remaining>=0?1:0;};
        try
        {
            byte[] stub=BindFixture(Convert.FromHexString(Stubs.ItemRaw119),Marshal.GetFunctionPointerForDelegate(reader),state,state+8,
                Marshal.GetFunctionPointerForDelegate(classifier),Marshal.GetFunctionPointerForDelegate(reject));
            byte[] probe=Replace(Convert.FromHexString(ProbeCode),0x6666666666666666,code.ToInt64()+0x200);
            check(stub.Length<=SceneCompatLayout.SlotBytes&&probe.Length<0x200,"machine code fits unchanged scene slots");
            Marshal.Copy(probe,0,code,probe.Length);Marshal.Copy(stub,0,code+0x200,stub.Length);
            if(!VirtualProtectEx(process,code,4096,0x20,out _)||!FlushInstructionCache(process,code,4096))throw new Win32Exception();
            var run=Marshal.GetDelegateForFunctionPointer<Probe>(code);
            byte[] Raw(uint template,int length)
            {
                var bytes=Enumerable.Range(0,length).Select(i=>(byte)(i*17+3)).ToArray();BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(2),template);return bytes;
            }
            void Reset(byte[] bytes,int remaining,int nativeSpace,bool nullCursor=false)
            {
                Marshal.Copy(bytes,0,input,bytes.Length);Marshal.WriteIntPtr(state,8,nullCursor?IntPtr.Zero:input);Marshal.WriteInt32(state,remaining);
                Marshal.Copy(Enumerable.Repeat((byte)0xA5,169).ToArray(),0,output,169);Marshal.Copy(new byte[40],0,observations,40);
                readerCalls=classifierCalls=rejectCalls=lastLength=0;classified=0;space=nativeSpace;readerOverrun=false;
            }
            void Invoke(bool accepted,string label)
            {
                run(output,observations);
                check((Marshal.ReadInt32(observations,32)&255)==(accepted?1:0),label+" native bool result");
                check(Marshal.ReadInt64(observations)==Marshal.ReadInt64(observations,8)
                    &&Marshal.ReadInt64(observations,16)==0x1122334455667788
                    &&Marshal.ReadInt64(observations,24)==0x2233445566778899,label+" Win64 stack/RBX/RSI preserved");
                check(!readerOverrun,label+" no raw reader overrun");
            }
            foreach(var (label,nativeSpace,length,template) in new (string,int,int,uint)[]{
                ("Odd",47,153,0x12345678),("Compass",48,153,0x87654321),
                ("ordinary",0,119,100),("rune",46,119,0x12345678),("unrelated space49",49,119,0x87654321),
                ("missing template",-1,119,123),("gold",48,119,0),("clear row",47,119,uint.MaxValue)})
            {
                var bytes=Raw(template,length);Reset(bytes,length,nativeSpace);Invoke(true,label);
                check(readerCalls==1&&lastLength==length&&rejectCalls==0,label+" exact single read length");
                check(template is 0 or uint.MaxValue?classifierCalls==0:classifierCalls==1&&classified==template,label+" native classification or explicit empty/gold sentinel");
                check(Marshal.ReadInt32(state)==0&&Marshal.ReadIntPtr(state,8)==input+length,label+" exact cursor and remaining");
                byte[] actual=new byte[169];Marshal.Copy(output,actual,0,actual.Length);
                check(actual.AsSpan(0,length).SequenceEqual(bytes)&&actual.AsSpan(length).ToArray().All(b=>b==0xA5),label+" full native fields and destination guard");
            }
            foreach(int nativeSpace in new[]{0,46,49})
            {
                byte[] compact=Raw(100,123);BinaryPrimitives.WriteUInt16LittleEndian(compact,0x8009);
                new byte[]{1,42,105,0}.CopyTo(compact,119);
                Reset(compact,123,nativeSpace);Invoke(true,"compact selection "+nativeSpace);
                check(readerCalls==2&&lastLength==4&&rejectCalls==0,"compact selection reads119 then4");
                check(Marshal.ReadInt32(state)==0&&Marshal.ReadIntPtr(state,8)==input+123,"compact selection consumes exact123");
                byte[] actual=new byte[169];Marshal.Copy(output,actual,0,actual.Length);
                var expected=Enumerable.Repeat((byte)0xA5,169).ToArray();compact.AsSpan(0,119).CopyTo(expected);
                BinaryPrimitives.WriteUInt16LittleEndian(expected,9);compact.AsSpan(119,4).CopyTo(expected.AsSpan(0x90));
                check(actual.SequenceEqual(expected),"compact selection clears wire marker and writes only native90..93");
                for(int remaining=119;remaining<123;remaining++)
                {
                    Reset(compact,remaining,nativeSpace);Invoke(false,"truncated compact selection "+remaining);
                    check(readerCalls==0&&rejectCalls==1&&lastLength==123&&Marshal.ReadIntPtr(state,8)==input,
                        "truncated compact selection rejects before any advance");
                    Marshal.Copy(output,actual,0,actual.Length);check(actual.All(value=>value==0xA5),"truncated compact selection preserves destination");
                }
            }
            foreach(int nativeSpace in new[]{47,48})
            {
                byte[] invalid=Raw(100,153);BinaryPrimitives.WriteUInt16LittleEndian(invalid,0x8009);
                Reset(invalid,153,nativeSpace);Invoke(false,"native153 rejects compact marker "+nativeSpace);
                check(readerCalls==0&&rejectCalls==1&&Marshal.ReadIntPtr(state,8)==input,"marked native153 leaves source cursor unchanged");
                byte[] actual=new byte[169];Marshal.Copy(output,actual,0,actual.Length);
                check(actual.All(value=>value==0xA5),"marked native153 preserves destination");
            }
            foreach(var (remaining,nativeSpace,required) in new[]{(0,47,119),(118,47,119),(-1,48,119),(119,47,153),(152,47,153),(152,48,153)})
            {
                Reset(Raw(123,153),remaining,nativeSpace,remaining<119);Invoke(false,"truncated "+remaining+"/"+nativeSpace);
                check(readerCalls==0&&rejectCalls==1&&lastLength==required,"truncated row only invokes native failure counter");
                check(classifierCalls==(remaining<119?0:1),"short legacy prefix does not peek or classify");
                check(Marshal.ReadIntPtr(state,8)==(remaining<119?IntPtr.Zero:input)&&Marshal.ReadInt32(state)==remaining-required,"truncated row leaves cursor and records native failure");
                byte[] actual=new byte[169];Marshal.Copy(output,actual,0,actual.Length);check(actual.All(b=>b==0xA5),"truncated row does not modify destination");
            }
            (int Space,int Length)[] rows=[(0,119),(47,153),(48,153),(0,119),(47,153)];
            var packet=rows.SelectMany((row,index)=>Raw((uint)(index+100),row.Length)).Concat(new byte[]{0xDE,0xAD,0xBE,0xEF}).ToArray();
            Reset(packet,packet.Length,0);int consumed=0;
            foreach(var row in rows)
            {
                space=row.Space;Invoke(true,"mixed row");consumed+=row.Length;
                check(Marshal.ReadIntPtr(state,8)==input+consumed,"mixed packet retains row boundaries");
            }
            check(readerCalls==rows.Length&&classifierCalls==rows.Length&&rejectCalls==0&&Marshal.ReadInt32(state)==4,"mixed lengths retain the exact following field");
            byte[] footer=new byte[4];Marshal.Copy(Marshal.ReadIntPtr(state,8),footer,0,4);check(footer.SequenceEqual(new byte[]{0xDE,0xAD,0xBE,0xEF}),"following field byte identity");
            byte[] selectedRow=Raw(100,123);BinaryPrimitives.WriteUInt16LittleEndian(selectedRow,0x8009);
            rows=[(0,123),(47,153),(0,119),(48,153),(0,123)];
            packet=rows.SelectMany(row=>row.Length==123?selectedRow:Raw(100,row.Length)).Concat(footer).ToArray();
            Reset(packet,packet.Length,0);consumed=0;
            foreach(var row in rows){space=row.Space;Invoke(true,"mixed compact row");consumed+=row.Length;check(Marshal.ReadIntPtr(state,8)==input+consumed,"mixed compact preserves boundary");}
            check(Marshal.ReadInt32(state)==4,"mixed compact retains following field");
        }
        finally
        {
            GC.KeepAlive(reader);GC.KeepAlive(classifier);GC.KeepAlive(reject);
            Marshal.FreeHGlobal(state);Marshal.FreeHGlobal(input);Marshal.FreeHGlobal(output);Marshal.FreeHGlobal(observations);VirtualFreeEx(process,code,0,0x8000);
        }
    }

    static void Installation(Action<bool,string> check)
    {
        ItemRawCompatibility.ValidateRegistry(SceneCompatSites.Values);check(true,"only ground drops and compass details use legacy widths");
        var signatures=ItemRawCompatibility.Signatures.ToDictionary(row=>row.Rva,row=>Convert.FromHexString(row.Bytes));
        ItemRawCompatibility.ValidateOriginal((rva,size)=>signatures[rva]);check(true,"matched classifier/cursor/failure helpers accepted");
        foreach(var row in signatures)
            for(int index=0;index<row.Value.Length;index++)
            {
                var bad=row.Value.ToArray();bad[index]^=1;bool rejected=false;
                try{ItemRawCompatibility.ValidateOriginal((rva,size)=>rva==row.Key?bad:signatures[rva]);}catch(InvalidDataException){rejected=true;}
                check(rejected,"every helper signature byte rejects mutation");
            }
        bool unreadable=false;try{ItemRawCompatibility.ValidateOriginal((rva,size)=>null);}catch(InvalidDataException){unreadable=true;}
        check(unreadable,"unreadable native helper rejects installation");
        string diagnostic="";
        try{ItemRawCompatibility.ValidateOriginal((rva,size)=>null);}catch(InvalidDataException error){diagnostic=error.Message;}
        check(diagnostic.Contains("rva=5078CC0")&&diagnostic.Contains("expected=")&&diagnostic.Contains("actual=UNREADABLE"),"failure identifies native address, expected bytes and unreadable memory");
        foreach(string fault in new[]{"missing","extra","reader","ordinary"})
        {
            var sites=SceneCompatSites.Values.ToList();int index=sites.FindIndex(row=>row.Rva==0x33E9385);
            switch(fault)
            {
                case "missing":sites.RemoveAt(index);break;
                case "extra":sites.Add((1,"E800000000",Stubs.ItemRaw119,0x5078CC0));break;
                case "reader":sites[index]=(sites[index].Rva,sites[index].Expected,sites[index].Stub,0x5078CA0);break;
                case "ordinary":sites[index]=(sites[index].Rva,sites[index].Expected,Stubs.Absent8,sites[index].Target);break;
            }
            bool rejected=false;try{ItemRawCompatibility.ValidateRegistry(sites);}catch(InvalidDataException){rejected=true;}check(rejected,"registry rejects "+fault);
        }
        const long image=0x140000000;
        var expected=BindFixture(Convert.FromHexString(Stubs.ItemRaw119),new(image+0x5078CC0),new(image+0xA5FE7B4),new(image+0xA5FE7C0),new(image+0x30D8D90),new(image+0x5078620));
        check(ItemRawCompatibility.Build(image).SequenceEqual(expected),"production binding matches all five exact native addresses");
        foreach(long marker in new[]{0x1111111111111111L,0x2222222222222222L,0x3333333333333333L,0x4444444444444444L,0x5555555555555555L})
        {
            var bad=Convert.FromHexString(Stubs.ItemRaw119);int offset=bad.AsSpan().IndexOf(BitConverter.GetBytes(marker));
            check(offset>=0,"native binding placeholder exists");bad[offset]^=1;bool rejected=false;
            try{ItemRawCompatibility.Bind(bad,image);}catch(InvalidDataException){rejected=true;}check(rejected,"corrupted binding cannot leave an unresolved native address");
        }
        bool oversized=false;try{ItemRawCompatibility.Bind(new byte[SceneCompatLayout.SlotBytes+1],image);}catch(InvalidDataException){oversized=true;}
        check(oversized,"binding rejects slot overflow");
    }

    static byte[] BindFixture(byte[] bytes,IntPtr reader,IntPtr remaining,IntPtr cursor,IntPtr classifier,IntPtr reject)
    {
        foreach(var (marker,address) in new[]{(0x1111111111111111L,reader),(0x2222222222222222L,remaining),(0x3333333333333333L,cursor),
            (0x4444444444444444L,classifier),(0x5555555555555555L,reject)})bytes=Replace(bytes,marker,address.ToInt64());
        return bytes;
    }
    static byte[] Replace(byte[] bytes,long marker,long value)
    {
        var pattern=BitConverter.GetBytes(marker);for(int offset=0;offset<=bytes.Length-8;offset++)
            if(bytes.AsSpan(offset,8).SequenceEqual(pattern)){BitConverter.GetBytes(value).CopyTo(bytes,offset);offset+=7;}return bytes;
    }
    [DllImport("kernel32.dll",SetLastError=true)]static extern IntPtr VirtualAllocEx(IntPtr process,IntPtr address,nuint size,uint allocation,uint protect);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool VirtualProtectEx(IntPtr process,IntPtr address,nuint size,uint protect,out uint previous);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool VirtualFreeEx(IntPtr process,IntPtr address,nuint size,uint free);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool FlushInstructionCache(IntPtr process,IntPtr address,nuint size);
}
