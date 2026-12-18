using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalEvildomChallengeCatalog(PvfResourceProvider resources,LocalPvfItemTemplates? items=null) : ILocalEvildomChallengeCatalog
{
    private readonly object _gate=new();
    private LocalDungeonDefinition? _definition;
    public LocalItemTemplate Material {get;private set;}=null!;
    public LocalDungeonDefinition Definition=>_definition??throw new InvalidOperationException("CN challenge resources were not prepared");
    public int Prepare()
    {
        lock(_gate)
        {
            if(_definition is not null)return 1;
            const int budget=1024*1024;
            var dungeons=resources.ReadIndex("dungeon",budget);var maps=resources.ReadIndex("map",budget);
            var monsters=resources.ReadIndex("monster",budget);var aics=resources.ReadIndex("aicharacter",budget);
            if(!dungeons.Entries.TryGetValue(400000105,out var path))throw new InvalidDataException("CN challenge dungeon index is missing");
            var definition=LocalDungeonCatalog.ParseDefinition(400000105,resources.ReadText(path,budget),
                id=>maps.Entries.TryGetValue(id,out var map)?resources.ReadDungeonMapText(map,budget):throw new InvalidDataException("CN challenge map index is missing"),
                id=>monsters.Entries.ContainsKey(id),mainline:true,knownAic:id=>aics.Entries.ContainsKey(id))!;
            var rooms=LocalDungeonNavigation.OrderedRooms(definition);
            if(rooms.Length!=15||!rooms.Select(r=>r.MapId).Order().SequenceEqual(Enumerable.Range(400000512,15).Select(id=>(uint)id))
                ||rooms.Sum(r=>r.Monsters.Length)!=29||rooms.Single(r=>r.X==12&&r.Y==0).Monsters.Count(m=>m.Code==407000556&&m.Type==3)!=1)
                throw new InvalidDataException("CN challenge placements differ from the complete native maze");
            var stackables=resources.ReadIndex("stackable",budget);
            if(!stackables.Entries.TryGetValue(490014021,out var materialPath))throw new InvalidDataException("CN completion material is missing from its actual resource index");
            var materialSource=new CommerceResourceTexts(resources);
            string materialText=materialSource.Text(materialPath);
            string materialHash=materialSource.Hash(materialPath);
            Material=LocalPvfGiftItemTemplates.Parse(490014021,false,materialText,materialHash);
            items?.RegisterGiftTemplates([Material]);
            _definition=definition;return 1;
        }
    }
    internal static LocalDungeonDefinition Bind(LocalDungeonDefinition definition,string text)
    {
        if(definition.Id!=400000105)return definition;
        int Scalar(string tag)
        {
            var rows=Regex.Matches(text,@"(?im)^\["+Regex.Escape(tag)+@"\]\s*\r?\n([^\[\r\n]+)");
            if(rows.Count!=1||!int.TryParse(rows[0].Groups[1].Value.Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int value))
                throw new InvalidDataException("CN challenge scalar is absent or repeated: "+tag);
            return value;
        }
        void Flag(string tag){if(Regex.Matches(text,@"(?im)^\["+Regex.Escape(tag)+@"\][ \t]*\r?$").Count!=1)throw new InvalidDataException("CN challenge flag is absent or repeated: "+tag);}
        foreach(string tag in new[]{"evildom war challenge dungeon","no fatigue","no experience monster and result","disable drop item","disable black diamond card reward"})Flag(tag);
        var objective=Regex.Matches(text,@"(?ims)^\[clear condition\]\s*\[hunt boss\]\s*(\d+)\s+(\d+)\s*\[/clear condition\]");
        if(objective.Count!=1||objective[0].Groups[1].Value!="407000556"||objective[0].Groups[2].Value!="1")
            throw new InvalidDataException("CN challenge requires its complete native hunt-boss objective");
        var coins=Regex.Match(text,@"(?ims)^\[coin info\]\s*(.*?)\[/coin info\]");
        var rows=Regex.Matches(coins.Groups[1].Value,@"(\d+)\s+`\[(normal|expert|master|king|slayer)\]`\s+(\d+)");
        if(rows.Count!=5||!rows.Select(row=>row.Groups[2].Value).SequenceEqual(new[]{"normal","expert","master","king","slayer"}))
            throw new InvalidDataException("CN challenge coin table is incomplete");
        var source=new LocalEvildomChallengeResource(92,checked((byte)Scalar("min party count")),checked((byte)Scalar("designate dungeon difficulty")),
            Scalar("individual map movement")==1,Scalar("enter without fatigue")==1,Scalar("gold card use")!=0,false,Scalar("char coin limit time"),
            rows.Select(row=>byte.Parse(row.Groups[3].Value,CultureInfo.InvariantCulture)).ToImmutableArray());
        var warps=Regex.Matches(text,@"(?im)\[source grid pos\]\s+(\d+)\s+(\d+)\s+\[dest grid pos\]\s+(\d+)\s+(\d+)")
            .Select(row=>new LocalDungeonWarp(byte.Parse(row.Groups[1].Value),byte.Parse(row.Groups[2].Value),byte.Parse(row.Groups[3].Value),byte.Parse(row.Groups[4].Value))).ToImmutableArray();
        definition=definition with {EvildomChallenge=source,EvildomClearCondition=new(false,407000556,1),Warps=warps,
            EntryFatigueCost=0,RoomFatigueCost=0,UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false};
        source.Validate(definition);return definition;
    }
}
