using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Retired narrow reader for explicit Parse compatibility fixtures and audits.
// Formal LocalDungeonDropCatalog.Prepare uses LocalIndependentDropCatalog.
// Inline independent rows use the recovered 100-version million-denominator
// comparison. The threshold, difficulty columns and item weights remain PVF
// inputs; this is a compatibility rule, not a claim that the original server
// implementation has been recovered byte-for-byte.
public sealed class LocalFarmingBossDropCatalog
{
    public const string Policy="FarmingBoss/ordinary-seven-identities;PVF-inline-single-legendary100;old-server-million-comparison;stable-local-draw/production-v3";
    private sealed record Pool(ImmutableArray<uint> Probabilities,ImmutableArray<(LocalItemTemplate Template,uint Weight)> Items,uint Total);
    private readonly ImmutableDictionary<uint,Pool> _pools;
    private readonly ImmutableDictionary<(uint Id,byte Maze),LocalDungeonDefinition> _definitions;
    public string Hash {get;}
    public int TemplateCount=>_pools.Values.SelectMany(pool=>pool.Items.Select(row=>row.Template.TemplateId)).Distinct().Count();
    private LocalFarmingBossDropCatalog(string hash,ImmutableDictionary<uint,Pool> pools,
        ImmutableDictionary<(uint,byte),LocalDungeonDefinition> definitions)
    {Hash=hash;_pools=pools;_definitions=definitions;}
    internal static bool SupportsDungeon(uint id)=>id is 100000002 or 100000176 or 100000177 or 100000178 or 100000179 or 100000180 or 100000181;
    private static bool Dungeon(uint id)=>SupportsDungeon(id);
    private static ImmutableArray<uint> Bosses(uint id)=>id switch
    {
        100000002=>[109009964],
        100000176=>[109010704],
        100000177=>[107002219,107002221,107002223],
        100000178=>[109010644],
        100000179=>[109010778],
        100000180=>[109010729],
        100000181=>[109010778],
        _=>[]
    };

    public static LocalFarmingBossDropCatalog Prepare(PvfResourceProvider resources,LocalPvfItemTemplates items,
        IEnumerable<LocalDungeonDefinition> definitions)
    {
        string source=resources.ReadText("etc/independent_drop.etc",1024*1024);
        var rows=LocalAwakeningMaterialDropCatalog.ParseIndependent(source);
        var selected=definitions.Where(definition=>Dungeon(definition.Id)).ToArray();
        var bossCodes=selected.SelectMany(definition=>Bosses(definition.Id)).ToHashSet();
        var ids=rows.InlinePools.Where(row=>bossCodes.Contains((uint)row.Header[1]))
            .SelectMany(row=>row.Items.Select(item=>item.Id)).Distinct().ToArray();
        items.Prepare(ids);var text=new CommerceResourceTexts(resources);
        var templates=new List<LocalItemTemplate>();
        foreach(uint id in ids)
        {
            string path=text.Resolve("equipment",id),script=text.Text(path);
            if(CommerceResourceTexts.Section(script,"rarity").Trim()!="6")
                throw new InvalidDataException("Farming Boss inline pool requires its declared legendary equipment");
            templates.Add(items.Get(id)??throw new InvalidDataException("Farming Boss equipment requires unsupported instance detail: "+id));
        }
        return Create(rows,templates,selected);
    }
    public static LocalFarmingBossDropCatalog Parse(string source,IEnumerable<LocalItemTemplate> templates,
        IEnumerable<LocalDungeonDefinition> definitions)=>Create(LocalAwakeningMaterialDropCatalog.ParseIndependent(source),templates,definitions);

