using System.Security.Cryptography;

namespace Serve100.Host;

public sealed record PvfFileIdentity(long Bytes,string Sha256);
public sealed record PvfStartupIdentity(PvfFileIdentity Server,PvfFileIdentity? Client,bool ExpectedHashChecked);

/// <summary>Readonly startup identity checks, independent of the launcher and player storage.</summary>
public static class PvfStartupIntegrity
{
    public static async Task<PvfStartupIdentity> CheckAsync(string serverPvf,string? clientDirectory=null,
        string? expectedSha256=null,CancellationToken token=default)
    {
        string? expected=string.IsNullOrWhiteSpace(expectedSha256)?null:expectedSha256.Trim();
        if(expected is not null && (expected.Length!=64 || !expected.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Resources:PvfSha256 must be a complete SHA256, or omitted for a custom matching PVF");
        using var server=Open(serverPvf);
        var identity=await ReadAsync(server,token);
        if(expected is not null && !string.Equals(identity.Sha256,expected,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Server PVF SHA256 differs from Resources:PvfSha256; restore the intended resource or explicitly update the local expected hash");
        PvfFileIdentity? clientIdentity=null;
        if(!string.IsNullOrWhiteSpace(clientDirectory))
        {
            using var client=Open(Path.Combine(clientDirectory,"Script.pvf"));
            clientIdentity=await ReadAsync(client,token);
            if(clientIdentity!=identity)
                throw new InvalidDataException("Client and server Script.pvf size/SHA256 differ; synchronize the intended PVF and restart both before using resource-dependent items");
        }
        return new(identity,clientIdentity,expected is not null);
    }

    private static FileStream Open(string path)=>new(Path.GetFullPath(path),FileMode.Open,FileAccess.Read,FileShare.Read,
        128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);

    private static async Task<PvfFileIdentity> ReadAsync(FileStream stream,CancellationToken token)
    {
        long bytes=stream.Length;
        if(bytes==0)throw new InvalidDataException("Required Script.pvf is empty");
        string digest=Convert.ToHexString(await SHA256.HashDataAsync(stream,token));
        if(stream.Length!=bytes || stream.Position!=bytes)throw new IOException("PVF changed during startup identity check");
        return new(bytes,digest);
    }
}
