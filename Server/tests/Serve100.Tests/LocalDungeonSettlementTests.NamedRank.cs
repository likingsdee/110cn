using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;
internal static partial class LocalDungeonSettlementTests
{
    private static readonly LocalDungeonRankExperienceRate RankRates=LocalDungeonExperienceCatalog.ParseRank(
        "[clear rank exp bonusrate]\n0.05 0.1 0.12 0.15 0.2", "[rank grade]\n99 90 80 60 50 30 20 10\n[/rank grade]");
    private sealed class RankedExp : ILocalDungeonClearExperienceCatalog
    {
        public LocalDungeonClearExperienceRate ClearExperience=>new(new('E',64),1);
        public LocalDungeonRankExperienceRate RankExperience=>RankRates;
    }
    private static Task NamedRankRules()
    {
        var d=new LocalDungeonDefinition(9,1,0,0,0,new(0,0,1,[]));
        foreach(uint code in new uint[]{50000,50003,51000,56000,60000})
            Check.True(LocalDungeonNamedExperienceRules.IsNamed(d,new(code,11,0)));
        foreach(uint code in new uint[]{49999,51001,55999,60001,3})
            Check.True(!LocalDungeonNamedExperienceRules.IsNamed(d,new(code,11,0)));
        Check.True(!LocalDungeonNamedExperienceRules.IsNamed(d,new(50000,11,3)));
        Check.True(!LocalDungeonNamedExperienceRules.IsNamed(d,new(50000,11,0){Dummy=true}));
        Check.True(!LocalDungeonNamedExperienceRules.IsNamed(d,new(50000,11,0){AiScriptIndex=0}));
        Check.True(!LocalDungeonNamedExperienceRules.IsNamed(d with {UsesOrdinaryRewards=false},new(50000,11,0)));
        Check.True(LocalDungeonNamedExperienceRules.IsNamed(d with {NamedMonsterCodes=[42]},new(42,11,0)));
        Check.True(LocalDungeonCatalog.ParseNamedMonsters("",_=>true) is null);
        Check.True(LocalDungeonCatalog.ParseNamedMonsters("[named monster]\n42 43",_=>true)!.Value.SequenceEqual(new uint[]{42,43}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseNamedMonsters("[named monster]\n42 42",_=>true));
        ILocalDungeonExperienceCatalog exp=new Exp();
        Check.Equal(60U,exp.Reward(d,new(50000,11,0),11));
        Check.Equal(60U,exp.Reward(d,new(50000,11,1),11)); // Named replaces, never stacks with champion.
        foreach(var (score,award) in new (byte,uint)[]{(0,0),(49,0),(50,50),(59,50),(60,100),(79,100),(80,120),(89,120),(90,150),(98,150),(99,200),(100,200)})
            Check.Equal(award,LocalDungeonClearExperienceRules.RankAward(1000,score,RankRates,0));
        Check.Equal(2791U,LocalDungeonClearExperienceRules.RankAward(13959,99,RankRates,0));
        Check.Equal(0U,LocalDungeonClearExperienceRules.RankAward(uint.MaxValue,99,RankRates,0));
        Check.Equal(1U,LocalDungeonClearExperienceRules.RankAward(100,99,RankRates,ulong.MaxValue-101));
        Check.Throws<InvalidDataException>(()=>LocalDungeonClearExperienceRules.RankAward(100,101,RankRates,0));
        Check.Throws<InvalidDataException>(()=>LocalDungeonExperienceCatalog.ParseRank("[clear rank exp bonusrate]\n0.1", "[rank grade]\n99 90 80 60 50 30 20 10"));
        Check.Throws<InvalidDataException>(()=>LocalDungeonClearExperienceRules.ValidateRank(RankRates with {Grades=[99,90,90,60,50,30,20,10]}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonClearExperienceRules.ValidateRank(RankRates with {Rates=[0,0,0,0,-1]}));
        var expected=new byte[285]; // 269-byte empty gold member plus two native code/EXP rows.
        BinaryPrimitives.WriteUInt32LittleEndian(expected,13959);
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(4),2791);
        expected[139]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(143),594);
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(151),1188);
        expected[155]=2;
        Convert.FromHexString("50C300007B03000053C300007B030000").CopyTo(expected,159);
        expected[175]=1;expected[219]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(221),13959);
        Check.Bytes(expected,LocalDungeonSettlementPackets.ClearReward(12177,594,0,1188,clearExperience:13959,rankExperience:2791,
            namedExperience:[new(50000,891),new(50003,891)]));
        Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ClearReward(1,0,0,0,namedExperience:[new(50000,1),new(50000,1)]));
        return Task.CompletedTask;
    }
    private static LocalDungeonPlayResultCommand RankedPlay(byte score=99)
    {var body=Play().CompleteBody.ToArray();body[10]=score;return new(score,body.ToImmutableArray());}
    private static byte[] NamedRankGoldVector(uint gold)
    {
        var old=GoldRewardVector(60,0,0,80,gold);var expected=new byte[old.Length+8];
        old.AsSpan(0,159).CopyTo(expected);old.AsSpan(159).CopyTo(expected.AsSpan(167));
        expected[0]=140;expected[4]=28;expected[155]=1;
        Convert.FromHexString("50C300003C000000").CopyTo(expected,159);return expected;
    }
    private static LocalDungeonSettlementExecutor RankedExecutor(Fixture f,ILocalAssetsStore? store=null)
        =>new(f.Store,store??f.Store,new FoundationExecutor(),clearExperience:new RankedExp(),progression:new LocalGameplayRulesTests.ProgressionCatalog());
    private static async Task<LocalDungeonSettlementOutcome> RankedResult(Fixture f,byte score=99)
        =>(LocalDungeonSettlementOutcome)f.Apply(await RankedExecutor(f).ExecuteAsync(RankedPlay(score),f.Context,default)).Outcome!;
    private static async Task<Fixture> NamedFixture(string name)
    {
        var f=await Seed(name,new(0,0,901,[new(50000,1,0),new(12,1,3)]));
        try
        {
            await Kill(f,402);await Kill(f,403);await Execute(f,Boss());return f;
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    private static async Task NamedRankStorage()
    {
        await using var f=await NamedFixture("named-rank");Check.Equal(140UL,f.Account.Selected!.Gameplay.Progression.Experience);
        long revision=f.Assets.Revision;
        await Sql(f,"CREATE TRIGGER rank_fail BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rank rollback'");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await RankedResult(f)).Result);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(140UL,f.Account.Selected.Gameplay.Progression.Experience);
        await Sql(f,"DROP TRIGGER rank_fail");
        var result=await RankedResult(f);Check.Equal(LocalDungeonSettlementStatus.Completed,result.Result);
        Check.Equal(140U,result.Receipt!.ClearExperienceAward);Check.Equal(28U,result.Receipt.RankExperienceAward);
        Check.Equal(308UL,f.Account.Selected.Gameplay.Progression.Experience);
        Check.True(result.Receipt.NamedExperience!.Value.SequenceEqual(new[]{new LocalDungeonNamedExperience(50000,60)}));
        var cold=await f.ColdStoreAsync();f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        revision=f.Assets.Revision;
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await RankedResult(f)).Result);Check.Equal(revision,f.Assets.Revision);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await RankedResult(f,90)).Result);Check.Equal(308UL,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Throws<InvalidDataException>(()=>LocalDungeonClearExperienceRules.Validate(result.Receipt with {RankExperienceAward=29},f.Run));
        await using var unknown=await NamedFixture("named-rank-unknown");var cause=new IOException("Rank COMMIT response lost");
        var effect=await RankedExecutor(unknown,new UnknownStore(unknown.Store,cause)).ExecuteAsync(RankedPlay(),unknown.Context,default);
        using(var prepared=effect.Prepared!)
        {try{prepared.Commit();throw new InvalidDataException("Expected unknown COMMIT");}catch(IOException actual){Check.True(ReferenceEquals(cause,actual));}}
        cold=await unknown.ColdStoreAsync();unknown.Account=await cold.ReadLocalEntryAsync(unknown.Account.OwnerGuid,unknown.Account.Epoch,default);unknown.Assets=await cold.ReadAssetsAsync(unknown.Account,default);
        Check.Equal(308UL,unknown.Account.Selected!.Gameplay.Progression.Experience);Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await RankedResult(unknown)).Result);
        await using var legacy=await ClearFixture("rank-legacy");await Execute(legacy,RankedPlay());
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await RankedResult(legacy)).Result);Check.Equal(100UL,legacy.Account.Selected!.Gameplay.Progression.Experience);
    }
}
