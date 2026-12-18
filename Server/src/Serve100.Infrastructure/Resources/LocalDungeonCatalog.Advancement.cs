using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private sealed record AdvancementBranch(int Gate,LocalQuestDefinition Quest,LocalDungeonDefinition Dungeon);

    public bool IsQuestDestination(int gate,uint dungeon,LocalQuestDefinition quest)
        =>quest.DestinationDungeons.Contains(checked((int)dungeon))
            ||Current().Advancement.Any(row=>row.Gate==gate&&row.Dungeon.Id==dungeon&&row.Quest==quest)
            ||WatcherQuestDestination(gate,dungeon,quest)
            ||quest.Id==12430&&Current().Mainline?.IsRoarCanyonQuestDestination(gate,dungeon,quest)==true
            ||quest.Id is 12372 or 12431 or 12432&&Current().Mainline?.IsClient110SideStoryDestination(gate,dungeon,quest)==true;

    private bool QualifiedAdvancement(AdvancementBranch branch,LocalCharacter character)
        =>quests is not null&&quests.Get(branch.Quest.Id)==branch.Quest&&character.Level>=branch.Dungeon.MinimumLevel
            &&LocalQuestsRules.IsCurrentDungeonCandidate(character,branch.Quest,quests);

    private ImmutableArray<AdvancementBranch> BuildAdvancement(ResourceIndex worlds,ResourceIndex dungeons,ResourceIndex maps,ResourceIndex monsters)
    {
        bool isClient110=resources.BudgetPolicy.IsClient110;
        int scriptBudget=isClient110?resources.BudgetPolicy.MaxScriptBytes:Budget;
        var result=ImmutableArray.CreateBuilder<AdvancementBranch>();
        uint firstAwakeningMap=isClient110?100008696U:53546U;
        foreach(var (gate,id,target,stage,exactQuest) in new (int,uint,uint,byte,ushort)[]
            {(7,7123,firstAwakeningMap,1,0),(17,5100,95264,2,0),(186,100000194,100000442,0,6422),(185,100000325,100001118,0,12301),
                (185,100000163,100000301,0,6226),(185,100000164,100000306,0,6227),
                (185,100000165,100000311,0,6228),(185,100000175,100000443,0,6413),
                (185,291100433,292106851,0,12155),(185,291100434,292106862,0,12156),(185,291100434,292106875,0,12157),
                (185,100000006,292106897,0,12158),(185,100000006,292106906,0,12159),(185,291100434,292106886,0,12163),
                (185,100000006,292106918,0,12164),(185,100000006,292106929,0,12165),(185,100000156,292106937,0,12166)})
        {
            void LoadEntry()
            {
                if(!worlds.Entries.TryGetValue(gate,out var worldPath)||!dungeons.Entries.TryGetValue(id,out var dungeonPath))
                    throw new InvalidDataException("Advancement worldmap or dungeon is missing");
                string world=resources.ReadText(worldPath,scriptBudget),dungeon=resources.ReadText(dungeonPath,scriptBudget);
                var selectors=AdvancementSelectors(world,id,allowImplicitInProgress:isClient110,isClient110:isClient110);
                var mazes=Regex.Split(dungeon,@"(?im)^\[maze info\]\s*$").Skip(1).ToArray();
                foreach(int maze in DistinctAdvancementMazes(mazes,isClient110))
                {
                    var connections=QuestConnections(mazes[maze],isClient110:isClient110);
                    var candidates=selectors.Where(q=>connections.IsEmpty||connections.Contains(q))
                        .Select(q=>quests!.Get(q)).Where(q=>q is {UnsupportedReason:null,Kind:LocalQuestKind.ClearMap}
                            &&(exactQuest!=0?q.Id==exactQuest:q.AwakeningAward?.Stage==stage||isClient110&&id==7123&&q.Grade=="epic")&&q.Data.Length>0&&q.Data[0]==target).ToArray();
                    if(candidates.Length==0)continue;
                    var definition=ParseDefinition(id,dungeon,map=>maps.Entries.TryGetValue(map,out var mapPath)
                        ?resources.ReadText(mapPath,scriptBudget):throw new InvalidDataException("Advancement room is missing"),
                        code=>monsters.Entries.ContainsKey(code),maze,mainline:isClient110&&id==7123,isClient110:isClient110)??throw new InvalidDataException("Advancement maze is missing");
                    if(!definition.Rooms.Any(room=>room.MapId==target||room.MapAliases.Contains(target)
                            ||room.CinematicLayer?.MapId==target||room.ExtraCinematicLayers.Any(layer=>layer.MapId==target))
                        ||definition.Difficulty!=(stage==2?2:0)
                        ||stage==2&&(!definition.DisableDrops||!definition.DisableClearReward||!definition.DisableExperience))
                        throw new InvalidDataException("Advancement maze no longer matches its target or reward restrictions");
                    definition=definition with {UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false};
                    if(isClient110&&id==7123)
                    {
                        var diffMatch=Regex.Match(dungeon,@"(?m)^\[difficulty level\]\s*$\s*([01](?:\s+[01]){4})");
                        if(diffMatch.Success)
                        {
                            var flags=diffMatch.Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
                            var selectable=flags.Select((v,i)=>(v,i)).Where(x=>x.v=="1").Select(x=>(byte)x.i).ToImmutableArray();
                            if(!selectable.IsEmpty)definition=definition with {SelectableDifficulties=selectable};
                        }
                        // 110CN 一觉 7123 的 [boss map] 指向 (4,0) 剧情房 76425（无阻塞怪，播完 Movie 630 后 MOVE MAP 进 5,0），
                        // 而真正的通关目标 [clear map] 100008696 与真 Boss 109015887 挂在 (7,0) 的 CinematicLayer 上。
                        // 对齐 BossX/BossY 到 (7,0)，避免 (4,0) 刚进房就被空 Boss 房规则提前结算、导致切往 (5,0) 被拒黑屏。
                        var targetRoom=definition.Rooms.FirstOrDefault(room=>room.MapId==target||room.CinematicLayer?.MapId==target);
                        if(targetRoom is not null&&(targetRoom.X!=definition.BossX||targetRoom.Y!=definition.BossY))
                            definition=definition with {BossX=targetRoom.X,BossY=targetRoom.Y};
                    }
                    if(id is 100000194 or 100000325||id==7123&&!isClient110)definition=AwakeningActors(definition,maps);
                    if(id==7123&&!isClient110)definition=FirstAwakeningTransfer(definition,maps);
                    foreach(var quest in candidates)
                    {
                        // The second-awakening maze has no local [quest connection].
                        // Its exact worldmap in-progress row is the authoritative link.
                        var qualified=connections.IsEmpty?definition with {QuestConnections=ImmutableHashSet.Create(quest!.Id)}:definition;
                        result.Add(new(gate,quest!,qualified));
                    }
                }
            }
            if(isClient110){try{LoadEntry();}catch(InvalidDataException){}}
            else LoadEntry();
        }
        if(result.GroupBy(row=>(row.Gate,row.Dungeon.Id,row.Quest.Id)).Any(group=>group.Count()!=1))
            throw new InvalidDataException("Advancement quest has ambiguous maze connections");
        return result.ToImmutable();
    }

    internal static IEnumerable<int> DistinctAdvancementMazes(string[] mazes,bool isClient110=false)
    {
        // PVF7123 repeats the complete 7103 and 7102 maze bodies twice.
        // Collapse only identical source, including every condition and map row;
        // differing bodies for the same quest still fail the ambiguity check.
        var seen=new HashSet<string>(StringComparer.Ordinal);
        var connected=new HashSet<ushort>();
        for(int index=0;index<mazes.Length;index++)
        {
            if(!seen.Add(mazes[index].Trim()))continue;
            if(QuestConnections(mazes[index],isClient110:isClient110).Any(quest=>!connected.Add(quest)))
                throw new InvalidDataException("Advancement quest has conflicting maze sources");
            yield return index;
        }
    }

    private LocalDungeonDefinition AwakeningActors(LocalDungeonDefinition definition,ResourceIndex maps)
    {
        uint map=definition.Id switch {7123=>53546,100000194=>100000355,100000325=>100001118,_=>throw new InvalidDataException("Unknown awakening APC map")};
        var room=definition.Rooms.Single(row=>row.MapId==map);
        string text=resources.ReadText(maps.Entries[map],Budget);
        var expected=map switch
        {
            53546=>new (uint Code,bool Hostile,byte Type)[]{(1521,false,0),(2005,true,3)},
            100000355=>[(25437,true,0),(5449,true,0),(10456,true,0)],
            100001118=>[(2100,false,0)],
            _=>throw new InvalidDataException("Unknown awakening APC source")
        };
        var projected=ProjectAwakeningActors(room,text,definition.MinimumLevel,expected);
        var aics=resources.ReadIndex("aicharacter",Budget);
        var source=new StringBuilder(definition.ResourceHash);
        foreach(uint code in expected.Select(row=>row.Code))
        {
            if(!aics.Entries.TryGetValue(code,out var path))throw new InvalidDataException("First-awakening APC template is absent");
            string template=resources.ReadText(path,Budget);
            if(string.IsNullOrWhiteSpace(template))throw new InvalidDataException("First-awakening APC template is empty");
            source.Append('\n').Append(code).Append(':').Append(path).Append(':').Append(resources.Probe(path).Sha256);
        }
        var rooms=definition.Rooms.Select(row=>row==room?projected:row).ToImmutableArray();
        return definition with {Rooms=rooms,Start=definition.Start==room?projected:definition.Start,
            ResourceHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.ToString())))};
    }

    internal static LocalDungeonRoom FirstAwakeningActors(LocalDungeonRoom room,string text,byte level)
    {
        if(room.MapId!=53546||level!=50)throw new InvalidDataException("First-awakening APC source is invalid");
        return ProjectAwakeningActors(room,text,level,[(1521,false,0),(2005,true,3)]);
    }
    private static LocalDungeonRoom ProjectAwakeningActors(LocalDungeonRoom room,string text,byte level,(uint Code,bool Hostile,byte Type)[] expected)
    {
        if(level==0||!room.Companions.IsEmpty||room.Monsters.Length+expected.Length>255||room.Monsters.Any(row=>row.AiScriptIndex is not null)
            ||Matches(text,@"^\[ai character\]").Count()!=1||Matches(text,@"^\[/ai character\]").Count()!=1)
            throw new InvalidDataException("Awakening APC projection has a mismatched source");
        string body=Block(text,"ai character");
        var rows=Regex.Matches(body,@"\G\s*(\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+`\[(character|monster)\]`\s+`\[(normal|boss)\]`\s+0\s+0\s*");
        if(rows.Count!=expected.Length||rows[^1].Index+rows[^1].Length!=body.Length
            ||rows.Where((row,i)=>row.Groups[1].Value!=expected[i].Code.ToString(CultureInfo.InvariantCulture)
                ||row.Groups[5].Value!=(expected[i].Hostile?"monster":"character")
                ||row.Groups[6].Value!=(expected[i].Type==3?"boss":"normal")).Any()
            ||rows.Any(row=>Enumerable.Range(2,3).Any(n=>!int.TryParse(row.Groups[n].Value,out _))))
            throw new InvalidDataException("Awakening APC script rows changed");
        var actors=room.Monsters.ToBuilder();var companions=ImmutableArray.CreateBuilder<LocalDungeonCompanion>();
        for(int i=0;i<expected.Length;i++)
        {
            var row=expected[i];
            if(row.Hostile)actors.Add(new(row.Code,level,row.Type){AiScriptIndex=(byte)i});
            else companions.Add(new(row.Code,level,5,(byte)i));
        }
        return room with {Monsters=actors.ToImmutable(),Companions=companions.ToImmutable()};
    }

    internal static ImmutableHashSet<ushort> AdvancementSelectors(string text,uint dungeon,bool allowImplicitInProgress=false,bool isClient110=false)
    {
        int maxText=isClient110?4*1024*1024:Budget;
        int maxQuest=isClient110?40000:30000;
        var extra=Match(text,@"^\[extra map\]");string main=extra.Success?text[..extra.Index]:text;
        if(text.Length>maxText||Matches(main,@"^\[dungeon\]").Count()!=1||Matches(main,@"^\[/dungeon\]").Count()!=1)
            throw new InvalidDataException("Advancement worldmap requires one complete main dungeon block");
        string body=Block(main,"dungeon");
        var tokens=Regex.Matches(body,@"\G\s*(?<token>\[in progress\]|\[is clear quest\]|-?\d+)\s*",RegexOptions.IgnoreCase);
        if(tokens.Count==0||tokens[^1].Index+tokens[^1].Length!=body.Length)
            throw new InvalidDataException("Advancement selector has unsupported qualification syntax");
        var result=ImmutableHashSet.CreateBuilder<ushort>();int at=0;
        long Integer()=>at<tokens.Count&&long.TryParse(tokens[at++].Groups["token"].Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long n)
            ?n:throw new InvalidDataException("Advancement selector has an incomplete row");
        while(at<tokens.Count)
        {
            long id=Integer();string mode="";
            if(at<tokens.Count&&tokens[at].Groups["token"].Value.StartsWith('['))mode=tokens[at++].Groups["token"].Value;
            long quest=Integer();
            if(id is <=0 or >int.MaxValue||quest<-1||quest==0||quest>=maxQuest||mode.Length>0&&quest==-1)
                throw new InvalidDataException("Advancement selector qualification is out of range");
            bool inProgress=mode.Equals("[in progress]",StringComparison.OrdinalIgnoreCase)||allowImplicitInProgress&&mode.Length==0&&quest>0;
            if(id==dungeon&&inProgress&&!result.Add((ushort)quest))
                throw new InvalidDataException("Advancement selector has a duplicate quest connection");
        }
        return result.ToImmutable();
    }
}
