using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class OculusEntryLedgerTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()=>[];

    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Oculus ledger three timeout releases retain immutable admissions and tickets beyond both caps in MySQL",RepeatedTimeouts);
        yield return("Oculus ledger only failed B is released after completed A and forfeit never releases its allowance",SelectiveRelease);
        yield return("Oculus ledger releases original periods without touching newer admissions and end observations stop clock rollback",CrossPeriodRelease);
        yield return("Oculus ledger reads golden v1 triplets and inherits their usage and ticket sequence in v2",LegacyInheritance);
        yield return("Oculus ledger refuses orphan conflicting reordered and tampered entry end proofs",Refusals);
    }

    private static DateTimeOffset At(int day,int hour=12,int minute=0)=>new(2026,10,day,hour,minute,0,TimeSpan.FromHours(8));
    private const long Frequency=1000,Started=1000,Expired=1_201_000;
    private sealed record Attempt(LocalOculusState Party,LocalOculusModeDefinition Mode,LocalDungeonState Run,LocalOculusEntryReceipt Receipt);
    private sealed class LedgerFixture(OculusPartyTests.Fixture inner,LocalAccountSnapshot account,LocalAssetsSnapshot assets):IAsyncDisposable
    {
        public OculusPartyTests.Fixture Inner {get;}=inner;
        public LocalAccountSnapshot Account {get;private set;}=account;
        public LocalAssetsSnapshot Assets {get;private set;}=assets;
        public static async Task<LedgerFixture> Create()
        {
            var inner=await OculusPartyTests.Fixture.Create(fatigue:156,mySql:true);
            try
            {
                await inner.EnterOwner();var account=inner.Account;
                return new(inner,account,await inner.AssetsStore.ReadAssetsAsync(account,inner.Token));
            }
            catch{await inner.DisposeAsync();throw;}
        }
        public (LocalOculusState Party,LocalOculusModeDefinition Mode,LocalDungeonState Run) Fresh(ushort modeId=2)
        {
            var mode=Inner.Catalog.Get(modeId)!;var id=Guid.NewGuid();var character=Account.Selected!;
            var party=new LocalOculusState(Account.OwnerGuid,Account.Epoch,character.Id,1,id,1,mode.Mode,
                LocalOculusPhase.Starting,8,[65],7,mode.SourceHash){Members=[character.Id],ArmedAtTimestamp=Started};
            var run=new LocalDungeonState(Account.OwnerGuid,Account.Epoch,character.Id,LocalDungeonPhase.Loading,
                -63,[mode.Dungeon.Id],mode.Dungeon,7){RunId=id,ActorFirst=402,Room=mode.Dungeon.Start,StartedAtTimestamp=Started};
            return(party,mode,run);
        }
        public async Task<Attempt> Admit(DateTimeOffset now,ushort modeId=2)
        {
            var source=Fresh(modeId);var plan=LocalOculusEntryRules.Plan(Account,Assets,source.Party,source.Mode,source.Run,now);
            await Save(plan.Character,plan.Assets);
            return new(source.Party with {Phase=LocalOculusPhase.Running,Ritual=LocalOculusRitualRules.Start(source.Mode,Started,Frequency)},
                source.Mode,source.Run,plan.Receipt);
        }
        public LocalOculusEntryEndPlan End(Attempt attempt,DateTimeOffset now,LocalOculusEntryEndReason reason=LocalOculusEntryEndReason.Timeout,long observed=Expired)
            =>LocalOculusEntryRules.PlanEnd(Account,Assets,attempt.Party,attempt.Mode,attempt.Run,now,observed,Frequency,reason);
        public async Task Save(LocalCharacter character,LocalAssetsSnapshot next)
        {
            using var write=await Inner.AssetsStore.PrepareGameplayChangeAsync(Account,Assets,character,next,Inner.Token);
            write.Commit();Account=write.ProposedAccount;Assets=write.ProposedAssets;
        }
        public Task Save(LocalOculusEntryEndPlan plan)=>Save(Account.Selected!,plan.Assets);
        public async Task SeedHistorical(LocalCharacter character,LocalAssetsSnapshot next,LocalOculusEntryReceipt entry)
        {
            // Historical-owner admissions are storage fixtures, not legal new
            // gameplay writes. Preserve their literal JSON and seed the account
            // binding that the v14 migration would backfill.
            long revision=checked(Assets.Revision+1);
            var receipts=next.Receipts.ToImmutableDictionary(pair=>pair.Key,pair=>pair.Value with {Revision=revision});
            await using(var db=await Inner.OpenMySqlAsync())
            await using(var tx=await db.BeginTransactionAsync(Inner.Token))
            using(var command=db.CreateCommand())
            {
                command.Transaction=tx;
                command.CommandText="UPDATE local_entry_characters SET revision=@revision,gameplay_json=@profile WHERE id=@id;"
                    +"UPDATE local_character_receipts SET receipts_json=@receipts WHERE character_id=@id;"
                    +"UPDATE local_entry_accounts SET oculus_guide_bindings_json=@bindings WHERE account='local';";
                command.Parameters.AddWithValue("@revision",revision);
                command.Parameters.AddWithValue("@receipts",JsonSerializer.SerializeToUtf8Bytes(receipts));
                command.Parameters.AddWithValue("@profile",JsonSerializer.SerializeToUtf8Bytes(character.Gameplay));
                command.Parameters.AddWithValue("@id",character.Id);
                command.Parameters.AddWithValue("@bindings",JsonSerializer.SerializeToUtf8Bytes(
                    new[]{new LocalOculusGuideBinding(entry.Week,entry.CharacterId,JsonSerializer.Serialize(entry),true)}));
                Check.Equal(3,await command.ExecuteNonQueryAsync(Inner.Token));
                await tx.CommitAsync(Inner.Token);
            }
            Account=await Inner.EntryStore.ReadLocalEntryAsync(Account.OwnerGuid,Account.Epoch,Inner.Token);
            Assets=await Inner.AssetsStore.ReadAssetsAsync(Account,Inner.Token);
        }
        public async Task Cold()
        {
            var store=await Inner.ColdMySqlStoreAsync();
            var account=await store.ReadLocalEntryAsync(Account.OwnerGuid,Account.Epoch,Inner.Token);
            var assets=await store.ReadAssetsAsync(account,Inner.Token);
            Check.True(LocalAssetsRules.SameAccountFacts(Account,account));
            Check.True(LocalItemRules.SameAssets(Assets,assets));Check.Equal(Assets.Revision,assets.Revision);
            Account=account;Assets=assets;
        }
        public ValueTask DisposeAsync()=>Inner.DisposeAsync();
    }
    private static void Counts(LocalAssetsSnapshot assets,DateTimeOffset now,long day,long week,byte daily,byte weekly)
        =>Check.Equal(new LocalOculusEntryCounts(day,week,daily,weekly),LocalOculusEntryRules.Read(assets,now));
    private static LocalOculusEntryEndReceipt EndReceipt(LocalAssetsSnapshot assets,Guid run)
        =>JsonSerializer.Deserialize<LocalOculusEntryEndReceipt>(assets.Receipts[LocalOculusEntryRules.EndKey(run)].Input)!;

    private static async Task RepeatedTimeouts()
    {
        await using var f=await LedgerFixture.Create();var unchanged=new Dictionary<string,LocalRewardReceipt>();
        for(int ticket=1;ticket<=3;ticket++)
        {
            var attempt=await f.Admit(At(18),ticket%2==0?(ushort)6:(ushort)2);
            Check.Equal((long)ticket,attempt.Receipt.DailyTicket);Check.Equal((long)ticket,attempt.Receipt.WeeklyTicket);
            Check.Equal((byte)1,attempt.Receipt.DailyOrdinal);Check.Equal((byte)1,attempt.Receipt.WeeklyOrdinal);
            Counts(f.Assets,At(18),20261018,20261015,1,1);
            string key=LocalOculusEntryRules.RunKey(attempt.Run.RunId);unchanged.Add(key,f.Assets.Receipts[key]);
            Check.True(f.Assets.Receipts.ContainsKey("oculus-entry:day:100000007:20261018:"+ticket));
            Check.True(f.Assets.Receipts.ContainsKey("oculus-entry:week:100000007:20261015:"+ticket));
            ushort fatigue=f.Account.Selected!.Gameplay.Progression.Fatigue;
            var end=f.End(attempt,At(18));Check.True(!end.Replay);Check.Equal((byte)0,end.Counts.DailyUsed);
            await f.Save(end);Check.Equal(fatigue,f.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal((ushort)(156-ticket*30),fatigue);Counts(f.Assets,At(18),20261018,20261015,0,0);
            var proof=EndReceipt(f.Assets,attempt.Run.RunId);Check.True(proof.Proof.Expired);
            Check.Equal(LocalOculusEntryEndReason.Timeout,proof.Reason);Check.Equal(unchanged[key].Input,proof.EntryInput);
            Check.Equal(unchanged[key].Revision,proof.EntryRevision);
            var before=f.Assets;long revision=before.Revision;
            var replay=f.End(attempt,At(18,13));Check.True(replay.Replay);Check.True(ReferenceEquals(before,replay.Assets));
            Check.Equal(revision,replay.Assets.Revision);
            Check.Throws<InvalidDataException>(()=>f.End(attempt,At(18),LocalOculusEntryEndReason.Forfeit));
            foreach(var original in unchanged)Check.True(LocalItemRules.SameReceipt(original.Value,f.Assets.Receipts[original.Key]));
            await f.Cold();Counts(f.Assets,At(18),20261018,20261015,0,0);
        }
        var fourth=await f.Admit(At(18),6);Check.Equal(4L,fourth.Receipt.DailyTicket);Check.Equal(4L,fourth.Receipt.WeeklyTicket);
        Check.Equal((ushort)36,f.Account.Selected!.Gameplay.Progression.Fatigue);
        Counts(f.Assets,At(18),20261018,20261015,1,1);
    }

    private static async Task SelectiveRelease()
    {
        await using var f=await LedgerFixture.Create();
        var a=await f.Admit(At(18));var aSource=f.Assets.Receipts[LocalOculusEntryRules.RunKey(a.Run.RunId)];
        // A has completed successfully: it has no failed/forfeit end receipt.
        var b=await f.Admit(At(19),6);Counts(f.Assets,At(19),20261019,20261015,1,2);
        await f.Save(f.End(b,At(19)));Counts(f.Assets,At(19),20261019,20261015,0,1);
        Check.True(LocalItemRules.SameReceipt(aSource,f.Assets.Receipts[aSource.Key]));
        Check.True(!f.Assets.Receipts.ContainsKey(LocalOculusEntryRules.EndKey(a.Run.RunId)));
        var c=await f.Admit(At(19));Check.Equal(2L,c.Receipt.DailyTicket);Check.Equal(3L,c.Receipt.WeeklyTicket);
        Check.Equal((byte)1,c.Receipt.DailyOrdinal);Check.Equal((byte)2,c.Receipt.WeeklyOrdinal);
        ushort fatigue=f.Account.Selected!.Gameplay.Progression.Fatigue;
        await f.Save(f.End(c,At(19),LocalOculusEntryEndReason.Forfeit,Started+1));
        Check.Equal(fatigue,f.Account.Selected!.Gameplay.Progression.Fatigue);
        Counts(f.Assets,At(19),20261019,20261015,1,2);
        Check.True(!EndReceipt(f.Assets,c.Run.RunId).Proof.Expired);
        Check.Throws<InvalidDataException>(()=>f.End(c,At(19),LocalOculusEntryEndReason.Timeout));
        var next=f.Fresh(6);Check.Throws<InvalidDataException>(()=>LocalOculusEntryRules.Plan(f.Account,f.Assets,next.Party,next.Mode,next.Run,At(20)));
        await f.Cold();Counts(f.Assets,At(20),20261020,20261015,0,2);
    }

    private static async Task CrossPeriodRelease()
    {
        foreach(var times in new[]{(Before:At(21,5,59),After:At(21,6),Day:20261021L,Week:20261015L,Weekly:(byte)1),
            (Before:At(22,5,59),After:At(22,6),Day:20261022L,Week:20261022L,Weekly:(byte)1)})
        {
            await using var f=await LedgerFixture.Create();var old=await f.Admit(times.Before);
            var current=await f.Admit(times.After,6);
            var currentReceipt=f.Assets.Receipts[LocalOculusEntryRules.RunKey(current.Run.RunId)];
            await f.Save(f.End(old,times.After));
            Counts(f.Assets,times.After,times.Day,times.Week,1,times.Weekly);
            Counts(f.Assets,times.Before,times.Day,times.Week,1,times.Weekly);
            Check.True(LocalItemRules.SameReceipt(currentReceipt,f.Assets.Receipts[currentReceipt.Key]));
            await f.Cold();Counts(f.Assets,times.Before,times.Day,times.Week,1,times.Weekly);
        }
        // The end itself must advance high-water periods even with no newer entry.
        await using(var f=await LedgerFixture.Create())
        {
            var old=await f.Admit(At(22,5,59));await f.Save(f.End(old,At(22,6)));
            Counts(f.Assets,At(21),20261022,20261022,0,0);await f.Cold();
            Counts(f.Assets,At(21),20261022,20261022,0,0);
            var admitted=await f.Admit(At(21),6);
            Check.Equal(20261022L,admitted.Receipt.Day);Check.Equal(20261022L,admitted.Receipt.Week);
            Check.Equal(1L,admitted.Receipt.DailyTicket);Check.Equal(1L,admitted.Receipt.WeeklyTicket);
        }
    }

    // Literal v1 wire/storage JSON: no new ticket properties may appear when it
    // is read and serialized. Its owner is deliberately a historical owner.
    private const string GoldenV1="""
        {"Policy":"OfficialSharedOculusEntryCnSchedule/v1","Owner":"11111111-1111-1111-1111-111111111111","Epoch":1,"CharacterId":1,"SelectionGeneration":1,"RunId":"22222222-2222-2222-2222-222222222222","Mode":2,"Dungeon":400000389,"ModeHash":"BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB","DungeonHash":"BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB","Maze":0,"Seed":7,"ActorFirst":402,"StartX":0,"StartY":0,"StartMap":100,"EnteredAt":"2026-10-18T04:00:00+00:00","Day":20261018,"Week":20261015,"DailyOrdinal":1,"WeeklyOrdinal":1,"DailyLimit":1,"WeeklyLimit":2,"FatigueCost":30,"FatigueBefore":156,"FatigueAfter":126}
        """;
    private static async Task LegacyInheritance()
    {
        await using var f=await LedgerFixture.Create();var legacy=JsonSerializer.Deserialize<LocalOculusEntryReceipt>(GoldenV1)!;
        Check.Equal(GoldenV1,JsonSerializer.Serialize(legacy));Check.Equal(0L,legacy.DailyTicket);Check.Equal(0L,legacy.WeeklyTicket);
        var run=new LocalRewardReceipt(LocalOculusEntryRules.RunKey(legacy.RunId),GoldenV1,"admitted");
        var seed=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(),run);
        seed=seed with {Receipts=seed.Receipts.Add("oculus-entry:day:100000007:20261018:1",run with {Key="oculus-entry:day:100000007:20261018:1"})
            .Add("oculus-entry:week:100000007:20261015:1",run with {Key="oculus-entry:week:100000007:20261015:1"})};
        var character=f.Account.Selected!;
        character=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {Fatigue=126}}};
        await Check.ThrowsAsync<InvalidDataException>(()=>f.Save(character,seed));
        await f.SeedHistorical(character,seed,legacy);
        var golden=f.Assets.Receipts[run.Key];Counts(f.Assets,At(18),20261018,20261015,1,1);
        var blocked=f.Fresh();Check.Throws<InvalidDataException>(()=>LocalOculusEntryRules.Plan(f.Account,f.Assets,blocked.Party,blocked.Mode,blocked.Run,At(18)));
        var attempt=await f.Admit(At(19),6);Check.Equal(1L,attempt.Receipt.DailyTicket);Check.Equal(2L,attempt.Receipt.WeeklyTicket);
        Check.Equal((byte)2,attempt.Receipt.WeeklyOrdinal);await f.Save(f.End(attempt,At(19)));
        Counts(f.Assets,At(19),20261019,20261015,0,1);Check.True(LocalItemRules.SameReceipt(golden,f.Assets.Receipts[run.Key]));
        await f.Cold();Counts(f.Assets,At(19),20261019,20261015,0,1);Check.Equal(GoldenV1,f.Assets.Receipts[run.Key].Input);
        var retry=await f.Admit(At(19));Check.Equal(3L,retry.Receipt.WeeklyTicket);Check.Equal((byte)2,retry.Receipt.WeeklyOrdinal);
    }

    private static LocalAssetsSnapshot ReplaceEnd(LocalAssetsSnapshot assets,Guid run,Func<LocalOculusEntryEndReceipt,LocalOculusEntryEndReceipt> change)
    {
        string key=LocalOculusEntryRules.EndKey(run);var receipt=assets.Receipts[key];
        return assets with {Receipts=assets.Receipts.SetItem(key,receipt with {Input=JsonSerializer.Serialize(change(EndReceipt(assets,run)))})};
    }
    private static void Reject(LocalAssetsSnapshot assets)=>Check.Throws<InvalidDataException>(()=>LocalOculusEntryRules.Read(assets,At(18)));
    private static async Task Refusals()
    {
        await using var f=await LedgerFixture.Create();var attempt=await f.Admit(At(18));
        Check.Throws<InvalidDataException>(()=>f.End(attempt,At(18),observed:Expired-1));
        Check.Throws<InvalidDataException>(()=>f.End(attempt,At(18),reason:(LocalOculusEntryEndReason)99));
        Check.Throws<InvalidDataException>(()=>f.End(attempt with {Run=attempt.Run with {Seed=8}},At(18)));
        Check.Throws<InvalidDataException>(()=>f.End(attempt with {Run=attempt.Run with {DungeonCleared=true}},At(18)));
        await f.Save(f.End(attempt,At(18)));var valid=f.Assets;Counts(valid,At(18),20261018,20261015,0,0);
        string key=LocalOculusEntryRules.EndKey(attempt.Run.RunId),sourceKey=LocalOculusEntryRules.RunKey(attempt.Run.RunId);
        Reject(valid with {Receipts=valid.Receipts.Remove(sourceKey)});
        Reject(valid with {Receipts=valid.Receipts.Remove("oculus-entry:day:100000007:20261018:1")});
        Reject(ReplaceEnd(valid,attempt.Run.RunId,end=>end with {EntryRevision=end.EntryRevision+1}));
        Reject(ReplaceEnd(valid,attempt.Run.RunId,end=>end with {EntryInput=end.EntryInput+" "}));
        Reject(ReplaceEnd(valid,attempt.Run.RunId,end=>end with {Day=20261019}));
        Reject(ReplaceEnd(valid,attempt.Run.RunId,end=>end with {RunId=Guid.NewGuid()}));
        Reject(ReplaceEnd(valid,attempt.Run.RunId,end=>end with {Reason=(LocalOculusEntryEndReason)99}));
        Reject(ReplaceEnd(valid,attempt.Run.RunId,end=>end with {Proof=end.Proof with {RunId=Guid.NewGuid()}}));
        Reject(ReplaceEnd(valid,attempt.Run.RunId,end=>end with {Proof=end.Proof with {Mode=6,Dungeon=100002669}}));
        Reject(ReplaceEnd(valid,attempt.Run.RunId,end=>end with {Proof=end.Proof with {ResourceHash=new('F',64)}}));
        Reject(ReplaceEnd(valid,attempt.Run.RunId,end=>end with {Proof=end.Proof with {RemainingMilliseconds=1}}));
        Reject(ReplaceEnd(valid,attempt.Run.RunId,end=>end with {Proof=end.Proof with {ObservedAt=Expired-1,RemainingMilliseconds=1}}));
        Reject(valid with {Receipts=valid.Receipts.SetItem(key,valid.Receipts[key] with {Revision=valid.Receipts[sourceKey].Revision})});
        string duplicate=key+":duplicate";
        Reject(valid with {Revision=valid.Revision+1,Receipts=valid.Receipts.Add(duplicate,valid.Receipts[key] with {Key=duplicate,Revision=valid.Revision+1})});
        var orphan=valid with {Receipts=valid.Receipts.Add("oculus-entry:week:100000007:20261015:8",
            new("oculus-entry:week:100000007:20261015:8","{}","admitted",valid.Revision))};Reject(orphan);
        // Other modules' receipts are outside this ledger, including their input format.
        var unrelated=valid with {Receipts=valid.Receipts.Add("ghent-special:unrelated",new("ghent-special:unrelated","not-json","anything",0))};
        Counts(unrelated,At(18),20261018,20261015,0,0);
        var second=await f.Admit(At(18),6);var secondSource=f.Assets.Receipts[LocalOculusEntryRules.RunKey(second.Run.RunId)];
        var rewritten=second.Receipt with {WeeklyTicket=1};string altered=JsonSerializer.Serialize(rewritten);
        var changed=f.Assets with {Receipts=f.Assets.Receipts.ToImmutableDictionary(pair=>pair.Key,pair=>pair.Value.Input==secondSource.Input?pair.Value with {Input=altered}:pair.Value)};
        Reject(changed);
    }
}
