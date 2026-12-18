using System.Buffers.Binary;
using System.IO.Compression;

namespace Serve100.Protocol;

/// <summary>
/// Standard lookup tables used by the 110CN 14-slot packet ciphers
/// (Blowfish Pi P/S, RFC 2144 CAST5 S1..S8, NIST Skipjack F, Tweaked Anubis S,
/// Khazad S, 3GPP KASUMI S7/S9). Stored zlib+base64 to keep source compact.
/// </summary>
internal static class Client110CipherTables
{
    public static readonly uint[] BlowfishP = DecodeU32(
        "eNoBSAC3/4hqPyTTCKOFLooZE0RzcAMiOAmk0DGfKZj6LgiJbE7s5iEoRXcT0DjPZlS+bAzpNLcprMDdUHzJtdWE" +
        "PxcJR7XZ1RaSG/t5iSTgH6U=");

    public static readonly uint[] BlowfishS = DecodeU32(
        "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" +
        "4nfO49+PV+Zywzp3gvSf");

    public static readonly uint[] Cast5S = DecodeU32(
        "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" +
        "rbJQAWju6oOiso2e9YvqkPYBkQ==");

    public static readonly byte[] SkipjackF = DecodeBytes(
        "eNoBAAH//qPXCYP4SPb0syEVeJmxr/nnLU2KzkzKLlKV2R5OOEQoCt8CoBfxYGgSt3rD6fo9U5aEa7ryY5oZfK7l" +
        "9fcWaqI5tnsPwZOBG+60GurQkS+4VbnahT9Bv+BaWIBfZgvYkDXVwKczBmVpRQCUVm2Ym3aX/LLCsP7bIOHr1uTd" +
        "R0odQu2ebkk8zUMn0gfU3sdnGInLMB+Nxo+qyHTcyV1cMaRwiGEsnw0rh1CCVGQmfQNANEscc9HE/TvM+3+r5j5b" +
        "pa0EI5wUUSLwKXlxfv+MDuIM77xydW83oezTjmKLhhDoCHcRvpJPJMUyNp3P86a7rF5sqRNXJbXjvag6AQVZKkbF" +
        "J3+B");

    public static readonly byte[] AnubisS = DecodeBytes(
        "eNoBAAH//qfT5nHQrE15OsmR/B5HVL2MpXr7Y7jd1OWzxb6piAyiOd8p2iuoy0xLIqokQXCm+VrisDZ95DP/YCAI" +
        "i16rf3h8LFfS3G1+DVOUwygnBl+tZ1xVSA5S6kJbXTBYUVk8TjiKchTnxt5QjpLRd5NFms4tA2K2ub+Waz8HEq5A" +
        "NEY+28/szMGhwNYd9GE7ENhooLEKaWxJ+nbEnptumcK3mLyPhR+0+BEuACUcKj0FT3uyMpCvGaP3c50VdO7Knw8b" +
        "dYaEnEqXGmX27Qm7JoPrb4EEakMBF+GH9Y3jI4BEFmYh/tUx2TUYAmTy8VbNgsi68O/p6P2J18e1pC+VEwvz4DcD" +
        "1H+B");

    public static readonly byte[] KhazadS = DecodeBytes(
        "eNoBAAH//rpUL3RT09JNUKyNv3BSmkzq1ZfRM1Fbpt5IqJnbMrf8456Rm+K7QW6ly2uVofOxAszEHRTDY9pdX9x9" +
        "zX9abFz3Jv/t6J1vjhmg8IkPB6/7CBUNBAFk33Z53T0WPzdtOLlz6TVVcXuMcoj2Kj5eJ0YMZWhhA8FX1tlY2GbX" +
        "Osg8+panmOy4x65pS6upZwpH8rUi5e6+K4ESgxsOI/VFIc5JLPnmtigXghqL/ooJyYdO4S7k4OuQpB6FYAAl9PGU" +
        "C+d17zQx1NCGfq39KTA7n/jGEwYFxRF3fHp4Nhw5WRhWs7AkILKSo8BEYhC0hEOTwkq9jy28nGpAz6KATx/KqkIL" +
        "Qn+B");

