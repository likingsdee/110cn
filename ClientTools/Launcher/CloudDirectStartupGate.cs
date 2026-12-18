using System.Buffers.Binary;
using Iced.Intel;

// The launcher installs these gates while its owned game is suspended. Scope
// checks preserve the caller's return address; only volatile RAX/R10/R11 change.
// Gate allocations remain alive for the game lifetime, including after release.
internal static class CloudDirectStartupGate
{
    internal const int CodeBytes = 114;
    internal const string HexTemplate = "4C8B142449BB00000000000000004D39DA0F843200000049BB00000000000000004D39DA0F841F00000049BB00000000000000004D39DA0F840C00000048B80000000000000000FFE049BB0000000000000000498B0349BA00000000000000004C39D00F8507000000F390E9E3FFFFFFFFE0";

    internal static byte[] BuildConnect(ulong imageBase, ulong gateAddress, ulong originalExport)
        => Build(imageBase, gateAddress, originalExport, false);

    internal static byte[] BuildAsyncSelect(ulong imageBase, ulong gateAddress, ulong originalExport)
        => Build(imageBase, gateAddress, originalExport, true);

    private static byte[] Build(ulong imageBase, ulong gateAddress, ulong originalExport, bool asynchronous)
    {
        RequirePointer(imageBase); RequirePointer(gateAddress); RequirePointer(originalExport);
        RequirePointer(checked(imageBase + 0x7156178));
        if (gateAddress == originalExport) throw new ArgumentException("Gate cannot be its original export.");
        byte[] bytes = Convert.FromHexString(HexTemplate);
        ulong[] scopes = asynchronous ? [imageBase + 0x51AB186, imageBase + 0x51AB3C3, imageBase + 0x51AEB13]
            : [imageBase + 0x331FB45, imageBase + 0x51AB243, 0];
        for (int i = 0; i < 3; i++) BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(6 + i * 19), scopes[i]);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(63), originalExport);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(75), imageBase + (asynchronous ? 0x7156090UL : 0x7156178UL));
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(88), gateAddress);
        return bytes;
    }

    internal static byte[] BuildInitializer(byte[] nativeConfiguration, ulong connectGate, ulong asyncGate)
    {
        RequirePointer(connectGate); RequirePointer(asyncGate);
        if (connectGate == asyncGate || nativeConfiguration.Length != 328
            || BinaryPrimitives.ReadUInt32LittleEndian(nativeConfiguration) != 328
            || BinaryPrimitives.ReadUInt32LittleEndian(nativeConfiguration.AsSpan(4)) != 1)
            throw new ArgumentException("Invalid direct startup gate configuration.");
        byte[] wrapper = new byte[344]; nativeConfiguration.CopyTo(wrapper, 0);
        BinaryPrimitives.WriteUInt64LittleEndian(wrapper.AsSpan(328), connectGate);
        BinaryPrimitives.WriteUInt64LittleEndian(wrapper.AsSpan(336), asyncGate);
        return wrapper;
    }

    private static void RequirePointer(ulong pointer)
    {
        if (pointer == 0 || pointer >= 0x800000000000) throw new ArgumentException("Invalid Win64 user address.");
    }

    internal static bool HasActiveFrame(long imageBase, long ip, ReadOnlySpan<byte> stack)
    {
        RequirePointer(checked((ulong)imageBase)); RequirePointer(checked((ulong)imageBase + 0x51AEC00));
        bool Inside(long value)
        {
            long rva = value - imageBase;
            // Frozen DBF582 snapshot: entire connect/setup and both callbacks,
            // including a native thread waiting inside a Winsock callee.
            return CloudDirectCallsites.IsReturnAddress(imageBase, value) || rva is >= 0x331F7D0 and < 0x331FED6 or >= 0x51AAE20 and < 0x51AB2AA
                or >= 0x51AB330 and < 0x51AB53D or >= 0x51AEA80 and < 0x51AEC00;
        }
        if (Inside(ip)) return true;
        // Same conservative, aligned raw-stack policy as OwnedThreadInspection.
        for (int offset = 0; offset + 8 <= stack.Length; offset += 8)
            if (Inside(BinaryPrimitives.ReadInt64LittleEndian(stack[offset..]))) return true;
        return false;
    }

    internal static int SelfTest()
    {
        const ulong image = 0x140000000, gate = 0x180000000, original = 0x7FFB12345678, hook = 0x7FFB87654321;
        int checks = 0;
        void Check(bool value, string message)
        { if (!value) throw new InvalidDataException(message); checks++; }
        foreach (bool asynchronous in new[] { false, true })
        {
            byte[] bytes = asynchronous ? BuildAsyncSelect(image, gate, original) : BuildConnect(image, gate, original);
            Check(bytes.Length == 114, "Frozen native validator gate size");
            var decoder = Decoder.Create(64, new ByteArrayCodeReader(bytes)); decoder.IP = gate;
            var decoded = new List<Instruction>();
            while (decoder.IP < gate + (ulong)bytes.Length)
            {
                decoder.Decode(out var instruction);
                Check(instruction.Code != Code.INVALID, "Independent x64 gate decoder");
                decoded.Add(instruction);
            }
            Check(decoded.Count == 20, "Complete gate instruction boundaries");
            Check(decoded[0].Mnemonic == Mnemonic.Mov && decoded[0].Op0Register == Register.R10
                && decoded[0].MemoryBase == Register.RSP && decoded[0].MemoryDisplacement64 == 0,
                "Scope reads the existing return address without changing the stack");
            ulong[] scopes = asynchronous ? [image + 0x51AB186, image + 0x51AB3C3, image + 0x51AEB13]
                : [image + 0x331FB45, image + 0x51AB243, 0];
            for (int i = 0; i < 3; i++)
            {
                Check(decoded[1 + i * 3].Mnemonic == Mnemonic.Mov
                    && decoded[1 + i * 3].Op0Register == Register.R11 && decoded[1 + i * 3].Immediate64 == scopes[i],
                    "Each scope is bound to its exact native return address");
                Check(decoded[2 + i * 3].Mnemonic == Mnemonic.Cmp && decoded[2 + i * 3].Op0Register == Register.R10
                    && decoded[2 + i * 3].Op1Register == Register.R11
                    && decoded[3 + i * 3].Mnemonic == Mnemonic.Je && decoded[3 + i * 3].NearBranchTarget == gate + 73,
                    "Matched callers branch to the wait loop");
            }
            Check(decoded[10].Immediate64 == original && decoded[11].Mnemonic == Mnemonic.Jmp
                && decoded[11].Op0Register == Register.RAX, "Unrelated callers tailjump the original export");
            Check(decoded[12].Immediate64 == image + (asynchronous ? 0x7156090UL : 0x7156178UL)
                && decoded[13].MemoryBase == Register.R11 && decoded[14].Immediate64 == gate,
                "Wait loop is bound to its own IAT slot and gate address");
            Check(decoded[15].Mnemonic == Mnemonic.Cmp && decoded[15].Op0Register == Register.RAX
                && decoded[15].Op1Register == Register.R10 && decoded[16].Mnemonic == Mnemonic.Jne
                && decoded[16].NearBranchTarget == gate + 112 && decoded[17].Mnemonic == Mnemonic.Pause
                && decoded[18].Mnemonic == Mnemonic.Jmp && decoded[18].NearBranchTarget == gate + 83
                && decoded[19].Mnemonic == Mnemonic.Jmp && decoded[19].Op0Register == Register.RAX,
                "Only an atomic IAT replacement releases a matched caller");
            Check(decoded.All(instruction => instruction.Mnemonic != Mnemonic.Mov
                || instruction.Op0Kind == OpKind.Register && instruction.Op0Register is Register.RAX or Register.R10 or Register.R11),
                "All four Windows argument registers and stack remain untouched");
            foreach (ulong caller in scopes.Where(value => value != 0))
            {
                int polls = 0;
                ulong target = Simulate(decoded, caller, () => ++polls < 3 ? gate : hook);
                Check(target == hook && polls == 3, "Matched caller waits and tailjumps the installed hook");
            }
            int unrelatedPolls = 0;
            Check(Simulate(decoded, image + 0x1000, () => { unrelatedPolls++; return gate; }) == original
                && unrelatedPolls == 0, "Unrelated caller never waits or reads the gated slot");
        }
        byte[] configuration = new byte[328];
        BinaryPrimitives.WriteUInt32LittleEndian(configuration, 328);
        BinaryPrimitives.WriteUInt32LittleEndian(configuration.AsSpan(4), 1);
        byte[] wrapper = BuildInitializer(configuration, gate, gate + 0x1000);
        Check(wrapper.Length == 344 && wrapper.AsSpan(0, 328).SequenceEqual(configuration)
            && BinaryPrimitives.ReadUInt64LittleEndian(wrapper.AsSpan(328)) == gate
            && BinaryPrimitives.ReadUInt64LittleEndian(wrapper.AsSpan(336)) == gate + 0x1000,
            "Gated initializer preserves the frozen328-byte ABI and appends two pointers");
        foreach (var range in new (uint Start, uint End)[] { (0x331F7D0, 0x331FED6), (0x51AAE20, 0x51AB2AA),
            (0x51AB330, 0x51AB53D), (0x51AEA80, 0x51AEC00) })
        {
            Check(HasActiveFrame((long)image, (long)(image + range.Start), []), "Current core transition is active");
            Check(!HasActiveFrame((long)image, (long)(image + range.End), []), "Function end is exclusive");
            byte[] stack = new byte[17]; BinaryPrimitives.WriteUInt64LittleEndian(stack.AsSpan(8), image + range.End - 1);
            Check(HasActiveFrame((long)image, (long)(image + 0x1000), stack), "Caller waiting in a callee remains active");
        }
        Check(!HasActiveFrame((long)image, (long)(image + 0x1000), new byte[7]), "Partial stack words do not authorize a match");
        foreach (Action invalid in new Action[] { () => BuildConnect(0, gate, original),
            () => BuildAsyncSelect(image, 0, original), () => BuildConnect(image, gate, gate),
            () => BuildInitializer(new byte[327], gate, gate + 0x1000), () => BuildInitializer(configuration, gate, gate) })
        {
            bool rejected = false; try { invalid(); } catch (ArgumentException) { rejected = true; }
            Check(rejected, "Invalid gate bindings fail closed");
        }
        Console.WriteLine($"PASS direct startup gates: independent x64 decode, scoped waits/tailcalls, ABI344 and active-frame fences ({checks} checks).");
        return 0;
    }

    // Execute the independently decoded instructions with controlled IAT reads.
    // This checks branch semantics without executing or starting a game process.
    private static ulong Simulate(IReadOnlyList<Instruction> instructions, ulong caller, Func<ulong> readSlot)
    {
        ulong rax = 0, r10 = 0, r11 = 0; bool equal = false; int at = 0;
        for (int steps = 0; steps < 200; steps++)
        {
            var instruction = instructions[at++];
            if (instruction.Mnemonic == Mnemonic.Mov)
            {
                ulong value = instruction.Op1Kind == OpKind.Immediate64 ? instruction.Immediate64
                    : instruction.MemoryBase == Register.RSP ? caller : readSlot();
                if (instruction.Op0Register == Register.RAX) rax = value;
                else if (instruction.Op0Register == Register.R10) r10 = value; else r11 = value;
            }
            else if (instruction.Mnemonic == Mnemonic.Cmp)
                equal = instruction.Op0Register == Register.R10 ? r10 == r11 : rax == r10;
            else if (instruction.Mnemonic == Mnemonic.Jmp && instruction.Op0Kind == OpKind.Register) return rax;
            else if (instruction.Mnemonic == Mnemonic.Jmp || instruction.Mnemonic == Mnemonic.Je && equal
                || instruction.Mnemonic == Mnemonic.Jne && !equal)
            {
                at = Enumerable.Range(0, instructions.Count).Single(index => instructions[index].IP == instruction.NearBranchTarget);
            }
        }
        throw new InvalidDataException("Gate did not reach a tailcall within its synthetic release schedule.");
    }
}
