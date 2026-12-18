using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class Level100ProgressionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Level100 real threshold vectors cross UInt32 award SP TP and stop exactly at100",Progression);
        yield return("Level100 old stats initialization preserves high cumulative EXP and rejects negative values",Initialization);
        yield return("Level100 old UInt32 JSON and high cumulative EXP restore through replacement owner and new SQLite store",Restore);
        yield return("Level100 low and high saved EXP asset owner and receipts survive dispose prepare and COMMIT SQL rollback",Rollback);
        yield return("Level100 quest award receipt remains UInt32 while cumulative EXP crosses99 to100",QuestAward);
        yield return("Level100 presentation caps ordinary EXP and preserves mastery across repeated loads and cold restore",Presentation);
        yield return("Level100 initialized reconnect binds experience resources without saving or advancing revisions",Rebind);
    }
    // Frozen cumulative thresholds from exptable.tbl SHA2564890A0A8...2B7;
    // this synthetic catalog neither loads PVF nor computes the expected rows.
    internal sealed class Catalog : ILocalProgressionCatalog
    {
        public LocalExperiencePresentationPolicy ExperiencePresentation {get;}=new(5317313722UL,[1000000UL,1040000UL,1081600UL]);
        private static readonly long[] Rows=[2021310320,2315706532,2615990668,2922280486,3320457250,3719032191,
            4118005308,4517376603,4917146074,5317313722];
        public long ThresholdForNext(byte level)=>level is >=90 and <=99?Rows[level-90]:throw new InvalidDataException("Unexpected threshold lookup");
        public ushort SkillPointsAtLevel(byte level)=>level is >=91 and <=100?(ushort)270:throw new InvalidDataException("Unexpected SP lookup");
        public ushort TraitPointsAtLevel(byte level)=>level is >=91 and <=100?(ushort)1:throw new InvalidDataException("Unexpected TP lookup");
        public LocalCharacterStats Growth(byte job,byte level,byte grow,LocalCharacterStats saved)
            =>saved with {Values=saved.Values.SetItem("strength",level*10L)};
    }
    private static LocalProgressionState State(ulong experience,ushort sp=10,ushort tp=3)=>new(experience,sp,tp,0,156,156,0,90,40);
    private static Task Presentation()
    {
        var catalog=new Catalog();var stats=new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats;
        foreach(var (level,total,ordinary,mastery,residual) in new (byte,ulong,ulong,uint,ulong)[]
        {
            (99,5317313721,5317313721,0,0),(100,5317313722,5317313722,0,0),
            (100,5318313721,5317313722,0,999999),(100,5318313722,5317313722,1,0),
            (100,5319353723,5317313722,2,1),(100,5321516923,5317313722,4,1)
        })
        {
            var change=LocalProgressionRules.AddExperience(0,level,stats,State(total),0,catalog);
            var p=change.Progression.Present(level);Check.Equal(ordinary,p.Experience);
            Check.Equal(mastery,p.MasteryLevel);Check.Equal(residual,p.MasteryExperience);
            Check.Equal(total,change.Progression.Experience);Check.Equal((ushort)10,change.Progression.Sp);Check.Equal((ushort)3,change.Progression.Tp);
            Check.True(ReferenceEquals(stats,change.Stats));
            var c=new LocalCharacter(1,0,"EXPT",0,level,0,0,stats,38,1,450,234,5,0,new string('A',64))
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=change.Progression}};
            Check.Equal(ordinary,LocalEntryModule.View(c).Experience);
            foreach(bool nativeProfile in new[]{false,true})
            {
                var actor=Serve100.Protocol.LocalEntryPackets.Mode0(LocalEntryModule.View(c),nativeProfile);
                Check.Equal(mastery,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(^32)));
                Check.Equal(residual,System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(actor.AsSpan(^28)));
            }
            byte[] expected=LocalEntryModule.CharacterState(c);
            for(int room=0;room<3;room++)Check.Bytes(expected,LocalEntryModule.CharacterState(c));
            Check.Equal(ordinary,System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(expected.AsSpan(1)));
            Check.Equal(mastery,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(expected.AsSpan(59)));
            Check.Equal(residual,System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(expected.AsSpan(63)));
            string json=JsonSerializer.Serialize(c.Gameplay);Check.True(!json.Contains("ExperiencePresentation",StringComparison.Ordinal));
            var restored=JsonSerializer.Deserialize<LocalGameplayProfile>(json)!;
            Check.True(restored.Progression.ExperiencePresentation is null);Check.True(LocalItemRules.SameProfile(c.Gameplay,restored));
            var rebound=LocalProgressionRules.BindExperiencePresentation(restored,catalog);
            Check.Equal(p,rebound.Progression.Present(level));
            Check.True(ReferenceEquals(rebound,LocalProgressionRules.BindExperiencePresentation(rebound,catalog)));
        }
        // Start one point below mastery 1. A real gain crosses once, then the next
        // room load and town rebuild must present the same 1 + 1 EXP baseline.
        var before=State(5318313721);
        var gained=LocalProgressionRules.AddExperience(0,100,stats,before,2,catalog);
        var earned=new LocalCharacter(1,0,"GAIN",0,100,0,0,stats,38,1,450,234,5,0,new string('A',64))
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=gained.Progression}};
        var reward=LocalEntryModule.CharacterState(earned);
        Check.Equal(0U,catalog.ExperiencePresentation.Project(100,before.Experience).MasteryLevel);
        Check.Equal(1U,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(reward.AsSpan(59)));
        var town=Serve100.Protocol.LocalEntryPackets.Mode0(LocalEntryModule.View(earned),true);
        Check.Bytes(reward.AsSpan(59,12).ToArray(),town.AsSpan(^32)[..12].ToArray());
        Check.Bytes(town.AsSpan(^32)[..12].ToArray(),LocalEntryModule.CharacterState(earned).AsSpan(59,12).ToArray());
        var saturated=new LocalExperiencePresentationPolicy(5317313722UL,[1000000UL,150644626479UL]).Project(100,ulong.MaxValue);
        Check.True(saturated.MasteryExperience<150644626479UL);
        Check.Throws<InvalidDataException>(()=>new LocalExperiencePresentationPolicy(1,[0UL]));
        return Task.CompletedTask;
    }
    private sealed class NoCommands : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>throw new InvalidOperationException("Unexpected inner command");
    }
    private static async Task Rebind()
    {
        var (store,path,account)=await Seed("presentation",5319353723UL,100);
        var assets=await store.ReadAssetsAsync(account,default);
        string before=Rows(path,"SELECT id,revision,gameplay_json FROM local_entry_characters ORDER BY id");
        var executor=new LocalSkillsExecutor(store,new LocalGameplayRulesTests.SkillsCatalog(),new Catalog(),new NoCommands());
        var effect=await executor.ExecuteAsync(new LocalGameplayInitializeCommand(),Context(account,assets),default);
        Check.True(effect.Prepared is null);
        var outcome=(LocalGameplayOutcome)effect.Outcome!;Check.Equal(LocalGameplayStatus.Unchanged,outcome.Result);
        Check.True(outcome.Apply);Check.Equal(account.Selected!.Revision,outcome.Account.Selected!.Revision);
        Check.Equal(account.AssetRevision,outcome.Account.AssetRevision);Check.Equal(assets.Revision,outcome.Assets!.Revision);
        Check.Equal(new LocalExperiencePresentation(5317313722UL,2,1),outcome.Account.Selected.Gameplay.Progression.Present(100));
        Check.Equal(before,Rows(path,"SELECT id,revision,gameplay_json FROM local_entry_characters ORDER BY id"));
    }
    private static Task Initialization()
    {
        var stats=new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats;
        var saved=stats with {Values=stats.Values.SetItem("exp",5317313722).SetItem("sp",17).SetItem("tp",4)};
        var skills=new LocalGameplayRulesTests.SkillsCatalog();var progression=new LocalGameplayRulesTests.ProgressionCatalog();
        var initialized=LocalGameplayInitialization.Initialize(0,saved,LocalGameplayProfile.Empty,skills,progression,DateTimeOffset.UnixEpoch);
        Check.Equal(5317313722UL,initialized.Progression.Experience);Check.Equal((ushort)17,initialized.Progression.Sp);
        Check.Equal((ushort)4,initialized.Progression.Tp);Check.True(initialized.Initialized);
        Check.Equal(stats.Get("hp_max"),saved.Get("hp_max"));
        var negative=saved with {Values=saved.Values.SetItem("exp",-1)};
        Check.Throws<OverflowException>(()=>LocalGameplayInitialization.Initialize(0,negative,LocalGameplayProfile.Empty,skills,progression,DateTimeOffset.UnixEpoch));
        Check.True(ReferenceEquals(initialized,LocalGameplayInitialization.Initialize(0,negative,initialized,skills,progression,DateTimeOffset.UnixEpoch)));
        return Task.CompletedTask;
    }
    private static Task Progression()
    {
        var stats=new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats;var catalog=new Catalog();
        var before=State(2021310319);
        var all=LocalProgressionRules.AddExperience(0,90,stats,before,3296003403,catalog);
        Check.Equal((byte)100,all.Level);Check.Equal(5317313722UL,all.Progression.Experience);
        Check.Equal((ushort)2710,all.Progression.Sp);Check.Equal((ushort)13,all.Progression.Tp);Check.Equal(1000L,all.Stats.Get("strength"));
        Check.Equal(2021310319UL,before.Experience);Check.Equal((ushort)10,before.Sp);
        // A UInt32-sized single award adds to a UInt64 total; crossing UInt32
        // within level97 must preserve the high word without inventing a level-up.
        var cross=LocalProgressionRules.AddExperience(0,97,stats,State(uint.MaxValue-1UL),2,catalog);
        Check.Equal((byte)97,cross.Level);Check.Equal(4294967296UL,cross.Progression.Experience);
        Check.Equal((ushort)10,cross.Progression.Sp);Check.Equal((ushort)3,cross.Progression.Tp);Check.True(ReferenceEquals(stats,cross.Stats));
        var level98=LocalProgressionRules.AddExperience(0,97,stats,State(4517376602),1,catalog);
        Check.Equal((byte)98,level98.Level);Check.Equal(4517376603UL,level98.Progression.Experience);Check.Equal((ushort)280,level98.Progression.Sp);Check.Equal((ushort)4,level98.Progression.Tp);
        var level100=LocalProgressionRules.AddExperience(0,99,stats,State(5317313721),1,catalog);
        Check.Equal((byte)100,level100.Level);Check.Equal((ushort)280,level100.Progression.Sp);Check.Equal((ushort)4,level100.Progression.Tp);
        var capped=LocalProgressionRules.AddExperience(0,100,stats,State(5717879547),uint.MaxValue,catalog);
        Check.Equal((byte)100,capped.Level);Check.Equal(10012846842UL,capped.Progression.Experience);
        Check.Equal((ushort)10,capped.Progression.Sp);Check.Equal((ushort)3,capped.Progression.Tp);Check.True(ReferenceEquals(stats,capped.Stats));
        var saturated=LocalProgressionRules.AddExperience(0,100,stats,State(ulong.MaxValue-1),10,catalog);
        Check.Equal(ulong.MaxValue,saturated.Progression.Experience);Check.Equal(1U,checked((uint)(saturated.Progression.Experience-(ulong.MaxValue-1))));
        foreach(var invalid in new[]{State(5317313721,ushort.MaxValue,3),State(5317313721,10,ushort.MaxValue)})
            Check.Throws<InvalidDataException>(()=>LocalProgressionRules.AddExperience(0,99,stats,invalid,1,catalog));
        Check.Throws<InvalidDataException>(()=>LocalProgressionRules.AddExperience(0,101,stats,State(5717879547),0,catalog));
        return Task.CompletedTask;
    }

    private static async Task<(SqliteStateStore Store,string Path,LocalAccountSnapshot Account)> Seed(string name,ulong experience,byte level=99)
    {
        string path=Path.Combine(Program.Work,"level100-"+name+"-"+Guid.NewGuid().ToString("N")+".db");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=State(experience),DuelSkills=name=="quest"?new([new(10,1,13)],50,7):null}};
        using(var create=await store.PrepareCreateAsync(account,"LEVELTEST",template,1,default)){create.Commit();account=create.Proposed;}
        var selected=account.Characters.Single();
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=selected},false,default))
        {select.Commit();account=select.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        using(var setup=await store.PrepareGameplayChangeAsync(account,assets,account.Selected! with {Level=level},assets,default))
        {setup.Commit();account=setup.ProposedAccount;}
        return(store,path,account);
    }
    private static async Task<LocalAccountSnapshot> Login(SqliteStateStore store)
    {
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {select.Commit();return select.Proposed;}
    }
    private static async Task Restore()
    {
        var (store,path,account)=await Seed("legacy",0,97);string schema=Rows(path,"SELECT name,sql FROM sqlite_schema ORDER BY name");
        long schemaVersion=Scalar(path,"SELECT version FROM next_schema_modules WHERE module='local-entry'");
        // Freeze the old numeric32 JSON representation independently of the new
        // ulong serializer. No DDL change or historical reward recalculation occurs.
        Sql(path,"UPDATE local_entry_characters SET gameplay_json=json_set(gameplay_json,'$.Progression.Experience',4294967295)");
        account=await Login(store);Check.Equal(4294967295UL,account.Selected!.Gameplay.Progression.Experience);
        var assets=await store.ReadAssetsAsync(account,default);var cross=LocalProgressionRules.AddExperience(0,97,account.Selected.Stats,account.Selected.Gameplay.Progression,2,new Catalog());
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected with {Gameplay=account.Selected.Gameplay with {Progression=cross.Progression}},assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        Check.Equal(4294967297UL,SavedExperience(path));var stale=account;
        await store.ReleaseOwnerAsync(account.OwnerGuid,default);account=await Login(store);
        Check.Equal(4294967297UL,account.Selected!.Gameplay.Progression.Experience);Check.Equal((ushort)10,account.Selected.Gameplay.Progression.Sp);
        var restart=new SqliteStateStore(path);await restart.InitializeLocalEntryAsync(default);account=await Login(restart);
        Check.Equal(4294967297UL,account.Selected!.Gameplay.Progression.Experience);Check.Equal((byte)97,account.Selected.Level);
        Check.Equal(schema,Rows(path,"SELECT name,sql FROM sqlite_schema ORDER BY name"));Check.Equal(schemaVersion,Scalar(path,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        string current=Facts(path);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var write=await restart.PrepareGameplayChangeAsync(stale,assets,stale.Selected!,assets,default);});
        Check.Equal(current,Facts(path));
        assets=await restart.ReadAssetsAsync(account,default);
        using(var write=await restart.PrepareGameplayChangeAsync(account,assets,account.Selected with {Gameplay=account.Selected.Gameplay with {Progression=State(ulong.MaxValue)}},assets,default))
        {write.Commit();account=write.ProposedAccount;}
        var final=new SqliteStateStore(path);await final.InitializeLocalEntryAsync(default);account=await Login(final);
        Check.Equal(ulong.MaxValue,account.Selected!.Gameplay.Progression.Experience);Check.Equal(ulong.MaxValue,SavedExperience(path));
    }

    private static readonly LocalItemTemplate Stack=new(110,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new string('A',64));
    private static async Task Rollback()
    {
        // The same three transaction failure points are needed for both historical
        // low32 and high64 saves; all unrelated rows are compared byte-for-byte.
        foreach(ulong experience in new[]{4294967295UL,5317313721UL})
        {
            var (store,path,account)=await Seed("rollback",experience);var before=await store.ReadAssetsAsync(account,default);
            var changed=LocalProgressionRules.AddExperience(0,99,account.Selected!.Stats,account.Selected.Gameplay.Progression,10,new Catalog());
            var character=account.Selected with {Level=changed.Level,Stats=changed.Stats,Gameplay=account.Selected.Gameplay with {Progression=changed.Progression}};
            var next=LocalAssetsRules.PlanChange(account,before,[],[new(Stack,2,new(0,0))],new(7),new("synthetic:level100","award:10","frozen:10"),character);
            string original=Facts(path);
            using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,character,next,default))
                Check.Equal(experience+10,abandoned.ProposedAccount.Selected!.Gameplay.Progression.Experience);
            Check.Equal(original,Facts(path));
            Sql(path,"CREATE TRIGGER fail_level100_prepare BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'synthetic level100 asset failure'); END");
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,character,next,default);});
            Check.Equal(original,Facts(path));Sql(path,"DROP TRIGGER fail_level100_prepare");
            Sql(path,"""
                CREATE TABLE fault_level100_parent(id INTEGER PRIMARY KEY);
                CREATE TABLE fault_level100_child(id INTEGER REFERENCES fault_level100_parent(id) DEFERRABLE INITIALLY DEFERRED);
                CREATE TRIGGER fail_level100_commit AFTER UPDATE OF gameplay_json ON local_entry_characters BEGIN INSERT INTO fault_level100_child VALUES(999); END;
                """);
            using(var write=await store.PrepareGameplayChangeAsync(account,before,character,next,default))
                Check.Throws<LocalEntryPersistenceException>(()=>write.Commit());
            Check.Equal(original,Facts(path));Check.Equal(experience,SavedExperience(path));Check.Equal(0L,Scalar(path,"SELECT COUNT(*) FROM fault_level100_child"));
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
            Sql(path,"DROP TRIGGER fail_level100_commit; DROP TABLE fault_level100_child; DROP TABLE fault_level100_parent;");
            var restored=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
            Check.Equal(experience,restored.Selected!.Gameplay.Progression.Experience);Check.Equal(account.OwnerGuid,restored.OwnerGuid);Check.Equal(account.Epoch,restored.Epoch);
        }
    }

    private static CommandContext Context(LocalAccountSnapshot account,LocalAssetsSnapshot assets)=>new(account.OwnerGuid,
        new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets)));
    private static LocalGameplayOutcome Commit(CommandEffect effect)
    {using var prepared=effect.Prepared;Check.True(prepared is not null);Check.True(prepared!.Commit() is null);return (LocalGameplayOutcome)prepared.Success.Outcome!;}
    private static async Task QuestAward()
    {
        var (store,path,account)=await Seed("quest",5317313721);var assets=await store.ReadAssetsAsync(account,default);
        var quest=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc.Replace("1 90","1 100",StringComparison.Ordinal));
        var quests=new LocalGameplayRulesTests.QuestCatalog(quest){Award=1};
        var executor=new LocalQuestsExecutor(store,quests,new Catalog(),_=>null,new FoundationExecutor());
        var accepted=Commit(await executor.ExecuteAsync(new LocalQuestAcceptCommand(100),Context(account,assets),default));account=accepted.Account;assets=accepted.Assets!;
        var ready=Commit(await executor.ExecuteAsync(new LocalQuestTriggerCommand(100,0,0),Context(account,assets),default));account=ready.Account;assets=ready.Assets!;
        var completed=Commit(await executor.ExecuteAsync(new LocalQuestCompleteCommand(100),Context(account,assets),default));
        Check.Equal(LocalGameplayStatus.Completed,completed.Result);Check.Equal(1U,completed.ExperienceAward);
        Check.Equal(5317313722UL,completed.Account.Selected!.Gameplay.Progression.Experience);Check.Equal((byte)100,completed.Account.Selected.Level);
        Check.Equal((ushort)280,completed.Account.Selected.Gameplay.Progression.Sp);Check.Equal((ushort)4,completed.Account.Selected.Gameplay.Progression.Tp);
        Check.Equal((ushort)320,completed.Account.Selected.Gameplay.DuelSkills!.Sp);Check.Equal((ushort)8,completed.Account.Selected.Gameplay.DuelSkills.Tp);
        using(var json=JsonDocument.Parse(completed.Assets!.Receipts["quest:100"].Result))Check.Equal(1U,json.RootElement.GetProperty("ExperienceAward").GetUInt32());
        account=await Login(store);assets=await store.ReadAssetsAsync(account,default);string original=Facts(path);
        var replay=await executor.ExecuteAsync(new LocalQuestCompleteCommand(100),Context(account,assets),default);
        Check.True(replay.Prepared is null);Check.Equal(1U,((LocalGameplayOutcome)replay.Outcome!).ExperienceAward);Check.Equal(original,Facts(path));
        Check.Equal(5317313722UL,SavedExperience(path));
        Check.Equal((ushort)320,account.Selected!.Gameplay.DuelSkills!.Sp);
        Check.Equal(new LocalLearnedSkill(10,1,13),account.Selected.Gameplay.DuelSkills.Skills.Single());
    }

    private static SqliteConnection Open(string path)
    {var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString());db.Open();return db;}
    private static void Sql(string path,string sql)
    {using var db=Open(path);using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();}
    private static long Scalar(string path,string sql)
    {using var db=Open(path);using var command=db.CreateCommand();command.CommandText=sql;return Convert.ToInt64(command.ExecuteScalar());}
    private static ulong SavedExperience(string path)
    {using var db=Open(path);using var command=db.CreateCommand();command.CommandText="SELECT gameplay_json FROM local_entry_characters";using var json=JsonDocument.Parse((string)command.ExecuteScalar()!);return json.RootElement.GetProperty("Progression").GetProperty("Experience").GetUInt64();}
    private static string Facts(string path)=>Rows(path,"SELECT * FROM local_entry_accounts ORDER BY account")+Rows(path,"SELECT * FROM local_entry_characters ORDER BY id")
        +Rows(path,"SELECT * FROM local_item_assets ORDER BY instance_id")+Rows(path,"SELECT * FROM local_weapon_assets ORDER BY instance_id")+Rows(path,"SELECT * FROM local_asset_sequences ORDER BY name");
    private static string Rows(string path,string sql)
    {
        using var db=Open(path);using var command=db.CreateCommand();command.CommandText=sql;using var reader=command.ExecuteReader();var rows=new List<object[]>();
        while(reader.Read()){var row=new object[reader.FieldCount];reader.GetValues(row);rows.Add(row);}return JsonSerializer.Serialize(rows);
    }
}
