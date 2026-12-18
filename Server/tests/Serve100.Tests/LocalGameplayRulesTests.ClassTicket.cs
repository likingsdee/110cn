using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    private sealed class TicketSkills : ILocalSkillCatalog
    {
        private readonly ReplacementSkillCatalog _base=new();
        public LocalSkillDefinition? Get(byte job,ushort id)=>_base.Get(job,id);
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>_base.Initial(job);
        public bool SupportsBranch(byte job,byte grow)=>_base.SupportsBranch(job,grow);
        public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte grow)
            =>(grow&15)==1?[new(20,3),new(50,(byte)(1+(grow>>4)))]:[new(30,1),new(60,(byte)(1+(grow>>4)))];
    }
    internal const string ClassTicketText="""
        [name]
        `转职变更书 第2册`
        [grade]
        1
        [rarity]
        3
        [usable job]
        `[swordman]`
        [/usable job]
        [attach type]
        `[account]`
        [minimum level]
        51
        [maximum level]
        100
        [stackable type]
        `[waste]` 0
        [action type]
        `[class change]`
        [/action type]
        [action usable place]
        `[seria room]` `[village]` `[dont use assult]`
        [/action usable place]
        [action usable server type]
        `[general server]` `[event server]`
        [/action usable server type]
        """;
    internal static LocalClassTicketDefinition TicketDefinition()
    {
        var template=LocalPvfGiftItemTemplates.Parse(2660779,false,ClassTicketText,new string('A',64));
        return LocalClassTicketResources.Parse(template,ClassTicketText);
    }
    private static Task ClassTicketStages()
    {
        var skills=new TicketSkills();
        for(byte stage=0;stage<=3;stage++)
        {
            var profile=ReplacementSkillProfile() with {Skills=[new(10,2,0),new(40,1,102),new(20,4,1),new(50,(byte)(stage+1),103)]};
            profile=profile with {Progression=profile.Progression with {GrowType=(byte)((stage<<4)|1)},
                DuelSkills=new(profile.Skills,101,12),SkillStyles=new(1,new(profile.Skills,201,22))};
            var next=LocalClassReplacementSkills.Replace(0,100,profile,(byte)((stage<<4)|2),skills);
            Check.Equal((byte)((stage<<4)|2),next.Progression.GrowType);
            Check.Equal((ushort)57,next.Progression.Sp);Check.Equal((ushort)17,next.Progression.Tp);
            Check.Equal((ushort)151,next.DuelSkills!.Sp);Check.Equal((ushort)251,next.SkillStyles!.Other.Sp);
            foreach(var page in new[]{next.Skills,next.DuelSkills.Skills,next.SkillStyles.Other.Skills})
            {Check.True(page.All(s=>s.Id is not (20 or 50)));Check.Equal((byte)(stage+1),page.Single(s=>s.Id==60).Level);}
            Check.Equal(profile.Quests,next.Quests);Check.Equal(profile.ClassReplacementCount,next.ClassReplacementCount);
            var round=LocalClassReplacementSkills.Replace(0,100,next,(byte)((stage<<4)|1),skills);
            Check.Equal(next.Progression.Sp,round.Progression.Sp);Check.Equal((byte)(stage+1),round.Skills.Single(s=>s.Id==50).Level);
        }
        byte[] raw=[65,0,2,0];var dto=LocalClassChangePackets.ReadTicket(raw);
        Check.Equal((ushort)65,dto.Slot);Check.Equal((byte)2,dto.Grow);Check.Equal((byte)0,dto.Mode);
        foreach(byte[] bad in new byte[][]{[],raw[..^1],[..raw,0]})Check.Throws<ProtocolException>(()=>LocalClassChangePackets.ReadTicket(bad));
        var definition=TicketDefinition();Check.Equal((byte)100,definition.MaximumLevel);
        foreach(string bad in new[]{ClassTicketText+"\n[cool time]\n1000",ClassTicketText.Replace("100\n","101\n"),
            ClassTicketText.Replace("[/action type]",""),ClassTicketText.Replace("[class change]","[jumping lv]")})
            Check.Throws<InvalidDataException>(()=>LocalClassTicketResources.Parse(definition.Template,bad));
        return Task.CompletedTask;
    }
    private static async Task ClassTicketTransaction()
    {
        var profile=new LocalGameplayProfile([new(10,2,9),new(12,1,0)],new(123,3,4,0x21,91,156,20261015,432,321),LocalQuestState.Empty,true);
        await using var seed=await Seed("CLASSTICKET",true,profile);var store=seed.Store;var account=seed.Account;
        using(var ready=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){ready.Commit();account=ready.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);var definition=TicketDefinition();
        var planned=LocalAssetsRules.PlanGrant(account,assets,LocalGiftBoxRules.Grant(definition.Template,2,DateTimeOffset.UtcNow));
        using(var grant=await store.PrepareGameplayChangeAsync(account,assets,account.Selected! with {Level=100},planned,default))
        {grant.Commit();account=grant.ProposedAccount;assets=grant.ProposedAssets;}
        var source=LocalItemRules.All(assets).Single(i=>i.Template.TemplateId==2660779);
        var skills=new ClassChangeSkills();var progression=new ProgressionCatalog();var quests=new QuestCatalog();
        var executor=new LocalClassTicketExecutor(store,id=>id==2660779?definition:null,skills,progression,quests,new NpcRangeDefaultRoutes(),new FoundationExecutor());
        var request=new LocalClassTicketCommand(source.Slot,2,0);
        string original=Facts();
        foreach(var bad in new[]{request with {Slot=64},request with {Grow=0},request with {Grow=3},request with {Mode=2}})
        {var reject=await executor.ExecuteAsync(bad,Ready(),default);Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)reject.Outcome!).Result);Check.Equal(original,Facts());}
        var notTown=await executor.ExecuteAsync(request,Context(account,assets),default);Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)notTown.Outcome!).Result);
        foreach(byte level in new byte[]{50,101})
            Check.Throws<InvalidDataException>(()=>LocalClassTicketRules.Plan(account with {Selected=account.Selected! with {Level=level}},assets,request,definition,skills,progression,quests,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        foreach(var invalid in new[]{source with {Attributes=source.Attributes with {Locked=true}},
            source with {Attributes=source.Attributes with {ExpiresAt=1}},source with {Template=source.Template with {ResourceHash=new string('B',64)}}})
            Check.Throws<InvalidDataException>(()=>LocalClassTicketRules.Plan(account,assets with {Items=[invalid]},request,definition,skills,progression,quests,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        foreach(byte grow in new byte[]{0,0x20,0x41})
            Check.Throws<InvalidDataException>(()=>LocalClassTicketRules.Plan(account with {Selected=account.Selected! with
                {Gameplay=profile with {Progression=profile.Progression with {GrowType=grow}}}},assets,request,definition,skills,progression,quests,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        var awakening=LocalQuestCatalog.Parse(6403,MeetNpc) with {AdvancementChain=4};
        var active=profile with {Quests=profile.Quests with {Active=profile.Quests.Active.Add(6403,new(awakening.Hash,[],ImmutableHashSet<string>.Empty))}};
        Check.Throws<InvalidDataException>(()=>LocalClassTicketRules.Plan(account with {Selected=account.Selected! with {Gameplay=active}},assets,request,definition,skills,progression,new QuestCatalog(awakening),DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        using((await executor.ExecuteAsync(request,Ready(),default)).Prepared!){ }
        Check.Equal(original,Facts());
        Sql("CREATE TRIGGER fail_ticket BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF NOT (NEW.gameplay_json <=> OLD.gameplay_json) THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic class ticket rollback'; END IF; END");
        try{var failure=await executor.ExecuteAsync(request,Ready(),default);Check.Equal(LocalGameplayStatus.PersistenceFailure,((LocalGameplayOutcome)failure.Outcome!).Result);Check.Equal(original,Facts());}
        finally{Sql("DROP TRIGGER fail_ticket");}
        var result=Commit(await executor.ExecuteAsync(request,Ready(),default));account=result.Account;assets=result.Assets!;
        Check.Equal(LocalGameplayStatus.ClassChanged,result.Result);Check.Equal((byte)0x22,account.Selected!.Gameplay.Progression.GrowType);
        Check.Equal((ushort)23,account.Selected.Gameplay.Progression.Sp);Check.Equal(1u,LocalItemRules.All(assets).Single(i=>i.InstanceId==source.InstanceId).Count);
        Check.Equal((byte)0,account.Selected.Gameplay.ClassReplacementCount);Check.Equal(0L,assets.Gold);
        string saved=Facts();var retry=await executor.ExecuteAsync(request,Ready(),default);Check.Equal(LocalGameplayStatus.Unchanged,((LocalGameplayOutcome)retry.Outcome!).Result);Check.Equal(saved,Facts());
        var stale=Ready();
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default)){select.Commit();account=select.Proposed;}
        assets=await store.ReadAssetsAsync(account,default);Check.Equal((byte)0x22,account.Selected!.Gameplay.Progression.GrowType);
        Check.Equal(1u,LocalItemRules.All(assets).Single(i=>i.InstanceId==source.InstanceId).Count);
        var old=await executor.ExecuteAsync(request with {Grow=1},stale,default);Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)old.Outcome!).Result);
        CommandContext Ready(){var c=Context(account,assets);return c with {Snapshot=c.Snapshot with {Modules=c.Snapshot.Modules!.SetItem(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town,true))}};}
        void Sql(string sql){using var db=seed.Open();using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
        string Facts()=>seed.Facts("SELECT revision,gameplay_json,stats_json,(SELECT r.receipts_json FROM local_character_receipts r WHERE r.character_id=local_entry_characters.id),gold FROM local_entry_characters")
            +seed.Facts("SELECT instance_id,count FROM local_item_assets ORDER BY instance_id");
    }
}
