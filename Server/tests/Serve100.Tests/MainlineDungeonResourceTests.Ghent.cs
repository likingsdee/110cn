using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private const string GhentWorld="[dungeon]\n100000002 [is clear quest] 12121\n[/dungeon]\n";
    private const string GhentGuide="[dungeon info]\n[dungeon index]\n100000002\n[difficulty]\n0\n[necessary questindex]\n12121\n[fatigue]\n8\n[/dungeon info]\n"
        +"[dungeon info]\n[dungeon index]\n100000002\n[difficulty]\n1\n[necessary questindex]\n12121\n[fatigue]\n8\n[/dungeon info]\n";
    private static string GhentDungeon=>"[minimum required level]\n96\n[basis level]\n135\n[difficulty level]\n1 1 0 0 0\n[use fatigue only start dungeon]\n8\n[/use fatigue only start dungeon]\n"+Maze(100)+Maze(200);
    private static LocalCharacter GhentCharacter()=>TownRouteCatalogTests.Character(100,12121) with
        {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=LocalQuestState.Empty with
            {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12121,1)}}};
    private static Task GhentAdmission()
    {
        var catalog=LocalDungeonCatalog.ParseFarmingResources(GhentWorld,GhentGuide,GhentDungeon,_=>Room,_=>true);
        var c=GhentCharacter();
        Check.True(catalog.AvailableForCharacter(183,c).SequenceEqual(new[]{100000002U}));
        Check.True(catalog.AvailableForCharacter(182,c).IsEmpty);
        foreach(byte difficulty in new byte[]{0,1})
        foreach(uint seed in new uint[]{0,1,2,3})
        {
            var definition=catalog.GetForCharacter(183,100000002,c,0,[],difficulty,seed)!;
            Check.Equal((byte)(seed%2),definition.MazeIndex);Check.Equal(difficulty,definition.Difficulty);
            Check.Equal((ushort)8,definition.EntryFatigueCost);Check.Equal((ushort)0,definition.RoomFatigueCost);
            Check.Equal((byte)135,definition.Rooms[0].Monsters[0].Level);
            Check.True(catalog.PreparedDefinitions().Any(d=>d.MatchesPreparedVariant(definition)));
            Check.True(!catalog.PreparedDefinitions().Any(d=>d.MatchesPreparedVariant(definition with {EntryFatigueCost=0})));
            Check.Equal(difficulty,LocalDungeonPackets.Info(new(definition.Id,definition.MazeIndex,definition.BossX,definition.BossY,
                definition.Start.X,definition.Start.Y,definition.Start.MapId,seed,[]){Difficulty=difficulty})[4]);
        }
        foreach(byte difficulty in new byte[]{2,3,4,255})Check.True(catalog.GetForCharacter(183,100000002,c,0,[],difficulty) is null);
        Check.True(catalog.GetForCharacter(183,100000002,c with {Level=95},0,[],0) is null);
        Check.True(catalog.AvailableForCharacter(183,c with {Gameplay=c.Gameplay with {Initialized=false}}).IsEmpty);
        Check.True(catalog.AvailableForCharacter(183,c with {Gameplay=c.Gameplay with {Quests=LocalQuestState.Empty}}).IsEmpty);
        foreach(string guide in new[]{GhentGuide.Replace("12121","12122",StringComparison.Ordinal),GhentGuide.Replace("\n8\n","\n1\n",StringComparison.Ordinal),
            GhentGuide.Replace("[difficulty]\n1","[difficulty]\n2",StringComparison.Ordinal),GhentGuide+GhentGuide})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseFarmingResources(GhentWorld,guide,GhentDungeon,_=>Room,_=>true));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseFarmingResources(GhentWorld,GhentGuide,
            GhentDungeon.Replace("`BBEE`","`AAAA`",StringComparison.Ordinal),_=>Room,_=>true));
        return Task.CompletedTask;
    }
    private static void GhentActual(PvfResourceProvider resources,LocalDungeonCatalog catalog,LocalDungeonDropCatalog drops,
        LocalDungeonPaidCardRewardCatalog paid)
    {
        var rows=catalog.PreparedDefinitions().Where(d=>d.Id==100000002).OrderBy(d=>d.MazeIndex).ToArray();
        Check.Equal(4,rows.Length);Check.Equal(40,rows.Sum(d=>d.Rooms.Length));
        Check.True(drops.PreparedLevels.Contains(135));
        var c=GhentCharacter();var gold=new LocalDungeonCardRewardCatalog(resources);gold.Prepare();
        var evidence=new List<object>();
        foreach(byte difficulty in new byte[]{0,1})
        for(uint seed=0;seed<4;seed++)
        {
            var d=catalog.GetForCharacter(183,100000002,c,0,[],difficulty,seed)!;
            Check.Equal((byte)seed,d.MazeIndex);Check.Equal(difficulty,d.Difficulty);
            Check.Equal((ushort)8,d.EntryFatigueCost);Check.Equal((ushort)0,d.RoomFatigueCost);
            var boss=d.Rooms.Single(r=>r.X==d.BossX&&r.Y==d.BossY);
            Check.True(boss.Monsters.Any(m=>m.Type==3));
            Check.True(d.Rooms.SelectMany(r=>r.Monsters).All(m=>m.Level==135&&m.AiScriptIndex is null));
            var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,183,[100000002],d,seed)
                {RunId=Guid.NewGuid(),ActorFirst=402,Room=boss,RewardLevel=100,DungeonCleared=true};
            for(int i=0;i<boss.Monsters.Length;i++)
            {
                ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run)+i));
                var rolled=drops.Roll(run,actor,boss.Monsters[i]);
                Check.True(rolled.SequenceEqual(drops.Roll(run,actor,boss.Monsters[i])));
            }
            var free=gold.Plan(run,10);Check.True(free.Gold>0);Check.Equal(free,gold.Plan(run,10));
            var paidPlan=paid.Plan(run,10);Check.Equal(JsonSerializer.Serialize(paidPlan),JsonSerializer.Serialize(paid.Plan(run,10)));
            evidence.Add(new {d.Id,d.MazeIndex,d.Difficulty,d.ResourceHash,Rooms=d.Rooms.Length,Monsters=d.Rooms.Sum(r=>r.Monsters.Length),
                FreeGold=free.Gold,FreePolicy=free.Policy,PaidCost=paidPlan.Cost,PaidUnavailable=paidPlan.UnavailableReason,ClientUI="NOT_OBSERVED"});
        }
        File.WriteAllText(Path.Combine(Program.Work,"ghent-palace-resources.json"),JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}));
    }
}
