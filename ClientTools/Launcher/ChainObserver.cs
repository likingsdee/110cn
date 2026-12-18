using System.Text;
using System.Text.Json;
using static Native;

internal static partial class Program
{
    const int ChainRecordSize=256, ChainRecordCount=64;
    sealed record ChainSite(string Name,string Kind,int Site,int Prefix,string Signature,int Function,string FunctionSignature,string Stub,AttackPanelSite? Panel=null);
    static ChainSite PanelChainSite(string name)
    {
        var panel=AttackPanelSites.Single(x=>x.Name==name);
        return new(name,"native_panel_getter_return",panel.Call,panel.Prefix,panel.Original,0x3C7C4B0,"48895C24185556574154415541564157",FormulaProbeStub.ChainPanelCode,panel);
    }
    static string ChainExpectedSignature(Target target,ChainSite site)=>site.Panel?.Signature(target.AttackPanel)??site.Signature;
    // Runtime-mapped bytes, confirmed at the natural call and its consumer.
    // Both panel calls have four register arguments; the other calls have one
    // (physical) or three (HP). None passes a fifth/stack argument.
    static readonly ChainSite[] ChainSites=[
        PanelChainSite("panel-physical"),
        PanelChainSite("panel-magical"),
        new("physical-formula","native_physical_formula_return",0x492972D,0x492972A,"488BCBE8AE100000480FBE830C010000F30F114518",0x492A7E0,"48895C241855488BEC4883EC5080790400",FormulaProbeStub.ChainPhysicalCode),
        new("hp-write","native_hp_write_return",0x3C9BD06,0x3C9BCF2,"488B442468488945984C8D4708488D5598488BCFE875553D01C644245200",0x5071280,"48895C240848897C24108B05F0C84C05",FormulaProbeStub.ChainHpCode)
    ];
    sealed class ChainObservation(ChainSite site,long context,StreamWriter writer)
    {
        public readonly ChainSite Site=site;
        public readonly long Context=context;
        public readonly StreamWriter Writer=writer;
        public ulong Read,Lost,ContentionDropped;
        public bool Finished;
        public string State="READY",Reason="";
    }
    static void ChainSave(string path,object value)
    {
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {File.WriteAllText(temp,JsonSerializer.Serialize(value),new UTF8Encoding(false));File.Move(temp,path,true);}
        finally {if(File.Exists(temp))File.Delete(temp);}
    }
    static void ChainStatus(Target target,bool terminal=false)
    {
      object payload=new {
        schema=1,pid=target.Process.Id,utc=DateTime.UtcNow,
        state=target.ChainObservers.Count==0?"UNAVAILABLE":target.ChainObservers.Any(x=>!x.Finished)?"READY":target.ChainObserverUnavailable.Count>0 || target.ChainObservers.Any(x=>x.State!="COMPLETE")?"PARTIAL":"COMPLETE",
        sites=target.ChainObservers.Select(x=>new {site=x.Site.Name,siteRva=$"0x{x.Site.Site:X}",state=x.State,reason=x.Reason,observations=x.Read,lost=x.Lost,contentionDropped=x.ContentionDropped}),
        unavailable=target.ChainObserverUnavailable,statusWriteErrors=target.ChainObserverStatusErrors,ui_status="NOT_OBSERVED"
      };
      try {ChainSave(Path.Combine(target.ChainObserverOutput,"status.json"),payload);}
      catch(IOException error) when((error.HResult&0xffff) is 32 or 33){target.ChainObserverStatusErrors++;}
      catch(UnauthorizedAccessException){target.ChainObserverStatusErrors++;}
      if(terminal) {
        try {ChainSave(Path.Combine(target.ChainObserverOutput,"final-status.json"),payload);}
        catch(IOException error) when((error.HResult&0xffff) is 32 or 33){ChainSave(Path.Combine(target.ChainObserverOutput,$"final-status-{Guid.NewGuid():N}.json"),payload);}
        catch(UnauthorizedAccessException){ChainSave(Path.Combine(target.ChainObserverOutput,$"final-status-{Guid.NewGuid():N}.json"),payload);}
      }
    }
    static bool ChainSignature(Target target,ChainSite site)=>
        Read(target.Handle,target.Base+site.Prefix,site.Signature.Length/2)?.SequenceEqual(Convert.FromHexString(ChainExpectedSignature(target,site)))==true
        && (site.FunctionSignature.Length==0 || Read(target.Handle,target.Base+site.Function,site.FunctionSignature.Length/2)?.SequenceEqual(Convert.FromHexString(site.FunctionSignature))==true);
    static void TryInstallChainObserver(Target target)
    {
        if(target.ChainObserverChecked || target.FormulaProbeContext==0)return;
        target.ChainObserverChecked=true;
        target.ChainObserverOutput=Path.Combine(Path.GetDirectoryName(FormulaProbeRequest)!,"native-chain");
        try {
            Directory.CreateDirectory(target.ChainObserverOutput);
            File.Copy(Path.Combine(target.FormulaProbeOutput,"identity.json"),Path.Combine(target.ChainObserverOutput,"launch-identity.json"),true);
            // One shared, persistent writer; all polls are on the launcher thread.
            target.ChainObserverWriter=new StreamWriter(new FileStream(Path.Combine(target.ChainObserverOutput,"events.jsonl"),FileMode.Append,FileAccess.Write,FileShare.ReadWrite),new UTF8Encoding(false));
            foreach(var site in ChainSites) {
                long context=0,code=0;
                try {
                    if(!ChainSignature(target,site))throw new InvalidDataException("runtime signature mismatch; site not installed");
                    context=VirtualAllocEx(target.Handle,IntPtr.Zero,0x5000,0x3000,0x04).ToInt64();
                    for(long near=(target.Base+0x1E000000+0xFFFF)&~0xFFFFL;near<target.Base+0x70000000;near+=0x10000) {
                        code=VirtualAllocEx(target.Handle,(IntPtr)near,0x1000,0x3000,0x04).ToInt64();if(code!=0)break;
                    }
                    if(context==0 || code==0)throw new InvalidOperationException("chain observer allocation");
                    byte[] stub=Convert.FromHexString(site.Stub);
                    ReplaceFormulaBinding(stub,0x2222222222222222,context);
                    if(site.Kind!="native_panel_getter_return")ReplaceFormulaBinding(stub,0x1111111111111111,target.Base+site.Function);
                    Write(target.Handle,code,stub);Protect(target.Handle,code,0x1000,0x20);
                    if(!FlushInstructionCache(target.Handle,(IntPtr)code,(nuint)stub.Length))throw new IOException("chain instruction flush");
                    int length=site.Kind=="native_panel_getter_return"?7:5;
                    byte[] patch=Enumerable.Repeat((byte)0x90,length).ToArray();RelativeCall(target.Base+site.Site,code).CopyTo(patch,0);
                    byte[] original=Convert.FromHexString(site.Signature).AsSpan(site.Site-site.Prefix,length).ToArray();
                    bool changed=false;
                    Suspend(target);
                    try {
                        if(!ChainSignature(target,site))throw new InvalidDataException("chain signature changed under suspension");
                        changed=true;WriteCode(target.Handle,target.Base+site.Site,patch);
                        Write(target.Handle,context+8,BitConverter.GetBytes(1));
                    } catch {if(changed)WriteCode(target.Handle,target.Base+site.Site,original);throw;}
                    finally {Resume(target);}
                    target.ChainObservers.Add(new ChainObservation(site,context,target.ChainObserverWriter));
                } catch(Exception error) {target.ChainObserverUnavailable.Add(site.Name+": "+error.Message);Log("CHAIN_OBSERVER_UNAVAILABLE "+site.Name+" "+error.Message);}
            }
            ChainSave(Path.Combine(target.ChainObserverOutput,"identity.json"),new {
                schema=1,pid=target.Process.Id,imageBase=$"0x{target.Base:X}",attackPanelDerived=target.AttackPanel,sites=ChainSites.Select(x=>new {x.Name,x.Kind,siteRva=$"0x{x.Site:X}",functionRva=$"0x{x.Function:X}",Signature=ChainExpectedSignature(target,x),x.FunctionSignature}),
                recordSize=ChainRecordSize,recordCount=ChainRecordCount,maxObservationsPerSite=1000000,
                contract="natural calls only; preserves all native post-call GPRs, flags and XMM registers; no synthetic getter or combat mutation",
                scope="panel EAX, physical XMM0, HP natural writer input/oldHP/raw guard; presentation and cause still require correlated evidence",ui_status="NOT_OBSERVED"
            });
            ChainStatus(target,target.ChainObservers.Count==0);
            if(target.ChainObservers.Count==0){target.ChainObserverWriter.Dispose();target.ChainObserverWriter=null;}
            Log($"CHAIN_OBSERVER_READY pid={target.Process.Id} sites={target.ChainObservers.Count} output={target.ChainObserverOutput}");
        } catch(Exception error) {Log("CHAIN_OBSERVER_UNAVAILABLE "+error.Message);FinishChainObserver(target,"observer setup failed: "+error.Message,true);}
    }
    static void PollChainObserver(Target target)
    {
        if(!target.ChainObserverChecked || target.ChainObservers.All(x=>x.Finished) || Clock.ElapsedMilliseconds<target.ChainObserverNextPoll)return;
        target.ChainObserverNextPoll=Clock.ElapsedMilliseconds+250;
        foreach(var observer in target.ChainObservers.Where(x=>!x.Finished)) {
            try {
                bool expired=Clock.ElapsedMilliseconds>=target.FormulaProbeDeadline;
                if(expired)Write(target.Handle,observer.Context+8,BitConverter.GetBytes(0));
                byte[] header=Read(target.Handle,observer.Context,24)??throw new IOException("chain header unavailable");
                ulong count=BitConverter.ToUInt64(header);observer.ContentionDropped=BitConverter.ToUInt64(header,16);
                if(count>observer.Read+ChainRecordCount){observer.Lost+=count-observer.Read-ChainRecordCount;observer.Read=count-ChainRecordCount;}
                while(observer.Read<count) {
                    ulong seq=observer.Read+1;long address=observer.Context+0x20+(long)((seq-1)%ChainRecordCount)*ChainRecordSize;
                    byte[] raw=Read(target.Handle,address,ChainRecordSize)??throw new IOException("chain record unavailable");
                    if(BitConverter.ToUInt64(raw)!=seq)break;
                    byte[]? commit=Read(target.Handle,address,8);if(commit==null || BitConverter.ToUInt64(commit)!=seq)break;
                    long Q(int offset)=>BitConverter.ToInt64(raw,offset);string H(int offset)=>$"0x{Q(offset):X}";
                    uint bits=BitConverter.ToUInt32(raw,64);float value=BitConverter.UInt32BitsToSingle(bits);
                    var site=observer.Site;
                    observer.Writer.WriteLine(JsonSerializer.Serialize(new {
                        schema=1,kind=site.Kind,site=site.Name,seq,pid=target.Process.Id,utc=DateTime.UtcNow,siteRva=$"0x{site.Site:X}",threadId=Q(120),tsc=BitConverter.ToUInt64(raw,144).ToString(),
                        callerReturnRva=$"0x{Q(8)-target.Base:X}",nativeTarget=H(16),nativeTargetRva=$"0x{Q(16)-target.Base:X}",
                        thisOrContext=H(24),argRdx=H(32),argR8=H(40),argR9=H(48),argR10=H(56),
                        damageType=unchecked((int)Q(32)),parameterMode=unchecked((int)Q(40)),includeStat=(Q(48)&255)!=0,
                        returnContract=site.Kind=="native_panel_getter_return"?"int32 EAX":site.Kind=="native_physical_formula_return"?"float32 XMM0":"void; RAX/XMM are raw registers only",
                        returnRaxHex=H(80),returnInt32=site.Kind=="native_panel_getter_return"?(int?)unchecked((int)Q(80)):null,returnXmm0Bits=$"0x{bits:X8}",returnXmm0=site.Kind=="native_physical_formula_return" && float.IsFinite(value)?(float?)value:null,
                        returnXmm0Raw=Convert.ToHexString(raw.AsSpan(64,16)),returnFlags=H(88),
                        hp=site.Kind=="native_hp_write_return"?new {newHp=Q(96),actor=H(104),oldHp=Q(112),guard=H(24),guardRaw=Convert.ToHexString(raw.AsSpan(128,16))}:null,
                        ui_status="NOT_OBSERVED"
                    }));observer.Read=seq;
                }
                bool budget=count>=1000000;
                if((expired || budget) && BitConverter.ToInt32(header,12)==0) {
                    Write(target.Handle,observer.Context+8,BitConverter.GetBytes(0));observer.Finished=true;
                    observer.State=observer.Lost>0 || observer.ContentionDropped>0 || budget || observer.Read==0?"PARTIAL":"COMPLETE";
                    observer.Reason=budget?"hit_limit":observer.Read==0?"no_observed_calls":observer.Lost>0 || observer.ContentionDropped>0?"lost_observations":"ttl";
                }
            } catch(Exception error) {
                observer.Finished=true;observer.State="PARTIAL";observer.Reason=error.Message;
                try {Write(target.Handle,observer.Context+8,BitConverter.GetBytes(0));}catch{}
            }
        }
        try {target.ChainObserverWriter?.Flush();bool terminal=target.ChainObservers.All(x=>x.Finished);ChainStatus(target,terminal);if(terminal){target.ChainObserverWriter?.Dispose();target.ChainObserverWriter=null;}}
        catch(Exception error){FinishChainObserver(target,"observer output failed: "+error.Message,true);}
    }
    static void FinishChainObserver(Target target,string reason="target exited before diagnostic TTL; no forced exit",bool invalidateCompleted=false)
    {
        foreach(var observer in target.ChainObservers.Where(x=>invalidateCompleted || !x.Finished)) {
            observer.Finished=true;observer.State="PARTIAL";observer.Reason=reason;
            try {Write(target.Handle,observer.Context+8,BitConverter.GetBytes(0));}catch{}
        }
        try {target.ChainObserverWriter?.Dispose();}catch{}finally {target.ChainObserverWriter=null;}
        if(target.ChainObserverOutput.Length>0)try {ChainStatus(target,true);}catch{}
    }
}
