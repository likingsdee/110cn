using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// A binding supplies proven meanings, never rewrites weights, items or raw source columns.
public sealed record LocalRaidRewardVerifiedPool(string Name,LocalRaidRewardAudience Audience,ImmutableArray<int> RowOrdinals);
public sealed record LocalRaidRewardVerifiedPhase(byte StageIndex,string SourceRuleSha256,string Evidence,
    LocalRaidRewardCountScope CountScope,ImmutableArray<LocalRaidRewardVerifiedPool> Pools,
    ImmutableDictionary<int,string> ExcludedRows);
public sealed partial class LocalRaidSourceRewardCatalog:ILocalRaidSourceRewardCatalog
{
    public const string SourceRewardV1="SourceRewardV1:ordinary-source-base-pools:all-qualified-real-members";
    private readonly PvfResourceProvider _resources;
    private readonly LocalRaidResourceCatalog _raids;private readonly ILocalRaidStageCatalog _stages;
    private readonly LocalPvfGiftBoxCatalog _gifts;
    private readonly ImmutableDictionary<byte,LocalRaidRewardResetPolicy> _resets;
    private readonly ImmutableDictionary<(byte Raid,byte Stage),LocalRaidRewardVerifiedPhase> _bindings;
    private readonly bool _unlimitedChallenges;
    private ImmutableDictionary<byte,LocalRaidRewardSource>? _definitions;
    private ImmutableDictionary<(byte,LocalRaidMode),LocalRaidRewardSource> _modeDefinitions=ImmutableDictionary<(byte,LocalRaidMode),LocalRaidRewardSource>.Empty;
    private LocalRaidSharedCurrencyPolicy? _sharedCurrencyPolicy;
    public LocalRaidSharedCurrencyPolicy SharedCurrencyPolicy=>_sharedCurrencyPolicy
        ??throw new InvalidOperationException("Actual shared raid currency resource must be prepared before admission");
    private ImmutableDictionary<uint,LocalGiftBoxDefinition> _raidBoosters=ImmutableDictionary<uint,LocalGiftBoxDefinition>.Empty;
    public LocalRaidSourceRewardCatalog(PvfResourceProvider resources,LocalRaidResourceCatalog raids,ILocalRaidStageCatalog stages,LocalPvfGiftBoxCatalog gifts,
        ImmutableDictionary<byte,LocalRaidRewardResetPolicy> resets,
        ImmutableDictionary<(byte Raid,byte Stage),LocalRaidRewardVerifiedPhase> bindings,bool unlimitedChallenges=false,
        bool guaranteedGoldCards=false,uint materialMultiplier=1)
    {
        _resources=resources;_raids=raids;_stages=stages;_gifts=gifts;
        uint normalizedMultiplier=materialMultiplier>1?materialMultiplier:0u;
        _resets=resets.ToImmutableDictionary(pair=>pair.Key,pair=>pair.Value with
            {UnlimitedChallenges=unlimitedChallenges,GuaranteedGoldCards=guaranteedGoldCards,MaterialMultiplier=normalizedMultiplier});
        _bindings=bindings;_unlimitedChallenges=unlimitedChallenges;
    }
    public LocalRaidRewardSource Get(byte raidType)=>_definitions?.GetValueOrDefault(raidType)
        ??throw new InvalidOperationException("Actual raid reward resources must be prepared before admission");
    public LocalRaidRewardSource Get(byte raidType,LocalRaidMode mode)=>mode==LocalRaidMode.Normal?Get(raidType)
        :_modeDefinitions.GetValueOrDefault((raidType,mode))??throw new InvalidDataException("No complete reward source for the requested raid mode");
    public LocalGiftBoxDefinition GetBooster(uint template)=>_raidBoosters.GetValueOrDefault(template)??_gifts.Get(template)
        ??throw new InvalidDataException("Actual raid reward booster has no complete source consumer: "+template);
    public LocalAssetGrant PrepareClaimGrant(LocalAssetGrant grant)
    {
        var frozen=grant.Template;
        if(frozen.OzmaFilmVariants is not null||!_gifts.Templates.TryGetValue(frozen.TemplateId,out var current)
            ||current.OzmaFilmVariants is null)return grant;
        // All fields, including this instance's resource hash, must agree.
        // Persisted completion/grant records remain untouched.
        var prepared=frozen with {OzmaFilmVariants=current.OzmaFilmVariants};
        return prepared==current?grant with {Template=prepared}:grant;
    }
    // Explicit local base-reward policy. This does not claim that native selectors or final raw columns were decoded.
    // Unknown source bytes/channels remain unsupported; optional PC room/privilege/auction pools are excluded by name.
    public static LocalRaidSourceRewardCatalog CreateSourceRewardV1(PvfResourceProvider resources,LocalRaidResourceCatalog raids,
        ILocalRaidStageCatalog stages,LocalPvfGiftBoxCatalog gifts,bool unlimitedChallenges=false,
        bool guaranteedGoldCards=false,uint materialMultiplier=1)
    {
        var known=new Dictionary<byte,string>{
            {0,"A111F9353DB0CF2B603B16C365B08F12BB5DDD67903553DBD01C06BC065878BB"},
            {1,"8888F831AD4704B71073D0CA644A374C22BCA6C31E0C87C3D5322D44A1B1BAC6"},
            {2,"46E359B249FF9197FC8F5937CDDC7F0233F30AE7AD538211E84190A716D992E0"},
            {3,"299A9EFBD70B2D8D6566C2A6399FDC481C0D05FDFFD2B5F6C37D963C90868FD7"},
            {6,"B9F441E9441679F2729F46AA75A278BC0FA904E618301929480FC3AD9FD64A8A"},
            {7,"AE325BE6D6C9D057B5B469D3498837AACC87A0FE50D7D406A01792F90B8AAD06"}};
        const string evidence="Local SourceRewardV1; official 2021 Siroco reset notice https://dnf.qq.com/webplat/info/news_version3/119/495/498/m21449/202103/884992.shtml ; official Ozma basic rewards/cumulative clear https://dnf.qq.com/cp/a20210618ozma/page3.html ; daily1/Sat06 UTC+8 are explicit local alignment settings";
        var resets=ImmutableDictionary.CreateBuilder<byte,LocalRaidRewardResetPolicy>();
        var bindings=ImmutableDictionary.CreateBuilder<(byte Raid,byte Stage),LocalRaidRewardVerifiedPhase>();
        bool isClient110=resources.BudgetPolicy.IsClient110;
        foreach(var raid in raids.Definitions)
        {
            byte type=checked((byte)raid.Type);
            if(!stages.TryGetOrdinary(type,out var program)||!known.TryGetValue(type,out string? hash)
                ||(!isClient110&&!program.Source.RuleEntrySha256.Equals(hash,StringComparison.OrdinalIgnoreCase))
                ||(isClient110&&(program.Source.RuleEntrySha256 is not {Length:64}||!program.Source.RuleEntrySha256.All(Uri.IsHexDigit))))
                throw new InvalidDataException("SourceRewardV1 requires one of the supported reviewed ordinary source declarations");
            resets.Add(type,new(SourceRewardV1,evidence,1,raid.WeeklyClearCount,6,DayOfWeek.Saturday,true,false)
                {UnlimitedChallenges=unlimitedChallenges});
            foreach(var phase in program.Stages)
            {
                var rows=phase.RewardDefinitionsOpaque.Select((row,index)=>Parse(row,index)).ToArray();
                var excluded=ImmutableDictionary.CreateBuilder<int,string>();
                foreach(var row in rows)
                {
                    if(row.Channel is "party_card" or "squad_item")
                    {
                        if(row.Selector==-1)continue;
                        if(type==7&&phase.WireIndex==1&&row.Channel=="party_card"&&row.Selector==3)continue;
                        throw new InvalidDataException("Unknown base reward selector is not covered by SourceRewardV1");
                    }
                    else if(row.Channel is "pcroom_card" or "pcroom_card_a" or "privilege_card" or "trophy_shop" or "bidding_item")
                        excluded.Add(row.Ordinal,"SourceRewardV1 does not enable this explicitly named optional privilege/auction channel");
                    else throw new InvalidDataException("Unknown reward audience/channel is not covered by SourceRewardV1");
                }
                var pools=rows.Where(row=>!excluded.ContainsKey(row.Ordinal)).GroupBy(row=>row.Channel)
                    .Select(group=>new LocalRaidRewardVerifiedPool(SourceRewardV1+":"+group.Key,LocalRaidRewardAudience.EveryEligibleMember,
                        group.Select(row=>row.Ordinal).ToImmutableArray())).ToImmutableArray();
                bindings.Add((type,phase.WireIndex),new(phase.WireIndex,program.Source.RuleEntrySha256,evidence,
                    LocalRaidRewardRules.SourceCountScope(type),pools,excluded.ToImmutable()));
            }
        }
        return new(resources,raids,stages,gifts,resets.ToImmutable(),bindings.ToImmutable(),unlimitedChallenges,guaranteedGoldCards,materialMultiplier);
    }
    public int Prepare()
    {
        if(_definitions is not null)return _definitions.Count;
        var result=ImmutableDictionary.CreateBuilder<byte,LocalRaidRewardSource>();
        foreach(var raid in _raids.Definitions)
        {
            byte type=checked((byte)raid.Type);
            if(!_stages.TryGetOrdinary(type,out var program))throw new InvalidDataException("Actual ordinary stage program is absent");
            if(!_resets.TryGetValue(type,out var reset))throw new InvalidDataException("Daily/weekly/reset/retry policy is unproven for raid "+type);
            _=LocalRaidRewardRules.Buckets(reset,DateTimeOffset.UnixEpoch);
            if(reset.WeeklyClearLimit!=raid.WeeklyClearCount)throw new InvalidDataException("Weekly clear limit differs from actual raid resource");
            var phases=ImmutableArray.CreateBuilder<LocalRaidRewardPhase>();var unavailable=new List<string>();
            foreach(var stage in program.Stages)
            {
                var rows=stage.RewardDefinitionsOpaque.Select((row,index)=>Parse(row,index)).ToImmutableArray();
                int? minimum=stage.MinimalDungeonClearCount??program.Common.TotalMinimalDungeonClearCount;
                if(minimum is null)unavailable.Add($"P{stage.WireIndex} minimum declaration is missing");
                var pools=ImmutableArray<LocalRaidRewardPool>.Empty;var scope=LocalRaidRewardCountScope.CurrentPhase;string evidence="";
                if(!_bindings.TryGetValue((type,stage.WireIndex),out var binding))
                    unavailable.Add($"P{stage.WireIndex} STATE REWARD audience/selector/presentation semantics are unproven");
                else
                {
                    if(binding.StageIndex!=stage.WireIndex||binding.SourceRuleSha256!=program.Source.RuleEntrySha256
                        ||string.IsNullOrWhiteSpace(binding.Evidence)||rows.Length>0&&binding.Pools.IsDefaultOrEmpty)
                        throw new InvalidDataException("Reward semantic binding differs from its exact actual source");
                    var used=binding.Pools.SelectMany(pool=>pool.RowOrdinals).Concat(binding.ExcludedRows.Keys).ToArray();
                    if(used.Length!=rows.Length||used.Distinct().Count()!=rows.Length||used.Order().Where((value,index)=>value!=index).Any()
                        ||binding.ExcludedRows.Any(p=>string.IsNullOrWhiteSpace(p.Value)))
                        throw new InvalidDataException("Every actual reward row requires exactly one evidenced audience or exclusion");
                    pools=binding.Pools.Select(pool=>new LocalRaidRewardPool(pool.Name,pool.Audience,
                        pool.RowOrdinals.Select(index=>rows[index]).ToImmutableArray())).ToImmutableArray();
                    if(pools.Any(pool=>pool.Rows.IsDefaultOrEmpty||pool.Rows.Any(row=>row.Selector!=-1
                        &&!(type==7&&stage.WireIndex==1&&row.Channel=="party_card"&&row.Selector==3))))
                        unavailable.Add($"P{stage.WireIndex} selector/rank-conditioned delivery is not implemented");
                    scope=binding.CountScope;evidence=binding.Evidence;
                }
                var included=pools.SelectMany(pool=>pool.Rows).ToArray();
                _gifts.Prepare(included.Select(row=>row.BoosterId));
                foreach(var row in included)
                {
                    if(row.BoosterId==490021380&&_gifts.Get(row.BoosterId) is null&&!_raidBoosters.ContainsKey(row.BoosterId))
                        PrepareOzmaEpicBooster(490021380,"53FD878CF0AE14E5BAC05D241887EC9C54FC95CF3D037F6E247853DD285D0018");
                    var booster=_raidBoosters.GetValueOrDefault(row.BoosterId)??_gifts.Get(row.BoosterId);
                    if(booster is not {RandomUse:true}||booster.RandomPools.IsDefaultOrEmpty
                        ||booster.RandomPools.SelectMany(pool=>pool.Entries).Any(entry=>entry.Weight>0
                            &&(entry.Reward.UnavailableReason is not null||entry.Reward.SpecialProduct is not null)))
                        unavailable.Add($"P{stage.WireIndex} row{row.Ordinal} booster={row.BoosterId} actual booster is not fully consumed: "+_gifts.UnavailableReasons.GetValueOrDefault(row.BoosterId));
                }
                phases.Add(new(stage.WireIndex,minimum??-1,scope,stage.RankDefinitionsOpaque,
                    stage.RewardDefinitionsOpaque,pools,evidence){HasRewards=rows.Length!=0});
            }
            var retry=ReadRetry(raid.NativeRules);
            int? accountLimit=ReadOptionalScalar(raid.NativeRules,"DAILY ACCOUNT ENTER LIMIT");
            // Identity binds the reviewed resource/draw policy. Admission-time
            // unlimited mode is frozen separately in policy_json, so changing
            // the host option cannot invalidate historical permanent receipts.
            string identity=Hash(LocalRaidRewardRules.Freeze(new {program.Source,reset=reset with {UnlimitedChallenges=false,GuaranteedGoldCards=false,MaterialMultiplier=0},Retry=retry,DailyAccountEntryLimit=accountLimit,Phases=phases.ToImmutable()}));
            result.Add(type,new(type,program.Source,identity,reset,phases.ToImmutable(),
                unavailable.Count==0?null:string.Join("; ",unavailable.Distinct())){Retry=retry,DailyAccountEntryLimit=accountLimit});
        }
        var modes=ImmutableDictionary.CreateBuilder<(byte,LocalRaidMode),LocalRaidRewardSource>();
        foreach(var pair in result)
        {
            foreach(var mode in PrepareGuide(pair.Key,pair.Value))modes.Add(mode.Key,mode.Value);
            foreach(var mode in PrepareHard(pair.Key,pair.Value))modes.Add(mode.Key,mode.Value);
        }
        if(_resources.BudgetPolicy.IsClient110)
        {
            var items=new LocalPvfItemTemplates(_resources);
            var materials=new Client110RaidMaterials(items.Get, _resources.ReadCommerceIndex("stackable").Entries.ContainsKey(Client110RaidMaterials.Selector));
            LocalRaidRewardSource Updated(LocalRaidRewardSource source)
                =>source with {Materials=materials,Identity=Hash(source.Identity+"|"+materials.Version)};
            foreach(byte type in new byte[]{6,7})
            {
                if(result.TryGetValue(type,out var normal))result[type]=Updated(normal);
                if(materials.FusionRewards&&modes.TryGetValue((type,LocalRaidMode.Guide),out var guide))
                    modes[(type,LocalRaidMode.Guide)]=guide with
                        {Materials=materials,Identity=Hash(guide.Identity+"|"+Client110RaidMaterials.GuideVersion)};
            }
            if(modes.TryGetValue((6,LocalRaidMode.Hard),out var hard))
                modes[(6,LocalRaidMode.Hard)]=Updated(hard);
        }
        var currency=ReadSharedCurrencyPolicy();
        _sharedCurrencyPolicy=currency;_modeDefinitions=modes.ToImmutable();_definitions=result.ToImmutable();return _definitions.Count;
    }
    private static LocalRaidRewardRow Parse(StageRawRow row,int ordinal)
    {
        if(row.Tag!="STATE REWARD"||row.Atoms.Length is not (5 or 6)||row.Atoms[0] is not StageRawString channel
            ||row.Atoms.Skip(1).Any(atom=>atom is not StageRawInteger))throw new InvalidDataException("Unknown actual reward grammar");
        int[] integers=row.Atoms.Skip(1).Cast<StageRawInteger>().Select(atom=>atom.Value).ToArray();
        if(integers[1]<=0||integers[2]<=0&&!(channel.Value=="trophy_shop"&&integers[2]==-1))throw new InvalidDataException("Actual reward has no positive weight or supported item/sentinel identity");
        return new(ordinal,channel.Value,integers[0],checked((ulong)integers[1]),integers[2]==-1?0:checked((uint)integers[2]),
            integers.Skip(3).ToImmutableArray(),Hash(LocalRaidRewardRules.Freeze(row)));
    }
    private void PrepareOzmaEpicBooster(uint id,string expected)
    {
        var index=_resources.ReadIndex("stackable",1024*1024);string path=index.Entries[id];
        string actualHash=_resources.Probe(path).Sha256;
        if(!_resources.BudgetPolicy.IsClient110&&!actualHash.Equals(expected,StringComparison.OrdinalIgnoreCase)
            ||actualHash is not {Length:64}||!actualHash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Ozma epic booster source changed: "+id);
        string text=_resources.ReadText(path,1024*1024);var script=new GiftResourceScript(text);
        var flag=script.Fields.Where(field=>field.Name=="set epic exchange instance type").ToArray();
        if(flag.Length!=1||flag[0].Value.Length!=0)throw new InvalidDataException("Actual Ozma epic instance flag is not one empty source flag");
        var targets=script.Fields.Where(field=>field.Name=="etc").SelectMany(field=>GiftResourceScript.Integers(field.Value)
            .Skip(1).Where((_,index)=>index%3==0)).Distinct().ToArray();_gifts.Prepare(targets);
        string ordinary=System.Text.RegularExpressions.Regex.Replace(text,@"(?im)^\s*\[set epic exchange instance type\]\s*$","");
        var template=_gifts.Templates[id];
        var definition=LocalPvfGiftBoxCatalog.Parse(template,ordinary,(target,count,reason)=>
            reason is not null?new(target,count,null,reason):_gifts.Templates.TryGetValue(target,out var reward)
                ?new(target,count,reward):new(target,count,null,"Ozma raid target has no complete actual template"));
        _raidBoosters=_raidBoosters.SetItem(id,definition with {SetEpicExchangeInstanceType=true});
    }
    private static int? ReadOptionalScalar(string text,string tag)
    {
        var rows=System.Text.RegularExpressions.Regex.Matches(text,@"(?im)^\s*\["+System.Text.RegularExpressions.Regex.Escape(tag)+@"\]\s*\r?\n\s*(\d+)\s*$");
        return rows.Count switch {0=>null,1=>int.Parse(rows[0].Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture),
            _=>throw new InvalidDataException("Ambiguous raid scalar: "+tag)};
    }
    private static LocalRaidRewardRetrySource? ReadRetry(string text)
    {
        int retry=ReadOptionalScalar(text,"RETRY")??throw new InvalidDataException("Actual retry policy is absent");
        if(retry==0)return null;if(retry!=1)throw new InvalidDataException("Unknown actual retry policy");
        var rows=System.Text.RegularExpressions.Regex.Matches(text,@"(?im)^\s*\[RETRY ITEM\]\s*\r?\n\s*(\d+)\s+(\d+)\s*$");
        if(rows.Count!=1)throw new InvalidDataException("Actual retry item is missing or ambiguous");
        return new(uint.Parse(rows[0].Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture),
            uint.Parse(rows[0].Groups[2].Value,System.Globalization.CultureInfo.InvariantCulture));
    }
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private LocalRaidSharedCurrencyPolicy ReadSharedCurrencyPolicy()
    {
        const string path="etc/raid/raidrewardlimit.etc";string text=_resources.ReadText(path,1024*1024);
        (uint Item,long Limit) Read(string tag)
        {
            var rows=System.Text.RegularExpressions.Regex.Matches(text,@"(?im)^\s*\["+System.Text.RegularExpressions.Regex.Escape(tag)+@"\]\s*\r?\n\s*(\d+)\s+(\d+)\s*$");
            if(rows.Count!=1)throw new InvalidDataException("Missing/ambiguous actual shared raid currency limit: "+tag);
            return(uint.Parse(rows[0].Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture),
                long.Parse(rows[0].Groups[2].Value,System.Globalization.CultureInfo.InvariantCulture));
        }
        var account=Read("top raid common coin limit");var character=Read("top raid common coin limit character");
        if(account.Item!=10308807||character.Item!=account.Item||account.Limit!=4000||character.Limit!=650)
            throw new InvalidDataException("SourceRewardV1 shared currency source changed; an explicit policy update is required");
        string hash=_resources.Probe(path).Sha256;
        if(!_resources.BudgetPolicy.IsClient110&&hash!="CF1D9A87C4E52631D69854FE6951EDCB640AE3B6100BDC2167E231DE9116DDFA"
            ||hash is not {Length:64}||!hash.All(Uri.IsHexDigit))
            throw new InvalidDataException("The reviewed shared raid currency source bytes changed");
        var policy=new LocalRaidSharedCurrencyPolicy("SourceRewardV1:SharedRaidCurrency:Sat06Utc8",account.Item,account.Limit,character.Limit,
            6,DayOfWeek.Saturday,path,hash,""){UnlimitedRewards=_unlimitedChallenges};
        return policy with {Identity=LocalRaidRewardRules.CurrencyPolicyIdentity(policy)};
    }
}
