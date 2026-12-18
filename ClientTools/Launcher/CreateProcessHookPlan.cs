using Iced.Intel;

// Only used for the owned client's CreateProcessW entry. System instructions
// come from this machine, not from a saved Windows build or from game data.
internal sealed class CreateProcessHookPlan
{
    internal const int ProbeSize = 64;
    internal const int AllocationSize = 4096;
    internal const ulong ContinuationMarker = 0x7777777777777777;
    internal byte[] Original { get; }
    internal ulong Entry { get; }
    readonly List<Instruction> instructions;
    static readonly byte[] Filter = Convert.FromHexString(Stubs.Hook);
    internal static int CounterOffset => Filter.Length - sizeof(int);
    internal static int TrampolineOffset => (Filter.Length + 15) & ~15;

    internal CreateProcessHookPlan(ulong entry, byte[] nativeBytes)
    {
        Entry = entry;
        var decoder = Decoder.Create(64, new ByteArrayCodeReader(nativeBytes));
        decoder.IP = entry;
        instructions = [];
        int length = 0;
        while (length < 14)
        {
            var instruction = decoder.Decode();
            // Do not follow somebody else's detour or copy a return/branch
            // across a function boundary. RIP-relative data is relocated below.
            if (instruction.IsInvalid || instruction.FlowControl != FlowControl.Next ||
                instruction.Length == 0 || length + instruction.Length > Math.Min(ProbeSize, nativeBytes.Length))
                throw new InvalidDataException("CreateProcessW 入口含跳转或无效指令，拒绝覆盖；请提供启动日志。");
            instructions.Add(instruction);
            length += instruction.Length;
        }
        Original = nativeBytes[..length];
    }

    internal byte[] BuildPayload(ulong block)
    {
        byte[] filter = (byte[])Filter.Clone();
        byte[] marker = BitConverter.GetBytes(ContinuationMarker);
        int markerAt = filter.AsSpan().IndexOf(marker);
        if (markerAt < 0 || filter.AsSpan(markerAt + marker.Length).IndexOf(marker) >= 0)
            throw new InvalidDataException("Helper continuation marker is not unique");
        ulong trampoline = checked(block + (uint)TrampolineOffset);
        BitConverter.GetBytes(trampoline).CopyTo(filter, markerAt);
        var relocated = new List<Instruction>(instructions)
        {
            Instruction.CreateBranch(Code.Jmp_rel32_64, checked(Entry + (uint)Original.Length))
        };
        using var stream = new MemoryStream();
        var codeBlock = new InstructionBlock(new StreamCodeWriter(stream), relocated, trampoline);
        if (!BlockEncoder.TryEncode(64, codeBlock, out string? error, out _))
            throw new InvalidDataException("Cannot relocate CreateProcessW: " + error);
        byte[] continuation = stream.ToArray();
        int length = checked(TrampolineOffset + continuation.Length);
        if (length > AllocationSize) throw new InvalidDataException("Helper trampoline exceeds allocation");
        byte[] result = new byte[length];
        filter.CopyTo(result, 0);
        continuation.CopyTo(result, TrampolineOffset);
        return result;
    }

    internal byte[] BuildEntryJump(ulong block)
    {
        byte[] jump = Enumerable.Repeat((byte)0x90, Original.Length).ToArray();
        jump[0] = 0xFF; jump[1] = 0x25;
        Array.Clear(jump, 2, 4);
        BitConverter.GetBytes(block).CopyTo(jump, 6);
        return jump;
    }

    internal bool MatchesOwnedPayload(ulong block, byte[] actual)
    {
        byte[] expected = BuildPayload(block);
        return actual.Length == expected.Length &&
            actual.AsSpan(0, CounterOffset).SequenceEqual(expected.AsSpan(0, CounterOffset)) &&
            actual.AsSpan(CounterOffset + 4).SequenceEqual(expected.AsSpan(CounterOffset + 4));
    }
}