    private static LocalFarmingBossDropCatalog Create(LocalAwakeningIndependentResource resource,IEnumerable<LocalItemTemplate> templates,
        IEnumerable<LocalDungeonDefinition> definitions)
    {
        var prepared=definitions.Take(4097).ToArray();
        if(prepared.Length>4096||prepared.Select(definition=>(definition.Id,definition.MazeIndex)).Distinct().Count()!=prepared.Length
            ||prepared.Any(definition=>!Dungeon(definition.Id)||!definition.UsesOrdinaryRewards||definition.DisableDrops
                ||definition.ResourceHash is not {Length:64}||!definition.ResourceHash.All(Uri.IsHexDigit)
                ||Bosses(definition.Id).Any(boss=>LocalDungeonNavigation.OrderedRooms(definition)
                    .Where(room=>room.X==definition.BossX&&room.Y==definition.BossY)
                    .SelectMany(room=>room.Monsters).Count(monster=>monster.Code==boss&&monster.Type==3&&!monster.Dummy)!=1)))
            throw new InvalidDataException("Farming Boss source differs from its supported frozen dungeon");
        var catalog=templates.ToImmutableDictionary(template=>template.TemplateId);
        var pools=ImmutableDictionary.CreateBuilder<uint,Pool>();
        var available=resource.InlinePools.Select(row=>(uint)row.Header[1]).ToHashSet();
        foreach(uint boss in prepared.SelectMany(definition=>Bosses(definition.Id)).Distinct().Where(available.Contains))
        {
            var matches=resource.InlinePools.Where(row=>row.Header[1]==boss).ToArray();
            if(matches.Length!=1)throw new InvalidDataException("Farming Boss requires one complete inline independent row");
            var row=matches[0];var header=row.Header;
            if(header[0]!=0||header[2]!=0||header[13]!=0||header[14]!=0||header[15]!=-1
                ||header.Skip(8).Take(5).Any(value=>value!=1)||header.Skip(3).Take(5).Any(value=>value>1000000)
                ||row.Items.Length>256||row.Items.Any(item=>item.Id==0||item.Weight==0)
                ||row.Items.Select(item=>item.Id).Distinct().Count()!=row.Items.Length)
                throw new InvalidDataException("Farming Boss independent row has unsupported counts conditions or weights");
            var candidates=ImmutableArray.CreateBuilder<(LocalItemTemplate,uint)>();ulong total=0;
            foreach(var item in row.Items)
            {
                if(!catalog.TryGetValue(item.Id,out var template)||template.MinimumLevel!=100||template.MythologyHash is not null)
                    throw new InvalidDataException("Farming Boss inline equipment is missing its level100 instance");
                LocalDungeonDropRules.ValidateReward(new(0,template,1,template.MaximumDurability));
                candidates.Add((template,item.Weight));total+=item.Weight;
            }
            if(total is 0 or >uint.MaxValue)throw new InvalidDataException("Farming Boss independent weights exceed one bounded pool");
            pools.Add(boss,new(header.Skip(3).Take(5).Select(value=>(uint)value).ToImmutableArray(),candidates.ToImmutable(),(uint)total));
        }
        string identity=Policy+"\n"+resource.Hash+"\n"+JsonSerializer.Serialize(catalog.OrderBy(row=>row.Key))
            +"\n"+JsonSerializer.Serialize(prepared.OrderBy(definition=>definition.Id).ThenBy(definition=>definition.MazeIndex));
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))),pools.ToImmutable(),
            prepared.ToImmutableDictionary(definition=>(definition.Id,definition.MazeIndex)));
    }

    /// <summary>
    /// Identifies the exact Boss/room/source combination owned by this
    /// dedicated PVF pool.  It deliberately returns false for stale or
    /// partially prepared state so the normal independent table can remain
    /// the only eligible source in that case.
    /// </summary>
    internal bool Covers(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
    {
        if(run.Definition is not {} definition||!Dungeon(definition.Id)||run.RunId==Guid.Empty
            ||!_definitions.TryGetValue((definition.Id,definition.MazeIndex),out var prepared)
            ||!prepared.MatchesPreparedVariant(definition)||definition.DisableDrops)
            return false;
        var room=run.Room??definition.Start;int index=actor-LocalDungeonNavigation.ActorBase(run);
        return index>=0&&index<room.Monsters.Length&&room.Monsters[index]==monster
            &&room.X==definition.BossX&&room.Y==definition.BossY&&monster.Type==3&&!monster.Dummy
            &&monster.AiScriptIndex is null&&Bosses(definition.Id).Contains(monster.Code)
            &&_pools.ContainsKey(monster.Code);
    }

    public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,Func<uint,uint>? random=null)
    {
        if(run.Definition is not {} definition||!Dungeon(definition.Id))return [];
        if(run.RunId==Guid.Empty||!_definitions.TryGetValue((definition.Id,definition.MazeIndex),out var prepared)
            ||!prepared.MatchesPreparedVariant(definition))throw new InvalidDataException("Farming Boss drop source is not prepared");
        var room=run.Room??definition.Start;int index=actor-LocalDungeonNavigation.ActorBase(run);
        if(index<0||index>=room.Monsters.Length||room.Monsters[index]!=monster)
            throw new InvalidDataException("Farming Boss drop actor is not in the loaded room");
        if(definition.DisableDrops||room.X!=definition.BossX||room.Y!=definition.BossY||monster.Type!=3||monster.Dummy
            ||monster.AiScriptIndex is not null||!Bosses(definition.Id).Contains(monster.Code)
            ||!_pools.TryGetValue(monster.Code,out var pool))return [];
        var stable=new LocalDungeonDropCatalog.StableDraw(run.Seed,run.RunId,actor,monster,Hash);
        uint Next(uint bound)
        {
            uint value=random is null?(uint)stable.Next(bound):random(bound);
            return value<bound?value:throw new InvalidDataException("Farming Boss draw exceeds its bound");
        }
        if(Next(1000000)>=pool.Probabilities[Math.Min((int)definition.Difficulty,4)])return [];
        uint draw=Next(pool.Total);
        foreach(var row in pool.Items)
        {
            if(draw>=row.Weight){draw-=row.Weight;continue;}
            return [new(0,row.Template,Next(999999998)+1,row.Template.MaximumDurability)];
        }
        throw new InvalidDataException("Farming Boss independent selection has no source row");
    }
}
