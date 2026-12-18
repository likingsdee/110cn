using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using static Native;

// Local display policy, not a native ACK: the renderer treats an ordinary
// monster with native send-die state 1 as hidden until native recovery/removal.
// Its earlier STATE_DIE outline is suppressed independently of the body fade.
internal static class MonsterDeathVisibilityCompatibility
{
    internal const int Site = 0x3C6B94F;
    internal const string Original = "4038B9CD030000";
    internal const int OutlineSite = 0x3BCD1F3;
    internal const string OutlineOriginal = "4180BF4C03000000";
    internal const int OutlineCodeOffset = 0x200;
    internal static readonly (int Rva, string Bytes)[] Signatures =
    [
        (Site, Original + "0F8470070000"),
        (OutlineSite, OutlineOriginal + "0F847D020000"),
        (0x3E3F619, "83F8050F84DC020000"), // state 5 enters native death update
        (0x3C79610, "4883EC284881C1404200004C8D442430488BC1488D510483E00F744A4883F80474364883F80874224883F80C740EE88D743F018B4424304883C428C3E86F763F018B4424304883C428C3E8F1753F018B4424304883C428C3E873753F018B4424304883C428C3E8F5743F018B4424304883C428C3"),
        (0x3E48289, "C683BA03000001"), // real monster C39 finalization
        (0x3C762C0, "4883EC28488B01FF90D80F00004C8D442430488BC8488D5008E852AA3F01488B4424304883C428C3"), // native signed 64-bit HP getter
        (0x3E3FBBC, "41C687BA03000000") // native retry clears sent state
    ];

    internal static void Validate(Func<int, int, byte[]?> read)
    {
        foreach (var signature in Signatures)
        {
            byte[] expected = Convert.FromHexString(signature.Bytes);
            if (read(signature.Rva, expected.Length)?.AsSpan().SequenceEqual(expected) != true)
                throw new InvalidDataException("怪物死亡等待显示入口版本不匹配。");
        }
    }

    internal static bool HasActiveFrame(long imageBase, long ip, ReadOnlySpan<byte> stack)
    {
        bool Inside(long value) => (value >= imageBase + 0x3C6B8F0 && value < imageBase + 0x3C6C0FD)
            || (value >= imageBase + 0x3BCC7A0 && value < imageBase + 0x3BCE150);
        if (Inside(ip)) return true;
        for (int offset = 0; offset + 8 <= stack.Length; offset += 8)
            if (Inside(BinaryPrimitives.ReadInt64LittleEndian(stack[offset..]))) return true;
        return false;
    }
}

