using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

public sealed record LocalWeiyangRandomSample(int Bound,int Value);

/// <summary>User-approved local sampling policy; not a reconstruction of the original server algorithms.</summary>
public static class LocalWeiyangSampling
{
    public const string Policy="LocalWeiyangSampling/v1";
    public static int Weighted(IReadOnlyList<ulong> weights,Func<int,int> random)
    {
        ulong total=0;foreach(ulong weight in weights)
        {if(weight>int.MaxValue||total>(ulong)int.MaxValue-weight)throw new InvalidDataException("Weiyang weighted source exceeds the supported random bound");total+=weight;}
        if(total==0)throw new InvalidDataException("Weiyang weighted source has no positive candidate");
        int value=random((int)total);if(value<0||(ulong)value>=total)throw new InvalidDataException("Weiyang random result exceeds its requested bound");
        ulong at=(ulong)value;for(int i=0;i<weights.Count;i++){if(at<weights[i])return i;at-=weights[i];}
        throw new InvalidDataException("Weiyang weighted source is incomplete");
    }
    internal static bool IsHash(string value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    internal static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    internal sealed class Draw(Func<int,int> source)
    {
        private readonly List<LocalWeiyangRandomSample> _samples=[];
        public int Next(int bound)
        {
            if(bound<=0||_samples.Count>=65536)throw new InvalidDataException("Weiyang random bound or draw budget is invalid");
            int value=source(bound);if(value<0||value>=bound)throw new InvalidDataException("Weiyang random result exceeds its requested bound");
            _samples.Add(new(bound,value));return value;
        }
        public ImmutableArray<LocalWeiyangRandomSample> Samples=>_samples.ToImmutableArray();
    }
    internal sealed class Replay(ImmutableArray<LocalWeiyangRandomSample> samples)
    {
        private int _at;
        public int Next(int bound)
        {
            if(samples.IsDefault||_at>=samples.Length||samples[_at].Bound!=bound||samples[_at].Value<0||samples[_at].Value>=bound)
                throw new InvalidDataException("Weiyang frozen random input is incomplete or conflicting");
            return samples[_at++].Value;
        }
        public void Complete(){if(samples.IsDefault||_at!=samples.Length)throw new InvalidDataException("Weiyang frozen random input has unused values");}
    }
}
