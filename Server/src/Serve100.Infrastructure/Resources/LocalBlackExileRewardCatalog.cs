using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Frozen reward resources only. Coordinators own committed clear and shared entitlement consumption.</summary>
public sealed class LocalBlackExileRewardCatalog : ILocalBlackExileRewardCatalog
{
    internal sealed record Source(bool Equipment,string Path,string Text,string Hash,
        IReadOnlyList<LocalItemRequirementToken>? RequirementTokens=null,LocalGiftSpecialProduct? SpecialProduct=null);
    private const int Budget=1024*1024;
    private readonly PvfResourceProvider? _resources;
    private readonly LocalPvfItemTemplates? _items;
    private readonly LocalCommerceCatalog? _commerce;
    private readonly object _gate=new();
    private ImmutableDictionary<uint,LocalBlackExileRewardPrepared>? _prepared;
    public LocalBlackExileRewardCatalog(PvfResourceProvider resources,LocalPvfItemTemplates items,LocalCommerceCatalog commerce)
    {_resources=resources??throw new ArgumentNullException(nameof(resources));_items=items??throw new ArgumentNullException(nameof(items));
        _commerce=commerce??throw new ArgumentNullException(nameof(commerce));}
    private LocalBlackExileRewardCatalog(ImmutableDictionary<uint,LocalBlackExileRewardPrepared> prepared)=>_prepared=prepared;
    public ImmutableArray<LocalBlackExileRewardPrepared> Prepared
    {get {lock(_gate)return (_prepared??throw new InvalidOperationException("Black/Exile rewards are not prepared"))
        .OrderBy(row=>row.Key).Select(row=>row.Value).ToImmutableArray();}}
    public LocalBlackExileRewardPrepared? Get(uint actualDungeon)=>Prepared.SingleOrDefault(row=>row.DungeonId==actualDungeon);

    public int Prepare(IEnumerable<LocalDungeonDefinition> definitions)
    {
        var modes=definitions.Where(def=>LocalBlackExileRewardRules.Supported(def.Id)).ToImmutableArray();
        lock(_gate)
        {
            if(_prepared is not null)
            {
                var old=_prepared.Values.SelectMany(row=>row.Definitions).ToArray();
                if(old.Length!=modes.Length||old.Any(def=>!modes.Contains(def)))
                    throw new InvalidDataException("Black/Exile reward preparation cannot replace frozen definitions");
                return _prepared.Values.SelectMany(row=>row.Templates.Keys.Concat(row.SpecialProducts.Keys)).Distinct().Count();
            }
            var resources=_resources!;var equipment=resources.ReadCommerceIndex("equipment");var stackable=resources.ReadCommerceIndex("stackable");
            var cache=new Dictionary<uint,Source>();
            Source Read(uint id)
            {
                if(cache.TryGetValue(id,out var source))return source;
                bool gear=equipment.Entries.ContainsKey(id);
                if(gear&&stackable.Entries.ContainsKey(id))throw new InvalidDataException($"Reward {id} has ambiguous resource owners");
                if(!(gear?equipment:stackable).Entries.TryGetValue(id,out var path))
                    throw new InvalidDataException($"Reward dependency {id} is absent from its original index");
                string text=resources.ReadText(path,Budget);LocalGiftSpecialProduct? special=null;
                bool specialKind=gear&&LocalGameplayResourceText.Section(text,"equipment type").Trim()=="`[talisman]` 16"
                    ||!gear&&LocalGameplayResourceText.Section(text,"stackable type").Trim()=="`[rune]` 0";
                if(specialKind)
                {
                    special=_commerce!.FindGmSpecialItem(id);
                    if(special is null){_commerce.PrepareGiftBoxes([id]);special=_commerce.FindGmSpecialItem(id);}
                    if(special is null)throw new InvalidDataException($"Reward special dependency {id} lacks a complete prepared core/detail owner");
                }
                return cache[id]=new(gear,path,text,resources.Probe(path).Sha256,
                    gear&&!specialKind?resources.ReadWeaponRequirementTokens(path):null,special);
            }
            var prepared=Build(resources.ReadText("etc/dungeonspecialreward.etc",Budget),modes,Read);
            _items!.RegisterGiftTemplates(prepared.Values.SelectMany(row=>row.Templates.Values).DistinctBy(row=>row.TemplateId));
            _prepared=prepared;return prepared.Values.SelectMany(row=>row.Templates.Keys.Concat(row.SpecialProducts.Keys)).Distinct().Count();
        }
    }
    internal static LocalBlackExileRewardCatalog Parse(string special,IEnumerable<LocalDungeonDefinition> definitions,Func<uint,Source> read)
        =>new(Build(special,definitions.ToImmutableArray(),read));