internal static partial class Program
{
    static void TryPatchMonsterDeathVisibility(Target target)
    {
        if (!MonsterDeathVisibilityCompatibility.Signatures.All(signature =>
            Read(target.Handle, target.Base + signature.Rva, signature.Bytes.Length / 2)
                ?.SequenceEqual(Convert.FromHexString(signature.Bytes)) == true)) return;
        Suspend(target);
        long block = 0;
        bool installed = false, safeToFree = true, resume = true;
        try
        {
            MonsterDeathVisibilityCompatibility.Validate((rva, size) => Read(target.Handle, target.Base + rva, size));
            // Conservatively defer the whole draw frame, including callees
            // returning into it. The original CMP has no persistent state.
            if (!IsMonsterDeathDrawIdle(target)) return;
            byte[] waitCode = Bind(Convert.FromHexString(MonsterDeathVisibilityStub.Code), 0x1111111111111111, target.Base);
            byte[] outlineCode = Bind(Convert.FromHexString(MonsterDeathOutlineStub.Code), 0x1111111111111111, target.Base);
            if (waitCode.Length > MonsterDeathVisibilityCompatibility.OutlineCodeOffset) throw new InvalidDataException("死亡显示代码范围重叠。");
            byte[] code = new byte[MonsterDeathVisibilityCompatibility.OutlineCodeOffset + outlineCode.Length];
            waitCode.CopyTo(code, 0);
            outlineCode.CopyTo(code, MonsterDeathVisibilityCompatibility.OutlineCodeOffset);
            for (long near = target.Base + 0x1B000000; near < target.Base + 0x70000000; near += 0x10000)
            {
                block = VirtualAllocEx(target.Handle, (nint)near, (nuint)code.Length, 0x3000, 0x04).ToInt64();
                if (block != 0) break;
            }
            if (block == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Allocate monster death display predicate");
            Write(target.Handle, block, code);
            Protect(target.Handle, block, code.Length, 0x20);
            if (!FlushInstructionCache(target.Handle, (nint)block, (nuint)code.Length) ||
                Read(target.Handle, block, code.Length)?.SequenceEqual(code) != true)
                throw new IOException("怪物死亡显示代码复验失败。");
            (int Rva, byte[] Patch, string Original)[] patches =
            [
                (MonsterDeathVisibilityCompatibility.Site, [.. RelativeCall(target.Base + MonsterDeathVisibilityCompatibility.Site, block), 0x90, 0x90], MonsterDeathVisibilityCompatibility.Original),
                (MonsterDeathVisibilityCompatibility.OutlineSite, [.. RelativeCall(target.Base + MonsterDeathVisibilityCompatibility.OutlineSite, block + MonsterDeathVisibilityCompatibility.OutlineCodeOffset), 0x90, 0x90, 0x90], MonsterDeathVisibilityCompatibility.OutlineOriginal)
            ];
            try
            {
                foreach (var patch in patches)
                {
                    WriteCode(target.Handle, target.Base + patch.Rva, patch.Patch);
                    if (Read(target.Handle, target.Base + patch.Rva, patch.Patch.Length)?.SequenceEqual(patch.Patch) != true)
                        throw new IOException("怪物死亡显示入口复验失败。");
                }
            }
            catch (Exception originalFailure)
            {
                try
                {
                    foreach (var patch in patches)
                    {
                        byte[] original = Convert.FromHexString(patch.Original);
                        WriteCode(target.Handle, target.Base + patch.Rva, original);
                        if (Read(target.Handle, target.Base + patch.Rva, original.Length)?.SequenceEqual(original) != true)
                            throw new IOException("怪物死亡显示入口回滚复验失败。");
                    }
                }
                catch (Exception rollbackFailure)
                {
                    safeToFree = false;
                    resume = false;
                    // Never resume an owned client with an unverified partial hook.
                    if (!TerminateProcess(target.Handle, 1))
                        throw new AggregateException(originalFailure, rollbackFailure, new Win32Exception(Marshal.GetLastWin32Error()));
                    throw new AggregateException(originalFailure, rollbackFailure);
                }
                throw;
            }
            installed = target.MonsterDeathVisibility = true;
            Log("MONSTER_DEATH_WAIT_HIDDEN: pinned ordinary monster draw skips native sent-death state 1; C39, retry and N38 retain native paths");
            Log("MONSTER_DEATH_OUTLINE_DISABLED: pinned ordinary monster STATE_DIE or HP<=0 skips outline only; native animation and fade retained");
        }
        finally
        {
            if (!installed && safeToFree && block != 0) VirtualFreeEx(target.Handle, (nint)block, 0, 0x8000);
            if (resume) Resume(target);
        }
    }

    static bool IsMonsterDeathDrawIdle(Target target)
    {
        foreach (ProcessThread thread in target.Process.Threads)
        {
            using (thread)
            {
                IntPtr handle = OpenThread(0x48, false, checked((uint)thread.Id));
                if (handle == IntPtr.Zero)
                {
                    int error=Marshal.GetLastWin32Error();
                    if(error==87)return false;
                    throw new Win32Exception(error);
                }
                IntPtr allocation = Marshal.AllocHGlobal(0x4E0);
                try
                {
                    bool active=OwnedThreadInspection.HasActiveFrame(
                        () => ReadOwnedThreadExitCode(handle,thread.Id), () => {
                    if (GetProcessIdOfThread(handle) != target.Process.Id)
                        throw new InvalidDataException("绘制线程不属于当前客户端。");
                    IntPtr context = (IntPtr)((allocation.ToInt64() + 15) & ~15L);
                    Marshal.Copy(new byte[0x4D0], 0, context, 0x4D0);
                    Marshal.WriteInt32(context, 0x30, 0x100001);
                    if (!GetThreadContext(handle, context)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    long ip = Marshal.ReadInt64(context, 0xF8), sp = Marshal.ReadInt64(context, 0x98);
                    byte[] basic = new byte[48];
                    if (NtQueryInformationThread(handle, 0, basic, basic.Length, out int returned) != 0 || returned != basic.Length)
                        throw new InvalidDataException("无法核对绘制线程栈边界。");
                    long teb = BitConverter.ToInt64(basic, 8);
                    byte[] bounds = Read(target.Handle, checked(teb + 8), 16)
                        ?? throw new InvalidDataException("无法读取绘制线程栈边界。");
                    long top = BitConverter.ToInt64(bounds), bottom = BitConverter.ToInt64(bounds, 8);
                    int stackBytes=OwnedThreadInspection.StackByteCount(bottom,top,sp);
                    byte[] stack = Read(target.Handle, sp, stackBytes)
                        ?? throw new InvalidDataException("无法核对活动绘制调用。");
                    return MonsterDeathVisibilityCompatibility.HasActiveFrame(target.Base, ip, stack);
                    },error=>ReportDeferredThreadSnapshot(target,thread.Id,error));
                    if(active)return false;
                }
                finally { Marshal.FreeHGlobal(allocation); CloseHandle(handle); }
            }
        }
        return true;
    }
}
