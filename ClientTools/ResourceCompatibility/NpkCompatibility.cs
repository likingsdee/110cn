using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

internal static class NpkCompatibility
{
    internal const int NpkOpenCall = 0x51B3E0A, NpkCreateFileIat = 0x71554B0;
    internal static readonly byte[] Signature = Convert.FromHexString("FF15A016FA01488BD84889442470488B5708488D4C2478E88A1BF4FA90488D4E50");

    internal static bool Matches(byte[]? bytes, byte[]? iat) => bytes is not null && bytes.SequenceEqual(Signature) && iat is { Length: 8 } && BitConverter.ToInt64(iat) > 0;
    internal static byte[] RelativeCall(long from, long to)
    {
        var call = new byte[] { 0xE8, 0, 0, 0, 0, 0x90 };
        BitConverter.GetBytes(checked((int)(to - from - 5))).CopyTo(call, 1);
        return call;
    }
    internal static byte[] Bind(byte[] code, long marker, long value)
    {
        byte[] result = (byte[])code.Clone(), needle = BitConverter.GetBytes(marker);
        int matches = 0;
        for (int i = 0; i <= result.Length - 8; i++)
            if (result.AsSpan(i, 8).SequenceEqual(needle))
            { BitConverter.GetBytes(value).CopyTo(result, i); matches++; }
        if (matches != 1) throw new InvalidDataException("资源兼容代码绑定标记数量不正确。");
        return result;
    }
    internal static byte[] Payload(long block, long baseAddress, string root)
    {
        if (root != Program.ResourceRoot(root)) throw new InvalidDataException("资源根目录没有使用固定绝对前缀。");
        byte[] code = Convert.FromHexString(NpkAbsolutePathStub.Code);
        int offset = (code.Length + 15) & ~15;
        // Bind the IAT slot address, never cache its target. Each invocation
        // resolves the live slot and preserves the existing protection jump.
        code = Bind(code, 0x1111111111111111, checked(baseAddress + NpkCreateFileIat));
        code = Bind(code, 0x2222222222222222, checked(block + offset));
        byte[] text = Encoding.Unicode.GetBytes(root + "\0");
        byte[] payload = new byte[offset + 4 + text.Length];
        code.CopyTo(payload, 0);
        BitConverter.GetBytes(root.Length).CopyTo(payload, offset);
        text.CopyTo(payload, offset + 4);
        return payload;
    }
    internal static byte[]? Read(NativeHandle handle, long at, int size)
    {
        var bytes = new byte[size];
        return Native.ReadProcessMemory(handle, (nint)at, bytes, (nuint)size, out var read) && read == (nuint)size ? bytes : null;
    }
    internal static void Write(NativeHandle handle, long at, byte[] bytes)
    {
        if (!Native.WriteProcessMemory(handle, (nint)at, bytes, (nuint)bytes.Length, out var written) || written != (nuint)bytes.Length)
            throw Native.Error("写入已归属进程内存失败");
        if (Read(handle, at, bytes.Length)?.SequenceEqual(bytes) != true) throw new IOException("进程内存写入后复核失败。");
    }
    internal static uint Protect(NativeHandle handle, long at, int size, uint protection)
    {
        if (!Native.VirtualProtectEx(handle, (nint)at, (nuint)size, protection, out uint old)) throw Native.Error("设置资源兼容代码保护失败");
        return old;
    }
    internal static void Flush(NativeHandle handle, long at, int size)
    {
        if (!Native.FlushInstructionCache(handle, (nint)at, (nuint)size)) throw Native.Error("刷新资源兼容指令缓存失败");
    }
    private static bool Matches(OwnedProcess target) => Matches(Read(target.Handle, target.Base + NpkOpenCall, Signature.Length), Read(target.Handle, target.Base + NpkCreateFileIat, 8));

