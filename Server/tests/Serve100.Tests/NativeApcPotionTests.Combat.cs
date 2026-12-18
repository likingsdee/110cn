using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class NativeApcPotionTests
{
    private sealed class SummonExperience : ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>10;}
    private sealed class SummonDrops : ILocalDungeonDropCatalog
    {
        public string Hash=>new('D',64);public int Calls;
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
        {Calls++;return [new(7)];}
    }
    private static async Task SummonCombat()
    {
        const uint item=2600029;
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();var template=PotionTests.Template(item);
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[new LocalAssetGrant(template,1,new(0,0))]);
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var source=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==item);
        var origin=new LocalDungeonRoom(0,0,91364,[new(10,1,0)]);
        var destination=new LocalDungeonRoom(1,0,91365,[new(11,1,3)]);
        var definition=new LocalDungeonDefinition(150,1,0,1,0,origin)
            {Rooms=[origin,destination],ResourceHash=new('A',64),UsesOrdinaryRewards=true};
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,11,[],definition)
            {RunId=Guid.NewGuid(),Room=origin,RewardLevel=1,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        CommandContext Context()=>new(f.Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),f.Account).Add(typeof(LocalAssetsSnapshot),f.Assets).Add(typeof(LocalDungeonState),run)));
        var recoverable=LocalDungeonCheckpoint.Capture(f.Account.Selected!,run);
        Check.True(recoverable.Gameplay.DungeonCheckpoint is not null);
        using(var saved=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,recoverable,f.Assets,default))
        {saved.Commit();f.Account=saved.ProposedAccount;f.Assets=saved.ProposedAssets;}
        // Synthetic independent88 layout: one14-byte F111 row and reason0.
        // Keep capture-specific timestamps, coordinates and raw frames outside Git.
        var bytes=new byte[88];bytes[4]=255;bytes[5]=255;bytes[30]=1;
        Convert.FromHexString("11F1180055000000000000000100").CopyTo(bytes,31);
        LocalDungeonDeathCommand Death(ushort target,ushort apc=24)
        {
            var body=(byte[])bytes.Clone();BinaryPrimitives.WriteUInt32LittleEndian(body,target);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(33),apc);
            return new(target,ushort.MaxValue,body.ToImmutableArray());
        }
        long now=1_000_000;var drops=new SummonDrops();
        var combat=new LocalDungeonCombatExecutor(f.AssetsStore,f.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),
            new SummonExperience(),new FoundationExecutor(),true,drops,clock:()=>now);
        async Task<LocalDungeonCombatOutcome> Execute(LocalDungeonDeathCommand command)
        {
            var effect=await combat.ExecuteAsync(command,Context(),default);using var prepared=effect.Prepared;
            return (LocalDungeonCombatOutcome)(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;
        }
        async Task NoWrite(LocalDungeonDeathCommand command,LocalDungeonCombatStatus wireStatus=LocalDungeonCombatStatus.Rejected)
        {
            string before=await f.ReadFactsAsync();var outcome=await Execute(command);
            Check.Equal(wireStatus,outcome.Result);
            Check.True(!outcome.Apply&&outcome.StateChanges.IsEmpty&&outcome.ExperienceAward==0&&outcome.Drops.IsDefaultOrEmpty);
            Check.Equal(before,await f.ReadFactsAsync());
        }
        await NoWrite(Death(402));
        var catalog=new LocalPvfPotionCatalog(actor=>actor==5405);Check.True(catalog.Prepare(template,CraftedText));
        var potion=new LocalPotionExecutor(f.AssetsStore,catalog,new FoundationExecutor(),()=>now,true);
        var used=await potion.ExecuteAsync(new LocalPotionUseCommand(10,source.Slot,0,27769,item),Context(),default);
        LocalPotionOutcome summoned;
        using(var prepared=used.Prepared!)
        {
            Check.True(prepared is not null);Check.True(run.NativeSummon is null);
            summoned=(LocalPotionOutcome)(prepared!.Commit()??prepared.Success).Outcome!;
        }
        Check.Equal(LocalPotionStatus.Used,summoned.Result);f.Account=summoned.Account;f.Assets=summoned.Assets!;run=summoned.SummonRun!;
        Check.True(f.Account.Selected!.Gameplay.DungeonCheckpoint is null,"summon consumption must atomically retire the older ordinary checkpoint");
        Check.True(run.NativeSummon is {Actor:0});Check.True(!LocalItemRules.All(f.Assets).Any(i=>i.InstanceId==source.InstanceId));
        var originalRun=run;
        foreach(var invalidRun in new[]{run with {NativeSummon=null},run with {RunId=Guid.NewGuid()},run with {InitializedRooms=[]}})
        {run=invalidRun;await NoWrite(Death(402));}
        foreach(var inactiveRun in new[]{originalRun with {Epoch=originalRun.Epoch+1},originalRun with {Owner=Guid.NewGuid()},
            originalRun with {Phase=LocalDungeonPhase.Loading}})
        {
            run=inactiveRun;
            await NoWrite(Death(402),LocalDungeonCombatStatus.Accepted);
        }
        run=originalRun;
        foreach(ushort invalid in new ushort[]{0,402,65535,f.Account.Selected!.Id})await NoWrite(Death(402,invalid));
        foreach(int offset in new[]{31,35,43,82})
        {
            var altered=Death(402).CompleteBody.ToArray();altered[offset]=offset==82?(byte)7:(byte)0;
            await NoWrite(Death(402) with {CompleteBody=altered.ToImmutableArray()});
        }
        var multiple=new byte[102];var single=Death(402).CompleteBody;
        single.AsSpan(0,45).CopyTo(multiple);single.AsSpan()[45..].CopyTo(multiple.AsSpan(59));multiple[30]=2;
        Convert.FromHexString("11F1190001000000000000000100").CopyTo(multiple,45);
        await NoWrite(Death(402) with {CompleteBody=multiple.ToImmutableArray()});
        await f.ExecuteMySqlAsync("CREATE TRIGGER reject_summon_death BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='death rollback'");
        try{await NoWrite(Death(402));Check.Equal((ushort)0,run.NativeSummon!.Actor);}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_summon_death");}
        int rolled=drops.Calls;
        var killed=await Execute(Death(402));Check.Equal(LocalDungeonCombatStatus.Accepted,killed.Result);
        Check.Equal(LocalDungeonSummonRules.Version,killed.ProvenanceVersion);Check.Equal(10U,killed.ExperienceAward);
        f.Account=killed.Account;f.Assets=killed.Assets!;run=killed.Run;Check.Equal((ushort)24,run.NativeSummon!.Actor);
        Check.Equal(rolled+1,drops.Calls);Check.Equal(1,killed.Drops.Length);Check.True(run.ClearedRooms.Contains((0,0)));
        var committed=f.Assets.Receipts[LocalDungeonCombatRules.DeathKey(run,origin,402)];
        var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(committed.Input)!;
        Check.Equal((ushort)24,input.SummonedActor!.Actor);Check.Equal(0, input.CompanionActor);
        foreach(var proof in new[]{input.SummonedActor with {Actor=25},input.SummonedActor with {AuthorizationKey="missing"},
            input.SummonedActor with {ReportedAt=1_900_000}})
            Check.Throws<InvalidDataException>(()=>LocalDungeonSummonRules.ValidateCommitted(input with {SummonedActor=proof},f.Assets,committed.Revision));
        now=1_900_000;
        var replay=await Execute(Death(402));Check.Equal(LocalDungeonCombatStatus.Replay,replay.Result);Check.Equal(rolled+1,drops.Calls);
        Check.Equal(0U,replay.ExperienceAward);
        var conflict=Death(402).CompleteBody.ToArray();conflict[^1]^=1;await NoWrite(Death(402) with {CompleteBody=conflict.ToImmutableArray()});
        run=run with {Room=destination,InitializedRooms=run.InitializedRooms.Add((1,0))};
        await NoWrite(Death(403)); // expired authorization cannot create another death
        now=1_000_100;await NoWrite(Death(403,25)); // one live source cannot switch APC identity
        var boss=await Execute(Death(403));Check.Equal(LocalDungeonCombatStatus.Accepted,boss.Result);
        f.Account=boss.Account;f.Assets=boss.Assets!;run=boss.Run;Check.True(run.DungeonCleared);
        Check.Equal(10U,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,run,origin,402).ExperienceAward);
        Check.Equal(10U,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,run,destination,403).ExperienceAward);
        var reopened=await f.ColdMySqlStoreAsync();var durable=await reopened.ReadAssetsAsync(f.Account,default);
        Check.Equal(3,durable.Receipts.Count);Check.True(LocalItemRules.SameAssets(f.Assets,durable));
        LocalDungeonSummonRules.ValidateCommitted(input,durable,committed.Revision);
        await f.Reconnect(Guid.NewGuid());
        run=run with {Owner=f.Account.OwnerGuid,Epoch=f.Account.Epoch,RunId=Guid.NewGuid(),DeadActors=[]};await NoWrite(Death(403));
    }
}
