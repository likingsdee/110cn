using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;

internal static class ChatPasteSelfTests
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate void Probe(IntPtr widget, IntPtr state, IntPtr other);

    internal static int Run()
    {
        int count = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidDataException("聊天粘贴自测失败：" + name);
            count++;
        }
        try
        {
            Signatures(Check);
            ActiveFrames(Check);
            Transactions(Check);
            Execute(Check);
            Console.WriteLine($"Chat paste self-test: {count}/{count}; synthetic Win64 widget/native call and patch rollback; no game or clipboard accessed");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    static void Signatures(Action<bool, string> check)
    {
        var signatures = ChatPasteCompatibility.Signatures.ToDictionary(s => s.Rva, s => Convert.FromHexString(s.Bytes));
        ChatPasteCompatibility.Validate((rva, size) => signatures[rva]);
        check(true, "frozen chat and native paste signatures accepted");
        foreach (var entry in signatures)
            for (int index = 0; index < entry.Value.Length; index++)
            {
                byte[] corrupt = entry.Value.ToArray(); corrupt[index] ^= 1;
                bool refused = false;
                try { ChatPasteCompatibility.Validate((rva, size) => rva == entry.Key ? corrupt : signatures[rva]); }
                catch (InvalidDataException) { refused = true; }
                check(refused, "each frozen signature byte rejects a mismatch");
            }
        foreach (byte[]? missing in new byte[]?[] { null, [], [0xE8] })
        {
            bool refused = false;
            try { ChatPasteCompatibility.Validate((rva, size) => missing); }
            catch (InvalidDataException) { refused = true; }
            check(refused, "unreadable or short signature rejects installation");
        }
        byte[] call = Convert.FromHexString("E89B74AB01");
        check(ChatPasteCompatibility.Site == 0x3625160 && ChatPasteCompatibility.Original == "E89B74AB01" &&
            ChatPasteCompatibility.Site + 5 + BinaryPrimitives.ReadInt32LittleEndian(call.AsSpan(1)) == 0x50DC600 &&
            ChatPasteCompatibility.NativePaste == 0x50DC600, "one complete native chat CALL and target remain frozen");
    }

    static void ActiveFrames(Action<bool, string> check)
    {
        const long image = 0x140000000;
        foreach (var (start, end) in new (int, int)[] { (0x36250B0, 0x36251A7), (0x50DC600, 0x50DC8E0) })
        {
            foreach (var (address, active) in new (int, bool)[] { (start - 1, false), (start, true), (end - 1, true), (end, false) })
            {
                check(ChatPasteCompatibility.HasActiveFrame(image, image + address, []) == active, "instruction activity uses exact half-open bounds");
                for (int offset = 0; offset < 24; offset += 8)
                {
                    byte[] stack = new byte[24];
                    BinaryPrimitives.WriteInt64LittleEndian(stack.AsSpan(offset), image + address);
                    check(ChatPasteCompatibility.HasActiveFrame(image, image + 0x1000, stack) == active, "stack return activity uses exact half-open bounds");
                }
            }
        }
        byte[] truncated = new byte[15];
        BinaryPrimitives.WriteInt64LittleEndian(truncated.AsSpan(7), image + 0x3625165);
        check(!ChatPasteCompatibility.HasActiveFrame(image, image + 0x1000, truncated), "incomplete trailing stack word does not fabricate a frame");
    }

    static void Transactions(Action<bool, string> check)
    {
        byte[] original = Convert.FromHexString("E89B74AB01"), patch = [0xE8, 1, 2, 3, 4];
        foreach (byte[]? initial in new byte[]?[] { null, [], [0xE8], patch })
        {
            int initialWrites = 0; bool refused = false;
            try { ChatPasteCompatibility.ApplyPatch(patch, _ => initialWrites++, () => initial); }
            catch (InvalidDataException) { refused = true; }
            check(refused && initialWrites == 0, "initial mismatch rejects before any write");
        }
        byte[] memory = original.ToArray(); int writesOk = 0;
        ChatPasteCompatibility.ApplyPatch(patch, bytes => { writesOk++; memory = bytes.ToArray(); }, () => memory.ToArray());
        check(writesOk == 1 && memory.SequenceEqual(patch), "one verified write installs the complete CALL");

        memory = original.ToArray(); int writes = 0;
        var writeFailure = new IOException("synthetic partial write"); Exception? observed = null;
        try
        {
            ChatPasteCompatibility.ApplyPatch(patch, bytes =>
            {
                writes++;
                if (writes == 1) { bytes.AsSpan(0, 2).CopyTo(memory); throw writeFailure; }
                memory = bytes.ToArray();
            }, () => memory.ToArray());
        }
        catch (Exception error) { observed = error; }
        check(ReferenceEquals(writeFailure, observed) && writes == 2 && memory.SequenceEqual(original),
            "partial write restores original bytes and retains the original failure");

        memory = original.ToArray(); writes = 0; int reads = 0; observed = null;
        try
        {
            ChatPasteCompatibility.ApplyPatch(patch, bytes => { writes++; memory = bytes.ToArray(); },
                () => ++reads == 2 ? new byte[5] : memory.ToArray());
        }
        catch (Exception error) { observed = error; }
        check(observed is IOException && observed is not ChatPasteRollbackException && writes == 2 && reads == 3 && memory.SequenceEqual(original),
            "failed patch verification restores and verifies original bytes");

        memory = original.ToArray(); writes = 0; observed = null;
        var rollbackFailure = new IOException("synthetic rollback write failure");
        try
        {
            ChatPasteCompatibility.ApplyPatch(patch, bytes =>
            {
                writes++;
                if (writes == 1) { bytes.AsSpan(0, 2).CopyTo(memory); throw writeFailure; }
                throw rollbackFailure;
            }, () => memory.ToArray());
        }
        catch (Exception error) { observed = error; }
        check(observed is ChatPasteRollbackException aggregate && aggregate.InnerExceptions.Contains(writeFailure) &&
            aggregate.InnerExceptions.Contains(rollbackFailure) && writes == 2,
            "unconfirmed rollback retains both failures for fail-closed process handling");

        memory = original.ToArray(); writes = 0; reads = 0; observed = null;
        try
        {
            ChatPasteCompatibility.ApplyPatch(patch, bytes => { writes++; memory = bytes.ToArray(); },
                () => ++reads == 1 ? memory.ToArray() : new byte[5]);
        }
        catch (Exception error) { observed = error; }
        check(observed is ChatPasteRollbackException unverified && unverified.InnerExceptions.Count == 2 && writes == 2 && reads == 3,
            "failed rollback readback remains unsafe despite a completed restoration write");
    }

    // Independent frozen harness and native substitute execute the production
    // stub. They allocate only this process's synthetic memory, never a game.
    static void Execute(Action<bool, string> check)
    {
        const string probeHex = "5355565741544155415641574883EC584889D6488974244048892648894E084C89461049B9EFCDAB89674523014C894E1848B8E0AC6824DF9B571348894424204889442428488944243048BB887766554433221148BD998877665544332248BFAA9988776655443349BCBBAA99887766554449BDCCBBAA998877665549BEDDCCBBAA9988776649BFEEDDCCBBAA998877E86B0300004889742438488B742440488946204889562848894E304C8946384C894E404C8956484C895E504889665848895E6048896E6848897E704C8966784C89AE800000004C89B6880000004C89BE90000000488B44242048898698000000488B442428488986A0000000F30F7F86A8000000488B442438488986F8000000488B442430488986000100004883C458415F415E415D415C5F5E5D5BC3";
        const string nativeHex = "4989D249898AB80000000FB68189050000498982C00000004989A2C800000041FF82D00000004D8982D80000004D898AE0000000498992E8000000410FB68089050000498982F0000000C74144FECA0DD048B8EFCDAB8967452301488944240848894424104889442418488944242066480F6EC048B808F7E6D5C4B3A27148B908F7E6D5C4B3A21248BA08F7E6D5C4B3A22349B808F7E6D5C4B3A23449B908F7E6D5C4B3A24549BA08F7E6D5C4B3A25649BB08F7E6D5C4B3A267C3";
        const int stubOffset = 0x400, nativeOffset = 0x800, widgetSize = 0x600, stateSize = 0x110;
        IntPtr process = new(-1);
        IntPtr memory = Native.VirtualAllocEx(process, IntPtr.Zero, 4096, 0x3000, 4);
        if (memory == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        IntPtr first = IntPtr.Zero, second = IntPtr.Zero, state = IntPtr.Zero;
        try
        {
            first = Marshal.AllocHGlobal(widgetSize); second = Marshal.AllocHGlobal(widgetSize); state = Marshal.AllocHGlobal(stateSize);
            byte[] code = Convert.FromHexString(ChatPasteStub.Code);
            byte[] placeholder = BitConverter.GetBytes(0x1111111111111111L);
            int bindings = 0;
            for (int offset = 0; offset + 8 <= code.Length; offset++)
                if (code.AsSpan(offset, 8).SequenceEqual(placeholder))
                { BitConverter.GetBytes((memory + nativeOffset).ToInt64()).CopyTo(code, offset); bindings++; }
            byte[] probe = Convert.FromHexString(probeHex), native = Convert.FromHexString(nativeHex);
            check(bindings == 1 && probe.Length < stubOffset && stubOffset + code.Length < nativeOffset && nativeOffset + native.Length < 4096,
                "one native address binding and disjoint synthetic code regions");
            Marshal.Copy(probe, 0, memory, probe.Length);
            Marshal.Copy(code, 0, memory + stubOffset, code.Length);
            Marshal.Copy(native, 0, memory + nativeOffset, native.Length);
            if (!Native.VirtualProtectEx(process, memory, 4096, 0x20, out _) ||
                !Native.FlushInstructionCache(process, memory, 4096)) throw new Win32Exception(Marshal.GetLastWin32Error());
            var run = Marshal.GetDelegateForFunctionPointer<Probe>(memory);
            foreach (bool swap in new[] { false, true })
                foreach (byte old in new byte[] { 0, 1, 2, 255 })
                {
                    IntPtr widget = swap ? second : first, other = swap ? first : second;
                    byte[] before = Enumerable.Repeat((byte)0xA6, widgetSize).ToArray(); before[0x589] = old;
                    byte[] otherBefore = Enumerable.Repeat((byte)0x5B, widgetSize).ToArray(); otherBefore[0x589] = 0x6C;
                    Marshal.Copy(before, 0, widget, before.Length); Marshal.Copy(otherBefore, 0, other, otherBefore.Length);
                    Marshal.Copy(new byte[stateSize], 0, state, stateSize);
                    run(widget, state, other);
                    string name = $"widget {(swap ? 2 : 1)} old flag {old}";
                    check(Marshal.ReadInt32(state, 0xD0) == 1 && Marshal.ReadIntPtr(state, 0xB8) == widget &&
                        Marshal.ReadInt64(state, 0xC0) == 1 && Marshal.ReadIntPtr(state, 0xD8) == other &&
                        Marshal.ReadInt64(state, 0xF0) == 0x6C && Marshal.ReadIntPtr(state, 0xE8) == state &&
                        Marshal.ReadInt64(state, 0xE0) == 0x0123456789ABCDEFL,
                        name + " invokes original once with unchanged arguments and only its paste flag enabled");
                    check(Marshal.ReadByte(widget, 0x589) == old, name + " restores exact original flag after native return");
                    BinaryPrimitives.WriteUInt32LittleEndian(before.AsSpan(0x44), 0xD00DCAFE);
                    byte[] after = new byte[widgetSize], otherAfter = new byte[widgetSize];
                    Marshal.Copy(widget, after, 0, after.Length); Marshal.Copy(other, otherAfter, 0, otherAfter.Length);
                    check(before.SequenceEqual(after) && otherBefore.SequenceEqual(otherAfter), name + " retains native widget effects and leaves other objects untouched");
                    check(Marshal.ReadInt64(state) == Marshal.ReadInt64(state, 0x58) &&
                        (Marshal.ReadInt64(state, 0xC8) & 15) == 8 &&
                        Marshal.ReadInt64(state, 0x98) == 0x13579BDF2468ACE0L &&
                        Marshal.ReadInt64(state, 0xA0) == 0x13579BDF2468ACE0L &&
                        Marshal.ReadInt64(state, 0x100) == 0x13579BDF2468ACE0L,
                        name + " stack alignment and caller locals survive native writes to all four shadow slots");
                    check(Marshal.ReadInt64(state, 0x60) == 0x1122334455667788L &&
                        Marshal.ReadInt64(state, 0x68) == 0x2233445566778899L &&
                        Marshal.ReadInt64(state, 0x70) == 0x33445566778899AAL &&
                        Marshal.ReadInt64(state, 0x78) == 0x445566778899AABBL &&
                        Marshal.ReadInt64(state, 0x80) == 0x5566778899AABBCCL &&
                        Marshal.ReadInt64(state, 0x88) == 0x66778899AABBCCDDL &&
                        Marshal.ReadInt64(state, 0x90) == 0x778899AABBCCDDEEL && Marshal.ReadIntPtr(state, 0xF8) == state,
                        name + " all Win64 nonvolatile general registers retained");
                    check(Marshal.ReadInt64(state, 0x20) == 0x71A2B3C4D5E6F708L &&
                        Marshal.ReadInt64(state, 0xA8) == 0x0123456789ABCDEFL && Marshal.ReadInt64(state, 0xB0) == 0,
                        name + " native return and XMM0 effects retained");
                }
        }
        finally
        {
            if (state != IntPtr.Zero) Marshal.FreeHGlobal(state);
            if (second != IntPtr.Zero) Marshal.FreeHGlobal(second);
            if (first != IntPtr.Zero) Marshal.FreeHGlobal(first);
            Native.VirtualFreeEx(process, memory, 0, 0x8000);
        }
    }
}
