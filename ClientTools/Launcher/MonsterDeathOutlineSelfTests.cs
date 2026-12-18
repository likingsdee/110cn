using System.ComponentModel;
using System.Runtime.InteropServices;

internal static class MonsterDeathOutlineSelfTests
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate void Probe(IntPtr actor, IntPtr state);

    internal static void Execute(Action<bool, string> check)
    {
        IntPtr process = new(-1);
        const int allocationSize = 0x5000;
        IntPtr memory = Native.VirtualAllocEx(process, IntPtr.Zero, allocationSize, 0x3000, 4);
        if (memory == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        IntPtr actor = Marshal.AllocHGlobal(1024), table = Marshal.AllocHGlobal(0xA28), state = Marshal.AllocHGlobal(256);
        try
        {
            const int predicateOffset = 0x200, getterOffset = 0x4000, hpGetterOffset = getterOffset - (0x3C79610 - 0x3C762C0);
            long image = memory.ToInt64() + getterOffset - 0x3C79610;
            byte[] code = Convert.FromHexString(MonsterDeathOutlineStub.Code);
            byte[] placeholder = BitConverter.GetBytes(0x1111111111111111L);
            for (int offset = 0; offset + 8 <= code.Length; offset++)
                if (code.AsSpan(offset, 8).SequenceEqual(placeholder)) BitConverter.GetBytes(image).CopyTo(code, offset);
            byte[] probe = Convert.FromHexString(MonsterDeathOutlineStub.Probe);
            byte[] getter = Convert.FromHexString(MonsterDeathOutlineStub.Getter);
            byte[] hpGetter = Convert.FromHexString(MonsterDeathOutlineStub.HpGetter);
            check(probe.Length < predicateOffset && code.Length < hpGetterOffset - predicateOffset && hpGetterOffset + hpGetter.Length < getterOffset, "outline synthetic code regions do not overlap");
            Marshal.Copy(probe, 0, memory, probe.Length);
            Marshal.Copy(code, 0, memory + predicateOffset, code.Length);
            Marshal.Copy(getter, 0, memory + getterOffset, getter.Length);
            Marshal.Copy(hpGetter, 0, memory + hpGetterOffset, hpGetter.Length);
            if (!Native.VirtualProtectEx(process, memory, allocationSize, 0x20, out _) ||
                !Native.FlushInstructionCache(process, memory, allocationSize)) throw new Win32Exception();
            var run = Marshal.GetDelegateForFunctionPointer<Probe>(memory);
            int siteOffset = MonsterDeathOutlineStub.ProbeSiteOffset;
            byte[] original = Convert.FromHexString(MonsterDeathVisibilityCompatibility.OutlineOriginal);
            byte[] patch = [0xE8, .. BitConverter.GetBytes(predicateOffset - siteOffset - 5), 0x90, 0x90, 0x90];
            check(patch.Length == original.Length, "outline CMP replaced without changing original JE or body continuation");
            byte[] xmm = Enumerable.Range(1, 96).Select(i => (byte)i).ToArray();

            void SetProfile(int phase = 5, int setter = 0x3E4D750)
            {
                Marshal.Copy(new byte[0xA28], 0, table, 0xA28);
                foreach (var (slot, rva) in new (int, int)[]
                { (0x80,0x3BD5A90),(0xF8,0x3BD40D0),(0x8C8,0x3C7DF40),(0xA20,0x3C762C0),(0xA18,setter),(0x230,0x3C79610) })
                    Marshal.WriteInt64(table, slot, image + rva);
                Marshal.Copy(new byte[1024], 0, actor, 1024);
                Marshal.WriteIntPtr(actor, table);
                Marshal.WriteInt32(actor, 0x100, phase); // synthetic getter result, not the native encoded state
                Marshal.WriteInt64(actor, 0x110, 100); // synthetic native 64-bit HP result
                Marshal.WriteByte(actor, 0x34C, 1);
            }
            void WriteSite(byte[] bytes)
            {
                if (!Native.VirtualProtectEx(process, memory, 4096, 4, out uint previous)) throw new Win32Exception();
                Marshal.Copy(bytes, 0, memory + siteOffset, bytes.Length);
                if (!Native.VirtualProtectEx(process, memory, 4096, previous, out _) ||
                    !Native.FlushInstructionCache(process, memory, 4096)) throw new Win32Exception();
            }
            void Case(string name, bool hidden)
            {
                byte[] before = new byte[1024]; Marshal.Copy(actor, before, 0, before.Length);
                Marshal.Copy(xmm, 0, state + 128, xmm.Length);
                WriteSite(original); run(actor, state);
                long originalFlags = Marshal.ReadInt64(state, 0x38);
                WriteSite(patch); run(actor, state);
                check((Marshal.ReadByte(state) == 1) == hidden, name);
                check(Marshal.ReadInt64(state, 8) == 0x1122334455667788L &&
                    Marshal.ReadInt64(state, 0x10) == 0x2233445566778899L &&
                    Marshal.ReadInt64(state, 0x18) == 0x33445566778899AAL &&
                    Marshal.ReadIntPtr(state, 0x20) == actor && Marshal.ReadIntPtr(state, 0x28) == actor &&
                    Marshal.ReadInt64(state, 0x30) == Marshal.ReadInt64(state, 0x40) &&
                    Marshal.ReadInt64(state, 0x48) == 0x445566778899AABBL &&
                    Marshal.ReadInt64(state, 0x50) == 0x5566778899AABBCCL &&
                    Marshal.ReadInt64(state, 0x58) == 0x66778899AABBCCDDL, name + " GPRs, shadow space and stack alignment");
                byte[] actualXmm = new byte[96]; Marshal.Copy(state + 128, actualXmm, 0, actualXmm.Length);
                check(actualXmm.SequenceEqual(xmm), name + " volatile XMM registers preserved");
                byte[] after = new byte[1024]; Marshal.Copy(actor, after, 0, after.Length);
                check(before.SequenceEqual(after), name + " actor unchanged");
                if (!hidden || Marshal.ReadByte(actor, 0x34C) == 0)
                    check((Marshal.ReadInt64(state, 0x38) & 0x8D5) == (originalFlags & 0x8D5), name + " original CMP flags");
            }

            SetProfile(); Case("death phase before C39 suppresses outline", true);
            Marshal.WriteByte(actor, 0x3BA, 1); Case("death phase after C39 suppresses outline", true);
            SetProfile(setter: 0x4725820); Case("alternate ordinary monster setter", true);
            foreach (int phase in new[] { -1, 0, 1, 2, 3, 4, 6, 9, int.MaxValue })
            { SetProfile(phase); Case("non-death phase " + phase + " keeps outline", false); }
            foreach (long hp in new[] { 0L, -1L, long.MinValue, 1L, 1L << 32, long.MaxValue })
            { SetProfile(0); Marshal.WriteInt64(actor, 0x110, hp); Case("pre-death phase with 64-bit HP " + hp, hp <= 0); }
            SetProfile(); Marshal.WriteByte(actor, 0x34C, 0); Case("original disabled outline", true);
            SetProfile(0); Marshal.WriteByte(actor, 0x34C, 2); Case("nonboolean enabled outline", false);
            foreach (int slot in new[] { 0x80, 0xF8, 0x8C8, 0xA20, 0xA18, 0x230 })
            {
                SetProfile(); Marshal.WriteInt64(table, slot, image + 0x1234);
                Case("unknown profile slot " + slot + " retains native draw without getter call", false);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(state); Marshal.FreeHGlobal(table); Marshal.FreeHGlobal(actor);
            Native.VirtualFreeEx(process, memory, 0, 0x8000);
        }
    }
}