    public static readonly byte[] KasumiS7 = DecodeBytes(
        "eNozM7KzEFOKS1Bjs49lEqpWNC9ULxJ1duTR99STlsyvCTTlrPQ3sbEySK3XqMhwc9cWqfKwFc/lTfFlFGAP4spM" +
        "Ki3x4Y7MYqgtSw5zlbOsCy8wFmSN54sKieZQTldIlHFKk5fS9WYJjVH1CjB0kS3WccjOkcgLVvHTEubXjCi3ZgYA" +
        "8tUfwQ==");

    public static readonly ushort[] KasumiS9 = DecodeU16(
        "eNoFwQNgGAAAwLD2tm3b9m7btm3btm3btm3btp0s4x0L6OUwyxqSiibjIRlo6mEHWJMxbuMPkyjlPCubmZZm8rPB" +
        "rMh15tHYDazjAy9MylkiAmVMw196motx3KYC461HYHL7hWy84iZTvG4IV/PWTiZynKVZwhFG2QO97zIv8544nHU9" +
        "U/1lAu/xxWn+IKQ12MkdVruYkmz3MCddYl0X8Zy5DKWhYfnJK8eyjyIcYIXTeURbh1HdNEbxI1vMbweiGZpPVCOv" +
        "SajDe2PzzL0+NCWFmc0JB1HUSVYyCsnpxE57c8v+/jYr7VnJPafRlxWUIIzRLeByWtvKJKbjkyMsZmFjcNzQzuG0" +
        "z11pVp+wzZ+eJ7x1nOBGXxOBCzQzCznozjGiesH5/ia+XwlGJTK62BrO4KsFyMtnYrmGuyy0EANtb1CbcNvEHmKt" +
        "GSnHUkoaw352sT99ne4s3tnOwUayFadcYD6OOpgHnCKPLwlHWmvxzXgu9xK1zOxoupqYZvRhlZG5yhEn8tFc7vYp" +
        "WMKjxDUTnSnLTENxhr+u4hlpGcUl41KVHyagOLGo6lRy+tJ1vmWWRZzCDVPQjbU0cgcvGGIx9hvRzmanLRspaBiu" +
        "ONwO7kXa0M0RbKE6pchiEB/bkAh2NLKzbUd58xmE7742sBksQwU3GZUmpre0j4xEeqoQkw/eNKGNCWsK7xrOlsSn" +
        "ORuszFyfOtL6NGIm/5zMHFs4w38s5BrpPEEo61nN8eywja1J5S8SsZU/juQi5RxCdutb3DGMtqa9CPCgMV3jY3b5" +
        "wNpM9olL/U5Ko3OFgVw0GjeIbVGS2dxF9iOHPQzOZQ8SiC4k95yBvM8+v7GL8ow1jg1swVBTe82rbicnx6ltAKfZ" +
        "TUIO2YB4ZPMWdZnPAN6Yn00Etyl7OEdHJrrVOw6yJ/tJRR+DMoGubOaASS3kcHqbmoLk4ZhV3ONJ1huCN4Snu5s9" +
        "b27O+B8FhwAQ");

    private static byte[] DecodeBytes(string base64Zlib)
    {
        byte[] compressed = Convert.FromBase64String(base64Zlib);
        using var input = new MemoryStream(compressed);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        zlib.CopyTo(output);
        return output.ToArray();
    }

    private static uint[] DecodeU32(string base64Zlib)
    {
        byte[] raw = DecodeBytes(base64Zlib);
        var result = new uint[raw.Length / 4];
        for (int i = 0; i < result.Length; i++)
            result[i] = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(i * 4));
        return result;
    }

    private static ushort[] DecodeU16(string base64Zlib)
    {
        byte[] raw = DecodeBytes(base64Zlib);
        var result = new ushort[raw.Length / 2];
        for (int i = 0; i < result.Length; i++)
            result[i] = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(i * 2));
        return result;
    }
}
