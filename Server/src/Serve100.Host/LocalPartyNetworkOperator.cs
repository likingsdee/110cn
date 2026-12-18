using System.Buffers.Binary;
using System.Net;

namespace Serve100.Host;

// BGP IPv4 lists from the 86 server (gaoyifan/china-operator-ip, MIT).
internal static class LocalPartyNetworkOperator
{
    private sealed record Range(uint First,uint Last);
    private static readonly Range[][] Operators= new[]{"chinanet","unicom","cmcc","cernet"}.Select(Load).ToArray();

    public static bool Same(IPAddress first,IPAddress second)
    {
        int owner=Classify(first);
        return owner>=0&&owner==Classify(second);
    }

    private static int Classify(IPAddress address)
    {
        uint ip=BinaryPrimitives.ReadUInt32BigEndian(address.GetAddressBytes());
        int owner=-1;
        for(int i=0;i<Operators.Length;i++)
        {
            var ranges=Operators[i];
            int lo=0,hi=ranges.Length;
            while(lo<hi)
            {
                int mid=lo+(hi-lo)/2;
                if(ranges[mid].Last<ip)lo=mid+1;else hi=mid;
            }
            if(lo==ranges.Length||ranges[lo].First>ip)continue;
            if(owner>=0)return -1;
            owner=i;
        }
        return owner;
    }

    private static Range[] Load(string name)
    {
        using var input=typeof(LocalPartyNetworkOperator).Assembly.GetManifestResourceStream("ChinaOperatorIp."+name)
            ??throw new InvalidDataException("Missing party IPv4 list: "+name);
        using var reader=new StreamReader(input);
        var ranges=new List<Range>();
        while(reader.ReadLine() is {} line)
        {
            if(string.IsNullOrWhiteSpace(line))continue;
            var prefix=IPNetwork.Parse(line.Trim());
            uint first=BinaryPrimitives.ReadUInt32BigEndian(prefix.BaseAddress.GetAddressBytes());
            uint last=(uint)(first+((1UL<<(32-prefix.PrefixLength))-1));
            ranges.Add(new(first,last));
        }
        var merged=new List<Range>();
        foreach(var range in ranges.OrderBy(r=>r.First))
        {
            if(merged.Count==0||range.First>(ulong)merged[^1].Last+1)merged.Add(range);
            else if(range.Last>merged[^1].Last)merged[^1]=new(merged[^1].First,range.Last);
        }
        return merged.ToArray();
    }
}
