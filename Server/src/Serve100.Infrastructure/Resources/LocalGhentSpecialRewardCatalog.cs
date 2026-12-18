using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Ghent's daily special-card source is separate from ordinary monster
/// drops. Resource weights are relative weights; no guessed smart-drop denominator.</summary>
public sealed class LocalGhentSpecialRewardCatalog(PvfResourceProvider resources,LocalPvfItemTemplates items)
    : ILocalDungeonSpecialRewardCatalog
{
    private sealed record Choice(uint Id,uint Weight,uint Count);
    private sealed record Container(uint Id,bool Smart,ImmutableArray<ImmutableArray<Choice>> Groups);
    private sealed record Gear(string Path,LocalItemTemplate Template);
    private sealed record Preference(string Weapon,string Armor);
    private sealed record Snapshot(byte Limit,string Hash,ImmutableDictionary<byte,LocalDungeonDefinition> Definitions,
        ImmutableDictionary<byte,ImmutableArray<Choice>> Rows,ImmutableDictionary<uint,Container> Containers,
        ImmutableDictionary<uint,LocalItemTemplate> Templates,ImmutableArray<Gear> Smart,ImmutableArray<Gear> Common,
        ImmutableDictionary<(byte Job,byte Grow),Preference> Preferences);
    private ImmutableDictionary<uint,Snapshot> _snapshots=ImmutableDictionary<uint,Snapshot>.Empty;
    private Snapshot? _snapshot=>_snapshots.GetValueOrDefault(LocalDungeonSpecialRewardRules.Ghent);
    public ImmutableArray<LocalDungeonSpecialRewardLimit> DailyLimits=>_snapshots
        .Where(row=>LocalDungeonSpecialRewardRules.CounterDungeon(row.Key)==row.Key).OrderBy(row=>row.Key)
        .Select(row=>new LocalDungeonSpecialRewardLimit(row.Key,row.Value.Limit)).ToImmutableArray();
    public byte DailyLimit(uint dungeon)=>LocalDungeonSpecialRewardRules.Supported(dungeon)
        ?_snapshots.GetValueOrDefault(LocalDungeonSpecialRewardRules.CounterDungeon(dungeon))?.Limit??(byte)0:(byte)0;
    internal string HashFor(uint dungeon)=>_snapshots[dungeon].Hash;
    public byte GhentDailyLimit=>_snapshot?.Limit??0;
    public string Hash=>_snapshot?.Hash??throw new InvalidOperationException("Farming special rewards were not prepared");
    internal ImmutableArray<(uint Container,uint Weight)> Weights(byte difficulty,uint dungeon=LocalDungeonSpecialRewardRules.Ghent)
        =>_snapshots[dungeon].Rows[difficulty].Select(row=>(row.Id,row.Weight)).ToImmutableArray();
    internal ImmutableArray<uint> SmartPool(byte job,byte grow,uint dungeon=LocalDungeonSpecialRewardRules.Ghent)
        =>Pool(_snapshots[dungeon],job,grow).Select(row=>row.Template.TemplateId).ToImmutableArray();
    private static readonly string[] Jobs=["SWORDMAN","FIGHTER","GUNNER","MAGE","PRIEST","AT GUNNER","THIEF",
        "AT FIGHTER","AT MAGE","DEMONIC SWORDMAN","CREATOR MAGE","AT SWORDMAN","KNIGHT","DEMONIC LANCER","AT PRIEST","GUN BLADER","ARCHER"];

    public int Prepare(IEnumerable<LocalDungeonDefinition> definitions)
    {
        var all=definitions.ToImmutableArray();
        var snapshots=ImmutableDictionary.CreateBuilder<uint,Snapshot>();
        foreach(uint dungeon in new uint[]{100000002,100000176,100000177,100000178,100000179,100000180,100000181})
            if(PrepareDungeon(all,dungeon) is {} source)snapshots.Add(dungeon,source);
        var templates=snapshots.Values.SelectMany(source=>source.Templates.Values).DistinctBy(template=>template.TemplateId).ToArray();
        items.RegisterGiftTemplates(templates);_snapshots=snapshots.ToImmutable();return templates.Length;
    }
    private Snapshot? PrepareDungeon(ImmutableArray<LocalDungeonDefinition> definitions,uint dungeon)
    {
        var prepared=definitions.Where(row=>row.Id==dungeon).ToImmutableDictionary(row=>row.MazeIndex);
        if(prepared.IsEmpty)return null;
        uint counter=LocalDungeonSpecialRewardRules.CounterDungeon(dungeon);
        string? smartType=counter switch {100000002=>"PLACE_OF_GENT",100000177=>"LAND_OF_MEMORY",100000176=>"MINE_OF_ABYSS",_=>null};
        var sources=new List<string>{LocalDungeonSpecialRewardRules.PolicyFor(dungeon)};
        string Read(string path)
        {
            string text=resources.ReadText(path,1024*1024);
            sources.Add(path);sources.Add(resources.Probe(path).Sha256);sources.Add(text);return text;
        }
        string special=Read("etc/dungeonspecialreward.etc");
        // Validate and freeze the account/adventure sections as part of the
        // same PVF source preparation. Their award owners are separate from
        // this character daily-card catalog, so parsing them must not silently
        // turn them into ordinary per-character grants.
        bool isClient110=resources.BudgetPolicy.IsClient110;
        _=LocalDungeonSpecialRewardNativeSource.Parse(special,resources.Probe("etc/dungeonspecialreward.etc").Sha256,isClient110);
        string block=LocalGameplayResourceText.Blocks(special,"dungeon")
            .Single(row=>Regex.IsMatch(row,@"^\s*"+counter+@"\s"));
        int[] values=Numbers(block);
        int aliases=counter==LocalDungeonSpecialRewardRules.DarkTemple?2:0;
        if(values.Length<4+aliases||values[1]!=aliases||aliases==2&&(values[2]!=100000180||values[3]!=100000181)
            ||values[2+aliases] is <1 or >32||values[3+aliases]!=0)
            throw new InvalidDataException("Farming special reward aliases/limit/cycle are unsupported");
        byte limit=(byte)values[2+aliases];var rows=new Dictionary<byte,List<Choice>>();
        for(int at=4+aliases;at<values.Length;)
        {
            if(values.Length-at<6)throw new InvalidDataException("Farming special reward row is truncated");
            int id=values[at++],kind=values[at++],difficulty=values[at++],weight=values[at++],notice=values[at++],count=values[at++];
            if(id<=0||kind is <0 or >5||difficulty is <0 or >4||weight<=0||notice is <0 or >2||count!=1)
                throw new InvalidDataException("Farming special reward row changed its supported grammar");
            if(kind==1)
            {
                if(at==values.Length||values[at++]!=0)throw new InvalidDataException("Ghent party-kind row is unsupported");
            }
            // Privilege and weekly rows have different entitlement owners.
            if(kind!=0)continue;
            if(!prepared.Values.All(def=>def.SelectableDifficulties.Contains((byte)difficulty)))
                throw new InvalidDataException("Farming special reward difficulty is not admitted by its guide");
            if(!rows.TryGetValue((byte)difficulty,out var pool))rows[(byte)difficulty]=pool=[];
            pool.Add(new((uint)id,(uint)weight,1));
        }
        if(!prepared.Values.All(def=>def.SelectableDifficulties.All(rows.ContainsKey)))
            throw new InvalidDataException("Farming special rewards lack an admitted difficulty");
        var stackable=resources.ReadCommerceIndex("stackable");var equipment=resources.ReadCommerceIndex("equipment");
        var templates=new Dictionary<uint,LocalItemTemplate>();
        LocalItemTemplate Template(uint id,bool gear)
        {
            if(templates.TryGetValue(id,out var existing))return existing;
            string path=(gear?equipment:stackable).Entries[id];string text=Read(path);
            string random=LocalGameplayResourceText.Section(text,"random option").Trim();
            if(random.Length>0&&random!="0")throw new InvalidDataException("Farming special gear requires unimplemented random detail");
            LocalItemTemplate result;
            try { result=ParseTemplate(id,gear,text,resources.Probe(path).Sha256,
                gear?resources.ReadWeaponRequirementTokens(path):null); }
            catch(InvalidDataException error){throw new InvalidDataException($"Farming special reward template {id} ({path}) is unsupported",error);}
            if(result.ResourceExpiration is not null||result.RelativeLifetimeSeconds!=0||result.DailyDeletion
                ||result.WeeklyDeletionDay is not null||result.AccountCommonInventory||result.FateCollection)
                throw new InvalidDataException("Farming special reward requires an unimplemented item lifecycle");
            templates.Add(id,result);return result;
        }
        var containers=new Dictionary<uint,Container>();
        foreach(uint id in rows.Values.SelectMany(pool=>pool).Select(row=>row.Id).Distinct())
        {
            string text=Read(stackable.Entries[id]);string type=LocalGameplayResourceText.Section(text,"stackable type").Trim();
            bool smart=type=="`[smart drop]` 0";
            if(!smart&&type!="`[booster]` 0"||smart&&(smartType is null
                ||LocalGameplayResourceText.Section(text,"smart drop dungeon type").Trim()!="`"+smartType+"`"))
                throw new InvalidDataException("Farming special container has an unsupported source type");
            var groups=ImmutableArray.CreateBuilder<ImmutableArray<Choice>>();
            string body=LocalGameplayResourceText.Section(text,"booster info");
            foreach(string group in LocalGameplayResourceText.Blocks(body,"etc"))
            {
                int[] numbers=Numbers(group);
                if(numbers.Length<4||numbers[0]!=1||(numbers.Length-1)%3!=0||numbers.Length>769)
                    throw new InvalidDataException("Farming material booster requires one bounded draw per group");
                var choices=ImmutableArray.CreateBuilder<Choice>();
                for(int at=1;at<numbers.Length;at+=3)
                {
                    if(numbers[at]<=0||numbers[at+1]<=0||numbers[at+2] is <1 or >1000000)
                        throw new InvalidDataException("Farming material booster weight or quantity is invalid");
                    bool gear=equipment.Entries.ContainsKey((uint)numbers[at]);
                    if(gear&&(counter==LocalDungeonSpecialRewardRules.Ghent||numbers[at+2]!=1))
                        throw new InvalidDataException("Special equipment booster requires one supported farming item");
                    var template=Template((uint)numbers[at],gear);
                    choices.Add(new(template.TemplateId,(uint)numbers[at+1],(uint)numbers[at+2]));
                }
                groups.Add(choices.ToImmutable());
            }
            if(groups.Count is 0 or >15||!string.IsNullOrWhiteSpace(Regex.Replace(body,@"(?ms)^\[etc\].*?^\[/etc\]","") ))
                throw new InvalidDataException("Farming material booster has an unsupported group");
            containers.Add(id,new(id,smart,groups.ToImmutable()));
        }
        ImmutableArray<Gear> smartGear=[],common=[];
        var preferences=ImmutableDictionary.CreateBuilder<(byte,byte),Preference>();
        if(containers.Values.Any(container=>container.Smart))
        {
        string smartTable=Read("etc/smartdroptable.etc");
        string smartBlock=LocalGameplayResourceText.Blocks(smartTable,"table").Single(row=>
            LocalGameplayResourceText.Section(row,"dungeon type").Split('`').Contains(smartType));
        ImmutableArray<Gear> GearPool(string tag)
        {
            var ids=Numbers(LocalGameplayResourceText.Section(smartBlock,tag));
            if(ids.Length is 0 or >512||ids.Any(id=>id<=0)||ids.Distinct().Count()!=ids.Length)
                throw new InvalidDataException("Farming smart equipment pool is absent, repeated or too large");
            if(!isClient110)return ids.Select(id=>new Gear(equipment.Entries[id],Template((uint)id,true))).ToImmutableArray();
            var pool=ImmutableArray.CreateBuilder<Gear>(ids.Length);
            foreach(int id in ids)
            {
                if(!equipment.Entries.TryGetValue(id,out string? path))continue;
                try{pool.Add(new Gear(path,Template((uint)id,true)));}
                catch(Exception ex) when(ex is InvalidDataException or FileNotFoundException){continue;}
            }
            if(pool.Count==0)throw new InvalidDataException("Farming smart equipment pool is absent, repeated or too large");
            return pool.ToImmutable();
        }
        smartGear=GearPool("smart drop item");common=GearPool("drop item");
        if(smartGear.Concat(common).Any(row=>row.Template.Kind==LocalItemKind.Stackable))
            throw new InvalidDataException("Farming smart pool contains a non-equipment item");
        var grows=new Dictionary<byte,byte>();
        foreach(Match match in Regex.Matches(Read("etc/smartdropjob.etc"),
            @"(?m)^\[(?<job>[A-Z ]+)\]\s*\[(?<grow>[A-Z ]+)\]\s*\[ITEM\](?<body>[\s\S]*?)^\[/ITEM\]"))
        {
            int job=Array.IndexOf(Jobs,match.Groups["job"].Value);
            if(job<0)throw new InvalidDataException("Farming smart job tag is unknown");
            byte grow=checked((byte)(grows.GetValueOrDefault((byte)job)+1));grows[(byte)job]=grow;
            string body=match.Groups["body"].Value;
            string Field(string field)
            {
                var found=Regex.Match(body,@"(?m)^\["+field+@"\]\s*\[([A-Z ]+)\]");
                return found.Success?found.Groups[1].Value:throw new InvalidDataException("Farming smart preference is incomplete");
            }
            preferences.Add(((byte)job,grow),new(Field("WEAPON"),Field("ARMOR")));
        }
        if(preferences.Count==0)throw new InvalidDataException("Farming smart job preference table is absent");
        }
        foreach(var definition in prepared.Values.OrderBy(row=>row.MazeIndex))sources.Add(definition.ResourceHash);
        using var sourceHash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> sourceLength=stackalloc byte[4];
        foreach(string source in sources)
        {
            byte[] bytes=Encoding.UTF8.GetBytes(source);
            BinaryPrimitives.WriteInt32LittleEndian(sourceLength,bytes.Length);sourceHash.AppendData(sourceLength);sourceHash.AppendData(bytes);
        }
        string hash=Convert.ToHexString(sourceHash.GetHashAndReset());
        var snapshot=new Snapshot(limit,hash,prepared,rows.ToImmutableDictionary(row=>row.Key,row=>row.Value.ToImmutableArray()),
            containers.ToImmutableDictionary(),templates.ToImmutableDictionary(),smartGear,common,preferences.ToImmutable());
        foreach(var profile in snapshot.Preferences)
            if(!(isClient110&&profile.Key.Job>=16)&&Pool(snapshot,profile.Key.Job,profile.Key.Grow).Length==common.Length)
                throw new InvalidDataException("Farming smart job preference has no matching weapon or armor");
        return snapshot;
    }

    public LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,DateTimeOffset now)
    {
        if(run.Definition is not {} current||!LocalDungeonSpecialRewardRules.Supported(current.Id))return null;
        uint dungeon=current.Id;
        var source=_snapshots.GetValueOrDefault(dungeon)??throw new InvalidOperationException("Dungeon special rewards were not prepared");
        LocalDungeonSpecialRewardPlan Bind(LocalDungeonSpecialRewardPlan plan)=>plan with
            {DungeonId=dungeon==LocalDungeonSpecialRewardRules.Ghent?0:dungeon};
        if(!run.Current(account)||!assets.Current(account)||run.Phase!=LocalDungeonPhase.Ready||!run.DungeonCleared
            ||account.Selected is not {Gameplay.Initialized:true} character||character.Level<run.Definition.MinimumLevel
            ||!source.Definitions.TryGetValue(run.Definition.MazeIndex,out var definition)||!definition.MatchesPreparedVariant(run.Definition))
            throw new InvalidDataException("Farming special card requires its current cleared frozen run");
        long day=LocalProgressionRules.DayKey(now);byte used=LocalDungeonSpecialRewardRules.Used(assets,day,dungeon);
        byte limit=LocalDungeonSpecialRewardCredits.Limit(assets,day,source.Limit,dungeon);
        if(used>=limit)return Bind(new(LocalDungeonSpecialRewardRules.PolicyFor(dungeon),source.Hash,day,limit,0,0,[]));
        var random=new Draw(run,source.Hash,character.Job,character.Gameplay.Progression.GrowType,day);
        Choice containerChoice=Select(source.Rows[run.Definition.Difficulty],random);
        Container container=source.Containers[containerChoice.Id];var rewards=ImmutableArray.CreateBuilder<LocalDungeonSpecialItemReward>();
        foreach(var group in container.Groups)
        {
            Choice choice=Select(group,random);Add(source.Templates[choice.Id],choice.Count);
        }
        if(container.Smart)
        {
            var pool=Pool(source,character.Job,(byte)(character.Gameplay.Progression.GrowType&15));
            if(pool.IsEmpty)throw new InvalidDataException("Farming smart card lacks a prepared job pool");
            Add(pool[(int)random.Next((uint)pool.Length)].Template,1);
        }
        var plan=Bind(new LocalDungeonSpecialRewardPlan(LocalDungeonSpecialRewardRules.PolicyFor(dungeon),source.Hash,day,limit,
            checked((byte)(used+1)),container.Id,rewards.ToImmutable()));LocalDungeonSpecialRewardRules.Validate(plan);return plan;
        void Add(LocalItemTemplate template,uint count)
        {
            var grant=LocalGiftBoxRules.Grant(template,count,now,template.Kind==LocalItemKind.Stackable?null:1+random.Next(999999998));
            rewards.Add(new(template,count,grant.Attributes,grant.Raw119,grant.Detail.IsDefault?[]:grant.Detail));
        }
    }

    private static ImmutableArray<Gear> Pool(Snapshot source,byte job,byte grow)
    {
        source.Preferences.TryGetValue((job,grow),out var preference);
        string Family(string tag,bool weapon)
        {
            string value=tag.Replace(" ","").ToLowerInvariant();
            return (weapon,value) switch
            {(true,"shortsword")=>"ssword",(true,"lightsword")=>"beamsword",(true,"handcannon")=>"hcannon",
             (true,"blade")=>"katana",(true,"blunt")=>"club",(true,"heavysword")=>"hsword",
             (true,"boxingglove")=>"boxglove",(true,"battleaxe")=>"axe",(true,"longbow")=>"lbow",
             (true,"shortbow")=>"sbow",(true,"lyrebow")=>"sbow",(true,"lyre")=>"sbow",
             (false,"light")=>"larmor",(false,"heavy")=>"harmor",_=>value};
        }
        static bool MatchesJob(Gear row,byte job)
            =>job<16
                ?(row.Template.UsableJobs&(1<<job))!=0
                :row.Template.UsableJobs==ushort.MaxValue
                    &&(row.Template.Kind!=LocalItemKind.Weapon
                        ||row.Path.Contains("/character/archer/",StringComparison.OrdinalIgnoreCase));
        return source.Smart.Where(row=>MatchesJob(row,job)&&(preference is null
            ||row.Template.Kind==LocalItemKind.Weapon&&row.Path.Contains("/weapon/"+Family(preference.Weapon,true)+"/",StringComparison.OrdinalIgnoreCase)
            ||row.Template.Kind==LocalItemKind.Equipment&&row.Path.Contains("/"+Family(preference.Armor,false)+"/",StringComparison.OrdinalIgnoreCase)))
            .Concat(source.Common).DistinctBy(row=>row.Template.TemplateId).OrderBy(row=>row.Template.TemplateId).ToImmutableArray();
    }
    internal static LocalItemTemplate ParseTemplate(uint id,bool equipment,string text,string hash,IReadOnlyList<LocalItemRequirementToken>? tokens)
        =>LocalPvfGiftItemTemplates.Parse(id,equipment,text,hash,tokens);
    private static int[] Numbers(string text)
    {
        var tokens=text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Any(token=>!int.TryParse(token,out _)))throw new InvalidDataException("Farming reward source requires complete integer rows");
        return tokens.Select(int.Parse).ToArray();
    }
    private static Choice Select(ImmutableArray<Choice> pool,Draw random)
    {
        uint total=checked((uint)pool.Sum(row=>(long)row.Weight));uint choice=random.Next(total);
        foreach(var row in pool){if(choice<row.Weight)return row;choice-=row.Weight;}
        throw new InvalidDataException("Farming reward weight selection is incomplete");
    }
    private sealed class Draw
    {
        private readonly byte[] _seed;private uint _counter;
        public Draw(LocalDungeonState run,string hash,byte job,byte grow,long day)
            =>_seed=SHA256.HashData(Encoding.UTF8.GetBytes($"{run.RunId:N}\n{run.Seed}\n{hash}\n{job}\n{grow}\n{day}"));
        public uint Next(uint upper)
        {
            if(upper==0)throw new InvalidDataException("Farming reward sample range is empty");
            uint threshold=unchecked(0U-upper)%upper;Span<byte> input=stackalloc byte[36];_seed.CopyTo(input);
            for(int attempt=0;attempt<16;attempt++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(input[32..],_counter++);uint sample=BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(input));
                if(sample>=threshold)return sample%upper;
            }
            throw new InvalidDataException("Farming reward rejection sampling did not complete");
        }
    }
}
