using System.ComponentModel;
using System.Runtime.InteropServices;
using static Native;

internal static partial class Program
{
    static void TryPatchQuestNavigation(Target target)
    {
        byte[] expected = Convert.FromHexString(QuestNavigationStub.Expected);
        byte[] noMainExpected = Convert.FromHexString(QuestNavigationStub.NoMainExpected);
        long site = target.Base + QuestNavigationStub.Site;
        long noMainSite = target.Base + QuestNavigationStub.NoMainSite;
        if (Read(target.Handle,site,expected.Length)?.SequenceEqual(expected) != true
            || Read(target.Handle,noMainSite,noMainExpected.Length)?.SequenceEqual(noMainExpected) != true) return;
        Suspend(target);
        try
        {
            if (Read(target.Handle,site,expected.Length)?.SequenceEqual(expected) != true)
                throw new InvalidOperationException("下一任务按钮入口版本不匹配。");
            if (Read(target.Handle,noMainSite,noMainExpected.Length)?.SequenceEqual(noMainExpected) != true)
                throw new InvalidOperationException("无主线任务回城入口版本不匹配。");
            byte[] code = Bind(Convert.FromHexString(QuestNavigationStub.Code),0x1111111111111111,target.Base);
            long block = 0;
            for (long near = target.Base + 0x1B000000; near < target.Base + 0x70000000; near += 0x10000)
            {
                block = VirtualAllocEx(target.Handle,(nint)near,(nuint)code.Length,0x3000,0x04).ToInt64();
                if (block != 0) break;
            }
            if (block == 0) throw new Win32Exception(Marshal.GetLastWin32Error(),"Allocate next-task compatibility");
            Write(target.Handle,block,code);
            Protect(target.Handle,block,code.Length,0x20);
            if (!FlushInstructionCache(target.Handle,(nint)block,(nuint)code.Length)) throw new Win32Exception();
            try
            {
                // Native no-main fallback used to choose option1 in some
                // worldmaps. The next-task button now always returns (B2).
                WriteCode(target.Handle,noMainSite,Convert.FromHexString(QuestNavigationStub.NoMainCode));
                WriteCode(target.Handle,site,RelativeCall(site,block));
            }
            catch
            {
                WriteCode(target.Handle,site,expected);
                WriteCode(target.Handle,noMainSite,noMainExpected);
                throw;
            }
            target.QuestNavigation = true;
            Log("Next-task button refreshes its accepted main quest; native region and entry handshake retained");
        }
        finally { Resume(target); }
    }
}
