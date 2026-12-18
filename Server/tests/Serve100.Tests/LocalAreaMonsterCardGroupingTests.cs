using Serve100.Infrastructure.Resources;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalAreaMonsterCardGroupingTests
{
    private const string Source="""
        [monster card group]
        [worlds]
        [world]
        [index]
        49
        [base drop ratio]
        143
        [card item list]
        100 600 101 400
        [/card item list]
        [/world]
        [world]
        [index]
        183
        [base drop ratio]
        154
        [card item list]
        200 200 201 720
        [/card item list]
        [/world]
        [world]
        [index]
        185
        [base drop ratio]
        154
        [card item list]
        200 200 201 720
        [/card item list]
        [exclude dungeon index]
        100000007 10 11
        [/exclude dungeon index]
        [/world]
        [/worlds]
        [dungeons]
        [dungeon]
        [index]
        100000151
        [base drop ratio]
        154
        [card item list]
        200 200 201 720
        [/card item list]
        [/dungeon]
        [/dungeons]
        [/monster card group]
        """;

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Area monster-card grouping keeps world and dungeon scopes and repeated payloads",ParseScopes);
        yield return ("Area monster-card grouping rejects malformed or repeated scopes",RejectMalformed);
        yield return ("Area monster-card grouping rolls the bound Ghent pool on the existing million scale",RollGhentPool);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Actual PVF area monster-card grouping prepares all scoped pools",ActualResources);
        yield return ("Actual PVF dungeon drop preparation reads all three card tables and marks shared zero rows",ActualDungeonDropPreparation);
    }

    private static Task ParseScopes()
    {
        var catalog=LocalAreaMonsterCardGroupingCatalog.Parse(Source);
        Check.Equal(4,catalog.GroupCount);
        Check.Equal(4,catalog.ItemCount);
        Check.True(catalog.Groups.Count(row=>row.Scope=="world")==3);
        Check.True(catalog.Groups.Count(row=>row.Scope=="dungeon")==1);
        Check.True(catalog.Groups.Single(row=>row.Scope=="world"&&row.Index==185).ExcludedDungeonIndexes.SequenceEqual(new uint[]{100000007,10,11}));
        Check.True(catalog.ItemIds.SetEquals(new uint[]{100,101,200,201}));
        Check.True(catalog.ItemIdsForScope("world",183).SetEquals(new uint[]{200,201}));
        Check.True(catalog.ItemIdsForScope("dungeon",100000151).SetEquals(new uint[]{200,201}));
        Check.True(catalog.Hash.Length==64);
        return Task.CompletedTask;
    }

    private static Task RejectMalformed()
    {
        Check.Throws<InvalidDataException>(()=>LocalAreaMonsterCardGroupingCatalog.Parse(Source.Replace("[base drop ratio]\n143","[base drop ratio]\n-1")));
        Check.Throws<InvalidDataException>(()=>LocalAreaMonsterCardGroupingCatalog.Parse(Source.Replace("[index]\n183","[index]\n49")));
        Check.Throws<InvalidDataException>(()=>LocalAreaMonsterCardGroupingCatalog.Parse(Source.Replace("100 600 101 400","100 0 101 400")));
        Check.Throws<InvalidDataException>(()=>LocalAreaMonsterCardGroupingCatalog.Parse(Source.Replace("[/card item list]","[/card item list]\n[unknown]\n1",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }

    private static Task RollGhentPool()
    {
        string source=Source.Replace("[base drop ratio]\n143","[base drop ratio]\n1000000",StringComparison.Ordinal);
        var templates=new[]{
            new LocalItemTemplate(100,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,new('A',64))
                {MonsterCard=true,WeaponQualification=LocalWeaponQualification.None},
            new LocalItemTemplate(101,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,new('B',64))
                {MonsterCard=true,WeaponQualification=LocalWeaponQualification.None},
            new LocalItemTemplate(200,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,new('D',64))
                {MonsterCard=true,WeaponQualification=LocalWeaponQualification.None},
            new LocalItemTemplate(201,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,new('E',64))
                {MonsterCard=true,WeaponQualification=LocalWeaponQualification.None}
        };
        var catalog=LocalAreaMonsterCardGroupingCatalog.Parse(source,templates);
        var room=new LocalDungeonRoom(0,0,100,[new(1,5,0)]);
        var definition=new LocalDungeonDefinition(100000002,1,0,0,0,room)
            {Rooms=[room],ResourceHash=new('C',64)};
        var run=new LocalDungeonState(Guid.Parse("12345678-1234-5678-90ab-1234567890ab"),1,1,
            LocalDungeonPhase.Ready,183,[],definition,7)
            {RunId=Guid.Parse("87654321-4321-8765-4321-abcdefabcdef"),Room=room,ActorFirst=402};
        var reward=catalog.Roll(run,402,room.Monsters[0]);
        Check.Equal(1,reward.Length);
        Check.True(reward[0].Template is {MonsterCard:true,TemplateId:100 or 101});
        Check.Equal(1U,reward[0].StackCount);
        return Task.CompletedTask;
    }

    private static Task ActualResources()
    {
        using var configuration=Serve100.Host.EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(configuration.PvfPath,configuration.ClientProfilePath);
        var items=new LocalPvfItemTemplates(resources);
        var catalog=LocalAreaMonsterCardGroupingCatalog.Prepare(resources,items);
        Check.Equal(5,catalog.GroupCount);
        Check.Equal(34,catalog.ItemCount);
        Check.True(catalog.Groups.Any(row=>row.Scope=="world"&&row.Index==49));
        Check.True(catalog.Groups.Any(row=>row.Scope=="dungeon"&&row.Index==100000151));
        return Task.CompletedTask;
    }

    private static Task ActualDungeonDropPreparation()
    {
        using var configuration=Serve100.Host.EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(configuration.PvfPath,configuration.ClientProfilePath);
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var dungeons=new LocalDungeonCatalog(resources,quests);var definitions=dungeons.PreparedDefinitions();
        var items=new LocalPvfItemTemplates(resources);
        items.Prepare(quests.All.SelectMany(quest=>quest.DropRules).Select(rule=>rule.Template).Distinct());
        var drops=new LocalDungeonDropCatalog(resources,items);drops.Prepare(definitions);
        Check.Equal(5,drops.AreaMonsterCardGroupCount);
        Check.Equal(34,drops.AreaMonsterCardItemCount);
        Check.Equal(605,drops.IndependentCardEntryCount);
        Check.Equal(20,drops.IndependentCardAreaReferenceCount);
        return Task.CompletedTask;
    }
}
