using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Reads the PVF completion-item source instead of inventing another dungeon
/// reward table. The dungeon's [difficulty dropitem list] selects the item
/// identities for the active map and difficulty; etc/secretshop.etc supplies
/// native weighted pools. The [dungeon] / [dungeon item difficulty] pools are
/// the final-Boss ground source, while [dungeon cash item] is the clear-result
/// source. The pool header selects the number of weighted draws, and each
/// six-field row stores quantity before weight. The final Boss owner draws from
/// the filtered PVF pool without replacement; unsupported rows retain their
/// weight and produce no object when selected. An exact
/// <c>itemdropinfo_clearreward.etc</c> <c>[dungeon_index specific reward rate]</c>
/// row is a native completion override for that dungeon index; it is selected
/// once with its source weights and does not merge with the generic cash pool.
/// Existing ordinary, card,
/// awakening and Oculus reward owners remain intact.
/// </summary>
public sealed class LocalDungeonPvFRewardCatalog : ILocalDungeonCompletionRewardCatalog
{
    public const string Policy="LocalDungeonPvFCompletion/v9;difficulty-allow-list;secretshop-dungeon-npc;clearreward-dungeon-index-override;ground-and-clear-pools;difficulty-subpools;native-six-field-pool;weighted-without-replacement;final-boss-only";
    private const string ResourcePath="etc/secretshop.etc";
    private const int Budget=1024*1024;
    private readonly record struct RewardKey(uint Dungeon,byte Maze,byte Difficulty,ushort ChallengeStage);
    internal sealed record Row(uint Item,uint Price,uint Quantity,uint Weight);
    internal sealed record NativePool(byte SelectionCount,ImmutableArray<Row> Rows);
    internal sealed record NativeNpcChoice(uint Dungeon,uint Npc,ImmutableArray<uint> Weights);
    internal sealed record NativeDifficultyPool(uint Npc,uint Dungeon,byte Difficulty,byte SelectionCount,byte Variant,ImmutableArray<Row> Rows);
    internal sealed record NativeSecretShopSnapshot(string Hash,ImmutableArray<NativeNpcChoice> NpcChoices,
        ImmutableDictionary<(uint Npc,uint Dungeon),NativePool> DungeonItems,
        ImmutableDictionary<(uint Npc,uint Dungeon),NativePool> CashItems,
        ImmutableArray<NativeDifficultyPool> DifficultyItems);
    private sealed record Candidate(Row Row,LocalItemTemplate? Template);
    private sealed record PreparedPool(byte SelectionCount,ImmutableArray<Candidate> Candidates,uint TotalWeight);
    private sealed record IndexedPreparedPool(ImmutableArray<Candidate> Candidates,uint TotalWeight);
    private sealed record PreparedNpcBranch(uint Npc,uint Weight,PreparedPool? Pool,PreparedPool? CompletionPool);
    private sealed record PreparedGroup(ImmutableArray<PreparedNpcBranch> Branches);
    private readonly ImmutableDictionary<RewardKey,PreparedGroup> _groups;
    private readonly ImmutableDictionary<(uint Dungeon,byte Maze),LocalDungeonDefinition> _definitions;
    private readonly ImmutableDictionary<(uint Dungeon,byte Maze),IndexedPreparedPool> _indexedClearRewards;

    public string Hash {get;}
    public int DungeonCount=>_groups.Count;
    public int GroupCount=>_groups.Values.Sum(group=>group.Branches.Sum(branch=>branch.Pool?.Candidates.Length??0));
    public int CompletionDungeonCount=>_groups.Values.Count(group=>group.Branches.Any(branch=>branch.CompletionPool?.Candidates.Any(IsCompletionCandidate)==true));
    public int CompletionGroupCount=>_groups.Values.Sum(group=>group.Branches.Sum(branch=>branch.CompletionPool?.Candidates.Count(IsCompletionCandidate)??0));
    public int IndexedClearRewardDungeonCount=>_indexedClearRewards.Count;

    private static bool IsCompletionCandidate(Candidate candidate)
        =>candidate.Template is {} template
            &&LocalItemRules.ValidTemplate(template)
            &&candidate.Row.Quantity>0&&candidate.Row.Quantity<=template.StackLimit;

    private LocalDungeonPvFRewardCatalog(string hash,
        ImmutableDictionary<RewardKey,PreparedGroup> groups,
        ImmutableDictionary<(uint Dungeon,byte Maze),LocalDungeonDefinition> definitions,
        ImmutableDictionary<(uint Dungeon,byte Maze),IndexedPreparedPool> indexedClearRewards)
    {_groups=groups;_definitions=definitions;_indexedClearRewards=indexedClearRewards;Hash=hash;}

