using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using static Native;

internal static partial class Program
{
    const int NpkOpenCall = 0x51B3E0A, NpkCreateFileIat = 0x71554B0;
    const string NpkOpenSignature = "FF15A016FA01488BD84889442470488B5708488D4C2478E88A1BF4FA90488D4E50";

    static bool NpkOpenMatches(Target target) => Read(target.Handle, target.Base + NpkOpenCall, NpkOpenSignature.Length / 2)
        ?.SequenceEqual(Convert.FromHexString(NpkOpenSignature)) == true
        && Read(target.Handle, target.Base + NpkCreateFileIat, 8) is { } binding && BitConverter.ToInt64(binding) > 0;

    static void TryPatchNpkAbsolutePath(Target target)
    {
        if (target.NpkAbsolutePath || !NpkOpenMatches(target)) return;
        // Only launcher-owned fresh processes reach this startup loop. The
        // configuration's client directory supplies the immutable resource root;
        // later ACE SetCurrentDirectory calls cannot change NPK resolution.
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Client)) + Path.DirectorySeparatorChar;
        if (root.Length > 512) throw new InvalidDataException("客户端资源目录过长，无法固定贴图包路径。");
        byte[] rootText = Encoding.Unicode.GetBytes(root + "\0");
        byte[] stub = Convert.FromHexString(NpkAbsolutePathStub.Code);
        int dataOffset = (stub.Length + 15) & ~15;
        int length = dataOffset + 4 + rootText.Length;
        long block = 0;
        bool retained = false;
        try
        {
            for (long near = target.Base + 0x1B000000; near < target.Base + 0x70000000; near += 0x10000)
            {
                block = VirtualAllocEx(target.Handle, (nint)near, (nuint)length, 0x3000, 0x04).ToInt64();
                if (block != 0) break;
            }
            if (block == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Allocate NPK absolute path compatibility");
            stub = Bind(stub, 0x1111111111111111, target.Base + NpkCreateFileIat);
            stub = Bind(stub, 0x2222222222222222, block + dataOffset);
            byte[] payload = new byte[length];
            stub.CopyTo(payload, 0);
            BitConverter.GetBytes(root.Length).CopyTo(payload, dataOffset);
            rootText.CopyTo(payload, dataOffset + 4);
            Write(target.Handle, block, payload);
            Protect(target.Handle, block, length, 0x20);
            if (!FlushInstructionCache(target.Handle, (nint)block, (nuint)stub.Length)) throw new Win32Exception();
            Suspend(target);
            try
            {
                if (!NpkOpenMatches(target)) throw new InvalidDataException("贴图包打开入口版本发生变化。");
                byte[] patch = new byte[6];
                RelativeCall(target.Base + NpkOpenCall, block).CopyTo(patch, 0);
                patch[5] = 0x90;
                try { WriteCode(target.Handle, target.Base + NpkOpenCall, patch); }
                catch
                {
                    try { WriteCode(target.Handle, target.Base + NpkOpenCall, Convert.FromHexString(NpkOpenSignature)[..6]); }
                    catch { retained = true; throw; }
                    throw;
                }
                // The stub/root remain until normal client exit, including if
                // Resume fails. Never free code referenced by the native call.
                retained = true;
                target.NpkAbsolutePath = true;
            }
            finally { Resume(target); }
            Log($"NPK_ABSOLUTE_PATH_READY pid={target.Process.Id} root={root} site=51B3E0A");
        }
        finally
        {
            if (block != 0 && !retained) VirtualFreeEx(target.Handle, (nint)block, 0, 0x8000);
        }
    }
}
