using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using static Native;

internal static partial class Program
{
    const string MusicModuleSha = "DA233648ED16DFC0C109447784E55995F8A11156D9C9E7C0F1FEB8E6B523473C";
    const int MusicWideIat = 0x1051D0;
    sealed record MusicOpenSite(string Name, int Call, int Iat, string Signature, string Stub);
    static readonly MusicOpenSite[] MusicOpenSites = [
        new("wide",0xA34B3,MusicWideIat,"FF15171D0600EB06FF15A71C0600488B4C2470488901488BC84883F8FF752BFF",MusicAbsolutePathStub.WideCode),
        new("ansi",0xA34BB,0x105168,"FF15A71C0600488B4C2470488901488BC84883F8FF752BFF15B01C060083F802",MusicAbsolutePathStub.AnsiCode)
    ];

    static bool MusicOpenMatches(Target target, long module, MusicOpenSite site) =>
        Read(target.Handle, module + site.Call, site.Signature.Length / 2)?.SequenceEqual(Convert.FromHexString(site.Signature)) == true
        && Read(target.Handle, module + site.Iat, 8) is { } pointer && BitConverter.ToInt64(pointer) > 0;

    static void TryPatchMusicAbsolutePath(Target target)
    {
        if (target.MusicAbsolutePath) return;
        ProcessModule? audio;
        try { audio = target.Process.Modules.Cast<ProcessModule>().FirstOrDefault(x => x.ModuleName.Equals("fmodex64.dll", StringComparison.OrdinalIgnoreCase)); }
        catch { return; }
        if (audio == null) return;
        string expectedPath = Path.Combine(Client, "fmodex64.dll");
        if (!Path.GetFullPath(audio.FileName).Equals(Path.GetFullPath(expectedPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("音乐组件路径与所选客户端不一致。");
        long module = audio.BaseAddress.ToInt64();
        if (!MusicOpenSites.All(site => MusicOpenMatches(target, module, site))) return;
        if (!FormulaFileSha(expectedPath).Equals(MusicModuleSha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("音乐组件版本与已验证客户端不一致。");
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Client)) + Path.DirectorySeparatorChar;
        if (root.Length > 512) throw new InvalidDataException("客户端资源目录过长，无法固定音乐路径。");
        byte[] rootText = Encoding.Unicode.GetBytes(root + "\0");
        var prepared = new List<(MusicOpenSite Site, long Code)>();
        var changed = new List<MusicOpenSite>();
        bool retained = false;
        try
        {
            foreach (var site in MusicOpenSites)
            {
                byte[] stub = Convert.FromHexString(site.Stub);
                int dataOffset = (stub.Length + 15) & ~15;
                int length = dataOffset + 4 + rootText.Length;
                long block = 0;
                // These CALLs belong to FMOD, far from the DNF image. Allocate
                // within rel32 reach of the audio module, not the game base.
                for (long near = module + 0x10000000; near < module + 0x70000000; near += 0x10000)
                {
                    block = VirtualAllocEx(target.Handle, (nint)near, (nuint)length, 0x3000, 0x04).ToInt64();
                    if (block != 0) break;
                }
                if (block == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Allocate music absolute path compatibility");
                prepared.Add((site, block));
                stub = Bind(stub, 0x1111111111111111, module + site.Iat);
                stub = Bind(stub, 0x2222222222222222, block + dataOffset);
                stub = Bind(stub, 0x3333333333333333, module + MusicWideIat);
                byte[] payload = new byte[length];
                stub.CopyTo(payload, 0);
                BitConverter.GetBytes(root.Length).CopyTo(payload, dataOffset);
                rootText.CopyTo(payload, dataOffset + 4);
                Write(target.Handle, block, payload);
                Protect(target.Handle, block, length, 0x20);
                if (!FlushInstructionCache(target.Handle, (nint)block, (nuint)stub.Length)) throw new Win32Exception();
            }
            Suspend(target);
            try
            {
                // The wide signature window includes the ANSI CALL. Validate
                // both original windows before changing either one.
                if (!MusicOpenSites.All(site => MusicOpenMatches(target, module, site)))
                    throw new InvalidDataException("音乐打开入口版本发生变化。");
                try
                {
                    foreach (var item in prepared)
                    {
                        byte[] patch = new byte[6];
                        RelativeCall(module + item.Site.Call, item.Code).CopyTo(patch, 0);
                        patch[5] = 0x90;
                        changed.Add(item.Site);
                        WriteCode(target.Handle, module + item.Site.Call, patch);
                    }
                }
                catch
                {
                    var failures = new List<Exception>();
                    foreach (var site in changed.AsEnumerable().Reverse())
                        try { WriteCode(target.Handle, module + site.Call, Convert.FromHexString(site.Signature)[..6]); }
                        catch (Exception error) { failures.Add(error); }
                    if (failures.Count != 0)
                    {
                        retained = true;
                        throw new AggregateException("音乐入口回滚未完成，保留兼容代码页。", failures);
                    }
                    throw;
                }
                retained = true;
                target.MusicAbsolutePath = true;
            }
            finally { Resume(target); }
            Log($"MUSIC_ABSOLUTE_PATH_READY pid={target.Process.Id} root={root} module={module:X} sites=A34B3,A34BB");
        }
        finally
        {
            if (!retained)
                foreach (var item in prepared) VirtualFreeEx(target.Handle, (nint)item.Code, 0, 0x8000);
        }
    }
}