    public static LocalDungeonPvFRewardCatalog Prepare(PvfResourceProvider resources,
        LocalPvfItemTemplates items,IEnumerable<LocalDungeonDefinition> definitions)
    {
        var prepared=definitions.Where(definition=>definition.UsesOrdinaryRewards&&!definition.DisableDrops
                &&!LocalOculusRewardRules.Supported(definition.Id)
                &&definition.DifficultyDropItems.Length==5
                &&definition.Difficulty<5)
            .GroupBy(definition=>(definition.Id,definition.MazeIndex))
            .Select(group=>group.First()).ToArray();
        string source=resources.ReadText(ResourcePath,Budget);
        string sourceHash=resources.Probe(ResourcePath).Sha256;
        var native=ParseNative(source,prepared.Select(definition=>definition.Id).ToHashSet());
        LocalDungeonClearRewardSource? clearRewards=null;
        try{clearRewards=LocalDungeonClearRewardSource.Prepare(resources);}
        catch(FileNotFoundException)
        {
            // Synthetic PVF fixtures can predate the separate clear-reward
            // source. The secret-shop completion path remains valid there.
        }
        var needed=new HashSet<uint>();
        var selected=new Dictionary<RewardKey,ImmutableArray<(NativeNpcChoice Choice,NativePool? Pool,NativePool? CompletionPool,int Slot)>>();
        foreach(var definition in prepared)
        {
            // The catalog holds the base PVF row. GetForCharacter later
            // materializes an ordinary difficulty or a challenge stage. Build
            // one frozen entry for each native variant now, so two enabled
            // [difficulty dropitem list] rows can never be merged into one
            // broader pool.
            foreach(var variant in Variants(definition))
            {
                var allow=AllowList(definition,variant);
                if(allow.IsEmpty)continue;
                int slot=DifficultySlot(definition,variant);
                var choices=native.NpcChoices.Where(choice=>choice.Dungeon==definition.Id).ToImmutableArray();
                if(choices.IsEmpty||slot>=5)continue;
                var branches=ImmutableArray.CreateBuilder<(NativeNpcChoice Choice,NativePool? Pool,NativePool? CompletionPool,int Slot)>();
                foreach(var choice in choices)
                {
                    NativePool? pool=PoolFor(native,definition.Id,variant,slot,choice.Npc,false);
                    NativePool? completion=PoolFor(native,definition.Id,variant,slot,choice.Npc,true);
                    pool=Filter(pool,allow,needed);
                    completion=Filter(completion,allow,needed);
                    branches.Add((choice,pool,completion,slot));
                }
                if(branches.Any(branch=>branch.Choice.Weights[slot]>0))selected[Key(variant)]=branches.ToImmutable();
            }
        }
        // A dungeon-index specific clear row is an exact native override. Only
        // variant 0 is eligible here: the current 100 PVF uses that variant
        // for ordinary settlement, while non-zero variants lack a proven
        // selector in the game protocol and remain audit-only.
        var indexedRows=clearRewards?.Native.DungeonIndexRewardRates
            .Where(row=>row.Variant==0&&prepared.Any(definition=>definition.Id==row.DungeonIndex))
            .GroupBy(row=>row.DungeonIndex)
            .ToImmutableDictionary(group=>group.Key,group=>group.SelectMany(row=>row.Items).ToImmutableArray())
            ??ImmutableDictionary<uint,ImmutableArray<LocalDungeonClearRewardSource.RewardItem>>.Empty;
        foreach(var row in indexedRows.Values.SelectMany(rows=>rows))needed.Add(row.Item);
        items.Prepare(needed);
        var groups=ImmutableDictionary.CreateBuilder<RewardKey,PreparedGroup>();
        foreach(var pair in selected)
        {
            var branches=ImmutableArray.CreateBuilder<PreparedNpcBranch>();
            foreach(var (choice,pool,completion,slot) in pair.Value)
            {
                PreparedPool? preparedPool=null;
                if(pool is not null)
                {
                    var candidates=pool.Rows.Select(row=>new Candidate(row,items.Get(row.Item))).ToImmutableArray();
                    ulong total=0;foreach(var candidate in candidates)total=checked(total+candidate.Row.Weight);
                    if(!candidates.IsEmpty&&total>0&&total<=int.MaxValue)
                        preparedPool=new(pool.SelectionCount,candidates,checked((uint)total));
                }
                PreparedPool? preparedCompletion=null;
                if(completion is not null)
                {
                    var candidates=completion.Rows.Select(row=>new Candidate(row,items.Get(row.Item))).ToImmutableArray();
                    ulong total=0;foreach(var candidate in candidates)total=checked(total+candidate.Row.Weight);
                    if(!candidates.IsEmpty&&total>0&&total<=int.MaxValue)
                        preparedCompletion=new(completion.SelectionCount,candidates,checked((uint)total));
                }
                branches.Add(new(choice.Npc,choice.Weights[slot],preparedPool,preparedCompletion));
            }
            if(branches.Any(branch=>branch.Weight>0))groups[pair.Key]=new(branches.ToImmutable());
        }
        var indexed=ImmutableDictionary.CreateBuilder<(uint Dungeon,byte Maze),IndexedPreparedPool>();
        foreach(var definition in prepared)
        {
            if(!indexedRows.TryGetValue(definition.Id,out var rows)||rows.IsEmpty)continue;
            var candidates=rows.Select(row=>new Candidate(new Row(row.Item,0,row.Quantity,row.Weight),items.Get(row.Item))).ToImmutableArray();
            ulong total=0;foreach(var candidate in candidates)total=checked(total+candidate.Row.Weight);
            if(!candidates.IsEmpty&&total>0&&total<=int.MaxValue)
                indexed[(definition.Id,definition.MazeIndex)]=new(candidates,checked((uint)total));
        }
        var frozen=prepared.Where(definition=>groups.Keys.Any(key=>key.Dungeon==definition.Id&&key.Maze==definition.MazeIndex)
                ||indexed.ContainsKey((definition.Id,definition.MazeIndex)))
            .ToImmutableDictionary(definition=>(definition.Id,definition.MazeIndex));
        var identity=new StringBuilder().Append(Policy).Append('\n').Append(ResourcePath).Append('|')
            .Append(sourceHash.ToUpperInvariant()).Append('\n');
        identity.Append("clearreward=").Append(clearRewards?.Hash??"missing").Append('\n');
        foreach(var pair in indexed.OrderBy(pair=>pair.Key.Dungeon).ThenBy(pair=>pair.Key.Maze))
        {
            identity.Append("indexed|").Append(pair.Key.Dungeon.ToString(CultureInfo.InvariantCulture)).Append('|').Append(pair.Key.Maze).Append('|');
            foreach(var candidate in pair.Value.Candidates)
                identity.Append(candidate.Row.Item).Append(',').Append(candidate.Row.Quantity).Append(',').Append(candidate.Row.Weight).Append(';');
            identity.Append('\n');
        }
        foreach(var pair in groups.OrderBy(pair=>pair.Key.Dungeon).ThenBy(pair=>pair.Key.Maze)
            .ThenBy(pair=>pair.Key.Difficulty).ThenBy(pair=>pair.Key.ChallengeStage))
        {
            identity.Append(pair.Key.Dungeon.ToString(CultureInfo.InvariantCulture)).Append('|').Append(pair.Key.Maze)
                .Append('|').Append(pair.Key.Difficulty).Append('|').Append(pair.Key.ChallengeStage).Append('\n');
            foreach(var branch in pair.Value.Branches)
            {
                identity.Append("npc=").Append(branch.Npc).Append("@").Append(branch.Weight).Append('|');
                AppendPool(identity,"ground",branch.Pool);
                AppendPool(identity,"completion",branch.CompletionPool);
            }
            identity.Append('\n');
        }
        // Freeze the complete PVF-selected source rows as well. Unsupported
        // equipment/package instances are not emitted by this stackable ground
        // owner, but a later resource change must still invalidate its rule
        // identity instead of silently reusing an old snapshot.
        foreach(var pair in selected.OrderBy(pair=>pair.Key.Dungeon).ThenBy(pair=>pair.Key.Maze)
            .ThenBy(pair=>pair.Key.Difficulty).ThenBy(pair=>pair.Key.ChallengeStage))
        {
            identity.Append("source|").Append(pair.Key.Dungeon.ToString(CultureInfo.InvariantCulture)).Append('|').Append(pair.Key.Maze)
                .Append('|').Append(pair.Key.Difficulty).Append('|').Append(pair.Key.ChallengeStage).Append('|');
            foreach(var (choice,pool,completion,slot) in pair.Value)
            {
                identity.Append("npc=").Append(choice.Npc).Append("@").Append(slot).Append('|').Append(string.Join(',',choice.Weights)).Append('|');
                AppendSource(identity,"ground",pool);
                AppendSource(identity,"completion",completion);
            }
            identity.Append('\n');
        }
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToString()))),groups.ToImmutable(),frozen,indexed.ToImmutable());

        static NativePool? Filter(NativePool? pool,ImmutableHashSet<uint> allow,HashSet<uint> needed)
        {
            if(pool is null)return null;
            var filtered=pool.Rows.Where(row=>allow.Contains(row.Item)&&row.Weight>0&&row.Quantity>0).ToImmutableArray();
            if(filtered.IsEmpty)return null;
            foreach(var row in filtered)needed.Add(row.Item);
            return pool with {Rows=filtered};
        }
        static void AppendPool(StringBuilder identity,string name,PreparedPool? pool)
        {
            identity.Append(name).Append('=');
            if(pool is null){identity.Append("none\n");return;}
            identity.Append("draws=").Append(pool.SelectionCount).Append('|');
            foreach(var candidate in pool.Candidates)
                identity.Append(candidate.Row.Item).Append(',').Append(candidate.Row.Price).Append(',').Append(candidate.Row.Quantity).Append(',').Append(candidate.Row.Weight).Append(';');
            identity.Append('\n');
        }
        static void AppendSource(StringBuilder identity,string name,NativePool? pool)
        {
            identity.Append(name).Append('=');
            if(pool is null){identity.Append("none\n");return;}
            identity.Append("draws=").Append(pool.SelectionCount).Append('|');
            foreach(var row in pool.Rows)identity.Append(row.Item).Append(',').Append(row.Price).Append(',').Append(row.Quantity).Append(',').Append(row.Weight).Append(';');
            identity.Append('\n');
        }
    }

    private static RewardKey Key(LocalDungeonDefinition definition)
        =>new(definition.Id,definition.MazeIndex,definition.Difficulty,definition.ChallengeStage);

    private static IEnumerable<LocalDungeonDefinition> Variants(LocalDungeonDefinition definition)
    {
        if(!definition.ChallengeStages.IsEmpty)
        {
            var slots=definition.DifficultyDropItems.Select((items,index)=>(items,index))
                .Where(row=>!row.items.IsEmpty).Select(row=>row.index).ToArray();
            if(slots.Length!=definition.ChallengeStages.Length)yield break;
            for(int index=0;index<slots.Length;index++)
                yield return definition with {Difficulty=4,ChallengeStage=definition.ChallengeStages[index]};
            yield break;
        }
        var difficulties=definition.SelectableDifficulties.IsEmpty
            ?ImmutableArray.Create(definition.Difficulty):definition.SelectableDifficulties;
        foreach(byte difficulty in difficulties.Distinct().Order())
            if(difficulty<5)yield return definition with {Difficulty=difficulty,ChallengeStage=0};
    }

    private static ImmutableHashSet<uint> AllowList(LocalDungeonDefinition prepared,LocalDungeonDefinition variant)
    {
        int slot;
        if(prepared.ChallengeStages.IsEmpty)slot=variant.Difficulty;
        else
        {
            var enabled=prepared.DifficultyDropItems.Select((items,index)=>(items,index))
                .Where(row=>!row.items.IsEmpty).Select(row=>row.index).ToArray();
            int stage=Array.IndexOf(prepared.ChallengeStages.ToArray(),variant.ChallengeStage);
            if(stage<0||stage>=enabled.Length)return ImmutableHashSet<uint>.Empty;
            slot=enabled[stage];
        }
        return slot<0||slot>=prepared.DifficultyDropItems.Length
            ?ImmutableHashSet<uint>.Empty:prepared.DifficultyDropItems[slot].ToImmutableHashSet();
    }

    private static int DifficultySlot(LocalDungeonDefinition prepared,LocalDungeonDefinition variant)
    {
        if(prepared.ChallengeStages.IsEmpty)return Math.Clamp((int)variant.Difficulty,0,4);
        var enabled=prepared.DifficultyDropItems.Select((items,index)=>(items,index))
            .Where(row=>!row.items.IsEmpty).Select(row=>row.index).ToArray();
        int stage=Array.IndexOf(prepared.ChallengeStages.ToArray(),variant.ChallengeStage);
        return stage<0||stage>=enabled.Length?5:enabled[stage];
    }

    private static NativePool? PoolFor(NativeSecretShopSnapshot native,uint dungeon,
        LocalDungeonDefinition variant,int difficultySlot,uint npc,bool completion)
    {
        NativePool? pool=null;
        // [dungeon item difficulty] is the native override for the challenge
        // reward branch. Its difficulty field is one-based while the dungeon
        // definition's enabled PVF slot is zero-based. Some 100 PVFs contain a
        // single override shared by both challenge stages, so a unique row is
        // retained when no exact one-based slot exists.
        if(!completion&&!variant.ChallengeStages.IsEmpty)
        {
            var rows=native.DifficultyItems.Where(row=>row.Dungeon==dungeon&&row.Npc==npc).ToArray();
            if(rows.Length!=0)
            {
                var exact=rows.Where(row=>row.Difficulty==difficultySlot+1
                    ||row.Variant==variant.ChallengeStage).ToArray();
                var chosen=exact.Length!=0?exact:rows.Length==1?rows:[];
                if(chosen.Length!=0)
                {
                    byte draws=chosen[0].SelectionCount;
                    if(chosen.Any(row=>row.SelectionCount!=draws))
                        throw new InvalidDataException("PVF dungeon difficulty pools disagree on draw count");
                    pool=new(draws,chosen.SelectMany(row=>row.Rows).ToImmutableArray());
                }
            }
        }
        if(pool is null)
        {
            if(completion)
                native.CashItems.TryGetValue((npc,dungeon),out pool);
            else if(native.DungeonItems.TryGetValue((npc,dungeon),out var ground))
                pool=ground;
            else if(!variant.ChallengeStages.IsEmpty)
                // A few challenge NPC branches have no dedicated [dungeon]
                // row and rely on the PVF cash pool as their fallback. Keep
                // that native fallback only for the ground branch; ordinary
                // maps never merge their clear pool into a ground pool.
                native.CashItems.TryGetValue((npc,dungeon),out pool);
        }
        return pool;
    }

    private static PreparedPool? SelectPool(PreparedGroup group,Func<uint,uint> next,bool completion)
    {
        ulong total=0;foreach(var branch in group.Branches)total=checked(total+branch.Weight);
        if(total==0||total>uint.MaxValue)return null;
        uint draw=next(checked((uint)total));
        foreach(var branch in group.Branches)
        {
            if(draw<branch.Weight)return completion?branch.CompletionPool:branch.Pool;
            draw-=branch.Weight;
        }
        throw new InvalidDataException("PVF dungeon NPC weights are inconsistent");
    }

    internal static Dictionary<(uint Dungeon,byte SelectionCount),NativePool> Parse(string source)
    {
        if(source.Length>Budget)throw new InvalidDataException("PVF dungeon completion source exceeds the preparation budget");
        var result=new Dictionary<(uint Dungeon,byte SelectionCount),NativePool>();
        foreach(string block in LocalGameplayResourceText.Blocks(source,"dungeon cash item"))
        {
            var values=LocalGameplayResourceText.Integers(block);
            if(values.Length<2||values.Length>4096||(values.Length-2)%6!=0)
                throw new InvalidDataException("PVF dungeon completion row has an invalid shape");
            uint dungeon=checked((uint)values[0]);
            byte selectionCount=values[1] is >=0 and <=255
                ?(byte)values[1]
                :throw new InvalidDataException("PVF dungeon completion selection count is invalid");
            if(dungeon==0||selectionCount==0)
                throw new InvalidDataException("PVF dungeon completion identity is invalid");
            var rows=ImmutableArray.CreateBuilder<Row>();
            for(int at=2;at<values.Length;at+=6)
            {
                int item=values[at],price=values[at+2],quantity=values[at+4],weight=values[at+5];
                if(item<=0||price<0||quantity<=0||weight<=0)
                    throw new InvalidDataException("PVF dungeon completion row contains an invalid value");
                rows.Add(new((uint)item,checked((uint)price),checked((uint)quantity),checked((uint)weight)));
            }
            var key=(dungeon,selectionCount);
            // Preserve repeated native rows. An exact duplicate is an
            // additional weighted entry, not a reason to collapse probability.
            result[key]=result.TryGetValue(key,out var existing)
                ?existing with {Rows=existing.Rows.AddRange(rows)}
                :new(selectionCount,rows.ToImmutable());
        }
        return result;
    }

    /// <summary>
    /// Read the complete native selection graph for offline verification. The
    /// first stage is <c>[dungeon npc]</c>: each dungeon row has five weights
    /// whose columns are the PVF difficulty indices and whose column total is
    /// 10000. The selected NPC then owns its dungeon, cash, or difficulty pool.
    /// The same snapshot is used by preparation and retained by the resource
    /// tests so the server cannot silently fall back to a merged cash pool.
    /// </summary>
    internal static NativeSecretShopSnapshot ParseNative(string source,IReadOnlySet<uint>? requiredDungeons=null)
    {
        if(source.Length>Budget)throw new InvalidDataException("PVF secret-shop source exceeds the preparation budget");
        var npcSection=LocalGameplayResourceText.Section(source,"dungeon npc");
        var numbers=LocalGameplayResourceText.Integers(npcSection).ToArray();
        if(numbers.Length<1||numbers[0]<0)throw new InvalidDataException("PVF dungeon NPC table is truncated");
        var choices=ImmutableArray.CreateBuilder<NativeNpcChoice>();
        // The current 100 PVF keeps a short legacy/default prefix before the
        // dungeon rows. Do not infer its width from the first NPC: scan only
        // complete seven-field rows and accept the dungeon identities required
        // by the prepared catalog. This also accepts older PVFs whose prefix
        // is absent and preserves the native repeated rows.
        for(int at=1;at+6<numbers.Length;at++)
        {
            if(numbers[at]<=0||numbers[at+1]<=0||numbers[(at+2)..(at+7)].Any(value=>value<0||value>10_000))continue;
            uint dungeon=checked((uint)numbers[at]);
            if(requiredDungeons is not null&&!requiredDungeons.Contains(dungeon))continue;
            if(requiredDungeons is null&&dungeon<100_000_000)continue;
            uint npc=checked((uint)numbers[at+1]);
            var weights=numbers[(at+2)..(at+7)].Select(value=>checked((uint)value)).ToImmutableArray();
            choices.Add(new(dungeon,npc,weights));
            at+=6;
        }
        if(choices.Count==0&&requiredDungeons is not null&&requiredDungeons.Count!=0)
            throw new InvalidDataException("PVF dungeon NPC table has no prepared dungeon rows");
        var item=ImmutableDictionary.CreateBuilder<(uint,uint),NativePool>();
        var cash=ImmutableDictionary.CreateBuilder<(uint,uint),NativePool>();
        var difficulties=ImmutableArray.CreateBuilder<NativeDifficultyPool>();
        foreach(string raw in LocalGameplayResourceText.Blocks(source,"npc"))
        {
            int firstTag=Regex.Match(raw,@"(?m)^\s*\[/?[^\]\r\n]+\]").Index;
            string headerText=firstTag==0?"":raw[..firstTag];
            var header=LocalGameplayResourceText.Integers(headerText);if(header.Length!=1||header[0]<=0)throw new InvalidDataException("PVF secret-shop NPC header is invalid");
            uint npc=checked((uint)header[0]);
            foreach(string block in ItemBlocks(raw))
            {
                var values=LocalGameplayResourceText.Integers(block).ToArray();
                if(values.Length<2||(values.Length-2)%6!=0)throw new InvalidDataException("PVF dungeon item row is malformed");
                uint dungeon=checked((uint)values[0]);byte draws=CheckedByte(values[1],"dungeon item draw count");
                var rows=Rows(values,2);item[(npc,dungeon)]=Merge(item.TryGetValue((npc,dungeon),out var old)?old:null,new(draws,rows));
            }
            foreach(string block in LocalGameplayResourceText.Blocks(raw,"dungeon cash item"))
            {
                var values=LocalGameplayResourceText.Integers(block).ToArray();
                if(values.Length<2||(values.Length-2)%6!=0)throw new InvalidDataException("PVF dungeon cash row is malformed");
                uint dungeon=checked((uint)values[0]);byte draws=CheckedByte(values[1],"dungeon cash draw count");
                var rows=Rows(values,2);cash[(npc,dungeon)]=Merge(cash.TryGetValue((npc,dungeon),out var old)?old:null,new(draws,rows));
            }
            foreach(string block in LocalGameplayResourceText.Blocks(raw,"dungeon item difficulty"))
            {
                var values=LocalGameplayResourceText.Integers(block).ToArray();
                if(values.Length<4||(values.Length-4)%6!=0)throw new InvalidDataException("PVF dungeon difficulty row is malformed");
                difficulties.Add(new(npc,checked((uint)values[0]),CheckedByte(values[1],"dungeon difficulty"),
                    CheckedByte(values[2],"dungeon difficulty draw count"),CheckedByte(values[3],"dungeon difficulty variant"),Rows(values,4)));
            }
        }
        foreach(var group in choices.GroupBy(row=>row.Dungeon))
            for(int index=0;index<5;index++)
                if(group.Sum(row=>(long)row.Weights[index])!=10_000)
                    throw new InvalidDataException("PVF dungeon NPC weights do not use the native 10000 column total");
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
        return new(hash,choices.ToImmutable(),item.ToImmutable(),cash.ToImmutable(),difficulties.ToImmutable());

        static byte CheckedByte(int value,string name)=>value is >=0 and <=255?(byte)value:throw new InvalidDataException("PVF "+name+" is outside one-byte range");
        static ImmutableArray<Row> Rows(int[] values,int start)
        {
            var rows=ImmutableArray.CreateBuilder<Row>();
            for(int index=start;index<values.Length;index+=6)
            {
                int item=values[index],price=values[index+2],quantity=values[index+4],weight=values[index+5];
                if(item<=0||price<0||quantity<=0||weight<=0)throw new InvalidDataException("PVF secret-shop row has an invalid value");
                rows.Add(new(checked((uint)item),checked((uint)price),checked((uint)quantity),checked((uint)weight)));
            }
            return rows.ToImmutable();
        }
        static NativePool Merge(NativePool? old,NativePool current)
            =>old is null?current:old.SelectionCount!=current.SelectionCount
                ?throw new InvalidDataException("PVF secret-shop duplicate pool changes its draw count")
                :old with {Rows=old.Rows.AddRange(current.Rows)};
        static IEnumerable<string> ItemBlocks(string text)
        {
            // Older synthetic PVF fixtures used [/dungeon item], while the
            // 100 resource uses the native [/dungeon] close tag. Both carry
            // the same six-field item pool and must remain readable.
            foreach(Match match in Regex.Matches(text,@"(?ims)^\[dungeon\]\s*(.*?)^\[/dungeon(?: item)?\]",RegexOptions.CultureInvariant))
                yield return match.Groups[1].Value;
        }
    }

    /// <summary>
    /// Free-card settlement owns the supported rows from the same PVF cash
    /// pool as the final Boss. The pool header is the native draw
    /// count and each selected row keeps its PVF quantity; the server does not
    /// invent a 23..28 range or a second probability denominator. A stable
    /// draw makes the result replayable before the free-card claim commits the
    /// grant. Unsupported templates retain their native weight but are not
    /// emitted by this settlement owner.
    /// </summary>
    public LocalDungeonCompletionRewardPlan? Plan(LocalDungeonState run,uint rewardWeight)
    {
        if(run.Definition is not {} definition||run.RunId==Guid.Empty||run.Phase!=LocalDungeonPhase.Ready
            ||!run.DungeonCleared||run.Death is not null||definition.DisableClearReward
            ||!definition.UsesOrdinaryRewards||definition.Difficulty>=5
            ||!_definitions.TryGetValue((definition.Id,definition.MazeIndex),out var prepared)
            ||!prepared.MatchesPreparedVariant(definition))return null;
        _=rewardWeight; // The PVF clear row is independent of the daily card entitlement.
        var draw=new CompletionDraw(run,definition,Hash);
        if(_indexedClearRewards.TryGetValue((definition.Id,definition.MazeIndex),out var indexed))
            return PlanIndexed(run,definition,draw,indexed);
        if(!_groups.TryGetValue(Key(definition),out var group))return null;
        var pool=SelectPool(group,draw.Next,true);
        if(pool is null)return null;
        var remaining=pool.Candidates.ToList();
        var items=ImmutableArray.CreateBuilder<LocalDungeonCompletionItemReward>();
        for(int pick=0;pick<pool.SelectionCount&&remaining.Count>0;pick++)
        {
            ulong total=0;foreach(var candidate in remaining)total=checked(total+candidate.Row.Weight);
            if(total==0||total>uint.MaxValue)throw new InvalidDataException("PVF completion weights are inconsistent");
            uint value=draw.Next(checked((uint)total));Candidate? selected=null;
            for(int index=0;index<remaining.Count;index++)
            {
                var candidate=remaining[index];
                if(value<candidate.Row.Weight){selected=candidate;remaining.RemoveAt(index);break;}
                value-=candidate.Row.Weight;
            }
            if(selected is null)throw new InvalidDataException("PVF completion weights are inconsistent");
            if(selected.Template is not {} template
                ||!LocalItemRules.ValidTemplate(template)||selected.Row.Quantity>template.StackLimit)
                continue;
            uint? qualitySeed=template.Kind==LocalItemKind.Stackable
                ?null
                :checked(1u+draw.Next(999_999_998));
            var grant=LocalGiftBoxRules.Grant(template,selected.Row.Quantity,DateTimeOffset.UnixEpoch,qualitySeed);
            items.Add(new(template,selected.Row.Quantity,grant.Attributes,grant.Raw119,ImmutableArray<byte>.Empty));
        }
        if(items.Count==0)return null;
        ulong totalValue=items.Aggregate(0UL,(sum,item)=>checked(sum+item.Count));
        if(totalValue==0||totalValue>uint.MaxValue)throw new OverflowException("PVF completion total exceeds native width");
        uint totalCount=(uint)totalValue;
        var plan=new LocalDungeonCompletionRewardPlan(LocalDungeonCompletionRewardRules.Policy,Hash,definition.Id,
            definition.MazeIndex,definition.Difficulty,totalCount,items.ToImmutable());
        LocalDungeonCompletionRewardRules.Validate(plan);return plan;
    }

    private LocalDungeonCompletionRewardPlan? PlanIndexed(LocalDungeonState run,LocalDungeonDefinition definition,
        CompletionDraw draw,IndexedPreparedPool pool)
    {
        // The indexed section has no draw-count header: one weighted native row
        // is the complete result. Unsupported templates retain their weight and
        // deliberately produce no grant instead of falling back to another row.
        uint value=draw.Next(pool.TotalWeight);Candidate? selected=null;
        foreach(var candidate in pool.Candidates)
        {
            if(value<candidate.Row.Weight){selected=candidate;break;}
            value-=candidate.Row.Weight;
        }
        if(selected?.Template is not {} template||!IsCompletionCandidate(selected))return null;
        uint? qualitySeed=template.Kind==LocalItemKind.Stackable
            ?null:checked(1u+draw.Next(999_999_998));
        var grant=LocalGiftBoxRules.Grant(template,selected.Row.Quantity,DateTimeOffset.UnixEpoch,qualitySeed);
        var item=new LocalDungeonCompletionItemReward(template,selected.Row.Quantity,grant.Attributes,grant.Raw119,ImmutableArray<byte>.Empty);
        var plan=new LocalDungeonCompletionRewardPlan(LocalDungeonCompletionRewardRules.Policy,Hash,definition.Id,
            definition.MazeIndex,definition.Difficulty,selected.Row.Quantity,[item]);
        LocalDungeonCompletionRewardRules.Validate(plan);return plan;
    }

    private sealed class CompletionDraw
    {
        private readonly byte[] _seed;private uint _counter;
        public CompletionDraw(LocalDungeonState run,LocalDungeonDefinition definition,string hash)
        {
            _seed=SHA256.HashData(Encoding.UTF8.GetBytes($"{Policy}|completion|{run.Seed}|{run.RunId:N}|{definition.Id}|{definition.MazeIndex}|{definition.Difficulty}|{definition.ChallengeStage}|{hash}"));
        }
        public uint Next(uint upper)
        {
            if(upper==0)throw new InvalidDataException("PVF completion draw range is empty");
            ulong threshold=unchecked(0UL-upper)%upper;
            Span<byte> input=stackalloc byte[36];_seed.CopyTo(input);
            for(int attempt=0;attempt<16;attempt++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(input[32..],_counter++);
                ulong sample=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(input));
                if(sample>=threshold)return checked((uint)(sample%upper));
            }
            throw new InvalidDataException("PVF completion draw exhausted its bounded rejection budget");
        }
    }

    public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,
        Func<uint,uint>? random=null)
    {
        if(run.Definition is not {} definition||run.RunId==Guid.Empty||definition.Difficulty>=5
            ||!_groups.TryGetValue(Key(definition),out var group)
            ||!_definitions.TryGetValue((definition.Id,definition.MazeIndex),out var prepared)
            ||!prepared.MatchesPreparedVariant(definition))return [];
        var room=run.Room??definition.Start;int index=actor-LocalDungeonNavigation.ActorBase(run);
        if(index<0||index>=room.Monsters.Length||room.Monsters[index]!=monster)
            throw new InvalidDataException("PVF dungeon completion actor is not in the loaded room");
        if(definition.DisableDrops||room.X!=definition.BossX||room.Y!=definition.BossY||monster.Type!=3||monster.Dummy||monster.AiScriptIndex is not null)return [];
        var stable=new LocalDungeonDropCatalog.StableDraw(run.Seed,run.RunId,actor,monster,Hash);
        uint Next(uint upper)
        {
            uint value=random is null?(uint)stable.Next(upper):random(upper);
            return value<upper?value:throw new InvalidDataException("PVF dungeon completion draw exceeds its bound");
        }
        var groups=SelectPool(group,Next,false);
        if(groups is null)return [];
        var rewards=ImmutableArray.CreateBuilder<LocalDungeonDropReward>();
        var remaining=groups.Candidates.ToList();
        for(int pick=0;pick<groups.SelectionCount&&remaining.Count>0;pick++)
        {
            ulong total=0;foreach(var candidate in remaining)total=checked(total+candidate.Row.Weight);
            if(total==0||total>int.MaxValue)
                throw new InvalidDataException("PVF dungeon completion weights are inconsistent");
            uint draw=Next(checked((uint)total));Candidate? selected=null;
            for(int candidateIndex=0;candidateIndex<remaining.Count;candidateIndex++)
            {
                var candidate=remaining[candidateIndex];
                if(draw<candidate.Row.Weight)
                {
                    selected=candidate;remaining.RemoveAt(candidateIndex);break;
                }
                draw-=candidate.Row.Weight;
            }
            if(selected is null)
                throw new InvalidDataException("PVF dungeon completion weights are inconsistent");
            if(selected.Template is not {} template||!LocalItemRules.ValidTemplate(template))
                continue;
            if(template.Kind==LocalItemKind.Stackable)
            {
                // Stackable rows keep their PVF quantity and the explicit
                // qualification marker used by the completion/settlement
                // owner. Unsupported quantities retain their source weight
                // but do not fall through to another row.
                if(selected.Row.Quantity<=template.StackLimit)
                    rewards.Add(new(0,template){StackCount=selected.Row.Quantity,PvfDungeonReward=true});
                continue;
            }
            // The same [dungeon] / [dungeon item difficulty] pool may carry
            // a single equipment row. It is a ground object, so it follows
            // the ordinary equipment receipt shape and is deliberately not
            // marked as a stackable PVF completion reward. A native quantity
            // other than one cannot be represented by an equipment ground
            // object and therefore remains an unsupported selected row.
            if(template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment
                &&selected.Row.Quantity==1)
                rewards.Add(new(0,template,checked(1u+Next(999_999_998)),template.MaximumDurability));
        }
        return rewards.ToImmutable();
    }
}
