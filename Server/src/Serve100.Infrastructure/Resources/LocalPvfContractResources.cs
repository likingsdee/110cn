using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 从 PVF 脚本识别「契约道具」并登记到 <see cref="LocalContractRegistry"/>。
/// 判定条件来自脚本本身：stackable type 为 etc/contract/单契约booster 且本地化名称含契约名。
/// 这样新增天数/小时档位或活动/任务/战令契约不需要硬编码清单。
/// </summary>
internal static class LocalPvfContractResources
{
    private static readonly Regex ContractType=new(@"^`\[(etc|contract|booster)\]`\s+0$",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);

    public static void Register(CommerceResourceTexts texts,uint template,GiftResourceScript script)
    {
        if(template==0)return;
        string type=script.Section("stackable type").Replace("\r","").Trim();
        if(!ContractType.IsMatch(type))return;
        string raw=script.Section("name").Replace("\r","").Trim();
        if(raw.Length==0)return;
        string name;
        try{name=texts.LocalizedText(raw);}
        catch(InvalidDataException){return;}
        catch(IOException){return;}
        if(!LocalContractRegistry.Parse(name,out var grant))return;
        // [booster] 类型只登记纯单张契约包装（仅含 [cera] 或无 [stackable]/[equipment] 池），绝不误收随机礼袋/礼盒。
        if(type.Contains("[booster]",StringComparison.OrdinalIgnoreCase))
        {
            string booster=script.Section("booster info");
            if(booster.Contains("[stackable]",StringComparison.OrdinalIgnoreCase)
                ||booster.Contains("[equipment]",StringComparison.OrdinalIgnoreCase)
                ||booster.Contains("[avatar]",StringComparison.OrdinalIgnoreCase))
                return;
        }
        LocalContractRegistry.Register(template,grant);
    }

    private sealed record CachedContractEntry(uint TemplateId,LocalContractRegistry.ContractGrant Grant);
    private sealed record CachedContractScan(CachedContractEntry[] Entries);

    private static LocalContractRegistry.ContractGrant? TryParseContractGrant(CommerceResourceTexts texts,uint template,GiftResourceScript script)
    {
        if(template==0)return null;
        string type=script.Section("stackable type").Replace("\r","").Trim();
        if(!ContractType.IsMatch(type))return null;
        string raw=script.Section("name").Replace("\r","").Trim();
        if(raw.Length==0)return null;
        string name;
        try{name=texts.LocalizedText(raw);}
        catch(InvalidDataException){return null;}
        catch(IOException){return null;}
        if(!LocalContractRegistry.Parse(name,out var grant))return null;
        // [booster] 类型只登记纯单张契约包装（仅含 [cera] 或无 [stackable]/[equipment] 池），绝不误收随机礼袋/礼盒。
        if(type.Contains("[booster]",StringComparison.OrdinalIgnoreCase))
        {
            string booster=script.Section("booster info");
            if(booster.Contains("[stackable]",StringComparison.OrdinalIgnoreCase)
                ||booster.Contains("[equipment]",StringComparison.OrdinalIgnoreCase)
                ||booster.Contains("[avatar]",StringComparison.OrdinalIgnoreCase))
                return null;
        }
        return grant;
    }

    /// <summary>
    /// 全量扫描 stackable 索引中的契约道具定义：覆盖 /cash/contract_*、chn_*、活动/任务/战令与 [booster] 契约。
    /// 结果按 PVF 身份整块缓存，热启动直接命中，零重扫开销。
    /// </summary>
    public static int Scan(CommerceResourceTexts texts)
    {
        int registered=LocalContractRegistry.Count;
        var cached=texts.Cached("contract-registry-v2","all",()=>
        {
            IReadOnlyDictionary<long,string> index;
            try{index=texts.Index("stackable");}
            catch(InvalidDataException){return new CachedContractScan([]);}
            catch(IOException){return new CachedContractScan([]);}
            var rows=index.Where(r=>r.Key>0&&r.Key<=uint.MaxValue).OrderBy(r=>r.Key).ToArray();
            var found=new List<CachedContractEntry>();
            CachedContractEntry? ParseOne(KeyValuePair<long,string> row)
            {
                try
                {
                    string rawText=texts.Text(row.Value);
                    if(!rawText.Contains("契约",StringComparison.Ordinal)
                        &&!rawText.Contains("黑钻",StringComparison.Ordinal)
                        &&!rawText.Contains("contract",StringComparison.OrdinalIgnoreCase)
                        &&!rawText.Contains("monarch",StringComparison.OrdinalIgnoreCase)
                        &&!rawText.Contains("expert",StringComparison.OrdinalIgnoreCase))
                        return null;
                    var grant=TryParseContractGrant(texts,(uint)row.Key,new GiftResourceScript(rawText));
                    return grant is null?null:new CachedContractEntry((uint)row.Key,grant.Value);
                }
                catch(InvalidDataException){return null;}
                catch(IOException){return null;}
            }
            if(rows.Length>128)
                ResourcePreparationBatch.Run(rows,ParseOne,entry=>{if(entry is not null)found.Add(entry);});
            else
                foreach(var row in rows){if(ParseOne(row) is {} entry)found.Add(entry);}
            return new CachedContractScan(found.ToArray());
        });
        foreach(var entry in cached.Entries)
            LocalContractRegistry.Register(entry.TemplateId,entry.Grant);
        return LocalContractRegistry.Count-registered;
    }
}
