using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private static LocalCharacter MemoryLandCharacter()=>GhentCharacter() with
    {
        Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=LocalQuestState.Empty with
            {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12143,1)}}
    };
    private static Task MemoryLandAdmission()
    {
        const string world="[dungeon]\n100000177 [is clear quest] 12143\n100000176 [is clear quest] 12143\n[/dungeon]\n";
        const string guide="[dungeon info]\n[dungeon index]\n100000177\n[difficulty]\n1\n[necessary questindex]\n12143\n[fatigue]\n8\n[/dungeon info]\n"
            +"[dungeon info]\n[dungeon index]\n100000177\n[difficulty]\n2\n[necessary questindex]\n12143\n[fatigue]\n8\n[/dungeon info]\n";
        string dungeon=GhentDungeon.Replace("\n96\n","\n98\n",StringComparison.Ordinal).Replace("1 1 0 0 0","0 1 1 0 0",StringComparison.Ordinal);
        var catalog=LocalDungeonCatalog.ParseFarmingResources(world,guide,dungeon,_=>Room,_=>true,100000177,184);
        var c=MemoryLandCharacter();
        Check.True(catalog.AvailableForCharacter(184,c).SequenceEqual(new[]{100000177U}));
        Check.True(catalog.AvailableForCharacter(183,c).IsEmpty);
        foreach(byte difficulty in new byte[]{1,2})
        foreach(uint seed in new uint[]{0,1,2})
        {
            var d=catalog.GetForCharacter(184,100000177,c,0,[],difficulty,seed)!;
            Check.Equal(difficulty,d.Difficulty);Check.Equal((byte)(seed%2),d.MazeIndex);
            Check.Equal((ushort)8,d.EntryFatigueCost);Check.Equal((ushort)0,d.RoomFatigueCost);
            Check.True(catalog.PreparedDefinitions().Any(p=>p.MatchesPreparedVariant(d)));
        }
        foreach(byte difficulty in new byte[]{0,3,4,255})Check.True(catalog.GetForCharacter(184,100000177,c,0,[],difficulty) is null);
        Check.True(catalog.AvailableForCharacter(184,c with {Level=97}).IsEmpty);
        Check.True(catalog.AvailableForCharacter(184,c with {Gameplay=c.Gameplay with {Quests=LocalQuestState.Empty}}).IsEmpty);
        Check.True(catalog.AvailableForCharacter(184,c with {Gameplay=c.Gameplay with {Initialized=false}}).IsEmpty);
        Check.True(catalog.GetForCharacter(184,100000176,c,0,[],1) is null);
        foreach(string bad in new[]{guide.Replace("12143","12142",StringComparison.Ordinal),guide.Replace("\n8\n","\n1\n",StringComparison.Ordinal),guide+guide,
            guide.Replace("[difficulty]\n2","[difficulty]\n0",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseFarmingResources(world,bad,dungeon,_=>Room,_=>true,100000177,184));
        return Task.CompletedTask;
    }
    private static void MemoryLandActual(PvfResourceProvider resources,LocalDungeonCatalog catalog,LocalDungeonDropCatalog drops,
        LocalDungeonPaidCardRewardCatalog paid)
    {
        var prepared=catalog.PreparedDefinitions().Single(d=>d.Id==100000177);
        Check.Equal(11,prepared.Rooms.Length);Check.Equal(56,prepared.Rooms.Sum(r=>r.Monsters.Length));
        Check.True(prepared.Rooms.SelectMany(r=>r.Monsters).All(m=>m.Level==135));
        Check.True(drops.PreparedLevels.Contains(135));
        var c=MemoryLandCharacter();var evidence=new List<object>();
        foreach(byte difficulty in new byte[]{1,2})
        {
            var d=catalog.GetForCharacter(184,100000177,c,0,[],difficulty)!;
            Check.Equal(difficulty,d.Difficulty);Check.Equal((byte)98,d.MinimumLevel);
            Check.Equal((ushort)8,d.EntryFatigueCost);Check.Equal((ushort)0,d.RoomFatigueCost);
            var combatRoom=d.Rooms.First(r=>!r.Monsters.IsEmpty);
            var run=new LocalDungeonState(Guid.NewGuid(),1,c.Id,LocalDungeonPhase.Ready,184,[100000177],d)
                {RunId=Guid.NewGuid(),ActorFirst=402,Room=combatRoom,RewardLevel=100};
            _=drops.Roll(run,LocalDungeonNavigation.ActorBase(run),combatRoom.Monsters[0]);
            _=paid.Plan(run with {DungeonCleared=true},1);
            evidence.Add(new{d.Id,d.Difficulty,d.ResourceHash,Rooms=d.Rooms.Length,d.MinimumLevel,d.EntryFatigueCost,d.RoomFatigueCost,ClientUI="NOT_OBSERVED"});
        }
        Check.True(catalog.GetForCharacter(184,100000177,c,0,[],0) is null);
        File.WriteAllText(Path.Combine(Program.Work,"memory-land-resources.json"),JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}));
    }
}
