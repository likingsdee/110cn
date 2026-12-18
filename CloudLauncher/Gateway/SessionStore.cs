using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace HF100.CloudGateway;

internal sealed class SessionStore : IDisposable
{
    private readonly ConcurrentDictionary<string, Session> sessions = new(StringComparer.Ordinal);
    private readonly object creationGate = new();

    internal LoginSession Create(string account, string mid)
    {
        lock (creationGate)
        {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach ((string key, Session session) in sessions)
        {
            if (session.ExpiresUtc <= now)
                if(sessions.TryRemove(new KeyValuePair<string, Session>(key, session)))session.Dispose();
        }
        if(sessions.Count>=10000)throw new InvalidOperationException("Login session capacity reached.");
        byte[] tokenBytes = RandomNumberGenerator.GetBytes(32);
        string token = Convert.ToHexString(tokenBytes);
        string digest = Convert.ToHexString(SHA256.HashData(tokenBytes));
        CryptographicOperations.ZeroMemory(tokenBytes);
        DateTimeOffset expires = now.AddHours(12);
        sessions[digest] = new Session(account, mid, expires);
        return new LoginSession(token, expires, mid);
        }
    }

    internal bool IsValid(string? token)=>TryGet(token,out _);

    internal bool TryGet(string? token,out Session session)
    {
        session=null!;
        if (token == null || token.Length != 64)
            return false;
        byte[] bytes;
        try
        {
            bytes = Convert.FromHexString(token);
        }
        catch (FormatException)
        {
            return false;
        }
        string digest = Convert.ToHexString(SHA256.HashData(bytes));
        CryptographicOperations.ZeroMemory(bytes);
        if (!sessions.TryGetValue(digest, out Session? found))
            return false;
        if (found.ExpiresUtc > DateTimeOffset.UtcNow && !found.Stop.IsCancellationRequested)
        {
            session=found;
            return true;
        }
        if(sessions.TryRemove(new KeyValuePair<string, Session>(digest, found)))found.Dispose();
        return false;
    }

    internal void Revoke(string? token)
    {
        if(token is null || token.Length!=64 || !token.All(Uri.IsHexDigit))return;
        string digest=Convert.ToHexString(SHA256.HashData(Convert.FromHexString(token)));
        if(sessions.TryRemove(digest,out Session? session))session.Dispose();
    }

    public void Dispose()
    {
        foreach(string key in sessions.Keys)
            if(sessions.TryRemove(key,out Session? session))session.Dispose();
    }

    internal sealed class Session : IDisposable
    {
        private readonly CancellationTokenSource stop=new();
        private int disposed;
        internal string Account {get;}
        internal string Mid {get;}
        internal DateTimeOffset ExpiresUtc {get;}
        internal CancellationToken Stop {get;}
        internal SemaphoreSlim TunnelSlots {get;}=new(16,16);

        internal Session(string account,string mid,DateTimeOffset expiresUtc)
        {
            Account=account;
            Mid=mid;
            ExpiresUtc=expiresUtc;
            Stop=stop.Token;
            TimeSpan remaining=expiresUtc-DateTimeOffset.UtcNow;
            stop.CancelAfter(remaining>TimeSpan.Zero?remaining:TimeSpan.Zero);
        }

        public void Dispose()
        {
            if(Interlocked.Exchange(ref disposed,1)!=0)return;
            stop.Cancel();stop.Dispose();
            // Running tunnels release their own slot during shutdown.
        }
    }
}
