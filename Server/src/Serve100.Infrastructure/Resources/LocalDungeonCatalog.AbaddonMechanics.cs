using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private static LocalAbaddonMechanics AbaddonMechanics(string parameters,string dungeon,LocalDungeonDefinition definition)
    {
        var limits=Numbers(Block(parameters,"limit time"));var kills=Numbers(Block(parameters,"monster kill time"));
        var hp=Numbers(Block(parameters,"monster hp percent time"));
        if(limits.Length%2!=0||kills.Length%3!=0||hp.Length%4!=0||Scalar(parameters,"server timeout check delay",-1)!=7000
            ||Scalar(parameters,"return to village time on fail",-1)!=3||!Numbers(Block(parameters,"account best time dungeon")).SequenceEqual(LocalAbaddonRules.Ids.Select(id=>(long)id)))
            throw new InvalidDataException("Abaddon timing resource is incomplete");
        var mapTimes=ImmutableDictionary.CreateBuilder<uint,uint>();
        foreach(var row in limits.Chunk(2))
        {
            if(row[0] is <=0 or >uint.MaxValue||row[1] is <1 or >60000)throw new InvalidDataException("Abaddon map limit exceeds its native range");
            if(definition.Rooms.Any(room=>room.MapId==row[0])&&!mapTimes.TryAdd((uint)row[0],(uint)row[1]))throw new InvalidDataException("Abaddon map timer is duplicated");
        }
        var killTimes=ImmutableDictionary.CreateBuilder<uint,uint>();var hpTimes=ImmutableArray.CreateBuilder<LocalAbaddonHpTime>();
        foreach(var row in kills.Chunk(3).Where(row=>row[0]==definition.Id))
        {
            if(row[1] is <=0 or >uint.MaxValue||row[2] is <1 or >60000||!killTimes.TryAdd((uint)row[1],(uint)row[2]))
                throw new InvalidDataException("Abaddon monster kill timer is invalid or duplicated");
        }
        foreach(var row in hp.Chunk(4).Where(row=>row[0]==definition.Id))
        {
            if(row[1] is <=0 or >uint.MaxValue||row[2] is <1 or >100||row[3] is <1 or >60000||hpTimes.Any(old=>old.Monster==row[1]))
                throw new InvalidDataException("Abaddon HP segment timer is invalid or duplicated");
            hpTimes.Add(new((uint)row[1],(byte)row[2],(uint)row[3]));
        }
        var symbols=ImmutableArray.CreateBuilder<LocalAbaddonSymbol>();
        if(Match(dungeon,@"^\[dungeon interaction system\]").Success)
        {
            string interaction=Block(dungeon,"dungeon interaction system");
            var rows=Matches(interaction,@"^\[interaction\]\s*([012])\s*(.*?)^\[/interaction\]").ToArray();
            string[] names=["blue","yellow","green"];
            if(rows.Length!=3||rows.Select(row=>row.Groups[1].Value).Distinct().Count()!=3)
                throw new InvalidDataException("Abaddon must retain all three native interactions");
            foreach(var row in rows)
            {
                int index=(int)Number(row.Groups[1].Value);string body=row.Groups[2].Value;
                if(!Match(body,@"^\[success condition\]\s*`dungeon symbol`\s*`"+names[index]+@" condition`\s+1\s*(?=\[)").Success)
                    throw new InvalidDataException("Abaddon interaction symbol changed");
                string appendage=Block(body,"add appendage");
                foreach(string stat in index switch {0=>new[]{"cast speed","move speed"},1=>["physical attack","magical attack"],_=>["physical defense","magical defense"]})
                    if(!Match(appendage,@"^\["+stat+@"\]\s*\[%\]\s*20\s*(?=\[|\z)").Success)
                        throw new InvalidDataException("Abaddon interaction lost its native twenty-percent appendage");
                var icon=Matches(Block(dungeon,"maze minimap ani icon"),@"\d+\s+(\d+)\s+(\d+)\s+`[^`]*\/"+names[index].ToUpperInvariant()+@"_named\.ani`\s+1").ToArray();
                if(icon.Length!=1)throw new InvalidDataException("Abaddon interaction lacks its color-matched room icon");
                byte x=checked((byte)Number(icon[0].Groups[1].Value)),y=checked((byte)Number(icon[0].Groups[2].Value));
                if(!definition.Rooms.Any(room=>room.X==x&&room.Y==y))throw new InvalidDataException("Abaddon symbol room is outside the frozen maze");
                symbols.Add(new(x,y,(byte)(1<<index)));
            }
            string complete=Block(Block(interaction,"complete interactions"),"add appendage");
            foreach(string stat in new[]{"physical attack","magical attack","physical defense","magical defense","cast speed","move speed"})
                if(!Match(complete,@"^\["+stat+@"\]\s*\[%\]\s*30\s*(?=\[|\z)").Success)
                    throw new InvalidDataException("Abaddon completion lost its native thirty-percent appendage");
        }
        return new(mapTimes.ToImmutable(),hpTimes.ToImmutable(),killTimes.ToImmutable(),symbols.ToImmutable());
    }

    private static ImmutableArray<LocalAbaddonMailReward> AbaddonMailRewards(string parameters,string source,LocalDungeonDefinition definition,
        Func<uint,LocalItemTemplate?> item)
    {
        string reward=Block(parameters,"reward");
        var prison=Matches(reward,@"^\[dungeon\]\s*"+definition.Id+@"\s+(.*?)^\[/dungeon\]").ToArray();
        if(prison.Length!=1)throw new InvalidDataException("Abaddon prison mail resource is absent or duplicated");
        var rows=Matches(prison[0].Groups[1].Value,@"\G\s*(\d+)\s+(\d+)\s+`([^`]+)`\s+`([^`]+)`\s+`([^`]+)`\s*").ToArray();
        if(rows.Length==0||rows[^1].Index+rows[^1].Length!=prison[0].Groups[1].Value.Length)
            throw new InvalidDataException("Abaddon prison mail rows are incomplete");
        var result=ImmutableArray.CreateBuilder<LocalAbaddonMailReward>();
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
        foreach(var row in rows)
        {
            int first=checked((int)Number(row.Groups[1].Value)),last=checked((int)Number(row.Groups[2].Value));string table=row.Groups[3].Value;
            if(first<0||last>10||last<first||(LocalAbaddonRules.First(definition.Id)?first<1:last!=0||first!=0))
                throw new InvalidDataException("Abaddon mail floor range is invalid");
            if(table is "abaddon_equip_4" or "abaddon_equip_6")continue; // Equipment item selection is explicitly paused.
            var tables=Matches(source,@"^\[table\]\s*`"+System.Text.RegularExpressions.Regex.Escape(table)+@"`\s+(.*?)^\[/table\]").ToArray();
            if(tables.Length!=1)throw new InvalidDataException("Abaddon fixed mail table is absent or duplicated");
            var fixedRow=Match(tables[0].Groups[1].Value,@"\A`card 1`\s+(\d+)\s+10000\s+(\d+)\s*\z");
            if(!fixedRow.Success)throw new InvalidDataException("Abaddon mail requires one fixed unconditional source row; item selection is paused");
            uint code=checked((uint)Number(fixedRow.Groups[1].Value)),count=checked((uint)Number(fixedRow.Groups[2].Value));
            var template=item(code)??throw new InvalidDataException("Abaddon mail attachment template is unavailable");
            if(code!=(first==0?10313060U:490014289U)||template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(template)
                ||count==0||count>template.StackLimit)throw new InvalidDataException("Abaddon fixed mail attachment is outside its native ordinary core");
            for(int floor=first;floor<=last;floor++)result.Add(new((byte)floor,table,row.Groups[4].Value,row.Groups[5].Value,new(hash,template,count)));
        }
        if(result.Select(row=>row.Floor).Distinct().Count()!=result.Count)throw new InvalidDataException("Abaddon fixed mail floors overlap");
        return result.ToImmutable();
    }
}
