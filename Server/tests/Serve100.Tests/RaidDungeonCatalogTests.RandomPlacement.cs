using System.Collections.Immutable;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class RaidDungeonCatalogTests
{
    // Synthetic source vectors verify the local policy and shared parser;
    // the full resource case separately reads the actual six PVF entries.
    private const string DynamicDeclaration="\n[random boss map]\n[boss index]\n52\n[/boss index]\n[coordinates]\n0 0 0 0\n[/coordinates]\n[/random boss map]";
    private static LocalDungeonCatalog.SirocoRandomBossLayout LocalPlacement(string? text=null,string? map=null,
        string? monsterHash=null,Func<uint,bool>? knownMonster=null,Func<uint,string?>? objectTypes=null,byte raid=6,uint id=100000236)
        =>LocalDungeonCatalog.ParseSirocoLocalRandomBossDefinition(raid,id,text??Flat+DynamicDeclaration,
            code=>code is 101 or 102?map??Map:throw new InvalidDataException("Missing synthetic map"),knownMonster??(code=>code is 51 or 52),_=>monsterHash??new('B',64),null,objectTypes??(_=>null));
    private static IEnumerable<(string,Func<Task>)> PlacementCases()
    {
        yield return("Siroco guide hard and squad random layouts preserve the explicit indexed placement policy",()=>{
            foreach(uint id in new uint[]{100000348,100000359,100000360,100000361,100000362,100000370,
                100000392,100000403,100000404,100000405,100000406,100000414,
                100000452,100000463,100000464,100000465,100000466,100000474})
            {
                var layout=LocalPlacement(id:id);
                Check.Equal(id,layout.Definition.Id);Check.Equal(2,layout.FinalBlockingType3Count);
                Check.True(layout.Definition.Start.Monsters.Select(m=>m.Code).SequenceEqual(new uint[]{51,52}));
            }
            foreach(uint id in new uint[]{100000347,100000393,100000453,100000473})
                Check.Throws<InvalidDataException>(()=>LocalPlacement(id:id));
            return Task.CompletedTask;
        });
        yield return("Siroco local placement appends a source boss and preserves every existing static actor",()=>{
            var value=LocalPlacement();var room=value.Definition.Start;
            Check.Equal(0,value.CoordinateRow);Check.Equal(new LocalRaidRandomBossCoordinates(0,0,0,0),value.OriginalRaw);
            Check.Equal(1,value.ExistingType3Count);Check.Equal(1,value.ExistingBlockingType3Count);
            Check.Equal(2,value.FinalType3Count);Check.Equal(2,value.FinalBlockingType3Count);
            Check.Equal(51U,room.Monsters[0].Code);Check.Equal(52U,room.Monsters[1].Code);
            Check.True(room.Monsters.All(monster=>monster.Type==3&&monster.BlocksRoom&&!monster.Dummy));
            Check.True(!value.Definition.UsesOrdinaryRewards&&!value.Definition.UsesOrdinaryMonsterDrops);
            Check.Equal((ushort)0,value.Definition.EntryFatigueCost);Check.Equal((ushort)0,value.Definition.RoomFatigueCost);
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseRaidDefinition(6,100000236,Flat+DynamicDeclaration,_=>Map,code=>code is 51 or 52));
            return Task.CompletedTask;
        });
        yield return("Siroco local placement identity binds original text map and indexed boss template",()=>{
            var value=LocalPlacement();
            Check.True(value.Definition.ResourceHash!=LocalPlacement(text:Flat+DynamicDeclaration+"\n").Definition.ResourceHash);
            Check.True(value.Definition.ResourceHash!=LocalPlacement(map:Map+"\n").Definition.ResourceHash);
            Check.True(value.Definition.ResourceHash!=LocalPlacement(monsterHash:new('C',64)).Definition.ResourceHash);
            Check.Equal(value.Definition.ResourceHash,LocalPlacement().Definition.ResourceHash);
            return Task.CompletedTask;
        });
        yield return("Siroco local placement rejects malformed foreign dangling duplicate and disconnected sources",()=>{
            foreach(string text in new[]{Flat,Flat+DynamicDeclaration+DynamicDeclaration,
                Flat.Replace("`boss` 0 0 101","`boss` 0 0 101\n`unknown conditional map` 0 0 999",StringComparison.Ordinal)+DynamicDeclaration,
                Flat.Replace("`boss` 0 0 101","`boss` 0 0 101 999",StringComparison.Ordinal)+DynamicDeclaration,
                Flat.Replace("[boss map]\n0 0","[boss map]\n",StringComparison.Ordinal)+DynamicDeclaration,
                Flat.Replace("[boss map]\n0 0","[boss map]\n0",StringComparison.Ordinal)+DynamicDeclaration,
                Flat+DynamicDeclaration.Replace("0 0 0 0","0 0 0 0 9 9 0 0",StringComparison.Ordinal),
                Flat+DynamicDeclaration.Replace("0 0 0 0","0 0 9 9",StringComparison.Ordinal),
                "[maze info]\n"+Flat+DynamicDeclaration})
                Check.Throws<InvalidDataException>(()=>LocalPlacement(text));
            Check.Throws<InvalidDataException>(()=>LocalPlacement(raid:3));Check.Throws<InvalidDataException>(()=>LocalPlacement(id:301));
            Check.Throws<InvalidDataException>(()=>LocalPlacement(knownMonster:code=>code==51));
            Check.Throws<InvalidDataException>(()=>LocalPlacement(objectTypes:code=>code==52?"[map object]":null));
            Check.Throws<InvalidDataException>(()=>LocalPlacement(map:Map.Replace("51 1","52 1",StringComparison.Ordinal)));
            Check.Throws<InvalidDataException>(()=>LocalPlacement(monsterHash:"not-a-source-hash"));
            var disconnected=Flat.Replace("[size]\n1 1","[size]\n2 1",StringComparison.Ordinal)
                .Replace("`boss` 0 0 101","`boss` 0 0 101\n`map` 1 0 102",StringComparison.Ordinal)+DynamicDeclaration;
            Check.Throws<InvalidDataException>(()=>LocalPlacement(disconnected));
            return Task.CompletedTask;
        });
        yield return("Siroco local placement materializes all connected coordinate tuples and selects deterministically by seed",()=>{
            const string multiGrid="""
                [minimum required level]
                100
                [basis level]
                100
                [size]
                2 2
                [greed]
                `JJMMDDGG`
                [map specification]
                `map` 0 0 101
                `boss` 1 0 102
                `map` 0 1 101
                `boss` 1 1 102
                [/map specification]
                [start map]
                0 0
                [/start map]
                [boss map]
                1 0
                [/boss map]
                [random boss map]
                [boss index]
                52
                [/boss index]
                [coordinates]
                0 0 1 0 0 1 1 1 1 0 0 1
                [/coordinates]
                [/random boss map]
                """;
            var single=LocalPlacement(multiGrid,map:"[monster]\n[/monster]\n");
            var all=LocalDungeonCatalog.ParseSirocoLocalRandomBossDefinitions(6,100000236,multiGrid,
                code=>code is 101 or 102?"[monster]\n[/monster]\n":throw new InvalidDataException("Missing map"),
                code=>code==52,_=>new('B',64),null,_=>null);
            Check.Equal(3,all.Length);
            Check.Equal(single.Definition.ResourceHash,all[0].Definition.ResourceHash);
            Check.Equal(3,all.Select(item=>item.Definition.ResourceHash).Distinct().Count());
            var expectedCoords=new[]
            {
                new LocalRaidRandomBossCoordinates(0,0,1,0),
                new LocalRaidRandomBossCoordinates(0,1,1,1),
                new LocalRaidRandomBossCoordinates(1,0,0,1)
            };
            for(int row=0;row<expectedCoords.Length;row++)
            {
                var expected=expectedCoords[row];
                var item=all[row];
                Check.Equal(row,item.CoordinateRow);
                Check.Equal(expected,item.OriginalRaw);
                Check.Equal(expected.RawA,item.Definition.Start.X);
                Check.Equal(expected.RawB,item.Definition.Start.Y);
                Check.Equal(expected.RawC,item.Definition.BossX);
                Check.Equal(expected.RawD,item.Definition.BossY);
                Check.Equal(1,item.Definition.Rooms.SelectMany(r=>r.Monsters).Count(m=>m.Code==52&&m.BlocksRoom));
                var bossRoom=item.Definition.Rooms.Single(r=>r.X==expected.RawC&&r.Y==expected.RawD);
                Check.Equal(52U,bossRoom.Monsters.Single().Code);
            }
            var variants=all.Select((item,idx)=>new Serve100.Game.LocalRaidDungeonDefinition(
                6,0,100000236,new((char)('1'+idx),64),item.Definition,item.Policy)).ToImmutableArray();
            var root=variants[0] with {Variants=variants};
            for(uint seed=0;seed<9;seed++)
            {
                var chosen=root.ForSeed(seed);
                Check.Equal(variants[(int)(seed%3)],chosen);
            }
            var staticDef=new Serve100.Game.LocalRaidDungeonDefinition(6,0,100000231,new('9',64),all[0].Definition,null);
            Check.True(ReferenceEquals(staticDef,staticDef.ForSeed(12345)));
            // Duplicate static boss in a non-zero candidate room still fails closed.
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseSirocoLocalRandomBossDefinitions(6,100000236,multiGrid,
                code=>code==102?"[monster]\n52 1 0 100 200 0 1 1 `[fixed]` `[boss]`\n[/monster]\n":"[monster]\n[/monster]\n",
                code=>code==52,_=>new('B',64),null,_=>null));
            return Task.CompletedTask;
        });
    }
}
