using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using static Native;

internal static partial class Program
{
    static string FormulaProbeRequest = "";
    static readonly int[] FormulaProbeSites = [0x3C7C7BE,0x3C7CF2B,0x492AA50];
    const int FormulaGuardReader = 0x5070B70;
    const int FormulaRecordSize = 32, FormulaRecordCount = 64;

    // This observer replaces only verified CALLs to the same reader. It
    // records the result of naturally occurring calls; it never calls a stat
    // getter itself or edits game parameters, damage, HP, resources or packets.
    static void TryInstallFormulaProbe(Target target)
    {
        if (FormulaProbeRequest.Length == 0 || target.FormulaProbeChecked) return;
        if(Read(target.Handle,target.Base+FormulaGuardReader,16)?.SequenceEqual(Convert.FromHexString("40538B01488BD9448BC8440FB7D0488B"))!=true) return;
        if (!FormulaProbeSites.All(site => Read(target.Handle,target.Base+site,5)?.SequenceEqual(RelativeCall(site,FormulaGuardReader)) == true)) return;
        target.FormulaProbeChecked = true;
        long context=0,code=0;
        var changed=new List<int>();
        try
        {
            using var document=JsonDocument.Parse(File.ReadAllText(FormulaProbeRequest));
            var request=document.RootElement;
            if(request.GetProperty("schema").GetInt32()!=1 || request.GetProperty("kind").GetString()!="formula-constants") throw new InvalidDataException("formula probe request schema");
            int seconds=request.GetProperty("seconds").GetInt32();
            if(seconds is <1 or >1200) throw new InvalidDataException("formula probe TTL");
            string session=Path.GetDirectoryName(FormulaProbeRequest)!;
            string diagnostics=Path.GetFullPath(Path.Combine(Project,"Work","Diagnostics"))+Path.DirectorySeparatorChar;
            if(!session.StartsWith(diagnostics,StringComparison.OrdinalIgnoreCase) || Path.GetDirectoryName(session)!=diagnostics.TrimEnd(Path.DirectorySeparatorChar)) throw new InvalidDataException("formula probe session outside diagnostic root");
            string output=Path.Combine(session,"native-formula");Directory.CreateDirectory(output);
            context=VirtualAllocEx(target.Handle,IntPtr.Zero,0x1000,0x3000,0x04).ToInt64();
            // The existing native CALL has a signed 32-bit displacement.
            // Allocate explicitly within its reach, as the other launcher stubs do.
            for(long near=(target.Base+0x1C000000+0xFFFF)&~0xFFFFL;near<target.Base+0x70000000;near+=0x10000) {
                code=VirtualAllocEx(target.Handle,(IntPtr)near,0x1000,0x3000,0x04).ToInt64();
                if(code!=0)break;
            }
            if(context==0 || code==0) throw new InvalidOperationException("formula probe allocation failed");
            byte[] stub=Convert.FromHexString(FormulaProbeStub.Code);
            ReplaceFormulaBinding(stub,0x1111111111111111,target.Base+FormulaGuardReader);
            ReplaceFormulaBinding(stub,0x2222222222222222,context);
            Write(target.Handle,code,stub);Protect(target.Handle,code,0x1000,0x20);
            if(!FlushInstructionCache(target.Handle,(IntPtr)code,(nuint)stub.Length)) throw new InvalidOperationException("formula probe code flush");
            foreach(int site in FormulaProbeSites)
                if(Math.Abs(code-(target.Base+site+5))>int.MaxValue) throw new InvalidOperationException("formula probe CALL displacement range");
            Suspend(target);
            try
            {
                foreach(int site in FormulaProbeSites)
                {
                    if(Read(target.Handle,target.Base+site,5)?.SequenceEqual(RelativeCall(site,FormulaGuardReader))!=true) throw new InvalidOperationException("formula probe signature changed");
                    changed.Add(site);WriteCode(target.Handle,target.Base+site,RelativeCall(target.Base+site,code));
                }
                Write(target.Handle,context+8,BitConverter.GetBytes(1));
            }
            catch { foreach(int site in changed) WriteCode(target.Handle,target.Base+site,RelativeCall(site,FormulaGuardReader));throw; }
            finally { Resume(target); }
            target.FormulaProbeContext=context;target.FormulaProbeOutput=output;
            target.FormulaProbeDeadline=Clock.ElapsedMilliseconds+seconds*1000L;
            File.WriteAllText(Path.Combine(output,"identity.json"),JsonSerializer.Serialize(new {
                schema=1,kind="naturally-executed-guard-reader",pid=target.Process.Id,createdUtc=target.Process.StartTime.ToUniversalTime(),
                client=Path.Combine(Client,"DNF.exe"),clientSha256=FormulaFileSha(Path.Combine(Client,"DNF.exe")),
                launcherSha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Environment.ProcessPath!))),
                imageBase=$"0x{target.Base:X}",readerRva=FormulaGuardReader,sites=FormulaProbeSites,seconds,
                signatureBasis="pinned client; mapped runtime unwind and direct CALL target; exact runtime CALL revalidated under suspension",
                scope="plaintext output only; not a final damage or HP deduction call trace",ui_status="NOT_OBSERVED"
            },new JsonSerializerOptions{WriteIndented=true}));
            WriteFormulaProbeStatus(target,"READY",null);
            Log($"FORMULA_PROBE_READY pid={target.Process.Id} output={output}");
        }
        catch(Exception error)
        {
            if(target.FormulaProbeContext!=0) {
                target.FormulaProbeFinished=true;
                try {Write(target.Handle,context+8,BitConverter.GetBytes(0));WriteFormulaProbeStatus(target,"PARTIAL",error.Message);}catch { }
            }
            Log("FORMULA_PROBE_UNAVAILABLE "+error.Message);
        }
    }

    static void ReplaceFormulaBinding(byte[] code,long marker,long value)
    {
        byte[] pattern=BitConverter.GetBytes(marker);int count=0;
        for(int i=0;i<=code.Length-8;i++) if(code.AsSpan(i,8).SequenceEqual(pattern)) {BitConverter.GetBytes(value).CopyTo(code,i);count++;}
        if(count!=1) throw new InvalidDataException("formula stub binding count");
    }
    static string FormulaFileSha(string path) {using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream));}
    static void WriteFormulaProbeStatus(Target target,string state,string? reason)
        => File.WriteAllText(Path.Combine(target.FormulaProbeOutput,"status.json"),JsonSerializer.Serialize(new {
            schema=1,state,reason,pid=target.Process.Id,observations=target.FormulaProbeRead,
            lost=target.FormulaProbeLost,utc=DateTime.UtcNow,ui_status="NOT_OBSERVED"
        },new JsonSerializerOptions{WriteIndented=true}));

    static void PollFormulaProbe(Target target)
    {
        if(target.FormulaProbeContext==0 || target.FormulaProbeFinished || Clock.ElapsedMilliseconds<target.FormulaProbeNextPoll) return;
        target.FormulaProbeNextPoll=Clock.ElapsedMilliseconds+250;
        try
        {
            byte[] raw=Read(target.Handle,target.FormulaProbeContext,0x20+FormulaRecordCount*FormulaRecordSize) ?? throw new IOException("formula ring read unavailable");
            ulong count=BitConverter.ToUInt64(raw);
            if(count>target.FormulaProbeRead+FormulaRecordCount) {target.FormulaProbeLost+=count-target.FormulaProbeRead-FormulaRecordCount;target.FormulaProbeRead=count-FormulaRecordCount;}
            while(target.FormulaProbeRead<count)
            {
                ulong seq=target.FormulaProbeRead+1;int offset=0x20+(int)((seq-1)%FormulaRecordCount)*FormulaRecordSize;
                if(BitConverter.ToUInt64(raw,offset)!=seq) break; // Writer has reserved but not committed this slot.
                byte[]? committed=Read(target.Handle,target.FormulaProbeContext+offset,8);
                if(committed==null || BitConverter.ToUInt64(committed)!=seq) break;
                uint bits=BitConverter.ToUInt32(raw,offset+16);float value=BitConverter.UInt32BitsToSingle(bits);
                long address=BitConverter.ToInt64(raw,offset+8),caller=BitConverter.ToInt64(raw,offset+24);
                File.AppendAllText(Path.Combine(target.FormulaProbeOutput,"events.jsonl"),JsonSerializer.Serialize(new {
                    schema=1,kind="formula_constant",seq,pid=target.Process.Id,utc=DateTime.UtcNow,
                    guardAddress=$"0x{address:X}",guardRva=$"0x{address-target.Base:X}",bits=$"0x{bits:X8}",
                    value=float.IsFinite(value)?(float?)value:null,callerReturnRva=$"0x{caller-target.Base:X}",
                    source="naturally executed native guard reader output",scope="no final damage/HP correlation",ui_status="NOT_OBSERVED"
                })+Environment.NewLine);
                target.FormulaProbeRead=seq;
            }
            bool budget=target.FormulaProbeRead>=10000;
            bool ttl=Clock.ElapsedMilliseconds>=target.FormulaProbeDeadline || budget;
            if(ttl) { Write(target.Handle,target.FormulaProbeContext+8,BitConverter.GetBytes(0));target.FormulaProbeFinished=true; }
            WriteFormulaProbeStatus(target,ttl?"COMPLETE":"READY",budget?"hit_limit; partial observations":target.FormulaProbeLost>0?"ring_overrun; partial observations":ttl&&target.FormulaProbeRead==0?"no observed calls":null);
        }
        catch(Exception error)
        {
            target.FormulaProbeFinished=true;
            try {Write(target.Handle,target.FormulaProbeContext+8,BitConverter.GetBytes(0));WriteFormulaProbeStatus(target,"PARTIAL",error.Message);}catch { }
            Log("FORMULA_PROBE_PARTIAL "+error.Message);
        }
    }
    static void FinishFormulaProbeOnExit(Target target)
    {
        if(target.FormulaProbeContext==0 || target.FormulaProbeFinished)return;
        target.FormulaProbeFinished=true;
        try {WriteFormulaProbeStatus(target,"PARTIAL","target exited before diagnostic TTL; no forced exit");}catch { }
    }
}
