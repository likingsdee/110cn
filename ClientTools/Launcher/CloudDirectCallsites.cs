using System.Buffers.Binary;
using Iced.Intel;

// Only these independently verified native calls enter the direct transport.
// The client's original IAT and caller-sensitive import proxies remain intact.
internal static class CloudDirectCallsites
{
    internal const int AllocationBytes = 8192, PageBytes = 4096, GateStride = 128;
    internal const string GateHex = "49BB000000000000000049BA0000000000000000498B034C39D07504F390EBF4FFE0";
    internal const string PrefixHex = "5152415041514883EC2848B9000000000000000048B80000000000000000FFD04883C428415941585A59";
    internal static readonly uint[] ImportRvas = [0x7156178, 0x7156138, 0x7156140, 0x7156148, 0x7156090];
    internal readonly record struct Site(uint Rva, int Slot);
    internal static readonly Site[] Sites =
    [
        new(0x331FB3F,0), new(0x51AB23D,0),
        new(0x332037C,1), new(0x332047D,1), new(0x332053D,1), new(0x332063C,1), new(0x51AF20E,1),
        new(0x3320151,2), new(0x3320176,2), new(0x51AED15,2),
        new(0x331FBA1,3), new(0x331FE10,3), new(0x331FE5F,3), new(0x51AB5BA,3),
        new(0x51AB180,4), new(0x51AB3BD,4), new(0x51AEB0D,4)
    ];

    internal static bool IsReturnAddress(long image, long address) =>
        Sites.Any(site => address == image + site.Rva + 6);

    internal static byte[] Original(Site site) => Call(site.Rva, ImportRvas[site.Slot]);

    internal static byte[] Call(ulong instruction, ulong slot)
    {
        byte[] result = [0xFF, 0x15, 0, 0, 0, 0];
        long distance = checked((long)slot - (long)instruction - 6);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(2), checked((int)distance));
        return result;
    }

    internal static byte[] Gate(ulong gate, ulong slot)
    {
        if (gate == 0 || slot == 0 || gate >= 0x800000000000 || slot >= 0x800000000000)
            throw new ArgumentException("Invalid direct dispatcher address.");
        byte[] code = Convert.FromHexString(PrefixHex + GateHex);
        ulong page = gate & ~4095UL;
        BinaryPrimitives.WriteUInt64LittleEndian(code.AsSpan(12), page + PageBytes + CloudDirectBootstrap.ContextOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(code.AsSpan(22), page + CloudDirectBootstrap.CodeOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(code.AsSpan(44), slot);
        BinaryPrimitives.WriteUInt64LittleEndian(code.AsSpan(54), gate);
        return code;
    }

    internal static byte[] Initializer(byte[] configuration, ulong gatePage, ulong dispatchPage)
    {
        if (configuration.Length != 328 || BinaryPrimitives.ReadUInt32LittleEndian(configuration) != 328
            || BinaryPrimitives.ReadUInt32LittleEndian(configuration.AsSpan(4)) != 1
            || gatePage == 0 || gatePage % PageBytes != 0 || dispatchPage != checked(gatePage + PageBytes)
            || dispatchPage >= 0x800000000000 - PageBytes)
            throw new ArgumentException("Invalid callsite initializer.");
        byte[] result = new byte[344]; configuration.CopyTo(result, 0);
        BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(328), gatePage);
        BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(336), dispatchPage);
        return result;
    }

    internal static int SelfTest()
    {
        const ulong image = 0x140000000, page = 0x15C000000, data = page + PageBytes;
        int checks = 0;
        void Check(bool value, string name) { if (!value) throw new Exception(name); checks++; }
        foreach (var site in Sites)
        {
            var original = Decoder.Create(64, new ByteArrayCodeReader(Original(site)));
            original.IP = image + site.Rva; original.Decode(out var a);
            Check(a.Mnemonic == Mnemonic.Call && a.Length == 6 && a.IPRelativeMemoryAddress == image + ImportRvas[site.Slot], "Native import target");
            var patched = Decoder.Create(64, new ByteArrayCodeReader(Call(image + site.Rva, data + (ulong)site.Slot * 8)));
            patched.IP = image + site.Rva; patched.Decode(out var b);
            Check(b.Mnemonic == Mnemonic.Call && b.Length == 6 && b.IPRelativeMemoryAddress == data + (ulong)site.Slot * 8, "Dedicated dispatch target");
            Check(a.NextIP == b.NextIP && IsReturnAddress((long)image, (long)b.NextIP), "Exact caller and active-frame identity preserved");
            Check(CloudDirectStartupGate.HasActiveFrame((long)image, (long)(image + 0x1000), BitConverter.GetBytes(b.NextIP)), "All captured core return addresses block installation while active");
        }
        for (int i = 0; i < 5; i++)
        {
            ulong gate = page + (ulong)i * GateStride, slot = data + (ulong)i * 8;
            byte[] bytes = Gate(gate, slot);
            var decoder = Decoder.Create(64, new ByteArrayCodeReader(bytes)); decoder.IP = gate;
            var code = new List<Instruction>();
            while (decoder.IP < gate + (ulong)bytes.Length) { decoder.Decode(out var instruction); code.Add(instruction); }
            Check(bytes.Length == 76 && code.Count == 21 && code.All(x => x.Code != Code.INVALID), "Complete gate decode");
            Check(code[5].Immediate64 == data + CloudDirectBootstrap.ContextOffset && code[6].Immediate64 == page + CloudDirectBootstrap.CodeOffset, "Gate calls only own shared bootstrap context");
            code = code.Skip(13).ToList();
            Check(code[0].Op0Register == Register.R11 && code[0].Immediate64 == slot && code[1].Op0Register == Register.R10 && code[1].Immediate64 == gate, "Gate binds only own slot and address");
            Check(code[2].Op0Register == Register.RAX && code[2].MemoryBase == Register.R11 && code[3].Mnemonic == Mnemonic.Cmp && code[3].Op0Register == Register.RAX && code[3].Op1Register == Register.R10, "Poll published pointer");
            Check(code[4].Mnemonic == Mnemonic.Jne && code[4].NearBranchTarget == gate + 74 && code[5].Mnemonic == Mnemonic.Pause && code[6].NearBranchTarget == gate + 62 && code[7].Mnemonic == Mnemonic.Jmp && code[7].Op0Register == Register.RAX, "Wait and tailjump without modifying arguments or stack");
        }
        bool overflow = false;
        try { Call(image, image + 0x80000006); } catch (OverflowException) { overflow = true; }
        Check(overflow, "Out-of-range RIP target rejected");
        byte[] config = new byte[328]; BinaryPrimitives.WriteUInt32LittleEndian(config, 328); BinaryPrimitives.WriteUInt32LittleEndian(config.AsSpan(4), 1);
        byte[] init = Initializer(config, page, data);
        Check(init.Length == 344 && init.AsSpan(0,328).SequenceEqual(config) && BinaryPrimitives.ReadUInt64LittleEndian(init.AsSpan(328)) == page && BinaryPrimitives.ReadUInt64LittleEndian(init.AsSpan(336)) == data, "Initializer ABI");
        Console.WriteLine($"PASS direct callsite routing: {checks} checks; no DNF started.");
        return 0;
    }
}
