using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class OculusBossDropTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()=>[];
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Oculus guide Boss freezes one total split to max-five piles with one weekly allowance and cold-read totals",()=>DropsAndPickup(2));
        yield return("Oculus single authorized GM Boss shares ground qualification with late native death and pickup",()=>DropsAndPickup(6,true));
        yield return("Oculus Boss weekly allowance is shared across modes survives relog rejects orphan facts and renews Thursday",Quota);
        yield return("Oculus Boss death SQL rollback keeps the same stable draw and leaves weekly qualification unconsumed",Rollback);
        yield return("Oculus legacy two-stack death remains readable and exhausts its already-paid week",Legacy);
        yield return("Oculus historical v3 double totals and equipment draw remain readable without rewriting or regrant",HistoricalDouble);
        yield return("Oculus legacy template flag does not block the next exhausted Boss death or alter paid rewards",LegacyTemplateFlag);
        yield return("Oculus Boss reward belongs to its admission week across reset and rejects changed character proof",EntryWeek);
        yield return("Oculus real TCP max-five ground rows publish one total and every actual pickup row",Native);
    }
    private static LocalItemTemplate Template=>new(10312874,LocalItemKind.Stackable,121,176,ushort.MaxValue,28,0,1,ushort.MaxValue,new('D',64));
    private static LocalDungeonState Run(OculusPartyTests.Fixture f)=>f.Owner.Snapshot.Get<LocalDungeonState>()!;
    private static LocalAssetsSnapshot Assets(OculusPartyTests.Fixture f)=>f.Owner.Snapshot.Get<LocalAssetsSnapshot>()!;
    private static uint Count(LocalAssetsSnapshot assets)=>checked((uint)LocalItemRules.All(assets).Where(row=>row.Template.TemplateId==10312874).Sum(row=>(long)row.Count));
    private static ushort Actor(OculusPartyTests.Fixture f)=>LocalDungeonNavigation.ActorBase(Run(f));
    private static LocalDungeonDeathCommand Death(OculusPartyTests.Fixture f)
    {
        ushort actor=Actor(f);var body=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Account.Selected!.Id);body[30]=1;
        return new(actor,f.Account.Selected.Id,body.ToImmutableArray());
    }
    internal static async Task<LocalDungeonCombatOutcome> Kill(OculusPartyTests.Fixture f)
        =>(LocalDungeonCombatOutcome)(await f.Owner.SubmitAsync(Death(f),f.Token)).Outcome!;
    internal static async Task FinalRoom(OculusPartyTests.Fixture f,ushort mode)
    {
        uint dungeon=f.Catalog.Get(mode)!.Dungeon.Id;
        Check.Equal(LocalOculusStatus.Created,((LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalOculusCreateCommand(mode,8,[65],7,true),f.Token)).Outcome!).Result);
        await f.Owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1),f.Token);
        Check.Equal(LocalOculusStatus.StartArmed,((LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalOculusStartCommand(),f.Token)).Outcome!).Result);
        await f.Owner.SubmitAsync(new LocalDungeonSelectCommand(dungeon),f.Token);
        var entered=(LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonEnterCommand(dungeon,true,0){Difficulty=4},f.Token)).Outcome!;
        Check.True(entered.Result==LocalDungeonStatus.EntryStarted,entered.Reason??entered.Result.ToString());
        await f.Owner.SubmitAsync(new LocalDungeonLoadedCommand(),f.Token);
        var normal=await Kill(f);Check.Equal(LocalDungeonCombatStatus.Accepted,normal.Result);Check.True(normal.Drops.IsEmpty);
        Check.Equal(LocalDungeonStatus.RoomStarted,((LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonMoveCommand(1,0),f.Token)).Outcome!).Result);
        await f.Owner.SubmitAsync(new LocalDungeonLoadedCommand(),f.Token);
    }
    internal static async Task<LocalDungeonPickupOutcome> Pickup(OculusPartyTests.Fixture f,uint key)
    {
        var body=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(body,key);
        return (LocalDungeonPickupOutcome)(await f.Owner.SubmitAsync(new LocalDungeonPickupCommand(key,body.ToImmutableArray()),f.Token)).Outcome!;
    }
    internal static void Configure(OculusPartyTests.Fixture f)
    {
        f.BossDropItems=id=>id==10312874?Template:null;
        OculusSettlementTests.BindSoloRewards(f);
    }
    private static async Task<LocalAssetsSnapshot> Cold(OculusPartyTests.Fixture f)
    {
        var store=await f.ColdMySqlStoreAsync();var account=await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        return await store.ReadAssetsAsync(account,f.Token);
    }
    private static async Task Relog(OculusPartyTests.Fixture f)
    {
        var old=f.Owner;await old.DisposeAsync();await f.EntryStore.ReleaseOwnerAsync(old.Id,f.Token);await f.EnterOwner();
    }
    private static LocalOculusBossDropPlan? Plan(OculusPartyTests.Fixture f,LocalAssetsSnapshot? assets=null,
        Func<uint,LocalItemTemplate?>? items=null,Func<uint,uint>? random=null)
    {
        var run=Run(f);var room=run.Room!;
        return LocalOculusBossDropRules.Plan(f.Account,assets??Assets(f),f.Owner.Snapshot.Get<LocalChannelState>(),f.Party,f.Catalog,
            run,room,Actor(f),room.Monsters[0],items??f.BossDropItems!,f.Clock,"",0,random);
    }

    private static async Task DropsAndPickup(ushort mode,bool gm=false)
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
        Configure(f);int draws=0;f.BossDropRandom=upper=>{Check.Equal(6U,upper);return draws++==0?0U:5U;};
        if(gm)f.WrapGameplay=inner=>new LocalGmExecutor(f.AssetsStore,new LocalGameplayRulesTests.QuestCatalog(),_=>null,new LocalGmPolicy(["local"]),inner);
        await f.EnterOwner();await FinalRoom(f,mode);Check.Equal(0,draws);
        var command=Death(f);LocalDungeonCombatOutcome death;
        if(gm)
        {
            var plan=(LocalGmOutcome)(await f.Owner.SubmitAsync(new LocalGmKillPlanCommand(),f.Token)).Outcome!;
            Check.Equal(LocalGmStatus.KillPlanned,plan.Result);Check.Equal(1,plan.KillActors.Length);
            death=(LocalDungeonCombatOutcome)(await f.Owner.SubmitAsync(new LocalGmKillActorCommand(plan.KillRunId,plan.KillActors[0]),f.Token)).Outcome!;
        }
        else death=await Kill(f);
        Check.Equal(LocalDungeonCombatStatus.Accepted,death.Result);Check.Equal(1,draws);Check.True(death.Run.DungeonCleared);
        Check.True(death.Drops.Select(drop=>drop.Reward.StackCount).SequenceEqual(new uint[]{5,5,5,5,3}));Check.Equal(0U,Count(Assets(f)));
        var saved=await Cold(f);long week=LocalOculusEntryRules.Periods(f.Clock).Week;
        Check.True(saved.Receipts.ContainsKey(LocalOculusBossDropRules.Key(week,1)));
        Check.Equal((byte)0,LocalOculusRewardEntitlements.Used(saved,f.Clock));
        var permanent=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,saved,Run(f),Run(f).Room!,death.Actor);
        Check.Equal(1,permanent.OculusBossPolicy!.Rounds.Length);
        Check.Equal((byte)1,permanent.OculusBossPolicy.WeeklyLimit);
        Check.Equal((byte)1,permanent.OculusBossPolicy.WeeklyOrdinal);
        var replay=(LocalDungeonCombatOutcome)(await f.Owner.SubmitAsync(command,f.Token)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Replay,replay.Result);Check.Equal(1,draws);
        var first=await Pickup(f,death.Drops[0].ObjectKey);Check.Equal(LocalDungeonPickupStatus.Accepted,first.Result);
        var uid=first.Granted!.InstanceId;Check.Equal(5U,Count(await Cold(f)));
        foreach(var drop in death.Drops.Skip(1))Check.Equal(LocalDungeonPickupStatus.Accepted,(await Pickup(f,drop.ObjectKey)).Result);
        Check.Equal(23U,Count(await Cold(f)));
        saved=await Cold(f);Check.Equal(23U,Count(saved));
        var items=LocalItemRules.All(saved).Where(row=>row.Template.TemplateId==10312874).OrderBy(row=>row.Slot).ToArray();
        Check.Equal(1,items.Length);Check.Equal(uid,items[0].InstanceId);Check.Equal(23U,items[0].Count);
        string key=LocalDungeonDropRules.PickupKey(Run(f),Run(f).Room!,death.Drops[^1].ObjectKey);
        var grants=saved.Receipts[key].Grants;Check.Equal(1,grants.Length);Check.Equal(3U,grants[0].Granted);
        long revision=f.Account.Selected!.Revision;
        Check.Equal(LocalDungeonPickupStatus.Replay,(await Pickup(f,death.Drops[0].ObjectKey)).Result);
        Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(23U,Count(await Cold(f)));Check.Equal(1,draws);
        Check.True(Run(f).GroundDrops.IsEmpty);
        f.Clock=f.Clock.AddDays(1);await Relog(f);await FinalRoom(f,mode);
        var spent=await Kill(f);Check.True(spent.Drops.IsEmpty);Check.Equal(1,draws);
        Check.Equal(23U,Count(await Cold(f)));
    }

    private static async Task Quota()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
        Configure(f);int draws=0;f.BossDropRandom=upper=>{Check.Equal(6U,upper);draws++;return 0;};
        f.Clock=new(2026,10,19,0,0,0,TimeSpan.Zero);await f.EnterOwner();await FinalRoom(f,2);
        var first=await Kill(f);Check.Equal(5,first.Drops.Length);Check.Equal(1,draws);
        string firstDeath=first.Drops[0].DeathKey,marker=LocalOculusBossDropRules.Key(20261015,1);
        f.Clock=f.Clock.AddDays(1);await Relog(f);await FinalRoom(f,6);var before=Assets(f);
        foreach(var changed in new[]{before with {Receipts=before.Receipts.Remove(marker)},before with {Receipts=before.Receipts.Remove(firstDeath)},
            before with {Receipts=before.Receipts.SetItem(marker,before.Receipts[marker] with {Result="{}"})}})
            Check.Throws<InvalidDataException>(()=>Plan(f,changed));
        Check.True(Plan(f,items:_=>null) is null);
        var second=await Kill(f);Check.Equal(LocalDungeonCombatStatus.Accepted,second.Result);Check.True(second.Drops.IsEmpty);Check.Equal(1,draws);
        var saved=await Cold(f);Check.True(!saved.Receipts.ContainsKey(LocalOculusBossDropRules.Key(20261015,2)));
        Check.Equal((byte)2,LocalOculusEntryRules.Read(saved,f.Clock).WeeklyUsed);
        Check.Equal((byte)0,LocalOculusRewardEntitlements.Used(saved,f.Clock));
        f.Clock=f.Clock.AddDays(1);await Relog(f);
        Check.Equal(LocalOculusStatus.Created,((LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalOculusCreateCommand(2,8,[65],7,true),f.Token)).Outcome!).Result);
        await f.Owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1),f.Token);
        Check.Equal(LocalOculusStatus.Rejected,((LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalOculusStartCommand(),f.Token)).Outcome!).Result);
        Check.Equal(1,draws);Check.Equal(saved.Receipts.Count,(await Cold(f)).Receipts.Count);
        f.Clock=new(2026,10,22,0,0,0,TimeSpan.Zero);await Relog(f);await FinalRoom(f,2);
        Check.Throws<InvalidDataException>(()=>Plan(f,items:_=>null));
        Check.Throws<InvalidDataException>(()=>Plan(f,random:_=>6));
        var next=await Kill(f);Check.Equal(5,next.Drops.Length);Check.Equal(2,draws);
        saved=await Cold(f);Check.True(saved.Receipts.ContainsKey(marker));Check.True(saved.Receipts.ContainsKey(LocalOculusBossDropRules.Key(20261022,1)));
        Check.Throws<InvalidDataException>(()=>Plan(f));
    }

    private static async Task EntryWeek()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
        Configure(f);f.Clock=new(2026,10,21,21,59,0,TimeSpan.Zero);await f.EnterOwner();await FinalRoom(f,2);
        f.Clock=f.Clock.AddMinutes(2);var death=await Kill(f);Check.True(death.Drops.Length is >=5 and <=6);
        var saved=await Cold(f);Check.True(saved.Receipts.ContainsKey(LocalOculusBossDropRules.Key(20261015,1)));
        Check.True(!saved.Receipts.ContainsKey(LocalOculusBossDropRules.Key(20261022,1)));
        var run=Run(f);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(f.Account,saved with {CharacterId=2},run,run.Room!,death.Actor));
        await Relog(f);await FinalRoom(f,6);Check.True((await Kill(f)).Drops.Length is >=5 and <=6);
        saved=await Cold(f);Check.True(saved.Receipts.ContainsKey(LocalOculusBossDropRules.Key(20261022,1)));
        f.Clock=f.Clock.AddDays(-2);await Relog(f);
        Check.Equal((byte)1,LocalOculusEntryRules.Read(await Cold(f),f.Clock).WeeklyUsed);
    }

    private static async Task Legacy()
    {
        // Synthetic old-format receipt, independently assembled with the v1
        // policy string, hash and two original ground rows; never player data.
        const string policy="OculusBossTimeGuide/CN20210914;user-authorized-uniform23-28;two-rounds;stable-sha256-rejection/v1";
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
        Configure(f);await f.EnterOwner();await FinalRoom(f,2);var death=await Kill(f);
        var saved=await Cold(f);string deathKey=death.Drops[0].DeathKey;
        var original=saved.Receipts[deathKey];var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(original.Result)!;
        var proof=result.OculusBossPolicy! with {Policy=policy,WeeklyOrdinal=0,WeeklyLimit=0,Rounds=[23,28]};
        var entry=JsonSerializer.Deserialize<LocalOculusEntryReceipt>(proof.EntryInput)!;
        var first=result.Drops[0] with {Reward=result.Drops[0].Reward with {StackCount=23}};
        var second=first with {ObjectKey=LocalDungeonDropRules.ObjectKey(death.Actor,1),SceneSlot=checked((ushort)(first.SceneSlot+1)),Reward=first.Reward with {StackCount=28}};
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(policy+"\n"+entry.ModeHash+"\n"+Template.ResourceHash)));
        result=result with {OculusBossPolicy=proof,Drops=[first,second],DropRuleHash=LocalAwakeningMaterialDropRules.CombineHash(proof.BaseHash,hash)};
        var legacy=original with {Result=JsonSerializer.Serialize(result)};
        Check.True(!legacy.Result.Contains("WeeklyOrdinal\"",StringComparison.Ordinal));
        LocalAssetsSnapshot Replace(LocalAssetsSnapshot assets)=>assets with {Receipts=assets.Receipts
            .Remove(LocalOculusBossDropRules.Key(proof.Week,1)).SetItem(deathKey,legacy)
            .Add(LocalOculusBossDropRules.Key(proof.Week),legacy with {Key=LocalOculusBossDropRules.Key(proof.Week)})};
        var historical=Replace(saved);var run=Run(f);
        var recovered=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,historical,run,run.Room!,death.Actor);
        Check.Equal(legacy.Result,JsonSerializer.Serialize(recovered));Check.True(recovered.Drops.Select(row=>row.Reward.StackCount).SequenceEqual(new uint[]{23,28}));
        f.Clock=f.Clock.AddDays(1);await Relog(f);await FinalRoom(f,6);
        Check.True(Plan(f,Replace(Assets(f)),items:_=>null) is null);
        Check.True(Plan(f,items:_=>null) is null);
    }

    private static async Task HistoricalDouble()
    {
        const string policy="OculusBossTimeGuide/PVF-weekly-limit;two-rounds;ground-max-five;stable-sha256-rejection/v3";
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
        Configure(f);await f.EnterOwner();await FinalRoom(f,2);var death=await Kill(f);var saved=await Cold(f);
        var run=Run(f);string key=death.Drops[0].DeathKey;var original=saved.Receipts[key];
        var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(original.Result)!;
        var entry=JsonSerializer.Deserialize<LocalOculusEntryReceipt>(result.OculusBossPolicy!.EntryInput)!;
        var quantities=new uint[]{5,5,5,5,3,5,5,5,5,5,3};var first=result.Drops[0];
        var drops=quantities.Select((count,index)=>first with {ObjectKey=LocalDungeonDropRules.ObjectKey(death.Actor,index),
            SceneSlot=checked((ushort)(first.SceneSlot+index)),Reward=first.Reward with {StackCount=count}}).ToImmutableArray();
        var noItem=new LocalOculusBossEquipmentPlan(LocalOculusBossEquipmentRules.Policy,new('C',64),100000,600,100600,0,0,0,0,0,null);
        foreach(var equipment in new LocalOculusBossEquipmentPlan?[]{null,noItem})
        {
            var proof=result.OculusBossPolicy with {Policy=policy,Rounds=[23,28],Equipment=equipment};
            string hash=LocalAwakeningMaterialDropRules.CombineHash(proof.BaseHash,
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(policy+"\n"+entry.ModeHash+"\n"+Template.ResourceHash))));
            if(equipment is not null)hash=LocalAwakeningMaterialDropRules.CombineHash(hash,equipment.Hash);
            var historical=original with {Result=JsonSerializer.Serialize(result with {OculusBossPolicy=proof,Drops=drops,DropRuleHash=hash})};
            string marker=LocalOculusBossDropRules.Key(proof.Week,1);
            var assets=saved with {Receipts=saved.Receipts.SetItem(key,historical).SetItem(marker,historical with {Key=marker})};
            var recovered=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,assets,run,run.Room!,death.Actor);
            Check.Equal(historical.Result,JsonSerializer.Serialize(recovered));
            Check.Equal(51U,recovered.Drops.Aggregate(0U,(sum,drop)=>sum+drop.Reward.StackCount));

        }
        Check.Equal(saved.Receipts[key],(await Cold(f)).Receipts[key]);
    }

    private static async Task LegacyTemplateFlag()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
        Configure(f);int draws=0;f.BossDropRandom=_=>{draws++;return 0;};
        await f.EnterOwner();await FinalRoom(f,2);var first=await Kill(f);
        Check.Equal(LocalDungeonCombatStatus.Accepted,first.Result);Check.Equal(1,draws);
        var good=await Cold(f);var firstRun=Run(f);string key=first.Drops[0].DeathKey;
        var receipt=good.Receipts[key];var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)!;
        string marker=LocalOculusBossDropRules.Key(result.OculusBossPolicy!.Week,1);
        const string field=",\"PetConsumable\":false";
        Check.True(receipt.Result.Contains(field));
        var historical=receipt with {Result=receipt.Result.Replace(field,"")};
        var legacy=good.Receipts.SetItem(key,historical).SetItem(marker,historical with {Key=marker});
        await OculusSettlementTests.SaveReceipts(f,legacy);
        var cold=await Cold(f);
        Check.Equal(23U,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,cold,firstRun,firstRun.Room!,first.Actor)
            .Drops.Aggregate(0U,(sum,drop)=>sum+drop.Reward.StackCount));
        foreach(string corrupted in new[]{historical.Result.Replace(",\"CashPackage\":false",""),
            historical.Result[..^1]+",\"UnknownRewardFlag\":false}"})
        {
            var invalid=cold with {Receipts=cold.Receipts.SetItem(key,historical with {Result=corrupted})
                .SetItem(marker,historical with {Key=marker,Result=corrupted})};
            Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(f.Account,invalid,firstRun,firstRun.Room!,first.Actor));
        }
        f.Clock=f.Clock.AddDays(1);await Relog(f);await FinalRoom(f,6);
        Check.True(Plan(f) is null); // Already-paid weekly allowance stays spent.
        var second=await Kill(f);Check.Equal(LocalDungeonCombatStatus.Accepted,second.Result);
        Check.True(second.Run.DungeonCleared);Check.True(second.Drops.IsEmpty);Check.Equal(1,draws);
        var after=await Cold(f);Check.Equal(historical,after.Receipts[key]);
        Check.Equal(historical with {Key=marker},after.Receipts[marker]);
        Check.Equal(0U,Count(after)); // No historical pickup or new grant was invented.
    }

    private static async Task Rollback()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
        Configure(f);await f.EnterOwner();await FinalRoom(f,2);var account=f.Account;var before=Assets(f);var run=Run(f);
        var expected=Plan(f)!;Check.True(expected.Rewards.All(row=>row.StackCount is >=1 and <=5));
        for(uint value=0;value<6;value++)
        {
            var plan=Plan(f,random:_=>value)!;uint total=23+value;
            Check.Equal(total,plan.Rewards.Aggregate(0U,(sum,row)=>sum+row.StackCount));
            Check.Equal((int)((23+value+4)/5),plan.Rewards.Length);
            uint[] perRound=value switch {0=>[5,5,5,5,3],1=>[5,5,5,5,4],2=>[5,5,5,5,5],3=>[5,5,5,5,5,1],4=>[5,5,5,5,5,2],_=>[5,5,5,5,5,3]};
            Check.True(plan.Rewards.Select(row=>row.StackCount).SequenceEqual(perRound));
        }
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER abort_oculus_boss BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='boss rollback'
            """);
        try
        {
            Check.Equal(LocalDungeonCombatStatus.Rejected,(await Kill(f)).Result);Check.Equal(account,f.Account);Check.Equal(before,Assets(f));Check.Equal(run,Run(f));
            Check.True(!before.Receipts.ContainsKey(LocalOculusBossDropRules.Key(expected.Proof.Week,1)));Check.Equal(before.Receipts.Count,(await Cold(f)).Receipts.Count);
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER abort_oculus_boss");}
        var actual=await Kill(f);Check.Equal(LocalDungeonCombatStatus.Accepted,actual.Result);
        Check.True(actual.Drops.Select(drop=>drop.Reward.StackCount).SequenceEqual(expected.Rewards.Select(row=>row.StackCount)));
        var source=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(Assets(f).Receipts[actual.Drops[0].DeathKey].Result)!;
        Check.Equal(expected.Proof.Policy,source.OculusBossPolicy!.Policy);
    }

    private static async Task Native()
    {
        await using var f=await OculusPartyTests.Fixture.Create(network:true,admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
        Configure(f);int draws=0;f.BossDropRandom=_=>draws++==0?0U:5U;
        var socket=await f.Open();await f.EnterTcp(socket);var client=new OculusSettlementTests.Client(socket);
        await client.Request(12,Convert.FromHexString("08000300000041424301000000000500000006020007"));
        await client.Request(36,Convert.FromHexString("5100000002BC020401055100000001000000000000"));await client.Request(1736,[]);
        await client.Request(15,Convert.FromHexString("8585D7170000"));await client.Request(16,Convert.FromHexString("8585D7170400000000FFFF0000000000000000000000000000"));
        await client.Request(37,new byte[8]);await client.Request(39,Death(f).CompleteBody.ToArray());
        var move=new byte[64];move[0]=1;await client.Request(45,move);await client.Request(37,new byte[8]);
        var frames=await client.Request(39,Death(f).CompleteBody.ToArray());
        byte[] ground=frames.Single(frame=>frame.Class==0&&frame.Opcode==38).Body;
        Check.Equal(643,ground.Length);Check.Equal((ushort)5,BinaryPrimitives.ReadUInt16LittleEndian(ground.AsSpan(2)));
        byte[] pickup=new byte[20];uint total=0;
        uint[] quantities=[5,5,5,5,3];
        for(int i=0;i<5;i++)
        {
            int offset=4+127*i;
            Check.Equal(10312874U,BinaryPrimitives.ReadUInt32LittleEndian(ground.AsSpan(offset+6)));
            uint quantity=quantities[i];Check.Equal(quantity,BinaryPrimitives.ReadUInt32LittleEndian(ground.AsSpan(offset+10)));total+=quantity;
            uint key=BinaryPrimitives.ReadUInt32LittleEndian(ground.AsSpan(offset));
            BinaryPrimitives.WriteUInt32LittleEndian(pickup,key);frames=await client.Request(43,pickup);
            Check.True(frames.Select(frame=>(frame.Class,frame.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,43),(0,39),(0,14),(0,13)}));
            Check.Bytes([1],frames[0].Body);Check.Equal(19,frames[1].Body.Length);
            Check.Equal((ushort)121,BinaryPrimitives.ReadUInt16LittleEndian(frames[1].Body.AsSpan(16)));
            var update=frames[2].Body;Check.Equal(156,update.Length);
            Check.Equal(total,BinaryPrimitives.ReadUInt32LittleEndian(update.AsSpan(9)));
        }
        Check.Equal(23U,Count(await Cold(f)));long revision=f.Account.Selected!.Revision;
        frames=await client.Request(43,pickup);Check.True(frames.All(frame=>frame.Opcode!=39));
        Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(23U,Count(await Cold(f)));Check.Equal(1,draws);
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }
}
