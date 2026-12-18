using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Host;

/// <summary>Short-lived gateway proof for one loopback backend connection.</summary>
public static class CloudTunnelTicket
{
    public const string Prefix = "S9A1-CLOUD/1 ";
    public const string Accepted = "S9A1-CLOUD-OK0\n";
    public const int MaximumBytes = 256;

    public static byte[] ReadKey(string? value)
    {
        if (value is null || value.Length != 64 || !value.All(Uri.IsHexDigit))
            throw new InvalidOperationException("S9A1_CLOUD_TUNNEL_KEY must contain a 32-byte hexadecimal key.");
        return Convert.FromHexString(value);
    }

    public static bool ValidAccount(string account) => account.StartsWith("cloud:", StringComparison.Ordinal)
        && uint.TryParse(account.AsSpan(6), NumberStyles.None, CultureInfo.InvariantCulture, out uint id)
        && id > 0 && account == "cloud:" + id.ToString(CultureInfo.InvariantCulture);

    public static byte[] Create(byte[] key, string account, DateTimeOffset now,IPAddress? peerAddress=null)
    {
        if (key.Length != 32 || !ValidAccount(account)) throw new ArgumentException("Invalid cloud admission identity.");
        string payload = account + "|" + now.AddSeconds(15).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
            + "|" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        if(peerAddress is not null)
        {
            if(peerAddress.IsIPv4MappedToIPv6)peerAddress=peerAddress.MapToIPv4();
            if(peerAddress.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork)payload+="|"+peerAddress;
        }
        byte[] bytes = Encoding.ASCII.GetBytes(payload);
        string signature = Convert.ToHexString(HMACSHA256.HashData(key, bytes));
        return Encoding.ASCII.GetBytes(Prefix + payload + "|" + signature + "\n");
    }

    public static (string Account, long Expiry, string Nonce) Verify(byte[] key, ReadOnlySpan<byte> header, DateTimeOffset now)
    {
        var proof=VerifyPeer(key,header,now);
        return (proof.Account,proof.Expiry,proof.Nonce);
    }

    public static (string Account,long Expiry,string Nonce,IPAddress? PeerAddress) VerifyPeer(byte[] key,ReadOnlySpan<byte> header,DateTimeOffset now)
    {
        if (header.Length > MaximumBytes || header.IsEmpty || header[^1] != (byte)'\n')
            throw new InvalidDataException("Cloud admission proof rejected.");
        string text = Encoding.ASCII.GetString(header[..^1]);
        if (!text.StartsWith(Prefix, StringComparison.Ordinal)) throw new InvalidDataException("Cloud admission proof rejected.");
        string[] fields = text[Prefix.Length..].Split('|');
        long instant = now.ToUnixTimeSeconds();
        if (fields.Length is not (4 or 5) || !ValidAccount(fields[0]) ||
            !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out long expiry) ||
            expiry < instant || expiry > instant + 30 || fields[2].Length != 32 || fields[^1].Length != 64 ||
            !fields[2].All(Uri.IsHexDigit) || !fields[^1].All(Uri.IsHexDigit))
            throw new InvalidDataException("Cloud admission proof rejected.");
        byte[] payload = Encoding.ASCII.GetBytes(string.Join('|', fields[..^1]));
        byte[] actual = HMACSHA256.HashData(key, payload);
        if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(fields[^1])))
            throw new InvalidDataException("Cloud admission proof rejected.");
        IPAddress? peer=null;
        if(fields.Length==5&&(!IPAddress.TryParse(fields[3],out peer)||peer.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork||peer.ToString()!=fields[3]))
            throw new InvalidDataException("Invalid gateway peer address.");
        return (fields[0], expiry, fields[2],peer);
    }
}
