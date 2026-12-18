using System.ComponentModel;
using System.Runtime.InteropServices;
using static Native;

internal static partial class Program
{
    static void TryPatchDungeonVisibility(Target target)
    {
        var sites = DungeonVisibilityStub.Sites;
        if (!sites.All(site => Read(target.Handle, target.Base + site.Rva, 5)
            ?.SequenceEqual(Convert.FromHexString(site.Expected)) == true)) return;
        Suspend(target);
        try
        {
            if (!sites.All(site => Read(target.Handle, target.Base + site.Rva, 5)
                ?.SequenceEqual(Convert.FromHexString(site.Expected)) == true))
                throw new InvalidOperationException("副本选择页显示入口版本不匹配。");
            byte[] code = Bind(Convert.FromHexString(DungeonVisibilityStub.Code), 0x1111111111111111, target.Base);
            long block = 0;
            for (long near = target.Base + 0x1B000000; near < target.Base + 0x70000000; near += 0x10000)
            {
                block = VirtualAllocEx(target.Handle, (nint)near, (nuint)code.Length, 0x3000, 0x04).ToInt64();
                if (block != 0) break;
            }
            if (block == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Allocate dungeon visibility compatibility");
            Write(target.Handle, block, code);
            Protect(target.Handle, block, code.Length, 0x20);
            if (!FlushInstructionCache(target.Handle, (nint)block, (nuint)code.Length)) throw new Win32Exception();
            try
            {
                foreach (var site in sites) WriteCode(target.Handle, target.Base + site.Rva, RelativeCall(target.Base + site.Rva, block));
            }
            catch
            {
                foreach (var site in sites) WriteCode(target.Handle, target.Base + site.Rva, Convert.FromHexString(site.Expected));
                throw;
            }
            target.DungeonVisibility = true;
            Log("Dungeon selector honors S2C5 level permissions before native quest visibility; task-only destinations retain native checks");
        }
        finally { Resume(target); }
    }
}