    private static ImmutableDictionary<uint,LocalBlackExileRewardPrepared> Build(string special,
        ImmutableArray<LocalDungeonDefinition> definitions,Func<uint,Source> read)
    {
        if(definitions.IsDefaultOrEmpty||definitions.Length>128||definitions.Any(def=>!LocalBlackExileRewardRules.Supported(def.Id)
            ||def.ResourceHash is not {Length:64}||def.ResourceHash.Any(c=>!Uri.IsHexDigit(c)))
            ||definitions.Select(def=>(def.Id,def.MazeIndex,def.Difficulty)).Distinct().Count()!=definitions.Length)
            throw new InvalidDataException("Black/Exile rewards require bounded complete prepared dungeon definitions");
        var shares=new Dictionary<uint,uint>();
        foreach(string block in LocalGameplayResourceText.Blocks(special,"dungeon special reward count share"))
        {
            int[] values=Numbers(block);if(values.Length%2!=0)throw new InvalidDataException("Reward count-share rows are truncated");
            for(int at=0;at<values.Length;at+=2)
                if(values[at]<=0||values[at+1]<=0||!shares.TryAdd((uint)values[at],(uint)values[at+1]))
                    throw new InvalidDataException("Reward count-share identity is invalid or repeated");
        }
        int[] doubled=Numbers(LocalGameplayResourceText.Section(special,"double reward dungeon list"));
        if(doubled.Length>4096||doubled.Any(id=>id<=0)||doubled.Distinct().Count()!=doubled.Length)
            throw new InvalidDataException("Reward double-round list is invalid or repeated");
        var blocks=LocalGameplayResourceText.Blocks(LocalGameplayResourceText.Section(special,"dungeon special reward add"),"dungeon");
        var prepared=ImmutableDictionary.CreateBuilder<uint,LocalBlackExileRewardPrepared>();
        foreach(var group in definitions.GroupBy(def=>def.Id).OrderBy(group=>group.Key))
        {
            uint id=group.Key,canonical=LocalBlackExileRewardRules.CounterDungeon(id);
            if(id==canonical?shares.ContainsKey(id):shares.GetValueOrDefault(id)!=canonical)
                throw new InvalidDataException($"Reward {id} changed its resource-declared canonical counter");
            var matches=blocks.Where(block=>Regex.IsMatch(block,@"^\s*"+id+@"\s")).ToArray();
            if(matches.Length!=1)throw new InvalidDataException($"Reward {id} has an absent or repeated source block");
            int[] values=Numbers(matches[0]);
            if(values.Length<4||values[1]<0||values[1]>32||values.Length<4+values[1])
                throw new InvalidDataException($"Reward {id} source header is malformed");
            int cursor=2+values[1];
            if(values.Skip(2).Take(values[1]).Any(alias=>alias<=0))throw new InvalidDataException("Reward alias is invalid");
            int limit=values[cursor++],cycle=values[cursor++];
            if(limit is <1 or >1000000||cycle is not (0 or 1))throw new InvalidDataException($"Reward {id} limit/cycle is unsupported");
            var rows=ImmutableArray.CreateBuilder<LocalBlackExileRewardRow>();
            while(cursor<values.Length)
            {
                int start=cursor;
                if(values.Length-cursor<6)throw new InvalidDataException($"Reward {id} has a truncated original row");
                int container=values[cursor++],kind=values[cursor++],difficulty=values[cursor++];int? condition=null,stage=null;
                if(difficulty==-1)
                {
                    if(values.Length-cursor<5)throw new InvalidDataException("Dynamic reward condition prefix is truncated");
                    condition=values[cursor++];stage=values[cursor++];
                    if(condition!=2||stage is <0 or >4)throw new InvalidDataException("Dynamic reward condition requires the supported exact stage selector2");
                }
                if(values.Length-cursor<3)throw new InvalidDataException("Reward original row is truncated");
                int weight=values[cursor++],notice=values[cursor++],count=values[cursor++],party=0;
                if(kind==1)
                {if(cursor==values.Length)throw new InvalidDataException("Reward party selector is absent");party=values[cursor++];}
                if(container<=0||kind is <0 or >5||difficulty is < -1 or >4||weight<0||notice is <0 or >255
                    ||count is <1 or >1000000||party is <0 or >255||rows.Count>=1024)
                    throw new InvalidDataException($"Reward {id} original columns are unsupported");
                rows.Add(new(rows.Count,(uint)container,kind,difficulty,condition,stage,(uint)weight,notice,(uint)count,party,
                    values[start..cursor].ToImmutableArray()));
            }
            if(rows.Count==0||!rows.Any(row=>row.KindRaw==0))throw new InvalidDataException("Reward source has no ordinary member pool");
            foreach(var pool in rows.GroupBy(row=>(row.KindRaw,row.DifficultyRaw,row.ConditionKindRaw,row.StageRaw,row.PartyKindRaw)))
                if(pool.Sum(row=>(long)row.Weight) is <=0 or >uint.MaxValue)throw new InvalidDataException("Reward relative weight sum is empty or unbounded");
            var hashes=new List<string>{LocalBlackExileRewardRules.Policy,id.ToString(),special};
            var sources=new Dictionary<uint,Source>();var templates=ImmutableDictionary.CreateBuilder<uint,LocalItemTemplate>();
            var specials=ImmutableDictionary.CreateBuilder<uint,LocalGiftSpecialProduct>();
            Source Read(uint item)
            {
                if(sources.TryGetValue(item,out var cached))return cached;
                if(sources.Count>=32768)throw new InvalidDataException("Reward dependency graph exceeds its preparation budget");
                Source source;
                try{source=read(item);}catch(Exception error) when(error is KeyNotFoundException or InvalidDataException)
                {throw new InvalidDataException($"Reward {id} dependency {item} is unavailable",error);}
                if(source.Hash is not {Length:64}||source.Hash.Any(c=>!Uri.IsHexDigit(c)))throw new InvalidDataException("Reward dependency lacks its source hash");
                hashes.Add(source.Path);hashes.Add(source.Hash);hashes.Add(source.Text);return sources[item]=source;
            }
            void Template(uint item)
            {
                if(templates.ContainsKey(item)||specials.ContainsKey(item))return;
                var source=Read(item);
                if(source.SpecialProduct is {} product)
                {
                    if(product.Template.TemplateId!=item||!LocalSpecialAssetsRules.ValidTemplate(product.Template))
                        throw new InvalidDataException("Reward special dependency differs from its complete factory");
                    LocalGiftSpecialRewards.Create(product,0,DateTimeOffset.UnixEpoch,1,random:_=>0);specials.Add(item,product);return;
                }
                string random=LocalGameplayResourceText.Section(source.Text,"random option").Trim();
                if(source.Equipment&&random.Length>0&&random!="0")throw new InvalidDataException("Reward equipment needs an unsupported random detail");
                LocalItemTemplate template;
                try{template=LocalPvfGiftItemTemplates.Parse(item,source.Equipment,source.Text,source.Hash,source.RequirementTokens);}
                catch(InvalidDataException error){throw new InvalidDataException($"Reward leaf {item} ({source.Path}) cannot construct a complete item",error);}
                var grant=LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UnixEpoch,1);
                byte location=template.AccountCommonInventory?LocalItemRules.CommonInventoryLocation:LocalItemRules.BagLocation(template);
                ushort slot=template.AccountCommonInventory?(ushort)0:template.FirstBagSlot;
                if(!LocalItemRules.ValidTemplate(template)||grant.Raw119.Length!=119
                    ||!LocalItemRules.SupportedNew(new(Guid.Empty,template,1,location,slot,grant.Attributes,grant.Raw119,grant.Detail.IsDefault?[]:grant.Detail)))
                    throw new InvalidDataException("Reward ordinary dependency lacks its complete pending core");
                templates.Add(item,template);
            }
            var containers=ImmutableDictionary.CreateBuilder<uint,LocalBlackExileRewardContainer>();
            foreach(uint container in rows.Select(row=>row.Container).Distinct())
            {
                var source=Read(container);string body=LocalGameplayResourceText.Section(source.Text,"booster info");
                var groups=ImmutableArray.CreateBuilder<LocalBlackExileRewardGroup>();
                if(string.IsNullOrWhiteSpace(body))
                {Template(container);groups.Add(new(1,[new(container,1,1)]));}
                else
                {
                    if(source.Equipment||LocalGameplayResourceText.Section(source.Text,"stackable type").Trim()!="`[booster]` 0")
                        throw new InvalidDataException("Reward automatic container has an unsupported resource owner");
                    foreach(string block in LocalGameplayResourceText.Blocks(body,"etc"))
                    {
                        int[] numbers=Numbers(block);
                        if(numbers.Length<4||(numbers.Length-1)%3!=0||numbers.Length>98305||numbers[0] is <1 or >255)
                            throw new InvalidDataException("Reward booster group is malformed");
                        var choices=ImmutableArray.CreateBuilder<LocalBlackExileRewardChoice>();
                        for(int at=1;at<numbers.Length;at+=3)
                        {
                            if(numbers[at]<=0||numbers[at+1]<0||numbers[at+2] is <1 or >1000000)
                                throw new InvalidDataException("Reward booster has an invalid original weight/quantity");
                            Template((uint)numbers[at]);
                            if(templates.TryGetValue((uint)numbers[at],out var leaf)&&leaf.Kind!=LocalItemKind.Stackable&&numbers[at+2]!=1)
                                throw new InvalidDataException("Reward equipment quantity needs one complete instance per outcome");
                            choices.Add(new((uint)numbers[at],(uint)numbers[at+1],(uint)numbers[at+2]));
                        }
                        if(choices.Sum(choice=>(long)choice.Weight) is <=0 or >uint.MaxValue)
                            throw new InvalidDataException("Reward booster relative weight sum is empty or unbounded");
                        groups.Add(new((byte)numbers[0],choices.ToImmutable()));
                    }
                    if(!string.IsNullOrWhiteSpace(Regex.Replace(body,@"(?ms)^\[etc\].*?^\[/etc\]","")))
                        throw new InvalidDataException("Reward booster has an unimplemented original group");
                }
                if(groups.Count is 0 or >32||groups.Sum(row=>(int)row.DrawCount)>1024)
                    throw new InvalidDataException("Reward container exceeds the complete group budget");
                containers.Add(container,new(container,source.Path,source.Hash,groups.ToImmutable()));
            }
            var admitted=group.OrderBy(def=>def.MazeIndex).ThenBy(def=>def.Difficulty).ToImmutableArray();
            hashes.AddRange(admitted.Select(def=>def.ResourceHash));
            prepared.Add(id,new(id,canonical,limit,cycle,admitted[0].Difficulty,doubled.Contains((int)id)?(byte)2:(byte)1,
                Hash(hashes),admitted,rows.ToImmutable(),containers.ToImmutable(),templates.ToImmutable(),specials.ToImmutable()));
        }
        return prepared.ToImmutable();
    }

    public LocalBlackExileRewardPlan Plan(uint actualDungeon,int stage,Func<uint,uint> random,DateTimeOffset now)
    {
        var source=Get(actualDungeon)??throw new InvalidDataException("Black/Exile reward dungeon is not prepared");
        var difficulties=source.Definitions.SelectMany(def=>def.SelectableDifficulties.IsEmpty?[def.Difficulty]:def.SelectableDifficulties).Distinct().ToArray();
        if(difficulties.Length!=1)throw new InvalidDataException("Reward requires the complete actual dungeon difficulty");
        return Plan(source.Definitions[0] with {Difficulty=difficulties[0]},stage,random,now);
    }
    public LocalBlackExileRewardPlan Plan(LocalDungeonDefinition dungeon,int stage,Func<uint,uint> random,DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(random);
        var source=Get(dungeon.Id)??throw new InvalidDataException("Black/Exile reward dungeon is not prepared");
        if(!source.Definitions.Any(def=>def.MatchesPreparedVariant(dungeon)))
            throw new InvalidDataException("Reward differs from its complete prepared actual dungeon");
        stage=stage<0?0:stage;
        if(stage>4)throw new InvalidDataException("Reward stage is outside the prepared dynamic selector");
        var rows=source.Rows.Where(row=>row.KindRaw==0&&(row.DifficultyRaw==dungeon.Difficulty
            ||row.DifficultyRaw==-1&&row.ConditionKindRaw==2&&row.StageRaw==stage)).ToImmutableArray();
        if(rows.IsEmpty)throw new InvalidDataException("Reward ordinary member difficulty/stage pool is absent");
        // Every possible outcome of this pool must remain constructible before the first draw.
        foreach(var choice in rows.SelectMany(row=>source.Containers[row.Container].Groups).SelectMany(row=>row.Choices)
            .DistinctBy(row=>(row.TemplateId,row.Count)))
        {
            if(source.Templates.TryGetValue(choice.TemplateId,out var template))LocalGiftBoxRules.Grant(template,choice.Count,now,1);
            else LocalGiftSpecialRewards.Create(source.SpecialProducts[choice.TemplateId],0,now,1,random:_=>0);
        }
        uint Next(uint upper)
        {uint value=random(upper);return value<upper?value:throw new InvalidDataException("Reward random source returned an out-of-range value");}
        var rounds=ImmutableArray.CreateBuilder<LocalBlackExileRewardRound>(source.RoundCount);
        for(int round=0;round<source.RoundCount;round++)
        {
            var row=Choose(rows,entry=>entry.Weight,Next);
            var ordinary=ImmutableArray.CreateBuilder<LocalAssetGrant>();var special=ImmutableArray.CreateBuilder<LocalSpecialAssetGrant>();
            foreach(var group in source.Containers[row.Container].Groups)
                for(int draw=0;draw<group.DrawCount;draw++)
                {
                    var choice=Choose(group.Choices,entry=>entry.Weight,Next);uint count=checked(choice.Count*row.Count);
                    if(source.Templates.TryGetValue(choice.TemplateId,out var template))
                    {
                        var grant=LocalGiftBoxRules.Grant(template,count,now,template.Kind==LocalItemKind.Stackable?null:1+Next(999999998));
                        ordinary.Add(grant with {Detail=grant.Detail.IsDefault?[]:grant.Detail});
                    }
                    else
                    {
                        if(count>1024)throw new InvalidDataException("Reward special quantity exceeds complete instance budget");
                        for(uint n=0;n<count;n++)special.Add(LocalGiftSpecialRewards.Create(source.SpecialProducts[choice.TemplateId],0,
                            now,1+Next(999999998),random:upper=>upper<=uint.MaxValue?Next((uint)upper):
                                throw new InvalidDataException("Reward special random range exceeds the exact uint source")));
                    }
                    if(ordinary.Count+special.Count>1024)throw new InvalidDataException("Reward round exceeds its complete grant budget");
                }
            rounds.Add(new(row.Index,row.Container,ordinary.ToImmutable(),special.ToImmutable()){SourceColumns=row.RawColumns});
        }
        var plan=new LocalBlackExileRewardPlan(LocalBlackExileRewardRules.Policy,source.ResourceHash,source.DungeonId,source.CounterDungeonId,
            source.Limit,source.CycleRaw,stage,source.RoundCount,rounds.ToImmutable()){Difficulty=dungeon.Difficulty};
        LocalBlackExileRewardRules.Validate(plan);return plan;
    }
    private static T Choose<T>(ImmutableArray<T> values,Func<T,uint> weight,Func<uint,uint> random)
    {
        uint ticket=random(checked((uint)values.Sum(row=>(long)weight(row))));
        foreach(var value in values){uint size=weight(value);if(ticket<size)return value;ticket-=size;}
        throw new InvalidDataException("Reward relative weight selection did not resolve an outcome");
    }
    private static int[] Numbers(string text)=>LocalGameplayResourceText.Integers(text).ToArray();
    private static string Hash(IEnumerable<string> values)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);Span<byte> size=stackalloc byte[4];
        foreach(string value in values){byte[] bytes=Encoding.UTF8.GetBytes(value);BinaryPrimitives.WriteInt32LittleEndian(size,bytes.Length);hash.AppendData(size);hash.AppendData(bytes);}
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
