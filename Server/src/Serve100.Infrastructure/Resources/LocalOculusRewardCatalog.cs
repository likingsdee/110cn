using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Only immutable reward resources. Periods, eligibility, consumption and SQL identities have separate owners.</summary>
public sealed class LocalOculusRewardCatalog : ILocalOculusRewardCatalog
{
    internal sealed record Source(bool Equipment,string Path,string Text,string Hash,
        IReadOnlyList<LocalItemRequirementToken>? RequirementTokens=null);
    private const int Budget=1024*1024;
    private readonly PvfResourceProvider? _resources;
    private readonly LocalPvfItemTemplates? _items;
    private readonly object _gate=new();
    private ImmutableDictionary<uint,LocalOculusRewardPrepared>? _prepared;
    public LocalOculusRewardCatalog(PvfResourceProvider resources,LocalPvfItemTemplates items)
    {_resources=resources??throw new ArgumentNullException(nameof(resources));_items=items??throw new ArgumentNullException(nameof(items));}
    private LocalOculusRewardCatalog(ImmutableDictionary<uint,LocalOculusRewardPrepared> prepared)=>_prepared=prepared;
    public ImmutableArray<LocalOculusRewardPrepared> Prepared
    {
        get {lock(_gate)return (_prepared??throw new InvalidOperationException("Oculus rewards must be prepared before use"))
            .OrderBy(row=>row.Key).Select(row=>row.Value).ToImmutableArray();}
    }
    public LocalOculusRewardPrepared? Get(uint actualDungeon)=>Prepared.SingleOrDefault(row=>row.DungeonId==actualDungeon);

    public int Prepare(IEnumerable<LocalOculusModeDefinition> modes)
    {
        var definitions=modes.Select(mode=>mode.Dungeon).ToImmutableArray();
        lock(_gate)
        {
            if(_prepared is not null)
            {
                BindDefinitions(_prepared,definitions);return _prepared.Values.SelectMany(row=>row.Templates.Keys).Distinct().Count();
            }
            var provider=_resources!;var stackable=provider.ReadCommerceIndex("stackable");var equipment=provider.ReadCommerceIndex("equipment");
            var cache=new Dictionary<uint,Source>();
            Source Read(uint id)
            {
                if(cache.TryGetValue(id,out var value))return value;
                bool gear=equipment.Entries.ContainsKey(id);
                if(gear&&stackable.Entries.ContainsKey(id))throw new InvalidDataException($"Oculus reward template {id} has ambiguous resource owners");
                if(!(gear?equipment:stackable).Entries.TryGetValue(id,out string? path))
                    throw new InvalidDataException($"Oculus reward template {id} is absent from its resource index");
                string text=provider.ReadText(path,Budget);
                return cache[id]=new(gear,path,text,provider.Probe(path).Sha256,
                    gear?provider.ReadWeaponRequirementTokens(path):null);
            }
            var prepared=Build(provider.ReadText("etc/dungeonspecialreward.etc",Budget),definitions,Read);
            // The complete graph must succeed before publishing any new catalog state.
            _items!.RegisterGiftTemplates(prepared.Values.SelectMany(row=>row.Templates.Values).DistinctBy(row=>row.TemplateId));
            _prepared=prepared;return prepared.Values.SelectMany(row=>row.Templates.Keys).Distinct().Count();
        }
    }
    internal static LocalOculusRewardCatalog Parse(string special,IEnumerable<LocalDungeonDefinition> definitions,Func<uint,Source> read)
        =>new(Build(special,definitions.ToImmutableArray(),read));

