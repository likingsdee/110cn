using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class RaidDungeonCatalogTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Siroco top-level static layout preserves the original source without granting ordinary access",TopLevel);
        yield return("Explicit ordinary raid maze keeps the existing parser while disabling ordinary rewards and fatigue",ExplicitMaze);
        yield return("Raid layout source hash binds original text and indexed map without a synthetic maze prefix",SourceIdentity);
        yield return("Raid static parser refuses dynamic or empty boss and ambiguous incomplete layout",Rejected);
        yield return("Raid static parser validates real map monster and complete conditional grammar",References);
        yield return("Raid random boss declarations preserve typed raw coordinates and reject residual references",RandomBoss);
        yield return("Legacy raids (Anton/Luke/Fiendwar) support heart boss, destroy-object clear, coin override and fallbacks",LegacyRaidsSupport);
        foreach(var test in PlacementCases())yield return test;
    }
    private const string Flat="""
        [minimum required level]
        100
        [basis level]
        100
        [size]
        1 1
        [greed]
        `AA`
        [map specification]
        `boss` 0 0 101
        [/map specification]
        [start map]
        0 0
        [/start map]
        [boss map]
        0 0
        [/boss map]
        """;
    private const string Map="[monster]\n51 1 0 100 200 0 1 1 `[fixed]` `[boss]`\n[/monster]\n";
    private static LocalDungeonDefinition Parse(string? text=null,byte raid=6,Func<uint,string>? readMap=null,Func<uint,bool>? knownMonster=null)
        =>LocalDungeonCatalog.ParseRaidDefinition(raid,301,text??Flat,readMap??(id=>id==101?Map:throw new InvalidDataException("missing synthetic map")),knownMonster??(id=>id==51));
    private static Task TopLevel()
    {
        var value=Parse();Check.Equal(301U,value.Id);Check.Equal((byte)0,value.MazeIndex);
        Check.Equal(101U,value.Start.MapId);Check.Equal((byte)100,value.MinimumLevel);Check.Equal(1,value.Rooms.Length);
        Check.Equal(51U,value.Start.Monsters.Single().Code);Check.True(value.Start.Monsters.Single().BlocksRoom);
        Check.True(LocalDungeonCatalog.ParseDefinition(301,Flat,_=>Map,id=>id==51) is null);
        Check.Throws<InvalidDataException>(()=>Parse(raid:3));Check.Throws<InvalidDataException>(()=>Parse(raid:7));
        return Task.CompletedTask;
    }
    private static Task ExplicitMaze()
    {
        foreach(byte raid in new byte[]{3,6,7})
        {
            var value=Parse("[maze info]\n"+Flat,raid);
            Check.Equal(101U,value.Start.MapId);Check.True(!value.UsesOrdinaryRewards);Check.True(!value.UsesOrdinaryMonsterDrops);
            Check.Equal((ushort)0,value.EntryFatigueCost);Check.Equal((ushort)0,value.RoomFatigueCost);
        }
        return Task.CompletedTask;
    }
    private static Task SourceIdentity()
    {
        var value=Parse();
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(Flat)));
        Span<byte> map=stackalloc byte[4];BinaryPrimitives.WriteUInt32LittleEndian(map,101);hash.AppendData(map);
        hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(Map)));
        Check.Equal(Convert.ToHexString(hash.GetHashAndReset()),value.ResourceHash);
        Check.True(value.ResourceHash!=Parse("[maze info]\n"+Flat).ResourceHash);
        return Task.CompletedTask;
    }
    private static Task Rejected()
    {
        foreach(string invalid in new[]{Flat+"\n[size]\n1 1",Flat+"\n[/random boss map]",Flat+"\n  [/random boss map]",
            Flat+"\n[/RANDOM BOSS MAP]",Flat.Replace("[/map specification]","",StringComparison.Ordinal),
            Flat.Replace("[boss map]\n0 0","[boss map]\n4 4",StringComparison.Ordinal),
            Flat+"\n[random boss map]\n[boss index]\n51\n[/boss index]\n[coordinates]\n0 0 0 0\n[/coordinates]\n[/random boss map]"})
            Check.Throws<InvalidDataException>(()=>Parse(invalid));
        Check.Throws<InvalidDataException>(()=>Parse(readMap:_=>"[monster]\n[/monster]"));
        Check.Throws<InvalidDataException>(()=>Parse(raid:9));
        return Task.CompletedTask;
    }
    private static Task References()
    {
        Check.Throws<InvalidDataException>(()=>Parse(knownMonster:_=>false));
        Check.Throws<InvalidDataException>(()=>Parse(readMap:_=>throw new InvalidDataException("missing map")));
        Check.Throws<InvalidDataException>(()=>Parse(readMap:_=>Map.Replace("[/monster]","`unknown condition`\n[/monster]",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }
    private static Task RandomBoss()
    {
        const string block="[random boss map]\n[boss index]\n51\n[/boss index]\n[coordinates]\n0 0 1 0 0 1 1 1\n[/coordinates]\n[/random boss map]";
        var value=LocalRaidDungeonCatalog.ParseRandomBoss(block,id=>id==51)!;
        Check.Equal(51U,value.Monster);Check.Equal(2,value.Coordinates.Length);
        Check.Equal(new LocalRaidRandomBossCoordinates(0,0,1,0),value.Coordinates[0]);
        Check.Equal(new LocalRaidRandomBossCoordinates(0,1,1,1),value.Coordinates[1]);
        Check.True(LocalRaidDungeonCatalog.ParseRandomBoss(Flat,id=>id==51) is null);
        foreach(string invalid in new[]{block+"\n"+block,Flat+"\n  [/random boss map]",Flat+"\n[/RANDOM BOSS MAP]",
            block+"\n"+block.ToUpperInvariant(),block+"\n[RANDOM BOSS MAP] 1\n[/RANDOM BOSS MAP] 1",
            block.Replace("1 1\n","1\n",StringComparison.Ordinal),
            block.Replace("[coordinates]","[unrecognized]",StringComparison.Ordinal),block.Replace("[/boss index]","51\n[/boss index]",StringComparison.Ordinal),
            block.Replace("0 0 1 0","-1 0 1 0",StringComparison.Ordinal),block.Replace("[/coordinates]","[/coordinates]\nresidual",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalRaidDungeonCatalog.ParseRandomBoss(invalid,id=>id==51));
        Check.Throws<InvalidDataException>(()=>LocalRaidDungeonCatalog.ParseRandomBoss(block,_=>false));
        return Task.CompletedTask;
    }
    private static Task LegacyRaidsSupport()
    {
        const string LegacyMaze="[maze info]\n"+Flat;
        foreach(byte raid in new byte[]{0,1,2})
        {
            var normal=Parse(LegacyMaze,raid:raid);
            Check.Equal(101U,normal.Start.MapId);
            Check.True(normal.RaidClearCondition is null);
        }
        // Anton heart dgn=220 restores blocking terminal flag on 65671 even with [change action].
        const string heartMap="[monster]\n65671 1 0 569 306 0 1 1 `[fixed]` `[boss]`\n[/monster]\n";
        var antonHeart=LocalDungeonCatalog.ParseRaidDefinition(0,220,LegacyMaze,id=>id==101?heartMap:throw new InvalidDataException("missing"),
            id=>id==65671,LocalRaidMode.Normal,null,null,code=>code==65671?"[change action]":null);
        Check.True(antonHeart.Start.Monsters.Single().BlocksRoom);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseRaidDefinition(0,219,LegacyMaze,id=>id==101?heartMap:throw new InvalidDataException("missing"),
            id=>id==65671,LocalRaidMode.Normal,null,null,code=>code==65671?"[change action]":null));

        // Luke [clear condition] [destroy object] satisfies layout check via passive object presence.
        const string objMap="[passive object]\n64062 100 200 0\n[/passive object]\n";
        string objDgn=LegacyMaze+"\n[clear condition]\n[destroy object]\n64062 1\n[/clear condition]\n";
        var lukeDestroy=LocalDungeonCatalog.ParseRaidDefinition(1,5063,objDgn,id=>id==101?objMap:throw new InvalidDataException("missing"),_=>false);
        Check.Equal(new LocalEvildomClearCondition(true,64062U,1),lukeDestroy.RaidClearCondition);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseRaidDefinition(1,5063,objDgn,id=>id==101?"":throw new InvalidDataException("missing"),_=>false));

        // Anton dgn=216 duplicate [coin limit] selects last when allowLastOverride=true, while default rejects.
        string dupCoin="[coin limit]\n4\n[coin limit]\n12\n";
        Check.Equal(12,LocalRaidDungeonCatalog.ParseCoinLimit(dupCoin,allowLastOverride:true));
        Check.Throws<InvalidDataException>(()=>LocalRaidDungeonCatalog.ParseCoinLimit(dupCoin));

        // Anton physical fallback table holds the canonical 14 DGNs and 73 maps.
        Check.Equal(14,AntonResourceFallbacks.Dungeons.Count);
        Check.Equal(73,AntonResourceFallbacks.Maps.Count);
        Check.Equal("dungeon/anton/phase2/blackvolcano.dgn",AntonResourceFallbacks.Dungeons[219]);
        Check.Equal("map/220_antonheart/17194(1,0)boss.map",AntonResourceFallbacks.Maps[17194]);
        return Task.CompletedTask;
    }
}
