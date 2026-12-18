using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalRubyWeight(uint Item,ulong Weight);
public sealed record LocalRubyTier(int Floor,ImmutableArray<LocalRubyWeight> Weights);
public sealed record LocalRubyJump(int Floor,int Rate,ImmutableArray<LocalRubyWeight> Distances);
public sealed record LocalRubyHiddenRate(int Floor,int Rate,int Reserved);
public sealed record LocalRubyHiddenReward(int Kind,int Minimum,int Maximum,ImmutableArray<ImmutableArray<LocalRubyWeight>> Rolls);
public sealed record LocalRubyResources(string Hash,ImmutableArray<LocalRubyTier> Prizes,ImmutableArray<LocalRubyJump> Jumps,
    ImmutableArray<LocalRubyHiddenRate> HiddenRates,ImmutableArray<uint> HiddenIds,int UpgradedRate,int BossRate,
    int NamedMinimum,int BossMinimum,int Cooldown,ImmutableArray<LocalRubyHiddenReward> HiddenPrizes,
    ImmutableArray<uint> BoxIds)
{
    public LocalRubyCompoundRules? Compound {get;init;}
    public ImmutableArray<uint> TreasureIds=>BoxIds.AddRange(Compound?.Tiers.Select(row=>row.Item).Where(id=>!BoxIds.Contains(id))??[]);
}
public sealed record LocalRubyAdvance(string Policy,byte First,byte Last,uint Next,ImmutableArray<uint> Boxes);

public static class LocalRubyRoutes
{
    public const string Policy="LocalRubyResourceRoutes/v1";
    public static bool Hidden(uint id)=>id is >=100000640 and <=100000650;
    public static ulong Draw(LocalDungeonState run,string salt,ulong maximum)
    {
        if(maximum==0)throw new InvalidDataException("Ruby resource draw is empty");
        byte[] bytes=SHA256.HashData(Encoding.UTF8.GetBytes($"{Policy}|{run.Definition!.ResourceHash}|{run.Seed}|{run.RubyEntry!.Floor}|{salt}"));
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes)%maximum;
    }
    private static uint Pick(ImmutableArray<LocalRubyWeight> weights,ulong sample)
    {
        foreach(var row in weights){if(sample<row.Weight)return row.Item;sample-=row.Weight;}
        return 0;
    }
    public static LocalRubyAdvance Plan(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        var resources=run.Definition!.RubyResources??throw new InvalidDataException("Ruby routing resources are absent");
        byte floor=run.RubyEntry!.Floor,last=floor;var boxes=ImmutableArray.CreateBuilder<uint>();
        if(Hidden(run.Definition.Id))
        {
            int index=resources.HiddenIds.IndexOf(run.Definition.Id),kind=index==10?2:index%2;
            var reward=resources.HiddenPrizes.Single(row=>row.Kind==kind&&floor>=row.Minimum&&floor<=row.Maximum);
            for(int i=0;i<reward.Rolls.Length;i++)
            {uint item=Pick(reward.Rolls[i],Draw(run,$"hidden-box:{i}",100));if(item!=0)boxes.Add(item);}
        }
        else
        {
            var jump=resources.Jumps.First(row=>floor<=row.Floor);
            if(floor<60&&Draw(run,"jump",100)<(ulong)jump.Rate)
            {
                ulong total=jump.Distances.Aggregate(0UL,(sum,row)=>checked(sum+row.Weight));
                uint distance=Pick(jump.Distances,Draw(run,"jump-distance",total));
                // Keep every five-floor checkpoint: skipping cannot erase its box.
                last=checked((byte)Math.Min(Math.Min(60,floor+distance-1),((floor+4)/5)*5));
            }
            if(last%5==0)
            {
                var prize=resources.Prizes.Single(row=>row.Floor==last);
                boxes.Add(Pick(prize.Weights,Draw(run,"checkpoint-box",prize.Weights.Aggregate(0UL,(sum,row)=>checked(sum+row.Weight)))));
            }
        }
        uint next=last==60?0:LocalRubyCurse.Ids[last];
        if(!Hidden(run.Definition.Id)&&floor>=resources.NamedMinimum&&next!=0)
        {
            int previous=LocalRubyCurse.Clears(assets).Where(row=>Hidden(row.Dungeon)&&row.Week==run.RubyEntry.Week)
                .Select(row=>(int)row.Floor).DefaultIfEmpty(-resources.Cooldown).Max();
            var rate=resources.HiddenRates.Single(row=>row.Floor==floor);
            // Explicit local interpretation of the resource's first rate column.
            // The second column is retained, not presented as recovered RNG.
            if(floor-previous>resources.Cooldown&&Draw(run,"hidden",100000)<(ulong)rate.Rate)
            {
                bool boss=floor>=resources.BossMinimum&&Draw(run,"hidden-boss",10000)<(ulong)resources.BossRate;
                int index=boss?10:checked((int)Draw(run,"hidden-map",5)*2)+(Draw(run,"hidden-upgrade",10000)<(ulong)resources.UpgradedRate?1:0);
                next=resources.HiddenIds[index];
            }
        }
        return new(Policy,floor,last,next,boxes.ToImmutable());
    }
}