    private static ImmutableDictionary<uint,LocalOculusRewardPrepared> Build(string special,
        ImmutableArray<LocalDungeonDefinition> definitions,Func<uint,Source> read)
    {
        if(definitions.IsDefaultOrEmpty||definitions.Length>16||definitions.Any(def=>!LocalOculusRewardRules.Supported(def.Id)
                ||def.Difficulty!=4||def.UsesOrdinaryRewards||def.ResourceHash.Length!=64||def.ResourceHash.Any(c=>!Uri.IsHexDigit(c)))
            ||definitions.Select(def=>(def.Id,def.MazeIndex)).Distinct().Count()!=definitions.Length
            ||new uint[]{LocalOculusRewardRules.Normal,LocalOculusRewardRules.Guide,LocalOculusRewardRules.Single}
                .Any(id=>!definitions.Any(def=>def.Id==id)))
            throw new InvalidDataException("Oculus rewards require the three frozen mode definitions at native difficulty4");
        var shares=new Dictionary<uint,uint>();
        foreach(string block in LocalGameplayResourceText.Blocks(special,"dungeon special reward count share"))
        {
            int[] pairs=Numbers(block);if(pairs.Length%2!=0)throw new InvalidDataException("Oculus special count-share row is truncated");
            for(int at=0;at<pairs.Length;at+=2)
            {
                if(pairs[at]<=0||pairs[at+1]<=0||!shares.TryAdd((uint)pairs[at],(uint)pairs[at+1]))
                    throw new InvalidDataException("Oculus special count-share identity is invalid or repeated");
            }
        }
        if(shares.GetValueOrDefault(LocalOculusRewardRules.Guide)!=LocalOculusRewardRules.Normal
            ||shares.GetValueOrDefault(LocalOculusRewardRules.Single)!=LocalOculusRewardRules.Normal
            ||shares.ContainsKey(LocalOculusRewardRules.Normal))
            throw new InvalidDataException("Oculus three modes lack their resource-declared canonical reward counter");
        var rewardSections=LocalGameplayResourceText.Section(special,"dungeon special reward add");
        var blocks=LocalGameplayResourceText.Blocks(rewardSections,"dungeon");
        var doubledSections=LocalGameplayResourceText.Blocks(special,"double reward dungeon list").ToArray();
        if(doubledSections.Length>1)throw new InvalidDataException("Oculus double-round list is repeated");
        int[] doubled=doubledSections.Length==0?[]:Numbers(doubledSections[0]);
        if(doubled.Length>1024||doubled.Any(id=>id<=0)||doubled.Distinct().Count()!=doubled.Length)
            throw new InvalidDataException("Oculus double-round list contains invalid or repeated identities");
        var result=ImmutableDictionary.CreateBuilder<uint,LocalOculusRewardPrepared>();
        foreach(uint id in definitions.Select(def=>def.Id).Distinct().Order())
        {
            var matching=blocks.Where(block=>Regex.IsMatch(block,@"^\s*"+id+@"\s")).ToArray();
            if(matching.Length!=1)throw new InvalidDataException($"Oculus reward {id} has an absent or repeated dungeon row");
            int[] values=Numbers(matching[0]);
            if(values.Length<4||values[1]!=0||values[2]!=1||values[3]!=1)
                throw new InvalidDataException($"Oculus reward {id} aliases/limit/cycleRaw changed from 0/1/1");
            var rows=ImmutableArray.CreateBuilder<LocalOculusRewardRow>();
            for(int at=4;at<values.Length;)
            {
                int start=at;
                if(values.Length-at<6)throw new InvalidDataException($"Oculus reward {id} has a truncated row at column {at}");
                int item=values[at++],kind=values[at++],difficulty=values[at++],weight=values[at++],notice=values[at++],count=values[at++];
                if(item<=0||kind is <0 or >5||difficulty!=4||weight<0||notice is <0 or >2||count!=1||rows.Count>=128)
                    throw new InvalidDataException($"Oculus reward {id} row {rows.Count} has unsupported original columns");
                int party=0;
                if(kind==1)
                {
                    if(at==values.Length||values[at] is <0 or >255)throw new InvalidDataException($"Oculus reward {id} row {rows.Count} lacks partyKindRaw");
                    party=values[at++];
                }
                rows.Add(new(rows.Count,(uint)item,new((byte)kind,(byte)difficulty,party),(uint)weight,notice,(uint)count,
                    values[start..at].ToImmutableArray()));
            }
            if(rows.Count==0||rows.GroupBy(row=>row.Pool).Any(group=>group.Sum(row=>(long)row.Weight) is <=0 or >uint.MaxValue))
                throw new InvalidDataException($"Oculus reward {id} has an empty or unbounded weighted pool");
            var sources=new List<string>{LocalOculusRewardRules.Policy,id.ToString(System.Globalization.CultureInfo.InvariantCulture),special};
            var containers=ImmutableDictionary.CreateBuilder<uint,LocalOculusRewardContainer>();
            var templates=ImmutableDictionary.CreateBuilder<uint,LocalItemTemplate>();
            var templatePaths=new Dictionary<uint,string>();
            Source Read(uint template)
            {
                Source source;
                try{source=read(template);}catch(Exception error) when(error is KeyNotFoundException or InvalidDataException)
                {throw new InvalidDataException($"Oculus reward {id} dependency {template} is unavailable",error);}
                if(source.Hash.Length!=64||source.Hash.Any(c=>!Uri.IsHexDigit(c)))throw new InvalidDataException($"Oculus reward dependency {template} lacks its source hash");
                sources.Add(source.Path);sources.Add(source.Hash);sources.Add(source.Text);return source;
            }
            void Template(uint template)
            {
                if(templates.ContainsKey(template))return;
                if(templates.Count>=4096)throw new InvalidDataException("Oculus reward template graph exceeds its preparation budget");
                var source=Read(template);
                try
                {
                    string random=LocalGameplayResourceText.Section(source.Text,"random option").Trim();
                    if(source.Equipment&&random.Length>0&&random!="0")throw new InvalidDataException("Equipment requires an unimplemented random detail");
                    var parsed=LocalPvfGiftItemTemplates.Parse(template,source.Equipment,source.Text,source.Hash,source.RequirementTokens);
                    var probe=LocalGiftBoxRules.Grant(parsed,1,DateTimeOffset.UnixEpoch,1);
                    if(parsed.FateCollection||parsed.AccountCommonInventory||!LocalItemRules.SupportedNew(new(Guid.Empty,parsed,1,0,
                        parsed.FirstBagSlot,probe.Attributes,probe.Raw119,probe.Detail.IsDefault?[]:probe.Detail)))
                        throw new InvalidDataException("Complete item acquisition requires another detail/container owner");
                    templates.Add(template,parsed);templatePaths.Add(template,source.Path);
                }
                catch(InvalidDataException error){throw new InvalidDataException($"Oculus reward template {template} ({source.Path}) is unsupported: {error.Message}",error);}
            }
            foreach(uint container in rows.Select(row=>row.Container).Distinct())
            {
                var source=Read(container);
                if(source.Equipment||LocalGameplayResourceText.Section(source.Text,"stackable type").Trim()!="`[booster]` 0")
                    throw new InvalidDataException($"Oculus reward container {container} ({source.Path}) requires a different original source type");
                string body=LocalGameplayResourceText.Section(source.Text,"booster info");
                var groups=ImmutableArray.CreateBuilder<LocalOculusRewardGroup>();
                foreach(string group in LocalGameplayResourceText.Blocks(body,"etc"))
                {
                    int[] numbers=Numbers(group);
                    if(numbers.Length<4||(numbers.Length-1)%3!=0||numbers.Length>12289||numbers[0] is <1 or >255)
                        throw new InvalidDataException($"Oculus container {container} ({source.Path}) has an unsupported draw group");
                    var choices=ImmutableArray.CreateBuilder<LocalOculusRewardChoice>();
                    for(int at=1;at<numbers.Length;at+=3)
                    {
                        if(numbers[at]<=0||numbers[at+1]<0||numbers[at+2] is <1 or >1000000)
                            throw new InvalidDataException($"Oculus container {container} has an invalid original weight/quantity");
                        Template((uint)numbers[at]);
                        var template=templates[(uint)numbers[at]];
                        if(template.Kind!=LocalItemKind.Stackable&&numbers[at+2]!=1)
                            throw new InvalidDataException($"Oculus equipment {numbers[at]} ({templatePaths[(uint)numbers[at]]}) requires a single complete instance");
                        var probe=LocalGiftBoxRules.Grant(template,(uint)numbers[at+2],DateTimeOffset.UnixEpoch,1);
                        if(!LocalItemRules.SupportedNew(new(Guid.Empty,template,(uint)numbers[at+2],0,template.FirstBagSlot,
                            probe.Attributes,probe.Raw119,probe.Detail.IsDefault?[]:probe.Detail)))
                            throw new InvalidDataException($"Oculus reward {numbers[at]} ({templatePaths[(uint)numbers[at]]}) has an unsupported complete quantity/detail");
                        choices.Add(new((uint)numbers[at],(uint)numbers[at+1],(uint)numbers[at+2]));
                    }
                    if(choices.Sum(choice=>(long)choice.Weight) is <=0 or >uint.MaxValue)
                        throw new InvalidDataException($"Oculus container {container} has an empty or unbounded weight sum");
                    groups.Add(new((byte)numbers[0],choices.ToImmutable()));
                }
                if(groups.Count is 0 or >16||groups.Sum(group=>(int)group.DrawCount)>256
                    ||!string.IsNullOrWhiteSpace(Regex.Replace(body,@"(?ms)^\[etc\].*?^\[/etc\]","")))
                    throw new InvalidDataException($"Oculus container {container} ({source.Path}) has an unsupported original group");
                containers.Add(container,new(container,source.Path,source.Hash,groups.ToImmutable()));
            }
            var admitted=definitions.Where(def=>def.Id==id).OrderBy(def=>def.MazeIndex).ToImmutableArray();
            sources.AddRange(admitted.Select(def=>def.ResourceHash));
            result.Add(id,new(id,LocalOculusRewardRules.CounterDungeon(id),1,1,doubled.Contains(checked((int)id))?(byte)2:(byte)1,Hash(sources),admitted,rows.ToImmutable(),
                containers.ToImmutable(),templates.ToImmutable()));
        }
        return result.ToImmutable();
    }

