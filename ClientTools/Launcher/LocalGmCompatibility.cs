using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using static Native;

internal static partial class Program
{
    const string LocalGmInstalled = "LOCAL_GM_TEXT_V1_READY";

    static bool LocalGmSignaturesMatch(Target target) =>
        Read(target.Handle, target.Base + LocalGmStub.Site, LocalGmStub.Expected.Length / 2)
            ?.SequenceEqual(Convert.FromHexString(LocalGmStub.Expected)) == true &&
        LocalGmStub.NativeApis.All(api => Read(target.Handle, target.Base + api.Rva, api.Expected.Length / 2)
            ?.SequenceEqual(Convert.FromHexString(api.Expected)) == true);

    // Called only under the explicit client.localGmCommands opt-in after scene
    // compatibility and the game codec. Account permission belongs to server.
    static void TryPatchLocalGm(Target target)
    {
        if (target.Seen.Contains(LocalGmInstalled) || !LocalGmSignaturesMatch(target)) return;
        byte[] original = Convert.FromHexString(LocalGmStub.Expected);
        byte[] stub = Convert.FromHexString(LocalGmStub.Code);
        if (Convert.ToHexString(SHA256.HashData(stub)) != LocalGmStub.CodeHash)
            throw new InvalidDataException("本地 GM 聊天桥接代码校验失败。");
        long site = checked(target.Base + LocalGmStub.Site), block = 0;
        bool suspended = false, retained = false, safeToResume = true;
        var failures = new List<Exception>();
        try
        {
            Suspend(target);
            suspended = true;
            if (!LocalGmSignaturesMatch(target)) throw new InvalidDataException("本地 GM 聊天入口或发包 API 版本发生变化。");
            int trampolineOffset = (stub.Length + 15) & ~15;
            int length = checked(trampolineOffset + original.Length + 14);
            for (long near = target.Base + 0x1B000000; near < target.Base + 0x70000000; near += 0x10000)
            {
                block = VirtualAllocEx(target.Handle, (nint)near, (nuint)length, 0x3000, 0x04).ToInt64();
                if (block != 0) break;
            }
            if (block == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Allocate local GM chat bridge");
            byte[] code = LocalGmBind(stub, 0x1111111111111111, target.Base);
            code = LocalGmBind(code, 0x2222222222222222, block + trampolineOffset);
            byte[] payload = new byte[length];
            code.CopyTo(payload, 0);
            original.CopyTo(payload, trampolineOffset);
            LocalGmAbsoluteJump(site + original.Length).CopyTo(payload, trampolineOffset + original.Length);
            Write(target.Handle, block, payload);
            if (Read(target.Handle, block, length)?.SequenceEqual(payload) != true)
                throw new IOException("本地 GM 聊天桥接代码写入复核失败。");
            Protect(target.Handle, block, length, 0x20);
            if (!FlushInstructionCache(target.Handle, (nint)block, (nuint)length)) throw new Win32Exception();
            byte[] patch = Enumerable.Repeat((byte)0x90, original.Length).ToArray();
            LocalGmAbsoluteJump(block).CopyTo(patch, 0);
            try
            {
                WriteCode(target.Handle, site, patch);
                if (Read(target.Handle, site, patch.Length)?.SequenceEqual(patch) != true)
                    throw new IOException("本地 GM 聊天入口写入复核失败。");
            }
            catch (Exception originalFailure)
            {
                // A partial write may already reference block. Keep it mapped
                // unless restoring all original bytes was independently proven.
                try
                {
                    WriteCode(target.Handle, site, original);
                    if (Read(target.Handle, site, original.Length)?.SequenceEqual(original) != true)
                        throw new IOException("本地 GM 聊天入口回滚复核失败。");
                }
                catch (Exception rollbackFailure)
                {
                    retained = true;
                    safeToResume = false;
                    throw new AggregateException("本地 GM 聊天入口安装及回滚失败。", originalFailure, rollbackFailure);
                }
                ExceptionDispatchInfo.Capture(originalFailure).Throw();
                throw;
            }
            retained = true;
            target.Seen.Add(LocalGmInstalled);
        }
        catch (Exception failure) { failures.Add(failure); }
        finally
        {
            // An unverified detour remains paused; Main's owned-process failure
            // cleanup closes it instead of letting an invalid jump execute.
            if (suspended && safeToResume) { try { Resume(target); } catch (Exception failure) { failures.Add(failure); } }
            if (block != 0 && !retained && !VirtualFreeEx(target.Handle, (nint)block, 0, 0x8000))
                failures.Add(new Win32Exception(Marshal.GetLastWin32Error(), "Free local GM chat bridge"));
        }
        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException("本地 GM 聊天桥接安装失败。", failures);
        Log($"LOCAL_GM_TEXT_V1_READY pid={target.Process.Id} site=040455A0 opcode=176 max=256");
    }

    static byte[] LocalGmBind(byte[] code, long marker, long value)
    {
        byte[] needle = BitConverter.GetBytes(marker);
        var offsets = Enumerable.Range(0, code.Length - 7)
            .Where(offset => code.AsSpan(offset, 8).SequenceEqual(needle)).ToArray();
        if (offsets.Length != 1) throw new InvalidDataException("本地 GM 桥接地址标记不唯一。");
        BitConverter.GetBytes(value).CopyTo(code, offsets[0]);
        return code;
    }

    static byte[] LocalGmAbsoluteJump(long destination)
    {
        byte[] jump = new byte[14];
        jump[0] = 0xFF; jump[1] = 0x25;
        BitConverter.GetBytes(destination).CopyTo(jump, 6);
        return jump;
    }
}
