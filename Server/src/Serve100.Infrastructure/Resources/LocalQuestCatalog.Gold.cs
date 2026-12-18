using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog
{
    private ImmutableDictionary<ushort,LocalQuestGoldPolicy> _gold=ImmutableDictionary<ushort,LocalQuestGoldPolicy>.Empty;
    private LocalQuestGoldTable? _goldTable;

    public uint GoldReward(LocalQuestDefinition quest,byte level)
    {
        if(_goldTable is null||!_gold.TryGetValue(quest.Id,out var policy))
            throw new InvalidDataException("Quest gold policy is unsupported or unprepared");
        return _goldTable.Calculate(policy,level);
    }

    public static LocalQuestGoldPolicy GoldPolicy(string text)=>GoldPolicy(text,isClient110:false);
    internal static LocalQuestGoldPolicy GoldPolicy(string text,bool isClient110)
    {
        string SectionValue(string name)=>isClient110?LastSection(text,name):LocalGameplayResourceText.Section(text,name);
        var levels=LocalGameplayResourceText.Integers(SectionValue("level"));
        string percentageText=SectionValue("gold multiple");
        int count=Regex.Matches(text,@"(?im)^\s*\[gold multiple\]\s*$").Count;
        var percentages=LocalGameplayResourceText.Integers(percentageText);
        if(!isClient110&&(count>1||count==1&&percentages.Length!=1||count==0&&percentages.Length!=0)
            ||isClient110&&(count>0&&percentages.Length!=1||count==0&&percentages.Length!=0))
            throw new InvalidDataException("Quest gold percentage requires one integer declaration");
        int percentage=count==0?100:percentages[0];
        if(percentage<0)throw new InvalidDataException("Quest gold percentage is negative");
        var flags=LocalGameplayResourceText.Integers(SectionValue("ignore quest level 4 exp"));
        int flagCount=Regex.Matches(text,@"(?im)^\s*\[ignore quest level 4 exp\]\s*$").Count;
        if(!isClient110&&(flagCount>1||flagCount==1&&(flags.Length!=1||flags[0] is not (0 or 1))||flagCount==0&&flags.Length!=0)
            ||isClient110&&(flagCount>0&&flags.Length>0&&(flags.Length!=1||flags[0] is not (0 or 1))))
            throw new InvalidDataException("Quest gold level flag requires one explicit boolean integer");
        string rewardType=FirstTag(SectionValue("reward type"),isClient110);
        string rewardData=SectionValue("reward int data");
        uint? source=rewardType=="item"||isClient110&&rewardType.Length==0&&rewardData.Contains("`[job]`",StringComparison.OrdinalIgnoreCase)
            ?ItemRewards(rewardData,isClient110:isClient110).Gold:null;
        return new(levels.IsEmpty?1:Math.Clamp(levels[0],1,isClient110?255:int.MaxValue),flagCount>0&&flags.Length==1&&flags[0]!=0,percentage,source);
    }
}

public sealed record LocalQuestGoldPolicy(int Level,bool IgnoreLevel,int Percent,uint? Source);

public sealed class LocalQuestGoldTable
{
    private sealed record Penalty(int First,int Last,int Percent);
    private readonly ImmutableArray<int> _values;
    private readonly ImmutableArray<Penalty> _penalties;
    private readonly int _basic;
    private LocalQuestGoldTable(ImmutableArray<int> values,ImmutableArray<Penalty> penalties,int basic)
    {_values=values;_penalties=penalties;_basic=basic;}

    public static LocalQuestGoldTable Parse(string text)
    {
        var values=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"gold reward table"));
        if(Regex.Matches(text,@"(?im)^\s*\[gold reward table\]\s*$").Count!=1||values.Length!=200||values.Any(v=>v<0))
            throw new InvalidDataException("Quest gold table requires200 nonnegative indexed rows");
        int basic=LocalGameplayResourceText.Scalar(text,"basic level penalty",100);
        if(basic<0||Regex.Matches(text,@"(?im)^\s*\[basic level penalty\]\s*$").Count>1)
            throw new InvalidDataException("Basic quest gold percentage is negative or duplicated");
        var penalties=ImmutableArray.CreateBuilder<Penalty>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // 0300DFC0 selects native row kind0, populated by the epic penalty tags.
        // Keep their source order; the first matching interval wins for every grade.
        foreach(Match tag in Regex.Matches(text,@"(?im)^\s*\[(epic green level penalty|epic grey level penalty)\]\s*$"))
        {
            string name=tag.Groups[1].Value;
            var row=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,name));
            if(!seen.Add(name)||row.Length!=3||row[0]>row[1]||row[2]<0)
                throw new InvalidDataException("Quest gold penalty requires distinct complete intervals");
            penalties.Add(new(row[0],row[1],row[2]));
        }
        if(seen.Count!=2)throw new InvalidDataException("Quest gold penalty intervals are absent");
        return new(values,penalties.ToImmutable(),basic);
    }

    public uint Calculate(LocalQuestGoldPolicy policy,byte playerLevel)
    {
        if(policy.Level<0||policy.Percent<0||policy.Source is >2000000)
            throw new InvalidDataException("Quest gold source or percentage is outside its prepared bounds");
        if(policy.Source is null)return 0;
        if(policy.Source.Value!=0)return policy.Source.Value;
        int level=policy.IgnoreLevel?playerLevel:policy.Level;
        if(level>=_values.Length)return 0;
        int percentage=_basic;
        if(!policy.IgnoreLevel)
        {
            int difference=playerLevel-policy.Level;
            foreach(var row in _penalties)
                if(difference>=row.First&&difference<=row.Last){percentage=row.Percent;break;}
        }
        // The matched client truncates after each signed division by100. Supported
        // resources must fit its32-bit products; reject overflow instead of wrapping.
        int first=checked(_values[level]*percentage)/100;
        return checked((uint)(checked(first*policy.Percent)/100));
    }
}
