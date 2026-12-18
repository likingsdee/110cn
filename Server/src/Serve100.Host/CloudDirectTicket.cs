using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Host;

/// <summary>Reusable launch grant carried only inside authenticated TLS connections.</summary>
public static class CloudDirectTicket
{
    public const string Prefix="S9A1-DIRECT/1 ";
    public const string Accepted="S9A1-DIRECT-OK0\n";
    public const int MaximumBytes=256;
    public static readonly TimeSpan MaximumLifetime=TimeSpan.FromHours(12);

    public static byte[] Create(byte[] key,string account,DateTimeOffset now,DateTimeOffset expires)
    {
        if(key.Length!=32||!CloudTunnelTicket.ValidAccount(account)||expires<=now||expires-now>MaximumLifetime
            ||expires.ToUnixTimeSeconds()<=now.ToUnixTimeSeconds())
            throw new ArgumentException("Invalid direct launch grant identity or lifetime.");
        string payload=account+"|"+expires.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
            +"|"+Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        return Encoding.ASCII.GetBytes(Prefix+payload+"|"+Convert.ToHexString(HMACSHA256.HashData(key,Encoding.ASCII.GetBytes(payload)))+"\n");
    }

    public static (string Account,long Expiry,string Nonce) Verify(byte[] key,ReadOnlySpan<byte> header,DateTimeOffset now)
    {
        if(key.Length!=32||header.IsEmpty||header.Length>MaximumBytes||header[^1]!=(byte)'\n')throw Rejected();
        foreach(byte value in header)if(value>127)throw Rejected();
        string text=Encoding.ASCII.GetString(header[..^1]);
        if(!text.StartsWith(Prefix,StringComparison.Ordinal))throw Rejected();
        string[] fields=text[Prefix.Length..].Split('|');
        long instant=now.ToUnixTimeSeconds();
        if(fields.Length!=4||!CloudTunnelTicket.ValidAccount(fields[0])
            ||!long.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out long expiry)
            ||fields[1]!=expiry.ToString(CultureInfo.InvariantCulture)
            ||fields[2].Length!=32||fields[3].Length!=64||!fields[2].All(Uri.IsHexDigit)||!fields[3].All(Uri.IsHexDigit))throw Rejected();
        byte[] actual=HMACSHA256.HashData(key,Encoding.ASCII.GetBytes(string.Join('|',fields[..3])));
        if(!CryptographicOperations.FixedTimeEquals(actual,Convert.FromHexString(fields[3])))throw new InvalidDataException(SignatureMismatch);
        if(expiry<=instant)throw new InvalidDataException(Expired);
        if(expiry>now.Add(MaximumLifetime).ToUnixTimeSeconds())throw new InvalidDataException(LifetimeExceeded);
        return(fields[0],expiry,fields[2]);
    }
    private const string Malformed="Direct launch grant malformed.";
    private const string SignatureMismatch="Direct launch grant signature mismatch.";
    private const string Expired="Direct launch grant expired.";
    private const string LifetimeExceeded="Direct launch grant lifetime exceeded.";
    private static InvalidDataException Rejected()=>new(Malformed);
}
