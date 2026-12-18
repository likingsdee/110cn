using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;
public static class LocalAccountCargoUpgradeCatalog
{
    public static LocalAccountCargoDefinition Parse(string text)
    {
        var script=new GiftResourceScript(text);
        if(script.Fields.Any(f=>f.Name is not ("required level" or "upgrade info" or "/upgrade info" or "account cargo end"))
            ||!byte.TryParse(script.Section("required level"),NumberStyles.None,CultureInfo.InvariantCulture,out byte level)||level is 0 or >100)
            throw new InvalidDataException("Account cargo opening level or metadata is unsupported");
        var values=script.Section("upgrade info").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
            .Select(v=>int.TryParse(v,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int n)?n:throw new InvalidDataException("Account cargo table contains an invalid integer")).ToArray();
        if(values.Length is 0 or >1536 || values.Length%6!=0)throw new InvalidDataException("Account cargo table requires complete six-field rows");
        var rows=ImmutableArray.CreateBuilder<LocalAccountCargoStage>();int previous=0,previousGold=0;
        for(int i=0;i<values.Length;i+=6)
        {
            int capacity=values[i],limit=values[i+1],material=values[i+2],count=values[i+3],gold=values[i+4],sku=values[i+5];
            if(capacity<=previous||capacity>256||limit<previousGold||material< -1||count<0||gold<0||sku< -1
                ||material==-1&&count!=0||material!=-1&&count==0||sku!=-1&&(material!=-1||gold!=0)
                ||sku==-1&&gold==0&&count==0)throw new InvalidDataException("Account cargo stage price or adjacency is invalid");
            rows.Add(new((ushort)previous,(ushort)capacity,(uint)limit,material<0?0:(uint)material,(uint)count,(uint)gold,sku));
            previous=capacity;previousGold=limit;
        }
        return new(level,rows.ToImmutable());
    }
}
