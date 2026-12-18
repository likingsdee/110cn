using System.Collections.Concurrent;
using System.Linq;

namespace Serve100.Game;

/// <summary>
/// 运行时登记的「契约道具 -> 账号特权」映射。
/// 来源是 PVF 脚本（stackable type + 本地化名称），不是硬编码清单：
/// 霸王之契约 / 达人之契约 / 晶之契约 / 成长之契约 等开启后按天数累加到账号到期时间。
/// </summary>
public static class LocalContractRegistry
{
    public readonly record struct ContractGrant(byte PremiumType,int Days,int ExtraSeconds=0)
    {
        public long TotalSeconds=>checked((long)Days*86400L+ExtraSeconds);
    }

    private static readonly ConcurrentDictionary<uint,ContractGrant> Entries=new();

    public static void Register(uint template,ContractGrant grant)
    {
        if(template==0||grant.PremiumType==0||grant.TotalSeconds<=0)return;
        Entries[template]=grant;
    }

    public static bool TryGet(uint template,out ContractGrant grant)=>Entries.TryGetValue(template,out grant);

    public static int Count=>Entries.Count;

    /// <summary>诊断用：按道具ID排序列出已登记的契约道具。</summary>
    public static (uint Template,byte PremiumType,int Days)[] Snapshot()
        =>Entries.OrderBy(e=>e.Key).Select(e=>(e.Key,e.Value.PremiumType,e.Value.Days)).ToArray();

    /// <summary>按道具名解析契约种类和时长；不是单张契约道具（如礼盒/礼包/礼袋/兑换券）时返回 false。</summary>
    public static bool Parse(string name,out ContractGrant grant)
    {
        grant=default;
        if(string.IsNullOrWhiteSpace(name))return false;
        if(name.Contains("礼盒",StringComparison.Ordinal)||name.Contains("礼包",StringComparison.Ordinal)
            ||name.Contains("宝箱",StringComparison.Ordinal)||name.Contains("礼袋",StringComparison.Ordinal)
            ||name.Contains("券",StringComparison.Ordinal))
            return false;
        byte? type=name switch
        {
            _ when name.Contains("霸王之契约",StringComparison.Ordinal)||name.Contains("霸王契约",StringComparison.Ordinal)=>LocalPremiumRules.Conqueror,
            _ when name.Contains("达人之契约",StringComparison.Ordinal)||name.Contains("达人契约",StringComparison.Ordinal)=>LocalPremiumRules.SkillMaster,
            _ when name.Contains("晶之契约",StringComparison.Ordinal)||name.Contains("晶之",StringComparison.Ordinal)=>LocalPremiumRules.Crystal,
            _ when name.Contains("成长之契约",StringComparison.Ordinal)||name.Contains("成长契约",StringComparison.Ordinal)=>LocalPremiumRules.Growth,
            _ when name.Contains("黑钻会员",StringComparison.Ordinal)||name.Contains("黑钻",StringComparison.Ordinal)=>LocalPremiumRules.BlackDiamond,
            _=>null
        };
        if(type is null)return false;
        // 兼容买一送一档位，如 "霸王之契约 (3+3天)" / "成长之契约 (15+15天)"
        var plusDays=System.Text.RegularExpressions.Regex.Match(name,@"(\d+)\s*\+\s*(\d+)\s*天",System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if(plusDays.Success&&int.TryParse(plusDays.Groups[1].Value,out int d1)&&int.TryParse(plusDays.Groups[2].Value,out int d2))
        {
            int sum=d1+d2;
            if(sum is >0 and <=3650){grant=new(type.Value,sum);return true;}
            return false;
        }
        var dayMatch=System.Text.RegularExpressions.Regex.Match(name,@"(\d+)\s*天",System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if(dayMatch.Success)
        {
            if(!int.TryParse(dayMatch.Groups[1].Value,out int days)||days is <=0 or >3650)return false;
            grant=new(type.Value,days);
            return true;
        }
        var hourMatch=System.Text.RegularExpressions.Regex.Match(name,@"(\d+)\s*小时",System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if(hourMatch.Success)
        {
            if(!int.TryParse(hourMatch.Groups[1].Value,out int hours)||hours is <=0 or >8760)return false;
            grant=new(type.Value,0,checked(hours*3600));
            return true;
        }
        return false;
    }
}
