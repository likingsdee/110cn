using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private ImmutableArray<LocalDungeonDefinition> PrepareEndGuide(ResourceIndex worlds,ResourceIndex dungeons,ResourceIndex maps,ResourceIndex monsters)
    {
        string worldPath=worlds.Entries[WatcherGate],path=dungeons.Entries[WatcherTerminalDungeon];
        string dummyPath=monsters.Entries[LocalWatcherRules.EndGuideTerminal];
        const string parametersPath="contents/2021/thewatcherofcrack/etc/thewatcherofcrack.etc";
        string world=resources.ReadText(worldPath,Budget),text=resources.ReadText(path,Budget),parameters=resources.ReadText(parametersPath,Budget);
        string dummy=resources.ReadText(dummyPath,Budget),procPath=EndGuideProcPath(dummyPath,dummy);
        string proc=resources.ReadText(procPath,Budget);
        var selectors=ParseSkySelector(world).Where(r=>r.Dungeon==WatcherTerminalDungeon).ToArray();
        var indices=Regex.Matches(proc,@"(?ims)^\[IS INDEX\]\s*(.*?)^\[/IS INDEX\]").Select(m=>Numbers(m.Groups[1].Value)).ToArray();
        bool hasBreakInCheck=proc.Contains("`BREAK_IN_MONSTER`",StringComparison.Ordinal)
            ||(proc.Contains("[COMPARE VAR]",StringComparison.Ordinal)&&proc.Contains("[==]",StringComparison.Ordinal)&&proc.Contains("[!=]",StringComparison.Ordinal));
        if(selectors.Length!=1||selectors[0].InProgress||selectors[0].Quest!=12483
            ||!Block(dummy,"category").Contains("`[unbeatable]`",StringComparison.Ordinal)
            ||!new[]{"`item`","`gold`","`exp`"}.All(v=>Block(dummy,"drop restriction").Contains(v,StringComparison.Ordinal))
            ||!LocalGameplayResourceText.Section(dummy,"proc action").Trim('`',' ','\r','\n','\t').Equals("Action/Proc.act",StringComparison.OrdinalIgnoreCase)
            ||indices.Length!=2||!indices[0].SequenceEqual(new long[]{109013262})
            ||!indices[1].SequenceEqual(new long[]{109013271,109013265,109013266,109013267,109013268,109013269})
            ||!hasBreakInCheck||!proc.Contains("`BEHAVIOR_STATE`",StringComparison.Ordinal)
            ||Regex.Matches(proc,@"(?im)^\[DESTROY\]\s*$").Count!=1
            ||!Numbers(Block(parameters,"certain epic drop boss map index")).SequenceEqual(new long[]{100003473,100003503}))
            throw new InvalidDataException("Terminal Guide selector, guaranteed boss or native destruction source differs");
        var tickets=LocalWatcherTicketCatalog.Prepare(resources,WatcherTerminalDungeon);
        string hash=WatcherHash(string.Join('\n',LocalWatcherRules.EndGuidePolicy,resources.Probe(worldPath).Sha256,resources.Probe(path).Sha256,
            resources.Probe(parametersPath).Sha256,resources.Probe(dummyPath).Sha256,resources.Probe(procPath).Sha256,tickets.Hash));
        var metadata=ParseWatcherResources(text,parameters,tickets,hash,id=>monsters.Entries.ContainsKey(id),true);
        var mazes=Regex.Split(text,@"(?im)^\[maze info\]\s*$").Skip(1).ToArray();
        if(mazes.Length!=8||mazes.Any(m=>Scalar(m,"maze chance rate",-1)!=5000))throw new InvalidDataException("Terminal Guide requires eight original maze weights");
        var mapHashes=new SortedDictionary<uint,string>();
        string Map(uint id){string p=maps.Entries[id];mapHashes[id]=resources.Probe(p).Sha256;return resources.ReadDungeonMapText(p,Budget);}
        var result=ImmutableArray.CreateBuilder<LocalDungeonDefinition>();
        for(int i=0;i<8;i++)
        {
            var d=ParseDefinition(WatcherTerminalDungeon,text,Map,id=>monsters.Entries.ContainsKey(id),i,mainline:true)
                ??throw new InvalidDataException("Terminal Guide maze is missing");
            LocalMainlineDungeonCatalog.RequireReachable(d);
            var boss=d.Rooms.Single(r=>r.X==d.BossX&&r.Y==d.BossY);
            if(d.Rooms.Length!=11||d.Start.Monsters.Length!=0||!d.QuestConnections.IsEmpty||d.EntryFatigueCost!=8||d.RoomFatigueCost!=0||!d.HellDungeon
                ||boss.MapId!=(i<4?100003473U:100003503U)||boss.Monsters.Count(m=>m.Code==LocalWatcherRules.EndGuideGuardian)!=1
                ||d.Rooms.Sum(r=>r.Monsters.Count(m=>m.Code==LocalWatcherRules.EndGuideTerminal))!=1)
                throw new InvalidDataException("Terminal Guide room graph or guardian differs");
            var rooms=d.Rooms.Select(r=>r with {Monsters=r.Monsters.Select(m=>m.Code==LocalWatcherRules.EndGuideTerminal?m with {Dummy=true}:m).ToImmutableArray()}).ToImmutableArray();
            var prepared=d with {Rooms=rooms,Start=rooms.Single(r=>r.X==d.Start.X&&r.Y==d.Start.Y),EntryTicketCount=27};
            ValidateEndGuideDefinition(prepared);result.Add(prepared);
        }
        string combined=WatcherHash(hash+"\n"+string.Join('\n',mapHashes.Select(r=>$"{r.Key}:{r.Value}"))+"\n"+string.Join('\n',result.Select(d=>d.ResourceHash)));
        metadata=metadata with {Hash=combined};
        return result.Select(d=>d with {Watcher=metadata,ResourceHash=WatcherHash(combined+"\n"+d.ResourceHash)}).ToImmutableArray();
    }
    internal static string EndGuideProcPath(string path,string dummy)
    {
        path=path.Replace('\\','/');
        string action=LocalGameplayResourceText.Section(dummy,"proc action").Trim('`',' ','\r','\n','\t');
        if(!action.Equals("Action/Proc.act",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Terminal Guide proc source differs");
        return LocalGameplayResourceText.Path(path[..(path.LastIndexOf('/')+1)]+action,"contents");
    }
    internal static void ValidateEndGuideDefinition(LocalDungeonDefinition definition)
    {
        var rooms=definition.Rooms;var bosses=rooms.Where(r=>r.X==definition.BossX&&r.Y==definition.BossY).ToArray();
        if(definition.Id!=WatcherTerminalDungeon||definition.MazeIndex>=8||!definition.AllowsOrdinaryMonsterDrops||!definition.DisableClearReward
            ||bosses.Length!=1||bosses[0].MapId!=(definition.MazeIndex<4?100003473U:100003503U))
            throw new InvalidDataException("Terminal Guide cannot deliver its guaranteed reward or no-card clear");
        var guardian=new LocalDungeonMonster(LocalWatcherRules.EndGuideGuardian,135,0);
        var terminal=new LocalDungeonMonster(LocalWatcherRules.EndGuideTerminal,135,3){Dummy=true};
        if(rooms.Sum(r=>r.Monsters.Count(m=>m.Code==guardian.Code))!=1||rooms.Sum(r=>r.Monsters.Count(m=>m.Code==terminal.Code))!=1
            ||bosses[0].Monsters.SingleOrDefault(m=>m.Code==guardian.Code)!=guardian||bosses[0].Monsters.SingleOrDefault(m=>m.Code==terminal.Code)!=terminal)
            throw new InvalidDataException("Terminal Guide guardian or destruction actor differs from its exact boss room source");
    }
    internal static byte EndGuideMaze(uint draw)=>draw<40000?(byte)(draw/5000):throw new InvalidDataException("Terminal Guide maze draw exceeds source weights");
    private static LocalDungeonDefinition SelectEndGuide(ImmutableArray<LocalDungeonDefinition> definitions,uint seed)
    {
        const ulong bound=40000;ulong threshold=unchecked(0UL-bound)%bound;
        for(uint counter=0;counter<128;counter++)
        {
            byte[] bytes=Encoding.UTF8.GetBytes(FormattableString.Invariant($"LocalTerminalGuideMaze/v1\n{definitions[0].Watcher!.Hash}\n{seed}\n{counter}"));
            ulong value=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(bytes));
            if(value>=threshold)return definitions[EndGuideMaze((uint)(value%bound))];
        }
        throw new InvalidDataException("Terminal Guide maze sampling exhausted its bounded attempts");
    }
}
