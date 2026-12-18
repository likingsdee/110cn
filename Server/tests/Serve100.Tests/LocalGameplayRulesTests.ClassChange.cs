using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    internal sealed class ClassChangeSkills : ILocalSkillCatalog
    {
        private readonly SkillsCatalog _skills=new();
        public LocalSkillDefinition? Get(byte job,ushort id)=>_skills.Get(job,id);
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>_skills.Initial(job);
        public bool SupportsBranch(byte job,byte grow)=>job==0&&grow is 1 or 2;
        public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte grow)
            =>job==0&&(grow&15)==1?[new(10,1),new(12,1)]:[];
    }
    private static async Task ClassChangeTransaction()
    {
        await using var seed=await Seed("CLASS",true);var store=seed.Store;var account=seed.Account;
        var keys=ImmutableArray.Create<byte>(88,9,10);
        var options=Enumerable.Range(0,372).Select(i=>(byte)(i%251)).ToImmutableArray();
        using(var ready=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,GameOptions=options,Hotkeys=keys},false,default))
        {ready.Commit();account=ready.Proposed;}
        var reread=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.True(account.GameOptions!=reread.GameOptions);
        Check.True(account.Hotkeys!=reread.Hotkeys);
        Check.True(!LocalAssetsRules.SameAccountFacts(account,reread with {Hotkeys=keys.SetItem(0,90)}));
        Check.True(LocalAssetsRules.SameAccountFacts(account,reread));
        Check.True(!LocalAssetsRules.SameAccountFacts(account,reread with {GameOptions=options.SetItem(104,255)}));
        Check.True(!LocalAssetsRules.SameAccountFacts(account,reread with {GameOptions=[]}));
        var before=await store.ReadAssetsAsync(account,default);var skills=new ClassChangeSkills();
        var executor=new LocalClassChangeExecutor(store,skills,new ProgressionCatalog(),new FoundationExecutor());
        string original=Facts();
        foreach(byte grow in new byte[]{0,3,5,16,255})
        {
            var refused=await executor.ExecuteAsync(new LocalClassChangeCommand(grow),Context(account,before),default);
            Check.True(refused.Prepared is null);Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)refused.Outcome!).Result);
        }
        var preview=await executor.ExecuteAsync(new LocalClassChangeCommand(1),Context(account,before),default);
        using(preview.Prepared!)
        {
            Check.True(preview.Prepared is not null);
            var proposed=(LocalGameplayOutcome)preview.Prepared!.Success.Outcome!;
            Check.Equal((byte)1,proposed.Account.Selected!.Gameplay.Progression.GrowType);
            Check.Equal((byte)0,account.Selected!.Gameplay.Progression.GrowType);
        }
        Check.Equal(original,Facts());
        Sql("CREATE TRIGGER fail_class BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF NOT (NEW.gameplay_json <=> OLD.gameplay_json) THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic class rollback'; END IF; END");
        try
        {
            var failed=await executor.ExecuteAsync(new LocalClassChangeCommand(1),Context(account,before),default);
            Check.True(failed.Prepared is null);Check.Equal(LocalGameplayStatus.PersistenceFailure,((LocalGameplayOutcome)failed.Outcome!).Result);
            Check.Equal(original,Facts());
        }
        finally{Sql("DROP TRIGGER fail_class");}
        var committed=Commit(await executor.ExecuteAsync(new LocalClassChangeCommand(1),Context(account,before),default));
        Check.Equal(LocalGameplayStatus.ClassChanged,committed.Result);
        Check.Bytes(options.ToArray(),committed.Account.GameOptions.ToArray());
        Check.Bytes(keys.ToArray(),committed.Account.Hotkeys.ToArray());
        var character=committed.Account.Selected!;
        Check.Equal((byte)1,character.Gameplay.Progression.GrowType);Check.Equal(account.Selected!.Revision+1,character.Revision);
        Check.Equal(account.Selected.Gameplay.Progression.Sp,character.Gameplay.Progression.Sp);
        Check.Equal(account.Selected.Gameplay.Progression.Tp,character.Gameplay.Progression.Tp);
        Check.Equal(account.Selected.Gameplay.Progression.Experience,character.Gameplay.Progression.Experience);
        Check.True(character.Gameplay.Skills.Any(s=>s.Id==10&&s.Level>=1));
        Check.Equal(account.Selected.Gameplay.Quests,character.Gameplay.Quests);
        string durable=Facts();
        var retry=await executor.ExecuteAsync(new LocalClassChangeCommand(1),Context(committed.Account,committed.Assets),default);
        Check.True(retry.Prepared is null);Check.Equal(LocalGameplayStatus.Unchanged,((LocalGameplayOutcome)retry.Outcome!).Result);
        Check.Equal(durable,Facts());
        var switchBranch=await executor.ExecuteAsync(new LocalClassChangeCommand(2),Context(committed.Account,committed.Assets),default);
        Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)switchBranch.Outcome!).Result);Check.Equal(durable,Facts());
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default))login.Commit();
        var stale=await executor.ExecuteAsync(new LocalClassChangeCommand(1),Context(committed.Account,committed.Assets),default);
        Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)stale.Outcome!).Result);
        using var restored=seed.Open();
        using var read=restored.CreateCommand();read.CommandText="SELECT gameplay_json FROM local_entry_characters";
        var profile=JsonSerializer.Deserialize<LocalGameplayProfile>((byte[])read.ExecuteScalar()!)!;
        Check.Equal((byte)1,profile.Progression.GrowType);Check.Equal(JsonSerializer.Serialize(character.Gameplay.Skills),JsonSerializer.Serialize(profile.Skills));
        void Sql(string sql)
        {using var db=seed.Open();using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();}
        string Facts()
            =>seed.Facts("SELECT revision,gameplay_json,stats_json,(SELECT r.receipts_json FROM local_character_receipts r WHERE r.character_id=local_entry_characters.id) FROM local_entry_characters");
    }
}
