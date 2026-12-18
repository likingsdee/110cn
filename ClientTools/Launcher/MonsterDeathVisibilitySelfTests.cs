using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;

internal static class MonsterDeathVisibilitySelfTests
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate void Probe(IntPtr actor, IntPtr state, int originalDil);
    const long Image = 0x140000000;

    internal static int Run()
    {
        int count = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidDataException("怪物死亡显示自测失败：" + name);
            count++;
        }
        try
        {
            var signatures = MonsterDeathVisibilityCompatibility.Signatures.ToDictionary(s => s.Rva, s => Convert.FromHexString(s.Bytes));
            MonsterDeathVisibilityCompatibility.Validate((rva, size) => signatures[rva]);
            Check(true, "matched renderer, writer and retry accepted");
            foreach (var entry in signatures)
                for (int index = 0; index < entry.Value.Length; index++)
                {
                    byte[] corrupt = entry.Value.ToArray(); corrupt[index] ^= 1;
                    bool rejected = false;
                    try { MonsterDeathVisibilityCompatibility.Validate((rva, size) => rva == entry.Key ? corrupt : signatures[rva]); }
                    catch (InvalidDataException) { rejected = true; }
                    Check(rejected, "every signature byte rejects mismatch");
                }
            Check(MonsterDeathVisibilityCompatibility.HasActiveFrame(Image, Image + 0x3C6B8F0, []), "active renderer defers installation");
            byte[] stack = new byte[24];
            BinaryPrimitives.WriteInt64LittleEndian(stack.AsSpan(8), Image + 0x3C6B95C);
            Check(MonsterDeathVisibilityCompatibility.HasActiveFrame(Image, Image + 0x3BCC7A0, stack), "renderer callee return defers installation");
            BinaryPrimitives.WriteInt64LittleEndian(stack.AsSpan(8), Image + 0x3C6C0FD);
            Check(!MonsterDeathVisibilityCompatibility.HasActiveFrame(Image, Image + 0x3C6C0FD, stack), "completed renderer permits installation");
            Check(MonsterDeathVisibilityCompatibility.HasActiveFrame(Image, Image + 0x3BCD1F3, []), "active outline renderer defers installation");
            BinaryPrimitives.WriteInt64LittleEndian(stack.AsSpan(8), Image + 0x3BCD310);
            Check(MonsterDeathVisibilityCompatibility.HasActiveFrame(Image, Image + 0x4DCB7B0, stack), "outline draw callee defers installation");
            Execute(Check);
            MonsterDeathOutlineSelfTests.Execute(Check);
            Console.WriteLine($"Monster death visibility self-test: {count}/{count}; synthetic Win64 CMP/CALL and actor profiles; no game launched");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    static void Execute(Action<bool, string> check)
    {
        IntPtr process = new(-1);
        IntPtr memory = Native.VirtualAllocEx(process, IntPtr.Zero, 4096, 0x3000, 4);
        if (memory == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        IntPtr actor = Marshal.AllocHGlobal(1024), table = Marshal.AllocHGlobal(0xA28), state = Marshal.AllocHGlobal(96);
        try
        {
            byte[] code = Convert.FromHexString(MonsterDeathVisibilityStub.Code);
            byte[] placeholder = BitConverter.GetBytes(0x1111111111111111L);
            for (int offset = 0; offset + 8 <= code.Length; offset++)
                if (code.AsSpan(offset, 8).SequenceEqual(placeholder)) BitConverter.GetBytes(Image).CopyTo(code, offset);
            const int predicateOffset = 0x200;
            byte[] probe = Convert.FromHexString(MonsterDeathVisibilityStub.Probe);
            Marshal.Copy(probe, 0, memory, probe.Length);
            Marshal.Copy(code, 0, memory + predicateOffset, code.Length);
            if (!Native.VirtualProtectEx(process, memory, 4096, 0x20, out _) ||
                !Native.FlushInstructionCache(process, memory, 4096)) throw new Win32Exception();
            var run = Marshal.GetDelegateForFunctionPointer<Probe>(memory);
            int siteOffset = MonsterDeathVisibilityStub.ProbeSiteOffset;
            byte[] original = Convert.FromHexString(MonsterDeathVisibilityCompatibility.Original);
            byte[] patch = [0xE8, .. BitConverter.GetBytes(predicateOffset - siteOffset - 5), 0x90, 0x90];
            check(patch.Length == original.Length, "one complete CMP replaced; original conditional branch retained");

            void SetProfile(int setter = 0x3E4D750)
            {
                Marshal.Copy(new byte[0xA28], 0, table, 0xA28);
                foreach (var (slot, rva) in new (int, int)[]
                { (0x80,0x3BD5A90),(0xF8,0x3BD40D0),(0x8C8,0x3C7DF40),(0xA20,0x3C762C0),(0xA18,setter) })
                    Marshal.WriteInt64(table, slot, Image + rva);
                Marshal.Copy(new byte[1024], 0, actor, 1024);
                Marshal.WriteIntPtr(actor, table);
                Marshal.WriteByte(actor, 0x3CD, 1);
            }
            void WriteSite(byte[] bytes)
            {
                if (!Native.VirtualProtectEx(process, memory, 4096, 4, out uint previous)) throw new Win32Exception();
                Marshal.Copy(bytes, 0, memory + siteOffset, bytes.Length);
                if (!Native.VirtualProtectEx(process, memory, 4096, previous, out _) ||
                    !Native.FlushInstructionCache(process, memory, 4096)) throw new Win32Exception();
            }
            void Case(string name, bool hidden, int dil = 0)
            {
                byte[] before = new byte[1024]; Marshal.Copy(actor, before, 0, before.Length);
                WriteSite(original); run(actor, state, dil);
                long originalFlags = Marshal.ReadInt64(state, 0x38);
                WriteSite(patch); run(actor, state, dil);
                check((Marshal.ReadByte(state) == 1) == hidden, name);
                check(Marshal.ReadInt64(state, 8) == 0x1122334455667788L &&
                    Marshal.ReadInt64(state, 0x10) == 0x2233445566778899L &&
                    Marshal.ReadInt64(state, 0x18) == 0x33445566778899AAL &&
                    Marshal.ReadIntPtr(state, 0x20) == actor && Marshal.ReadInt64(state, 0x28) == dil &&
                    Marshal.ReadInt64(state, 0x30) == Marshal.ReadInt64(state, 0x40) &&
                    Marshal.ReadInt64(state, 0x48) == 0x445566778899AABBL &&
                    Marshal.ReadInt64(state, 0x50) == 0x5566778899AABBCCL &&
                    Marshal.ReadInt64(state, 0x58) == 0x66778899AABBCCDDL, name + " registers and stack preserved");
                byte[] after = new byte[1024]; Marshal.Copy(actor, after, 0, after.Length);
                check(before.SequenceEqual(after), name + " actor state remains read-only");
                if (!hidden || Marshal.ReadByte(actor, 0x3BA) != 1)
                    check((Marshal.ReadInt64(state, 0x38) & 0x8D5) == (originalFlags & 0x8D5), name + " original CMP flags preserved");
            }

            SetProfile(); Case("living/unreported monster draws", false);
            Marshal.WriteByte(actor, 0x3BA, 1); Case("reported ordinary monster hidden", true);
            SetProfile(0x4725820); Marshal.WriteByte(actor, 0x3BA, 1); Case("second native monster setter hidden", true);
            Marshal.WriteByte(actor, 0x3BA, 0); Case("native timeout reset restores drawing", false);
            Marshal.WriteByte(actor, 0x3BA, 2); Case("unknown report state uses original drawing", false);
            SetProfile(); Marshal.WriteByte(actor, 0x3CD, 0); Case("original invisible branch retained", true);
            SetProfile(); Case("original DIL comparison retained", true, 1);
            Marshal.WriteByte(actor, 0x3CD, 2); Case("original nonboolean visibility comparison retained", false, 1);
            foreach (var (slot, name) in new (int, string)[]
            { (0x80,"NPC/unknown type"),(0xF8,"player/proxy key"),(0x8C8,"unknown death getter"),(0xA20,"unknown HP getter"),(0xA18,"unknown setter") })
            {
                SetProfile(); Marshal.WriteByte(actor, 0x3BA, 1); Marshal.WriteInt64(table, slot, Image + 0x1234);
                Case(name + " draws normally", false);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(state); Marshal.FreeHGlobal(table); Marshal.FreeHGlobal(actor);
            Native.VirtualFreeEx(process, memory, 0, 0x8000);
        }
    }
}
