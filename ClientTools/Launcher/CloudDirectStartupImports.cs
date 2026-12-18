internal static class CloudDirectStartupImports
{
    // Matching disk image's original WS2_32 descriptor at RVA A07FCFC.
    internal static readonly (string Name, uint Rva, ushort Ordinal)[] Entries =
    [
        ("connect", 0x7156178, 4), ("send", 0x7156138, 19),
        ("recv", 0x7156140, 16), ("closesocket", 0x7156148, 3),
        ("WSAAsyncSelect", 0x7156090, 101)
    ];

    internal static bool AllUnresolved(ReadOnlySpan<ulong> observed)
    {
        if (observed.Length != Entries.Length) return false;
        for (int i = 0; i < Entries.Length; i++)
            if (observed[i] != (0x8000000000000000UL | Entries[i].Ordinal)) return false;
        return true;
    }

    internal static bool IsReady(ReadOnlySpan<ulong> observed, ReadOnlySpan<ulong> expected)
    {
        if (observed.Length != Entries.Length || expected.Length != Entries.Length)
            throw new ArgumentException("All five direct imports must be checked.");
        bool ready = true;
        for (int i = 0; i < Entries.Length; i++)
        {
            if (expected[i] == 0 || expected[i] >= 0x800000000000)
                throw new ArgumentException("Invalid system export address.");
            if (observed[i] == (0x8000000000000000UL | Entries[i].Ordinal))
                ready = false;
            else if (observed[i] != expected[i])
                throw new InvalidDataException($"直连启动网络入口不匹配：{Entries[i].Name} IAT_RVA=0x{Entries[i].Rva:X} actual=0x{observed[i]:X} expected=0x{expected[i]:X}。");
        }
        return ready;
    }

    internal static int SelfTest()
    {
        ulong[] expected = Enumerable.Range(0, Entries.Length).Select(i => 0x7FF000001000UL + (ulong)i * 256).ToArray();
        ulong[] pending = Entries.Select(e => 0x8000000000000000UL | e.Ordinal).ToArray();
        int checks = 0;
        void Check(bool condition) { if (!condition) throw new Exception("Direct import readiness assertion failed."); checks++; }
        void Reject(ulong[] values)
        {
            try { IsReady(values, expected); }
            catch (InvalidDataException) { checks++; return; }
            throw new Exception("Unknown direct import was accepted.");
        }
        Check(IsReady(expected, expected));
        Check(AllUnresolved(pending));
        Check(!AllUnresolved(expected));
        Check(!IsReady(pending, expected));
        for (int i = 0; i < Entries.Length; i++)
        {
            ulong[] values = [.. expected]; values[i] = pending[i];
            Check(!AllUnresolved(values));
            Check(!IsReady(values, expected));
            foreach (ulong invalid in new ulong[] { 0, 0x140001000, expected[i] + 1, pending[i] + 256 })
            {
                values[i] = invalid; Reject(values);
            }
        }
        // A pending early entry cannot hide a later unknown replacement.
        ulong[] mixed = [.. pending]; mixed[^1] = expected[^1] + 1; Reject(mixed);
        Console.WriteLine($"PASS direct import readiness: {checks} checks; no DNF started.");
        return 0;
    }
}
