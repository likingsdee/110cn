using static Native;

internal static partial class Program
{
    // Four natural vtable+1148 calls in the pinned 100 character panel:
    // mode 1 supplies the colour baseline, mode 3 supplies the displayed value.
    // Enable the native STR/INT multiplier for both, retaining their modes,
    // supplemental attack, rounding and all downstream presentation logic.
    const string AttackPanelIncludeStat = "41B101"; // mov r9b,1 (same length as xor r9d,r9d)
    sealed record AttackPanelSite(string Name,int Prefix,int Call,int FlagOffset,string Original)
    {
        public string Signature(bool enabled) => enabled
            ? Original[..(FlagOffset*2)]+AttackPanelIncludeStat+Original[((FlagOffset+3)*2)..]
            : Original;
    }
    static AttackPanelSite[] AttackPanelSites => AttackPanelContract.Sites;
    // An explicit owner avoids partial-class static field ordering when the
    // observer constructs its call-site table from these same signatures.
    static class AttackPanelContract
    {
      public static readonly AttackPanelSite[] Sites = [
        new("physical-comparison",0x4A2BBD1,0x4A2BBE5,3,"488B064533C941BF01000000458BC733D2488BCEFF90481100008BF0"),
        new("panel-physical",0x4A2BBF2,0x4A2BC02,7,"488B4F104C8B114533C933D2458D470241FF9248110000448BF0"),
        new("magical-comparison",0x4A2BDE8,0x4A2BDFD,3,"488B064533C941BF01000000458BC7418BD7488BCEFF90481100008BF0"),
        new("panel-magical",0x4A2BE0A,0x4A2BE1B,7,"488B4F104C8B114533C9458D4702418BD741FF9248110000448BF0")
      ];
    }

    static bool AttackPanelSignature(Target target,AttackPanelSite site,bool enabled) =>
        Read(target.Handle,target.Base+site.Prefix,site.Original.Length/2)?.AsSpan()
            .SequenceEqual(Convert.FromHexString(site.Signature(enabled))) == true;

    static void TryPatchAttackPanel(Target target)
    {
        if(target.AttackPanelChecked)return;
        // Validate all calls before writing any of them. The caller has already
        // verified the pinned executable and waited for the game code to unpack.
        foreach(var site in AttackPanelSites) {
            byte[]? current=Read(target.Handle,target.Base+site.Prefix,site.Original.Length/2);
            if(current==null)return;
            if(!current.AsSpan().SequenceEqual(Convert.FromHexString(site.Original))) {
                target.AttackPanelChecked=true;
                Log($"ATTACK_PANEL_SIGNATURE_UNAVAILABLE site={site.Name} rva={site.Prefix:X} actual={Convert.ToHexString(current)}");
                return;
            }
        }
        Suspend(target);
        var attempted=new List<AttackPanelSite>();
        try {
            if(!AttackPanelSites.All(site=>AttackPanelSignature(target,site,false)))
                throw new InvalidOperationException("角色面板攻击取值入口版本不匹配。");
            foreach(var site in AttackPanelSites) {
                attempted.Add(site);
                WriteCode(target.Handle,target.Base+site.Prefix+site.FlagOffset,Convert.FromHexString(AttackPanelIncludeStat));
            }
            if(!AttackPanelSites.All(site=>AttackPanelSignature(target,site,true)))
                throw new InvalidOperationException("角色面板攻击取值补丁写入校验失败。");
            target.AttackPanel=true;
            target.AttackPanelChecked=true;
            Log("ATTACK_PANEL_DERIVED_ATTACK_ENABLED sites=4 physical=4A2BC02 magical=4A2BE1B comparison=mode1 display=mode3 option=strength-intelligence");
        } catch(Exception failure) {
            var rollbackErrors=new List<Exception>();
            foreach(var site in attempted.AsEnumerable().Reverse()) {
                try {
                    WriteCode(target.Handle,target.Base+site.Prefix+site.FlagOffset,Convert.FromHexString(site.Original).AsSpan(site.FlagOffset,3).ToArray());
                    if(!AttackPanelSignature(target,site,false))throw new IOException("恢复后签名校验失败。");
                } catch(Exception error) {rollbackErrors.Add(new IOException("角色面板恢复失败："+site.Name,error));}
            }
            if(rollbackErrors.Count>0)throw new AggregateException("角色面板补丁失败，部分位置无法恢复。",new[]{failure}.Concat(rollbackErrors));
            throw;
        } finally {Resume(target);}
    }
}
