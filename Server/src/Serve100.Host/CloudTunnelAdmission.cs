using System.Net.Sockets;
using System.Text;

namespace Serve100.Host;

public sealed class CloudTunnelAdmission
{
    private readonly byte[] key;
    private readonly Dictionary<string, long> nonces = new(StringComparer.Ordinal);
    private readonly object gate = new();
    private readonly bool nativeTownProfile140;

    public CloudTunnelAdmission(byte[] key,bool nativeTownProfile140=false)
    {
        if (key.Length != 32) throw new ArgumentException("A 32-byte gateway key is required.", nameof(key));
        this.key = (byte[])key.Clone();
        this.nativeTownProfile140=nativeTownProfile140;
    }

    public async Task<string> AuthenticateAsync(Socket socket, CancellationToken cancellation)
    {
        return (await AuthenticatePeerAsync(socket,cancellation)).Account;
    }

    public async Task<(string Account,System.Net.IPAddress? Address)> AuthenticatePeerAsync(Socket socket,CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        byte[] header = new byte[CloudTunnelTicket.MaximumBytes];
        int size = 0;
        while (size < header.Length)
        {
            int received = await socket.ReceiveAsync(header.AsMemory(size, 1), SocketFlags.None, timeout.Token);
            if (received == 0) throw new InvalidDataException("Cloud admission proof missing.");
            size++;
            if (header[size - 1] == (byte)'\n') break;
        }
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var proof = CloudTunnelTicket.VerifyPeer(key, header.AsSpan(0, size), now);
        lock (gate)
        {
            foreach (string nonce in nonces.Where(pair => pair.Value < now.ToUnixTimeSeconds()).Select(pair => pair.Key).ToArray())
                nonces.Remove(nonce);
            if (nonces.Count >= 16384 || !nonces.TryAdd(proof.Nonce, proof.Expiry))
                throw new InvalidDataException("Cloud admission proof already used or admission capacity reached.");
        }
        byte[] reply = Encoding.ASCII.GetBytes(CloudTunnelTicket.Accepted);
        if(nativeTownProfile140)reply[^2]=(byte)'1';
        int sent = 0;
        while (sent < reply.Length)
        {
            int count = await socket.SendAsync(reply.AsMemory(sent), SocketFlags.None, timeout.Token);
            if (count == 0) throw new IOException("Cloud admission acknowledgement failed.");
            sent += count;
        }
        return (proof.Account,proof.PeerAddress);
    }
}