    public LocalOculusRewardPlan Plan(LocalDungeonDefinition dungeon,LocalOculusRewardPoolKey pool,Func<uint,uint> random,DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(random);
        var source=Get(dungeon.Id)??throw new InvalidDataException("Oculus reward dungeon is not prepared");
        if(pool.Difficulty!=dungeon.Difficulty||!source.Definitions.Any(def=>def.MatchesPreparedVariant(dungeon)))
            throw new InvalidDataException("Oculus reward plan differs from the prepared actual mode variant");
        var choices=source.Rows.Where(row=>row.Pool==pool).ToImmutableArray();
        if(choices.IsEmpty)throw new InvalidDataException("Oculus reward raw pool selector is not prepared");
        // Every original outcome must be constructible before the first draw.
        foreach(var choice in choices.SelectMany(row=>source.Containers[row.Container].Groups)
            .SelectMany(group=>group.Choices).DistinctBy(choice=>(choice.TemplateId,choice.Count)))
            LocalGiftBoxRules.Grant(source.Templates[choice.TemplateId],choice.Count,now,1);
        uint Next(uint upper)
        {
            uint value=random(upper);return value<upper?value:throw new InvalidDataException("Oculus reward random source returned an out-of-range value");
        }
        var rounds=ImmutableArray.CreateBuilder<LocalOculusRewardRound>(source.RoundCount);
        for(int round=0;round<source.RoundCount;round++)
        {
            var selected=Choose(choices,row=>row.Weight,Next);
            var rewards=ImmutableArray.CreateBuilder<LocalOculusRewardItem>();
            foreach(var group in source.Containers[selected.Container].Groups)
                for(int draw=0;draw<group.DrawCount;draw++)
                {
                    var choice=Choose(group.Choices,row=>row.Weight,Next);var template=source.Templates[choice.TemplateId];
                    var grant=LocalGiftBoxRules.Grant(template,choice.Count,now,template.Kind==LocalItemKind.Stackable?null:1+Next(999999998));
                    rewards.Add(new(template,choice.Count,grant.Attributes,grant.Raw119,grant.Detail.IsDefault?[]:grant.Detail));
                }
            rounds.Add(new(selected.Index,selected.Container,rewards.ToImmutable()));
        }
        var plan=new LocalOculusRewardPlan(LocalOculusRewardRules.Policy,source.ResourceHash,source.DungeonId,source.CounterDungeonId,
            source.Limit,source.CycleRaw,pool,source.RoundCount,rounds.MoveToImmutable());
        LocalOculusRewardRules.Validate(plan);return plan;
    }
    private static T Choose<T>(ImmutableArray<T> choices,Func<T,uint> weight,Func<uint,uint> next)
    {
        uint total=checked((uint)choices.Sum(choice=>(long)weight(choice))),ticket=next(total);
        foreach(var choice in choices){uint value=weight(choice);if(ticket<value)return choice;ticket-=value;}
        throw new InvalidDataException("Oculus reward weight selection is incomplete");
    }
    private static void BindDefinitions(ImmutableDictionary<uint,LocalOculusRewardPrepared> prepared,ImmutableArray<LocalDungeonDefinition> definitions)
    {
        var before=prepared.Values.SelectMany(row=>row.Definitions).ToArray();
        if(before.Length!=definitions.Length||before.Any(def=>!definitions.Any(candidate=>candidate==def)))
            throw new InvalidDataException("Oculus reward preparation cannot replace its frozen mode definitions");
    }
    private static int[] Numbers(string text)=>LocalGameplayResourceText.Integers(text).ToArray();
    private static string Hash(IEnumerable<string> sources)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);Span<byte> size=stackalloc byte[4];
        foreach(string source in sources){byte[] bytes=Encoding.UTF8.GetBytes(source);BinaryPrimitives.WriteInt32LittleEndian(size,bytes.Length);hash.AppendData(size);hash.AppendData(bytes);}
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
