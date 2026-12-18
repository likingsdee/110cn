using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Startup-only resource preparation. This recognizes explicit ACT triggers,
// not a general ACT interpreter or a permission inferred from off-screen positions.
internal sealed partial class LocalDungeonCinematicBindings(PvfResourceProvider resources)
{
    private const int Budget=1048576;
    private readonly Dictionary<(uint Map,bool UpperTerminal),ImmutableArray<LocalDungeonCinematicDestroyRule>> _maps=[];
    private readonly ResourceIndex _index=resources.ReadIndex("map",Budget),_movies=resources.ReadIndex("cinematic",Budget);
    private static MatchCollection All(string text,string pattern)=>Regex.Matches(text,pattern,RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2));
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal static int? FirstAwakeningEntryBehavior(uint map,string text)
    {
        if(map is not (57791 or 57792))return null;
        var match=All(text,@"\A\s*\[ON START MAP\]\s*\[LIMIT\]\s*1\s*\[WHICH\]\s*\[CHARACTER\]\s*\[DO BEHAVIOR\]\s*\[CHECKUP OBJECT\]\s*(\d+)\s*\z");
        return match.Count==1&&int.TryParse(match[0].Groups[1].Value,out int behavior)?behavior:null;
    }
    internal static int? DelayedEntryBehavior(string text)
    {
        var match=All(text,@"\A\s*\[LIMIT\]\s*1\s*\[DELAY DO BEHAVIOR\]\s*(?:`ME`|\[ME\])\s*(\d+)\s+100\s*\z");
        return match.Count==1&&int.TryParse(match[0].Groups[1].Value,out int behavior)?behavior:null;
    }
    public LocalDungeonDefinition Bind(LocalDungeonDefinition definition)
    {
        if(!resources.BudgetPolicy.IsClient110)return BindCore(definition);
        try{return BindCore(definition);}
        catch(InvalidDataException){return definition;}
    }
    private LocalDungeonDefinition BindCore(LocalDungeonDefinition definition)
    {
        if(definition.QuestConnections.IsEmpty||definition.Id is 100000194 or 100000325)return definition;
        definition=BindEndingSource(definition,(path,map)=>map?resources.ReadDungeonMapText(path,Budget):resources.ReadText(path,Budget));
        var rooms=definition.Rooms.Select(room=>
        {
            if(LocalWisdomStory.OculusSequence(definition,room)||LocalWisdomStory.OculusFinale(definition,room))
                return BindClient110OculusCinematics(definition,room,(path,map)=>map?resources.ReadDungeonMapText(path,Budget):resources.ReadText(path,Budget));
            if(BindClient110SideStory(definition,room) is {} sideStory)return sideStory;
            if(LocalAventusStory.Layer(definition,room))return room with {CinematicDestroys=AventusTerminal(room)};
            if(LocalWeiyangStory.Layer(definition,room))
            {
                var layer=room.CinematicLayer!;
                var terminal=WeiyangTerminal(room);
                return room with {CinematicLayer=layer with {CinematicDestroys=terminal}};
            }
            if(definition.Id==21&&definition.MazeIndex==2&&definition.QuestConnections.SetEquals([3198])
                &&room.MapId==53363&&room.X==3&&room.Y==0)
                return CaptiveBeliever(room);
            if(LocalNoireCinematic.SharedLayer(definition,room))
            {
                var noireBindings=Prepare(room.CinematicLayer!,false);
                if(noireBindings.Length!=1||noireBindings[0] is not {Index:0,Movie:426,TriggerIndex:null})
                    throw new InvalidDataException("Noire layer lacks its final movie426 destruction");
                return room with {CinematicDestroys=noireBindings};
            }
            if(resources.BudgetPolicy.IsClient110&&room.CinematicEntry is null
                &&LocalWisdomStory.Layer(definition,room)&&room.Monsters.Any(m=>m.BlocksRoom)
                &&TryBindClient110ScriptedEntry(room) is {} entryProof)
                room=room with {CinematicEntry=entryProof};
            if(room.Monsters.IsEmpty||!room.MapAliases.IsEmpty||room.CinematicLayer is not null&&room.ScriptTransfer is null
                ||room.Monsters.Any(m=>m.Code==107000909))return room;
            bool upperTerminal=definition.Id==100000175&&definition.MazeIndex==1
                &&definition.QuestConnections.SetEquals([6413])&&room.MapId==100000443&&room.X==0&&room.Y==0;
            var key=(room.MapId,upperTerminal);
            if(!_maps.TryGetValue(key,out var bindings))_maps.Add(key,bindings=Prepare(room,upperTerminal));
            return bindings.IsEmpty?room:room with {CinematicDestroys=bindings};
        }).ToImmutableArray();
        if(rooms.SequenceEqual(definition.Rooms))return definition;
        return definition with {Rooms=rooms,Start=rooms.Single(r=>r.X==definition.Start.X&&r.Y==definition.Start.Y),
            ResourceHash=Hash(definition.ResourceHash+"\n"+string.Join('\n',rooms.SelectMany(r=>r.CinematicDestroys.Select(rule=>$"{r.X},{r.Y},{r.MapId}:{rule}"))
                .Concat(rooms.Where(r=>r.CinematicLayer is not null).SelectMany(r=>r.CinematicLayer!.CinematicDestroys.Select(rule=>$"layer:{r.X},{r.Y},{r.CinematicLayer!.MapId}:{rule}")))
                .Concat(resources.BudgetPolicy.IsClient110?rooms.Where(r=>r.CinematicEntry is not null).Select(r=>$"entry:{r.X},{r.Y},{r.MapId}:{r.CinematicEntry!.MapId}:{r.CinematicEntry.Movie}:{r.CinematicEntry.Hash}"):[]))) };
    }
    // 110CN 剧情房若在 [ON START MAP] 直接播含 [CHANGE MAP] 且无 [DESTROY] 的过场电影切入 layered 层，
    // 基座内的阻塞怪永远不会由客户端上报死亡；在启动期核对地图/ACT/CMT 资源并绑定 CinematicEntry 放行切层。
    private LocalDungeonCinematicClearProof? TryBindClient110ScriptedEntry(LocalDungeonRoom room)
    {
        if(room.CinematicLayer is not {} layer||!_index.Entries.TryGetValue(room.MapId,out string? mapPath))return null;
        int scriptBudget=resources.BudgetPolicy.MaxScriptBytes;
        string map;
        try{map=resources.ReadDungeonMapText(mapPath,scriptBudget);}
        catch(Exception error) when(error is FileNotFoundException or InvalidDataException){return null;}
        var reference=All(map,@"^\[basic action\]\s*`([^`]+)`");
        if(reference.Count!=1)return null;
        string relative=reference[0].Groups[1].Value.Replace('\\','/');
        if(relative.StartsWith('/')||relative.Split('/').Any(p=>p is ".." or "." or "")||relative.Contains(':'))return null;
        string actionPath=mapPath[..(mapPath.LastIndexOf('/')+1)]+relative;
        string action;
        try{action=resources.ReadText(actionPath,scriptBudget);}
        catch(Exception error) when(error is FileNotFoundException or InvalidDataException){return null;}
        var behaviors=All(action,@"\[BEHAVIOR\](.*?)\[/BEHAVIOR\]");
        foreach(Match trigger in All(action,@"\[TRIGGER\](.*?)\[/TRIGGER\]"))
        {
            string body=trigger.Groups[1].Value;
            if(!body.Contains("[ON START MAP]",StringComparison.Ordinal))continue;
            var target=Regex.Match(body,@"\[DO BEHAVIOR\]\s*(?:`ME`|\[ME\])\s*(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            if(!target.Success||!int.TryParse(target.Groups[1].Value,out int behaviorIndex)||behaviorIndex<0||behaviorIndex>=behaviors.Count)continue;
            var cinematic=Regex.Match(behaviors[behaviorIndex].Groups[1].Value,@"\[CINEMATIC\]\s*(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            if(!cinematic.Success||!uint.TryParse(cinematic.Groups[1].Value,out uint movie)||movie==0||!_movies.Entries.TryGetValue(movie,out string? moviePath))continue;
            string movieText;
            try{movieText=resources.ReadText(moviePath,scriptBudget);}
            catch(Exception error) when(error is FileNotFoundException or InvalidDataException){return null;}
            if(movieText.Contains("[CHANGE MAP]",StringComparison.Ordinal)&&!movieText.Contains("[DESTROY]",StringComparison.Ordinal))
            {
                string proofHash=Hash(string.Join('\n',"client110-scripted-entry",mapPath,Hash(map),actionPath,Hash(action),moviePath,Hash(movieText)));
                return new(layer.MapId,movie,proofHash);
            }
        }
        return null;
    }
    private ImmutableArray<LocalDungeonCinematicDestroyRule> WeiyangTerminal(LocalDungeonRoom room)
    {
        var terminal=Prepare(room.CinematicLayer!,false);
        if(terminal.Length!=1||terminal[0] is not {Index:0,Movie:400000065,TriggerIndex:null})
            throw new InvalidDataException("Weiyang introduction lacks its final movie400000065 destruction");
        string moviePath=_movies.Entries[400000065],movie=resources.ReadText(moviePath,Budget);
        var destroys=All(movie,@"\[DESTROY\]\s*(.*?)\[/DESTROY\]");
        if(destroys.Count!=1||!Regex.IsMatch(destroys[0].Groups[1].Value,@"\A\s*\[IS SHOW DIE\]\s*0\s*\[IS REWARD\]\s*0\s*\z"))
            throw new InvalidDataException("Weiyang cinematic terminal must remain a hidden zero-reward destruction");
        string mapPath=_index.Entries[room.MapId],map=resources.ReadDungeonMapText(mapPath,Budget);
        var references=All(map,@"^\[basic action\]\s*`([^`]+)`");
        if(references.Count!=1||references[0].Groups[1].Value!="Action/Story_CMT_01_03.act")
            throw new InvalidDataException("Weiyang introduction transition action changed");
        string actionPath=mapPath[..(mapPath.LastIndexOf('/')+1)]+references[0].Groups[1].Value;
        string action=resources.ReadText(actionPath,Budget);
        var triggers=All(action,@"^\[TRIGGER\]\s*(.*?)^\[/TRIGGER\]");
        var behaviors=All(action,@"^\[BEHAVIOR\]\s*(.*?)^\[/BEHAVIOR\]");
        if(triggers.Count!=1||behaviors.Count!=1
            ||!Regex.IsMatch(triggers[0].Groups[1].Value,@"\A\s*\[ON START MAP\]\s*\[DO BEHAVIOR\]\s*(?:`ME`|\[ME\])\s*0\s*\z")
            ||!Regex.IsMatch(behaviors[0].Groups[1].Value,@"\A\s*\[CINEMATIC\]\s*400000064\s*\z"))
            throw new InvalidDataException("Weiyang introduction transition trigger changed");
        string transitionPath=_movies.Entries[400000064],transition=resources.ReadText(transitionPath,Budget);
        var maps=All(transition,@"^\[MAP\]\s*(\d+)\s*");
        var changes=All(transition,@"^\[CHANGE MAP\]\s*(.*?)^\[/CHANGE MAP\]");
        if(maps.Count!=1||maps[0].Groups[1].Value!="400000709"||changes.Count!=1
            ||!Regex.IsMatch(changes[0].Groups[1].Value,@"\A\s*\[X MIN\]\s*778\s*\[X MAX\]\s*778\s*\[Y MIN\]\s*337\s*\[Y MAX\]\s*337\s*\[Z MIN\]\s*0\s*\[Z MAX\]\s*0\s*\[CHARACTER VIEW\]\s*1\s*\z"))
            throw new InvalidDataException("Weiyang introduction transition movie changed");
        return [terminal[0] with {Hash=Hash(string.Join('\n',terminal[0].Hash,mapPath,Hash(map),actionPath,Hash(action),transitionPath,Hash(transition)))}];
    }
    private LocalDungeonRoom CaptiveBeliever(LocalDungeonRoom room)
    {
        if(room.Monsters.Length!=10||room.Monsters[9] is not {Code:61103,Type:0,Dummy:false,AiScriptIndex:null})return room;
        string mapPath=_index.Entries[room.MapId],map=resources.ReadDungeonMapText(mapPath,Budget);
        var reference=All(map,@"^\[basic action\]\s*`([^`]+)`");
        if(reference.Count!=1||reference[0].Groups[1].Value.Replace('\\','/')!="Action/53363.act")return room;
        string actionPath=mapPath[..(mapPath.LastIndexOf('/')+1)]+"Action/53363.act";
        string action=resources.ReadText(actionPath,Budget);
        const string expected="[TRIGGER] [LIMIT] 1 [DELAY DO BEHAVIOR] [ME] 0 100 [/TRIGGER] "
            +"[BEHAVIOR] [CINEMATIC] 202 [/BEHAVIOR] [TRIGGER] [ON END CINEMATIC] 202 "
            +"[WHICH] [MONSTER] [CHECKUP] [IS INDEX] 61103 [/IS INDEX] [/CHECKUP] "
            +"[DO BEHAVIOR] [CHECKUP OBJECT] 1 [/TRIGGER] [BEHAVIOR] [DESTROY] [/BEHAVIOR]";
        if(Regex.Replace(action,@"\s+"," ",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2)).Trim()!=expected)return room;
        string moviePath=_movies.Entries[202],movie=resources.ReadText(moviePath,Budget);
        // This destruction belongs to the ACT's movie-end trigger, rather than
        // a DESTROY inside the movie. Freeze that exact chain; reason7 alone
        // never authorizes an ordinary monster's removal.
        var rule=new LocalDungeonCinematicDestroyRule(9,202,null,
            Hash(string.Join('\n',mapPath,Hash(map),actionPath,Hash(action),moviePath,Hash(movie))));
        return room with {CinematicDestroys=[rule]};
    }
    private ImmutableArray<LocalDungeonCinematicDestroyRule> Prepare(LocalDungeonRoom room,bool upperTerminal)
    {
        string mapPath=_index.Entries[room.MapId],map=resources.ReadDungeonMapText(mapPath,Budget);
        var reference=All(map,@"^\[basic action\]\s*`([^`]+)`");
        if(reference.Count!=1)return [];
        string relative=reference[0].Groups[1].Value.Replace('\\','/');
        if(relative.StartsWith('/')||relative.Split('/').Any(p=>p is ".." or "." or "")||relative.Contains(':'))return [];
        string actionPath=mapPath[..(mapPath.LastIndexOf('/')+1)]+relative;
        string action;
        try{action=resources.ReadText(actionPath,Budget);}catch(FileNotFoundException){return [];}
        var behaviors=All(action,@"^\[BEHAVIOR\]\s*(.*?)^\[/BEHAVIOR\]");
        var placements=All(map,@"^\[monster\]\s*(.*?)^\[/monster\]");
        if(placements.Count!=1)return [];
        var rows=All(placements[0].Groups[1].Value,@"(\d+)\s+(\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(\d+)\s+(\d+)\s+(?:`[^`]+`\s*)+");
        if(rows.Count!=room.Monsters.Count(m=>m.AiScriptIndex is null))return [];
        var rules=new Dictionary<byte,LocalDungeonCinematicDestroyRule>();var ambiguous=new HashSet<byte>();
        foreach(Match trigger in All(action,@"^\[TRIGGER\]\s*(.*?)^\[/TRIGGER\]"))
        {
            string text=trigger.Groups[1].Value;
            var start=All(text,@"\A\s*(?:\[LIMIT\]\s*1\s*)?\[ON START MAP\]\s*\[DO BEHAVIOR\]\s*(?:`ME`|\[ME\])\s*(\d+)\s*\z");
            var dead=All(text,@"\A\s*(?:\[LIMIT\]\s*1\s*)?\[WHICH\]\s*\[MONSTER\]\s*\[CHECKUP\]\s*\[IS INDEX\]\s*(\d+)\s*\[/IS INDEX\]\s*\[HP\]\s*\[=\]\s*0\s*\[%\]\s*\[/CHECKUP\]\s*\[DO BEHAVIOR\]\s*(?:`ME`|\[ME\])\s*(\d+)\s*\z");
            int? characterEntry=FirstAwakeningEntryBehavior(room.MapId,text);
            int? delayedEntry=DelayedEntryBehavior(text);
            // 剧情房开场电影：ON START MAP -> [LIMIT] 1 -> CINEMATIC，电影结尾用
            // GROUP DESTROY 销毁整房对象（如斯卡萨之巢 3327 电影544）。
            var startCinematic=All(text,@"\A\s*\[ON START MAP\]\s*\[LIMIT\]\s*1\s*\[WHICH\]\s*\[CHARACTER\]\s*\[DO BEHAVIOR\]\s*(?:`ME`|\[ME\])\s*(\d+)\s*\z");
            // HP 阈值触发：某只怪血量降到 N POINT 以下时播电影（如 AT-5T 56021
            // HP<=10 触发电影2211），电影结尾同样是 GROUP DESTROY。
            var hpCinematic=All(text,@"\A\s*(?:\[LIMIT\]\s*1\s*)?\[WHICH\]\s*\[MONSTER\]\s*\[CHECKUP\]\s*\[IS INDEX\]\s*(\d+)\s*\[/IS INDEX\]\s*\[HP\]\s*\[<=\]\s*(\d+)\s*\[POINT\]\s*\[/CHECKUP\]\s*\[DO BEHAVIOR\]\s*(?:`ME`|\[ME\])\s*(\d+)\s*\z");
            if(start.Count+dead.Count+(characterEntry is null?0:1)+(delayedEntry is null?0:1)+startCinematic.Count+hpCinematic.Count!=1)continue;
            if(startCinematic.Count==1||hpCinematic.Count==1)
            {
                int groupBehavior;
                if(startCinematic.Count==1)
                {
                    if(!int.TryParse(startCinematic[0].Groups[1].Value,out groupBehavior))continue;
                }
                // [IS INDEX] 后面跟的是怪物 code（如 56021），不是生成行号：
                // 只用来确认房间确实生成了这只非 AI 脚本的怪。
                else if(!int.TryParse(hpCinematic[0].Groups[3].Value,out groupBehavior)
                    ||!uint.TryParse(hpCinematic[0].Groups[1].Value,out uint hpTriggerCode)
                    ||!room.Monsters.Any(m=>m.Code==hpTriggerCode&&m.AiScriptIndex is null))continue;
                if(groupBehavior<0||groupBehavior>=behaviors.Count)continue;
                var cinematic=All(behaviors[groupBehavior].Groups[1].Value,@"\A\s*\[CINEMATIC\]\s*(\d+)\s*\z");
                if(cinematic.Count!=1||!uint.TryParse(cinematic[0].Groups[1].Value,out uint groupMovie)||groupMovie==0
                    ||!_movies.Entries.TryGetValue(groupMovie,out string? groupMoviePath))continue;
                string groupMovieText=resources.ReadText(groupMoviePath,Budget);
                var groupMaps=All(groupMovieText,@"^\[MAP\]\s*(\d+)\s*");
                if(groupMaps.Count!=1||uint.Parse(groupMaps[0].Groups[1].Value)!=room.MapId)continue;
                string groupHash=Hash(string.Join('\n',mapPath,Hash(map),actionPath,Hash(action),groupMoviePath,Hash(groupMovieText)));
                // GROUP DESTROY 一次性销毁整组：组内每个成员都是一条独立规则。
                // 只绑 [IS SHOW DIE] 0 的成员 —— 它们上报零行 owner=FFFF reason7；
                // SHOW DIE 1 的成员上报 reason0（普通死亡形状），不能按脚本移除处理。
                foreach(Match group in All(groupMovieText,
                    @"\[ACTOR\]\s*\[TYPE\]\s*\[GROUP\](.*?)\[GROUP INFO\](.*?)\[/GROUP INFO\](.*?)\[/ACTOR\](.*?)\[DESTROY\]\s*\[IS SHOW DIE\]\s*([01])\s*(?:\[IS REWARD\]\s*[01]\s*)?\[/DESTROY\]"))
                {
                    if(group.Groups[5].Value!="0")continue;
                    foreach(Match member in All(group.Groups[2].Value,@"\[ACTOR\]\s*\[TYPE\]\s*\[MONSTER\]\s*\[INDEX\]\s*(\d+)"))
                    {
                        if(!byte.TryParse(member.Groups[1].Value,out byte memberIndex)||memberIndex>=rows.Count
                            ||room.Monsters[memberIndex].AiScriptIndex is not null
                            ||room.Monsters[memberIndex].Code==107000909
                            ||rows[memberIndex].Groups[1].Value!=room.Monsters[memberIndex].Code.ToString())continue;
                        var memberRule=new LocalDungeonCinematicDestroyRule(memberIndex,groupMovie,null,groupHash);
                        if(rules.TryGetValue(memberIndex,out var memberPrior)&&memberPrior!=memberRule)ambiguous.Add(memberIndex);
                        else rules[memberIndex]=memberRule;
                    }
                }
                // 同一部电影在组销毁之外还可能有单片 [ACTOR]…[DESTROY]（如 2211 的
                // dummy 63821）。组没覆盖到的生成行仍按单片规则绑定。
                foreach(Match destroy in All(groupMovieText,
                    @"\[ACTOR\]\s*\[TYPE\]\s*\[MONSTER\]\s*\[INDEX\]\s*(\d+)\s*\[POS\]\s*(-?\d+)\s+(-?\d+)\s*\[/ACTOR\]\s*\[DESTROY\]\s*\[IS SHOW DIE\]\s*([01])\s*(?:\[IS REWARD\]\s*[01]\s*)?\[/DESTROY\]"))
                {
                    if(destroy.Groups[4].Value!="0")continue;
                    if(!byte.TryParse(destroy.Groups[1].Value,out byte singleIndex)||singleIndex>=rows.Count
                        ||room.Monsters[singleIndex].AiScriptIndex is not null
                        ||room.Monsters[singleIndex].Code==107000909
                        ||rows[singleIndex].Groups[1].Value!=room.Monsters[singleIndex].Code.ToString())continue;
                    var singleRule=new LocalDungeonCinematicDestroyRule(singleIndex,groupMovie,null,groupHash);
                    if(rules.TryGetValue(singleIndex,out var singlePrior)&&singlePrior!=singleRule)ambiguous.Add(singleIndex);
                    else rules[singleIndex]=singleRule;
                }
                continue;
            }
            byte? dependency=null;int behavior;
            if(dead.Count==1)
            {
                uint code=uint.Parse(dead[0].Groups[1].Value);var targets=room.Monsters.Select((m,i)=>(m,i)).Where(r=>r.m.Code==code&&r.m is {Type:3,Dummy:false,AiScriptIndex:null}).ToArray();
                if(targets.Length!=1)continue;dependency=checked((byte)targets[0].i);behavior=int.Parse(dead[0].Groups[2].Value);
            }
            else behavior=characterEntry??delayedEntry??int.Parse(start[0].Groups[1].Value);
            if(behavior>=behaviors.Count)continue;
            string behaviorPattern=characterEntry is not null
                ?@"\A\s*\[CINEMATIC\]\s*(\d+)\s*\[NAME HIDE ON\]\s*\z"
                :@"\A\s*\[CINEMATIC\]\s*(\d+)\s*(?:\[KILL ALL MONSTER NOT BOSS\]\s*)?\z";
            var movieRef=All(behaviors[behavior].Groups[1].Value,behaviorPattern);
            if(movieRef.Count!=1||!uint.TryParse(movieRef[0].Groups[1].Value,out uint movieId)||movieId==0||!_movies.Entries.TryGetValue(movieId,out string? moviePath))continue;
            string movie=resources.ReadText(moviePath,Budget);var movieMaps=All(movie,@"^\[MAP\]\s*(\d+)\s*");
            if(movieMaps.Count!=1||uint.Parse(movieMaps[0].Groups[1].Value)!=room.MapId)continue;
            foreach(Match destroy in All(movie,@"\[ACTOR\]\s*\[TYPE\]\s*\[MONSTER\]\s*\[INDEX\]\s*(\d+)\s*\[POS\]\s*(-?\d+)\s+(-?\d+)\s*\[/ACTOR\]\s*\[DESTROY\]\s*\[IS SHOW DIE\]\s*([01])\s*(?:\[IS REWARD\]\s*[01]\s*)?\[/DESTROY\]"))
            {
                // In movie5108, SHOW DIE 1 actors emit ordinary reason0 deaths.
                // Bind only the hidden removal that emits the strict reason7 report.
                if((characterEntry is not null||delayedEntry is not null)&&destroy.Groups[4].Value!="0")continue;
                if(!byte.TryParse(destroy.Groups[1].Value,out byte index)||index>=rows.Count||index==dependency
                    ||room.Monsters[index].AiScriptIndex is not null||room.Monsters[index].Code==107000909
                    ||room.Monsters[index].Code==107009972&&!(upperTerminal&&index==0&&movieId==13803&&dependency is null
                        &&room.Monsters[index] is {Level:100,Type:3,Dummy:true,BlocksRoom:true})
                    ||rows[index].Groups[1].Value!=room.Monsters[index].Code.ToString())continue;
                var rule=new LocalDungeonCinematicDestroyRule(index,movieId,dependency,Hash(string.Join('\n',mapPath,Hash(map),actionPath,Hash(action),moviePath,Hash(movie))));
                if(rules.TryGetValue(index,out var prior)&&prior!=rule)ambiguous.Add(index);else rules[index]=rule;
            }
        }
        return rules.Where(pair=>!ambiguous.Contains(pair.Key)).OrderBy(pair=>pair.Key).Select(pair=>pair.Value).ToImmutableArray();
    }
}
