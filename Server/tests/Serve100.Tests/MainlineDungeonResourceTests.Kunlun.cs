using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    public static IEnumerable<(string,Func<Task>)> KunlunCases()
    {yield return("Kunlun world30 admits only its three declared ordinary dungeons and preserves level gate and difficulty refusals",KunlunAdmission);}
    public static IEnumerable<(string,Func<Task>)> KunlunFullCases()
    {yield return("Kunlun actual PVF three dungeons retain actors fatigue party limits and durable entry traversal settlement return",ActualKunlun);}

    private static Task KunlunAdmission()
    {
        const string world="[dungeon]\n3200 -1 3201 -1 3202 -1 9617 [in progress] 7942\n[/dungeon]\n";
        var worlds=new Dictionary<int,string>{{30,world},{20,world}};
        var ids=new HashSet<uint>();LocalMainlineDungeonCatalog.IncludeKunlun(worlds,ids);
        Check.True(ids.SetEquals([3200U,3201U,3202U]));
        var quests=new Quests();
        var catalog=LocalMainlineDungeonCatalog.Parse(worlds,ids,new HashSet<ushort>(),quests,
            _=>"[minimum required level]\n84\n[basis level]\n87\n[limit party count]\n3\n"+Maze(100),_=>Room,_=>true);
        var actor=Character(quests,false) with {Level=84};
        Check.True(catalog.Available(30,actor).SequenceEqual(new uint[]{3200,3201,3202}));
        Check.True(catalog.Available(20,actor).IsEmpty);
        Check.True(catalog.Available(30,actor with {Level=83}).IsEmpty);
        Check.True(catalog.Available(30,actor with {Gameplay=actor.Gameplay with {Initialized=false}}).IsEmpty);
        foreach(uint id in ids)
        {
            var definition=catalog.Get(30,id,actor,0,[],0)!;
            Check.Equal((byte)3,definition.MaximumPartyMembers);Check.True(definition.QuestConnections.IsEmpty);
            Check.True(catalog.Get(30,id,actor,0,[],1) is null);
            Check.True(catalog.Get(20,id,actor,0,[],0) is null);
        }
        ids.Clear();LocalMainlineDungeonCatalog.IncludeKunlun(new Dictionary<int,string>{{20,world}},ids);Check.Equal(0,ids.Count);
        ids.Clear();LocalMainlineDungeonCatalog.IncludeKunlun(new Dictionary<int,string>{{30,"[dungeon]\n3200 [in progress] 7942 3201 -1 9999 -1\n[/dungeon]\n"}},ids);
        Check.True(ids.SetEquals([3201U]));
        return Task.CompletedTask;
    }

    private static async Task ActualKunlun()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var catalog=new LocalDungeonCatalog(resources,quests);
        var actor=TownRouteCatalogTests.Character(84) with {Gameplay=LocalGameplayProfile.Empty with {Initialized=true}};
        Check.True(catalog.AvailableForCharacter(30,actor).SequenceEqual(new uint[]{3200,3201,3202}));
        Check.True(!catalog.AvailableForCharacter(20,actor).Any(id=>id is >=3200 and <=3202));
        Check.True(!catalog.AvailableForCharacter(30,actor with {Level=83}).Any(id=>id is >=3200 and <=3202));
        foreach(var (id,count,start,boss,code,multiplier) in new (uint,int,uint,uint,uint,decimal)[]
            {(3200,5,38115,38119,69037,1.14m),(3201,5,38120,38124,69033,1.14m),(3202,4,38125,38128,69761,1.69m)})
        {
            var definition=catalog.GetForCharacter(30,id,actor,0,[],0)
                ??throw new InvalidOperationException("Kunlun ordinary definition must be prepared before admission");
            Check.Equal((byte)84,definition.MinimumLevel);Check.Equal((byte)87,definition.BasisLevel);
            Check.Equal((byte)3,definition.MaximumPartyMembers);Check.Equal((ushort)8,definition.EntryFatigueCost);
            Check.Equal((ushort)0,definition.RoomFatigueCost);Check.Equal(multiplier,definition.ExperienceMultiplier);
            Check.True(!definition.DisableDrops&&!definition.DisableClearReward&&!definition.DisableExperience&&definition.UsesOrdinaryRewards);
            Check.Equal(count,definition.Rooms.Length);Check.Equal(start,definition.Start.MapId);
            var terminal=definition.Rooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY);
            Check.Equal(boss,terminal.MapId);Check.Equal(code,terminal.Monsters.Single(m=>m.Type==3).Code);
            Check.True(definition.Rooms.All(room=>!room.Monsters.IsEmpty));
            await LocalDungeonSettlementTests.KunlunTransactions(definition,catalog);
        }
    }
}
