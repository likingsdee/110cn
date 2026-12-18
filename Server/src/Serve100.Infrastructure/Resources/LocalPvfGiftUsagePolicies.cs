using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalPvfGiftUsagePolicies
{
    internal static bool IsField(string name)=>name is "cool time" or "cooltime group" or "cooltime maintenance"
        or "total usable count" or "total weekly usable count" or "total weekly usable count reset day"
        or "total accumulated usable count" or "total accumulated usable count reward";

    internal static LocalGiftBoxUsagePolicy? Parse(IReadOnlyList<GiftResourceScript.Field> fields,
        Func<uint,uint,string?,LocalGiftBoxReward> resolve,bool isClient110=false)
    {
        string Unique(string name)
        {
            var values=fields.Where(f=>f.Name==name).ToArray();
            // AF044 05346C12..C34 sets resource+48B bit3 only if absent.
            // Only repeated complete gift blocks have this verified contract.
            if(name=="impossible contents"&&values.Length>1&&values.All(f=>f.Value=="`gift`")
                &&fields.Count(f=>f.Name=="/impossible contents")==values.Length
                &&values.All(f=>fields.Any(close=>close.Start==f.End&&close.Name=="/impossible contents"&&close.Value.Length==0)))
                return "`gift`";
            if(isClient110 && name=="impossible contents" && values.Length>1)
                return string.Join(" ",values.Select(f=>f.Value));
            return values.Length switch {0=>"",1=>values[0].Value,_=>throw new InvalidDataException("Ambiguous gift usage field: "+name)};
        }
        uint Number(string name,uint maximum=uint.MaxValue)
        {
            string value=Unique(name);
            if(value.Length==0)
            {
                if(fields.Any(f=>f.Name==name))throw new InvalidDataException("Gift usage field is empty: "+name);
                return 0;
            }
            return uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out uint number) && number<=maximum
                ?number:throw new InvalidDataException("Gift usage integer is invalid: "+name);
        }
        bool consume=true;string impossible=Unique("impossible contents");
        if(impossible.Length!=0)
        {
            var flags=Regex.Matches(impossible,@"`([^`]+)`");
            if(flags.Count==0 || !string.IsNullOrWhiteSpace(Regex.Replace(impossible,@"`[^`]+`","")))
                throw new InvalidDataException("Gift impossible-contents grammar is malformed");
            foreach(Match flag in flags)
            {
                string name=flag.Groups[1].Value;
                if(name=="delete booster")consume=false;
                else if(name is not ("gift" or "charac cargo" or "ban redeemitem")
                    && !(isClient110 && name is "jumping server" or "hardcore mode" or "amplify upgrade" or "random option"))
                    throw new InvalidDataException("Gift requires an unsupported contents restriction: "+name);
            }
        }
        string maintenance=Unique("cooltime maintenance");
        if(fields.Any(f=>f.Name=="cooltime maintenance") && !Regex.IsMatch(maintenance,@"^1\s+1\s+1$"))
            throw new InvalidDataException("Gift cooldown persistence modes are unsupported");
        uint cooldown=Number("cool time"),group=Number("cooltime group"),daily=Number("total usable count"),weekly=Number("total weekly usable count");
        byte reset=fields.Any(f=>f.Name=="total weekly usable count reset day")
            ?(byte)Number("total weekly usable count reset day",6):(byte)4;
        uint accumulated=Number("total accumulated usable count");
        var rewards=ImmutableArray.CreateBuilder<LocalGiftBoxAccumulatedReward>();
        if(fields.Any(f=>f.Name=="total accumulated usable count reward"))
        {
            string raw=Unique("total accumulated usable count reward");
            int at=Enumerable.Range(0,fields.Count).Single(i=>fields[i].Name=="total accumulated usable count reward");
            if(at+1>=fields.Count || fields[at+1].Name!="/total accumulated usable count reward")
                throw new InvalidDataException("Gift accumulated reward list is not closed");
            uint[] values=GiftResourceScript.Integers(raw);
            if(values.Length%3!=0 || values.Length/3>255)
                throw new InvalidDataException("Gift accumulated reward tuple width or count is invalid");
            var grouped=new Dictionary<uint,ImmutableArray<LocalGiftBoxReward>.Builder>();
            for(int i=0;i<values.Length;i+=3)
            {
                uint threshold=values[i],id=values[i+1],count=values[i+2];
                if(threshold==0 || id==uint.MaxValue || count==0)
                    throw new InvalidDataException("Gift accumulated reward threshold, identity or quantity is invalid");
                if(!grouped.TryGetValue(threshold,out var list))grouped[threshold]=list=ImmutableArray.CreateBuilder<LocalGiftBoxReward>();
                list.Add(resolve(id,count,null));
            }
            foreach(var entry in grouped.OrderBy(p=>p.Key))rewards.Add(new(entry.Key,entry.Value.ToImmutable()));
        }
        if(consume && cooldown==0 && group==0 && daily==0 && weekly==0 && accumulated==0 && rewards.Count==0)return null;
        return new(consume,cooldown,daily,weekly,reset){CooldownGroup=group,AccumulatedLimit=accumulated,AccumulatedRewards=rewards.ToImmutable()};
    }
}
