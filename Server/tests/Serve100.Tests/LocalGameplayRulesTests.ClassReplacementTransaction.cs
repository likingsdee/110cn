using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    internal sealed class ReplacementProgression(byte minimum=1,byte maximum=69) : ILocalProgressionCatalog
    {
        private readonly ProgressionCatalog _base=new();
        public LocalClassReplacementPolicy ClassReplacementPolicy=>new(minimum,maximum,[0,100113]);
        public long ThresholdForNext(byte level)=>_base.ThresholdForNext(level);
        public ushort SkillPointsAtLevel(byte level)=>_base.SkillPointsAtLevel(level);
        public LocalCharacterStats Growth(byte job,byte level,byte grow,LocalCharacterStats saved)=>_base.Growth(job,level,grow,saved);
    }
    private static async Task ClassReplacementTransaction()
    {
        var profile=new LocalGameplayProfile([new(10,2,9),new(12,1,0)],new(123,3,4,1,91,156,20261015,432,321),LocalQuestState.Empty,true);
        await using var seed=await Seed("RECLASS",true,profile);var store=seed.Store;var account=seed.Account;
        using(var ready=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){ready.Commit();account=ready.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        using(var grant=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,assets with {Gold=200226},default))
        {grant.Commit();account=grant.ProposedAccount;assets=grant.ProposedAssets;}
        var skills=new ClassChangeSkills();var progression=new ReplacementProgression();
        var executor=new LocalClassChangeExecutor(store,skills,progression,new FoundationExecutor());
        foreach(var request in new LocalClassReplacementCommand[]{new(0,0),new(3,0),new(2,2),new(2,255)})
            Check.Throws<InvalidDataException>(()=>LocalClassReplacementRules.Plan(account.Selected!,assets,request,skills,progression));
        SkillError(19,()=>LocalClassReplacementRules.Plan(account.Selected! with {Gameplay=profile with {Progression=profile.Progression with {GrowType=0}}},assets,new(2,0),skills,progression));
        foreach(byte grow in new byte[]{0x11,0x21,0x31})
            Check.Throws<InvalidDataException>(()=>LocalClassReplacementRules.Plan(account.Selected! with {Gameplay=profile with {Progression=profile.Progression with {GrowType=grow}}},assets,new(2,0),skills,progression));
        foreach(byte level in new byte[]{0,70})
            Check.Throws<InvalidDataException>(()=>LocalClassReplacementRules.Plan(account.Selected! with {Level=level},assets,new(2,0),skills,progression));
        Check.Throws<InvalidDataException>(()=>LocalClassReplacementRules.Plan(account.Selected!,assets,new(2,0),skills,new ReplacementProgression(15)));
        // Free replacement commits one count and refunds only paid rank 2.
        var free=Commit(await executor.ExecuteAsync(new LocalClassReplacementCommand(2,0),Context(account,assets),default));
        account=free.Account;assets=free.Assets!;
        Check.Equal(LocalGameplayStatus.ClassChanged,free.Result);Check.Equal((byte)1,account.Selected!.Gameplay.ClassReplacementCount);
        Check.Equal((ushort)23,account.Selected.Gameplay.Progression.Sp);Check.Equal(200226L,assets.Gold);
        string before=Facts();
        var preview=await executor.ExecuteAsync(new LocalClassReplacementCommand(1,1),Context(account,assets),default);
        using(preview.Prepared!)
        {
            Check.True(preview.Prepared is not null);var pending=(LocalGameplayOutcome)preview.Prepared!.Success.Outcome!;
            Check.Equal(100113L,pending.Assets!.Gold);Check.Equal((byte)2,pending.Account.Selected!.Gameplay.ClassReplacementCount);
        }
        Check.Equal(before,Facts());
        Sql("CREATE TRIGGER fail_reclass BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF NOT (NEW.gameplay_json <=> OLD.gameplay_json) THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic replacement rollback'; END IF; END");
        try
        {
            var failed=await executor.ExecuteAsync(new LocalClassReplacementCommand(1,0),Context(account,assets),default);
            Check.True(failed.Prepared is null);Check.Equal(LocalGameplayStatus.PersistenceFailure,((LocalGameplayOutcome)failed.Outcome!).Result);
            Check.Equal(before,Facts());Check.Equal((byte)1,account.Selected.Gameplay.ClassReplacementCount);Check.Equal(200226L,assets.Gold);
        }
        finally{Sql("DROP TRIGGER fail_reclass");}
        var paid=Commit(await executor.ExecuteAsync(new LocalClassReplacementCommand(1,1),Context(account,assets),default));
        account=paid.Account;assets=paid.Assets!;Check.Equal(100113L,assets.Gold);Check.Equal((byte)2,account.Selected!.Gameplay.ClassReplacementCount);
        Check.Equal((ushort)23,account.Selected.Gameplay.Progression.Sp);Check.Equal((ushort)4,account.Selected.Gameplay.Progression.Tp);
        string committed=Facts();
        var retry=await executor.ExecuteAsync(new LocalClassReplacementCommand(1,0),Context(account,assets),default);
        Check.True(retry.Prepared is null);Check.Equal(LocalGameplayStatus.Unchanged,((LocalGameplayOutcome)retry.Outcome!).Result);Check.Equal(committed,Facts());
        var oldAccount=account;var oldAssets=assets;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default)){select.Commit();account=select.Proposed;}
        assets=await store.ReadAssetsAsync(account,default);Check.Equal(100113L,assets.Gold);
        Check.Equal((byte)2,account.Selected!.Gameplay.ClassReplacementCount);Check.Equal((ushort)23,account.Selected.Gameplay.Progression.Sp);
        string owned=Facts();
        var stale=await executor.ExecuteAsync(new LocalClassReplacementCommand(2,0),Context(oldAccount,oldAssets),default);
        Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)stale.Outcome!).Result);Check.Equal(owned,Facts());
        void Sql(string sql)
        {using var db=seed.Open();using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();}
        string Facts()
            =>seed.Facts("SELECT revision,gameplay_json,stats_json,(SELECT r.receipts_json FROM local_character_receipts r WHERE r.character_id=local_entry_characters.id),gold,coin,state FROM local_entry_characters");
    }
}