    internal static void TryInstall(OwnedProcess target, string root)
    {
        target.VerifyLineage();
        if (target.NpkPatched) return;
        if (target.Base == 0) target.Base = Native.ModuleBase(target.Identity.Pid, target.Identity.Image);
        if (target.Base == 0 || !Matches(target))
        {
            if (!target.WaitingLogged)
            {
                target.WaitingLogged = true;
                Program.Log($"WAIT_NATIVE_NPK_SIGNATURE pid={target.Identity.Pid} base={target.Base:X}; 仅在原始 6 字节 call、后邻签名和实时 IAT 均匹配时修改。");
            }
            return;
        }
        long block = 0;
        bool retained = false, suspended = false;
        try
        {
            int size = Payload(0, target.Base, root).Length;
            // Existing launcher's proven allocation range, aligned to Windows
            // allocation granularity, also strictly checked for rel32 reach.
            for (long near = (checked(target.Base + 0x1B000000) + 0xFFFF) & ~0xFFFFL; near < checked(target.Base + 0x70000000); near += 0x10000)
            {
                _ = RelativeCall(checked(target.Base + NpkOpenCall), near);
                block = Native.VirtualAllocEx(target.Handle, (nint)near, (nuint)size, 0x3000, 0x04).ToInt64();
                if (block != 0) break;
            }
            if (block == 0) throw Native.Error("无法在 rel32 范围内分配资源兼容代码");
            byte[] payload = Payload(block, target.Base, root);
            Write(target.Handle, block, payload);
            Protect(target.Handle, block, payload.Length, 0x20); // R-X, root data is immutable too.
            Flush(target.Handle, block, payload.Length);
            int status = Native.NtSuspendProcess(target.Handle);
            if (status != 0) throw new InvalidOperationException($"无法暂停已归属客户端，NTSTATUS=0x{status:X8}。");
            suspended = true;
            target.VerifyLineage();
            if (!Matches(target)) throw new InvalidDataException("暂停后原始 NPK call、后邻签名或 IAT 不再匹配，拒绝修改。");
            long site = checked(target.Base + NpkOpenCall);
            byte[] original = Signature[..6], call = RelativeCall(site, block);
            uint old = Protect(target.Handle, site, call.Length, 0x40);
            try
            {
                // Once a write is attempted, the block must be retained until
                // either installation or a fully verified rollback is proven.
                retained = true;
                Write(target.Handle, site, call);
                Flush(target.Handle, site, call.Length);
                Protect(target.Handle, site, call.Length, old);
                target.NpkPatched = true;
            }
            catch (Exception installation)
            {
                try
                {
                    Protect(target.Handle, site, original.Length, 0x40);
                    Write(target.Handle, site, original);
                    Flush(target.Handle, site, original.Length);
                    Protect(target.Handle, site, original.Length, old);
                    retained = false;
                    Program.Log($"NPK_ROLLBACK_OK pid={target.Identity.Pid}; 原始 call 与保护已恢复。");
                }
                catch (Exception rollback)
                {
                    throw new IOException("NPK 安装失败且原始入口回滚失败；保留可能被引用的兼容代码以避免悬空跳转。", new AggregateException(installation, rollback));
                }
                throw new IOException("NPK 兼容入口安装失败，已完整恢复原始 call。", installation);
            }
            Program.Log($"NPK_ABSOLUTE_PATH_READY pid={target.Identity.Pid} root={root} site=51B3E0A block={block:X} iatRva=71554B0");
        }
        finally
        {
            Exception? cleanup = null;
            if (suspended)
            {
                int status = Native.NtResumeProcess(target.Handle);
                if (status != 0) cleanup = new InvalidOperationException($"恢复已归属客户端失败，NTSTATUS=0x{status:X8}；请查看日志。");
            }
            if (block != 0 && !retained && !Native.VirtualFreeEx(target.Handle, (nint)block, 0, 0x8000))
                cleanup = new IOException("释放未被引用的兼容代码失败。", Native.Error("VirtualFreeEx"));
            if (cleanup is not null) throw cleanup;
        }
    }
}
