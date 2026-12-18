using System.ComponentModel;
using System.Runtime.InteropServices;

internal static class CreateProcessHookSelfTests
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi, SetLastError = true)]
    delegate long Probe(IntPtr application, IntPtr command, long p3, long p4, long p5, long p6, long p7, long p8, long p9, long p10);

    internal static int Run()
    {
        int checks = 0;
        void Check(bool value, string message)
        {
            if (!value) throw new InvalidDataException(message);
            checks++;
        }
        try
        {
            // These are synthetic legal instruction variants, not assertions
            // that a particular Windows release uses these exact bytes.
            foreach (string hex in new[] {
                "4C8BDC4883EC68498363F000488B8424B8000000",
                "4C8BDC4883EC78498363F000488B8424C8000000",
                "48894C240848895424104C89442418",
                "F30F1EFA48894C240848895424104C89442418" })
            {
                byte[] bytes = Convert.FromHexString(hex);
                var plan = new CreateProcessHookPlan(0x7FFA00001000, bytes);
                Check(plan.Original.Length >= 14 && bytes.AsSpan(0, plan.Original.Length).SequenceEqual(plan.Original), "Whole instruction boundary");
                byte[] payload = plan.BuildPayload(0x7FFA00100000);
                Check(plan.MatchesOwnedPayload(0x7FFA00100000, payload), "Owned payload acceptance");
                payload[CreateProcessHookPlan.CounterOffset] = 9;
                Check(plan.MatchesOwnedPayload(0x7FFA00100000, payload), "Mutable counter acceptance");
                payload[^1] ^= 1;
                Check(!plan.MatchesOwnedPayload(0x7FFA00100000, payload), "Changed continuation rejection");
            }
            foreach (string hex in new[] { "E90000000090909090909090909090", "FF25000000000000000000000000", "C39090909090909090909090909090", "0F0B90909090909090909090909090", "4889", "" })
            {
                bool refused = false;
                try { _ = new CreateProcessHookPlan(0x10000000, Convert.FromHexString(hex)); }
                catch (InvalidDataException) { refused = true; }
                Check(refused, "Refuse branch, return, invalid or truncated entry");
            }
            foreach (bool ripRelative in new[] { false, true })
                RunSyntheticNative(ripRelative, Check);

            IntPtr kernelbase = Native.GetModuleHandle("kernelbase.dll");
            IntPtr entry = Native.GetProcAddress(kernelbase, "CreateProcessW");
            Check(entry != IntPtr.Zero, "Current Windows export");
            byte[] native = new byte[CreateProcessHookPlan.ProbeSize];
            Marshal.Copy(entry, native, 0, native.Length);
            var current = new CreateProcessHookPlan((ulong)entry.ToInt64(), native);
            _ = current.BuildPayload((ulong)entry.ToInt64() + 0x100000);
            Check(current.Original.Length >= 14, "Current Windows native prologue relocation");
            Console.WriteLine($"CreateProcess compatibility: {checks}/{checks} PASS; OS={Environment.OSVersion.Version}; native={Convert.ToHexString(current.Original)}; synthetic Win64 execution, no game or child process launched");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    static void RunSyntheticNative(bool ripRelative, Action<bool, string> check)
    {
        IntPtr process = new(-1), memory = Native.VirtualAllocEx(new(-1), IntPtr.Zero, 8192, 0x3000, 0x40);
        if (memory == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        IntPtr text = IntPtr.Zero;
        try
        {
            ulong entry = (ulong)memory.ToInt64(), block = entry + 4096;
            byte[] native = Enumerable.Repeat((byte)0x90, 512).ToArray();
            byte[] prefix = Convert.FromHexString(ripRelative
                ? "488B05F900000048894C24089090" // mov rax,[entry+100h]; save rcx; nops
                : "48894C240848895424104C89442418");
            prefix.CopyTo(native, 0);
            // All remaining register/stack arguments must arrive unchanged.
            byte[] tail = Convert.FromHexString((ripRelative ? "4C01C0" : "4C89C0") +
                "4C01C8480344242848034424304803442438480344244048034424484803442450C3");
            tail.CopyTo(native, prefix.Length);
            BitConverter.GetBytes(37L).CopyTo(native, 256);
            Marshal.Copy(native, 0, memory, native.Length);
            var plan = new CreateProcessHookPlan(entry, native[..CreateProcessHookPlan.ProbeSize]);
            byte[] payload = plan.BuildPayload(block), jump = plan.BuildEntryJump(block);
            Marshal.Copy(payload, 0, (IntPtr)(long)block, payload.Length);
            Marshal.Copy(jump, 0, memory, jump.Length);
            if (!Native.FlushInstructionCache(process, memory, 8192)) throw new Win32Exception();
            var call = Marshal.GetDelegateForFunctionPointer<Probe>(memory);
            long expected = 52 + (ripRelative ? 37 : 0);
            check(call(IntPtr.Zero, IntPtr.Zero, 3, 4, 5, 6, 7, 8, 9, 10) == expected, "Native continuation and all ten arguments");
            text = Marshal.StringToHGlobalUni("TPHelper.Installer.exe");
            check(call(text, IntPtr.Zero, 3, 4, 5, 6, 7, 8, 9, 10) == 0 && Marshal.GetLastPInvokeError() == 2, "Existing filter result and error");
            check(Marshal.ReadInt32((IntPtr)(long)block, CreateProcessHookPlan.CounterOffset) == 1, "Counter remains separate from trampoline");
            Marshal.Copy(plan.Original, 0, memory, plan.Original.Length);
            if (!Native.FlushInstructionCache(process, memory, (nuint)plan.Original.Length)) throw new Win32Exception();
            check(call(text, IntPtr.Zero, 3, 4, 5, 6, 7, 8, 9, 10) == expected, "Restored original entry remains callable");
        }
        finally
        {
            if (text != IntPtr.Zero) Marshal.FreeHGlobal(text);
            Native.VirtualFreeEx(process, memory, 0, 0x8000);
        }
    }
}
