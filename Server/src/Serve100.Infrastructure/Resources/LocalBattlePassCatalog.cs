using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class LocalBattlePassCatalog
{
    public static LocalBattlePassDefinition Parse(string text,string hash,bool isClient110=false)
    {
        uint[] Vector(string key)
        {
            var values=CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,key));
            if(values.Length==0||values.Any(v=>v<=0||v>uint.MaxValue||v!=Math.Truncate(v)))
                throw new InvalidDataException("Invalid Battle Pass resource field: "+key);
            return values.Select(v=>(uint)v).ToArray();
        }
        uint Scalar(string key)
        {
            var values=Vector(key);
            if(values.Length!=1)
                throw new InvalidDataException("Invalid Battle Pass resource field: "+key);
            return values[0];
        }
        uint[] certificates=isClient110?Vector("certificate index"):[Scalar("certificate index")];
        var exp=CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,"exp table"));
        int maxLevel=isClient110&&exp.Length==100?50:100;
        var rewards=ImmutableDictionary.CreateBuilder<int,ImmutableArray<LocalBattlePassReward>>();
        foreach(Match match in Regex.Matches(text,@"(?s)\[level reward\]\s*(.*?)\[/level reward\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
        {
            var numbers=CommerceResourceTexts.Numbers(match.Groups[1].Value);
            if(numbers.Length<4||(numbers.Length-1)%3!=0||numbers.Any(n=>n<0||n>uint.MaxValue||n!=Math.Truncate(n)))
                throw new InvalidDataException("Invalid Battle Pass reward tuple");
            int level=checked((int)numbers[0]);var rows=ImmutableArray.CreateBuilder<LocalBattlePassReward>();
            for(int i=1;i<numbers.Length;i+=3)
            {
                if(numbers[i]==0||numbers[i+1]==0||numbers[i+2]>1)throw new InvalidDataException("Invalid Battle Pass reward grant");
                rows.Add(new((uint)numbers[i],(uint)numbers[i+1],(byte)numbers[i+2]));
            }
            if(level<1||level>maxLevel||!rewards.TryAdd(level,rows.ToImmutable()))throw new InvalidDataException("Duplicate Battle Pass reward level");
        }
        if(exp.Length!=maxLevel*2||Enumerable.Range(0,maxLevel).Any(i=>exp[i*2]!=i+1)||exp.Where((_,i)=>i%2==1&&i<maxLevel*2-1).Any(n=>n<=0||n>int.MaxValue||n!=Math.Truncate(n))||exp[maxLevel*2-1]!=0||rewards.Count!=maxLevel)
            throw new InvalidDataException("Battle Pass level progression is incomplete");
        LocalBattlePassMaximumBonus? maximumBonus=null;
        if(!isClient110||text.Contains("[max level bonus]",StringComparison.Ordinal))
        {
            var bonus=CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,"max level bonus"));
            if(bonus.Length!=5||bonus.Any(n=>n<=0||n>uint.MaxValue||n!=Math.Truncate(n))||bonus[0]>int.MaxValue)
                throw new InvalidDataException("Battle Pass maximum-level reward is incomplete");
            maximumBonus=new((int)bonus[0],(uint)bonus[1],(uint)bonus[2],(uint)bonus[3],(uint)bonus[4]);
        }
        ImmutableArray<int> weeklyGainableExp=[];
        int communityGiveExp=10;
        ImmutableArray<LocalBattlePassCommunityTakeReward> communityTakeRewards=[];
        int ceraConsumptionPercent=0;
        if(isClient110)
        {
            if(text.Contains("[weekly gainable exp]",StringComparison.Ordinal))
            {
                var pairs=CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,"weekly gainable exp"));
                if(pairs.Length>=2&&pairs.Length%2==0)
                {
                    var byWeek=new SortedDictionary<int,int>();
                    for(int i=0;i<pairs.Length;i+=2)
                    {
                        int wk=(int)pairs[i];
                        int cap=(int)pairs[i+1];
                        if(wk>=0&&cap>0)byWeek[wk]=cap;
                    }
                    if(byWeek.Count>0)weeklyGainableExp=byWeek.Values.ToImmutableArray();
                }
            }
            if(text.Contains("[community give reward exp]",StringComparison.Ordinal))
            {
                var give=CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,"community give reward exp"));
                if(give.Length==1&&give[0]>0&&give[0]<=int.MaxValue)communityGiveExp=(int)give[0];
            }
            if(text.Contains("[community take reward exp info]",StringComparison.Ordinal))
            {
                var take=CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,"community take reward exp info"));
                if(take.Length>=2&&take.Length%2==0)
                {
                    var rows=ImmutableArray.CreateBuilder<LocalBattlePassCommunityTakeReward>(take.Length/2);
                    for(int i=0;i<take.Length;i+=2)
                    {
                        int threshold=(int)take[i];
                        int rewardExp=(int)take[i+1];
                        if(threshold>0&&rewardExp>0)rows.Add(new(threshold,rewardExp));
                    }
                    communityTakeRewards=rows.ToImmutable();
                }
            }
            if(text.Contains("[cera consumption exp percentage]",StringComparison.Ordinal))
            {
                var pct=CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,"cera consumption exp percentage"));
                if(pct.Length==1&&pct[0]>=0&&pct[0]<=100)ceraConsumptionPercent=(int)pct[0];
            }
        }
        var definition=new LocalBattlePassDefinition(hash,certificates[0],Scalar("package index"),Scalar("buy restrict code"),rewards.ToImmutable(),exp.Where((_,i)=>i%2==1).Select(n=>(int)n).ToImmutableArray())
        {
            AlternateCertificates=certificates.Length>1?certificates[1..].ToImmutableArray():[],
            MaximumBonus=maximumBonus,
            WeeklyGainableExp=weeklyGainableExp,
            CommunityGiveRewardExp=communityGiveExp,
            CommunityTakeRewards=communityTakeRewards,
            CeraConsumptionExpPercentage=ceraConsumptionPercent
        };
        return LocalBattlePassMissionCatalog.Apply(definition,text,isClient110);
    }
    internal static (LocalBattlePassDefinition? Definition,ImmutableArray<LocalCashOffer> Offers) Prepare(CommerceResourceTexts resources,LocalBattlePassSchedule schedule)
    {
        const string path="etc/chn_battlepass.etc";
        var text=resources.OptionalText(path);if(string.IsNullOrWhiteSpace(text))return(null,[]);
        schedule.Validate();
        bool isClient110=resources.BudgetPolicy.IsClient110;
        var definition=Parse(text,resources.Hash(path),isClient110) with {Schedule=schedule};
        var offers=ImmutableArray.CreateBuilder<LocalCashOffer>();
        string package=CommerceResourceTexts.Block(resources.Text("etc/(r)cerashop.etc"),"package");
        IEnumerable<(uint Template,bool Deluxe)> candidates=isClient110
            ?definition.AlternateCertificates.Prepend(definition.Certificate).Select(id=>(id,false)).Append((definition.Package,true))
            :[(definition.Certificate,false),(definition.Package,true)];
        foreach(var (template,deluxe) in candidates)
        {
            var matches=Regex.Matches(package,@"(?<!\S)(\d+)\s+"+template+@"\s+0\s+0\s+(\d+)\s+``\s+1\s+(\d+)\s+-1\s+-1\s+255(?=\s|$)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            if(matches.Count==0&&isClient110)continue;
            if(matches.Count!=1)throw new InvalidDataException("Battle Pass immediate package quote is absent or ambiguous");
            uint Number(int group)=>uint.Parse(matches[0].Groups[group].Value,CultureInfo.InvariantCulture);
            if(Number(3)!=(deluxe?definition.BuyCode:definition.BuyCode+1)||Number(2)==0)
                throw new InvalidDataException("Battle Pass purchase dependency code differs from the matched pair");
            var item=resources.Text(resources.Resolve("stackable",template));
            string itemType=Regex.Replace(CommerceResourceTexts.Section(item,"stackable type").Trim(),@"\s+"," ");
            bool validSource=itemType=="`[contract]` 0"
                ||(isClient110&&itemType=="`[waste]` 0"&&CommerceResourceTexts.Section(item,"action type").Contains("[set battle pass type]",StringComparison.Ordinal));
            if(!validSource)
                throw new InvalidDataException("Battle Pass source is not an immediate contract");
            offers.Add(new(Number(1),template,1,Number(2)){BattlePass=new(definition,deluxe)});
        }
        return(definition,offers.ToImmutable());
    }
}
