using System.Net;
using System.Net.Sockets;
using Iced.Intel;

internal static class CloudNativeFields
{
    internal static byte[] LoginStub(byte[] original, string address, string port)
    {
        if (!IPAddress.TryParse(address, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork
            || ip.ToString() != address || address.Length > 15 || !ushort.TryParse(port, out ushort number)
            || number == 0 || number.ToString(System.Globalization.CultureInfo.InvariantCulture) != port)
            throw new InvalidDataException("Invalid native channel endpoint.");
        byte[] result = (byte[])original.Clone();
        Patch(9, address.Length); Patch(4, port.Length);
        return result;

        void Patch(int before, int after)
        {
            byte[] expected = [0x49, 0xC7, 0xC0, (byte)before, 0, 0, 0];
            int match = -1;
            for (int i = 0; i <= result.Length - expected.Length; i++)
                if (result.AsSpan(i, expected.Length).SequenceEqual(expected))
                {
                    if (match >= 0) throw new InvalidDataException("Ambiguous native TCLS length instruction.");
                    match = i;
                }
            if (match < 0) throw new InvalidDataException("Native TCLS length instruction changed.");
            BitConverter.GetBytes(after).CopyTo(result, match + 3);
        }
    }

    internal static int SelfTest()
    {
        foreach (var endpoint in new[] { ("127.0.0.1", "7001"), ("103.236.92.250", "7001"), ("203.123.123.123", "17001") })
        {
            byte[] original = Convert.FromHexString(Stubs.Login);
            byte[] stub = LoginStub(original, endpoint.Item1, endpoint.Item2);
            var decoder = Decoder.Create(64, new ByteArrayCodeReader(stub));
            var lengths = new List<long>();
            while (decoder.IP < (ulong)stub.Length)
            {
                decoder.Decode(out var instruction);
                if (instruction.Mnemonic == Mnemonic.Mov && instruction.Op0Kind == OpKind.Register
                    && instruction.Op0Register == Register.R8 && instruction.Op1Kind == OpKind.Immediate32to64)
                    lengths.Add(instruction.Immediate32to64);
            }
            if (!lengths.SequenceEqual(new long[] { endpoint.Item1.Length, endpoint.Item2.Length, 2 }))
                throw new InvalidOperationException("TCLS native string lengths must match the actual cloud address and port.");
            if (!original.SequenceEqual(Convert.FromHexString(Stubs.Login))) throw new InvalidOperationException("Shared stub mutated.");
        }
        Console.WriteLine("PASS native TCLS IPv4/port string lengths through independent x64 decoder.");
        return 0;
    }
}
