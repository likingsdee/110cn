using System.Text.Json;
using static Native;

internal static partial class Program
{
    const int DamageObserverSite=0x3DDCAA8, DamageObserverFunction=0x49296D0;
    const int DamageObserverRecordSize=512, DamageObserverContextSize=384;
    // One context argument; native returns signed64 in RAX and stores it at
    // context+110. The wrapper observes the context after this natural call.
    static void TryInstallDamageObserver(Target target)
    {
        if(target.DamageObserverChecked)return;
        if(Read(target.Handle,target.Base+DamageObserverFunction,16)?.SequenceEqual(Convert.FromHexString("405553488BEC4883EC788B8108010000"))!=true
            || Read(target.Handle,target.Base+DamageObserverSite,5)?.SequenceEqual(RelativeCall(DamageObserverSite,DamageObserverFunction))!=true)return;
        target.DamageObserverChecked=true;
        long context=0,code=0;bool changed=false;
        try {
            string output=Path.Combine(Path.GetDirectoryName(FormulaProbeRequest)!,"native-damage");Directory.CreateDirectory(output);
            context=VirtualAllocEx(target.Handle,IntPtr.Zero,0x10000,0x3000,0x04).ToInt64();
            for(long near=(target.Base+0x1D000000+0xFFFF)&~0xFFFFL;near<target.Base+0x70000000;near+=0x10000){
                code=VirtualAllocEx(target.Handle,(IntPtr)near,0x1000,0x3000,0x04).ToInt64();if(code!=0)break;
            }
            if(context==0 || code==0)throw new InvalidOperationException("damage observer allocation failed");
            byte[] stub=Convert.FromHexString(FormulaProbeStub.DamageCode);
            ReplaceFormulaBinding(stub,0x1111111111111111,target.Base+DamageObserverFunction);
            ReplaceFormulaBinding(stub,0x2222222222222222,context);
            Write(target.Handle,code,stub);Protect(target.Handle,code,0x1000,0x20);
            if(!FlushInstructionCache(target.Handle,(IntPtr)code,(nuint)stub.Length))throw new InvalidOperationException("damage observer instruction flush");
            byte[] call=RelativeCall(target.Base+DamageObserverSite,code);
            Suspend(target);
            try {
                if(Read(target.Handle,target.Base+DamageObserverSite,5)?.SequenceEqual(RelativeCall(DamageObserverSite,DamageObserverFunction))!=true)throw new InvalidOperationException("damage observer signature changed");
                changed=true;WriteCode(target.Handle,target.Base+DamageObserverSite,call);
                Write(target.Handle,context+8,BitConverter.GetBytes(1));
            } catch {if(changed)WriteCode(target.Handle,target.Base+DamageObserverSite,RelativeCall(DamageObserverSite,DamageObserverFunction));throw;}
            finally {Resume(target);}
            target.DamageObserverContext=context;target.DamageObserverOutput=output;
            File.Copy(Path.Combine(target.FormulaProbeOutput,"identity.json"),Path.Combine(output,"launch-identity.json"),true);
            File.WriteAllText(Path.Combine(output,"identity.json"),JsonSerializer.Serialize(new {
                schema=1,pid=target.Process.Id,siteRva=DamageObserverSite,functionRva=DamageObserverFunction,contextBytes=DamageObserverContextSize,
                basis="pinned mapped native direct CALL; one RCX context; signed64 RAX also written at context+110",
                scope="natural calculation return/context; not an observed HP deduction or UI acceptance",ui_status="NOT_OBSERVED"
            }));
            DamageObserverStatus(target,"READY",null);Log($"DAMAGE_OBSERVER_READY pid={target.Process.Id} output={output}");
        }catch(Exception error){
            if(target.DamageObserverContext!=0){target.DamageObserverFinished=true;try{Write(target.Handle,context+8,BitConverter.GetBytes(0));DamageObserverStatus(target,"PARTIAL",error.Message);}catch{}}
            Log("DAMAGE_OBSERVER_UNAVAILABLE "+error.Message);
        }
    }
    static void DamageObserverStatus(Target target,string state,string? reason)=>File.WriteAllText(Path.Combine(target.DamageObserverOutput,"status.json"),JsonSerializer.Serialize(new {
        schema=1,state,reason,pid=target.Process.Id,observations=target.DamageObserverRead,lost=target.DamageObserverLost,utc=DateTime.UtcNow,ui_status="NOT_OBSERVED"
    }));
    static void PollDamageObserver(Target target)
    {
        if(target.DamageObserverContext==0 || target.DamageObserverFinished || Clock.ElapsedMilliseconds<target.DamageObserverNextPoll)return;
        target.DamageObserverNextPoll=Clock.ElapsedMilliseconds+250;
        try {
            byte[] header=Read(target.Handle,target.DamageObserverContext,8)??throw new IOException("damage ring header unavailable");ulong count=BitConverter.ToUInt64(header);
            if(count>target.DamageObserverRead+64){target.DamageObserverLost+=count-target.DamageObserverRead-64;target.DamageObserverRead=count-64;}
            while(target.DamageObserverRead<count){
                ulong seq=target.DamageObserverRead+1;long address=target.DamageObserverContext+0x20+(long)((seq-1)%64)*DamageObserverRecordSize;
                byte[] raw=Read(target.Handle,address,DamageObserverRecordSize)??throw new IOException("damage record unavailable");
                if(BitConverter.ToUInt64(raw)!=seq)break;
                byte[]? commit=Read(target.Handle,address,8);if(commit==null || BitConverter.ToUInt64(commit)!=seq)break;
                byte[] ctx=raw.AsSpan(48,DamageObserverContextSize).ToArray();
                float? F(int offset){float f=BitConverter.ToSingle(ctx,offset);return float.IsFinite(f)?f:null;}
                File.AppendAllText(Path.Combine(target.DamageObserverOutput,"events.jsonl"),JsonSerializer.Serialize(new {
                    schema=1,kind="native_final_damage_return",seq,pid=target.Process.Id,utc=DateTime.UtcNow,
                    calculatedDamage=BitConverter.ToInt64(raw,8),contextDamage=BitConverter.ToInt64(ctx,0x110),
                    callerReturnRva=$"0x{BitConverter.ToInt64(raw,16)-target.Base:X}",callerRdi=$"0x{BitConverter.ToInt64(raw,24):X}",callerRsi=$"0x{BitConverter.ToInt64(raw,32):X}",
                    contextAddress=$"0x{BitConverter.ToInt64(raw,40):X}",contextHex=Convert.ToHexString(ctx),
                    inputs=new{baseDamage=F(0),damageType=ctx[5],physicalEquipment=F(0x33),magicalEquipment=F(0x37),strength=F(0x43),intelligence=F(0x47),
                        strengthRevision=F(0x129),intelligenceRevision=F(0x12D),attackMultiplier=F(0x131),damageCompression=F(0x169)},
                    scope="context after native calculation; final HP subtraction and display require same-hit evidence",ui_status="NOT_OBSERVED"
                })+Environment.NewLine);target.DamageObserverRead=seq;
            }
            bool budget=target.DamageObserverRead>=10000,ttl=Clock.ElapsedMilliseconds>=target.FormulaProbeDeadline || budget;
            if(ttl){Write(target.Handle,target.DamageObserverContext+8,BitConverter.GetBytes(0));target.DamageObserverFinished=true;}
            DamageObserverStatus(target,ttl?"COMPLETE":"READY",budget?"hit_limit; partial observations":target.DamageObserverLost>0?"ring_overrun; partial observations":ttl&&target.DamageObserverRead==0?"no observed calls":null);
        }catch(Exception error){target.DamageObserverFinished=true;try{Write(target.Handle,target.DamageObserverContext+8,BitConverter.GetBytes(0));DamageObserverStatus(target,"PARTIAL",error.Message);}catch{}Log("DAMAGE_OBSERVER_PARTIAL "+error.Message);}
    }
    static void FinishDamageObserverOnExit(Target target){if(target.DamageObserverContext==0 || target.DamageObserverFinished)return;target.DamageObserverFinished=true;try{DamageObserverStatus(target,"PARTIAL","target exited before TTL; no forced exit");}catch{}}
}
