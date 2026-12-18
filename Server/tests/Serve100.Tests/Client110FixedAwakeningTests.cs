using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110FixedAwakeningTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN fixed first awakening marker and free ranks enforce profession branch stage and character level",MarkerAndEligibility);
        yield return("110CN fixed first awakening recovery preserves both page balances shortcuts ordinary skills and duel state",PagesAndBalances);
        yield return("110CN fixed first awakening prepared rollback and entry recovery commit before N19 then survive reconnect",StorageAndEntry);
        if(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DNF110_PVF_PATH"))
            &&!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")))
            yield return("110CN actual PVF fixed first awakening job0 level95 grow23 skill85 recovers rank10 without third awakening quests",ActualResources);
    }

    private static readonly DateTimeOffset Now=new(2026,12,8,10,0,0,TimeSpan.Zero);
    private const string FixedSkill="""
        [type]
        `[active]`
        [fixed level skill]
        [required level]
        50
        [required level range]
        5
        [maximum level]
        30
        [growtype maximum level]
        0 0 0 30 0 0
        [skill fitness growtype]
        3
        [skill fitness second growtype]
        1
        [purchase cost]
        0
        """;

    private sealed class Skills:ILocalSkillCatalog
    {
        public LocalSkillDefinition First {get;}=LocalSkillCatalog.Parse(85,FixedSkill);
        private readonly LocalSkillDefinition _ordinary=new(19,true,1,0,[20],[],[],[],[],[10],[],0,"SYNTHETIC");
        public LocalSkillDefinition? Get(byte job,ushort id)=>job==0?id switch{85=>First,19=>_ordinary,_=>null}:null;
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
        public ImmutableArray<LocalSkillDefinition> AutomaticAwakeningSkills(byte job)=>job==0?[First]:[];
    }
    private static LocalGameplayProfile Profile()=>LocalGameplayProfile.Empty with
    {
        Initialized=true,Skills=[new(19,2,2),new(85,1,7)],
        Progression=LocalProgressionState.Empty with {GrowType=0x23,Sp=99,Tp=7,Hp=100,Mp=80},
        SkillStyles=new(0,new([new(19,3,3),new(85,2,8)],17,8)),
        DuelSkills=new([new(19,1,4),new(85,1,9)],31,9)
    };
    private static LocalCharacter Character(LocalGameplayProfile profile)=>TownRouteCatalogTests.Character(95) with
        {Id=22,Job=0,Gameplay=profile};
    private static LocalAccountSnapshot Account(LocalGameplayProfile profile,bool contract=false)
    {
        var character=Character(profile);
        return LocalAccountSnapshot.Empty(Guid.NewGuid()) with {Epoch=1,Selected=character,Characters=[character],
            Phase=LocalEntryPhase.TownReady,Premium=LocalAccountPremium.Empty with
            {SkillMasterExpiresAt=contract?Now.AddHours(1).ToUnixTimeSeconds():0}};
    }
    private static byte Rank(LocalGameplayProfile profile)=>profile.Skills.Single(row=>row.Id==85).Level;

    private static Task MarkerAndEligibility()
    {
        var catalog=new Skills();var fixedSkill=catalog.First;var profile=Profile();
        Check.True(fixedSkill.FixedLevel);Check.True(!fixedSkill.Purchasable&&!fixedSkill.OrdinarySp&&!fixedSkill.UsesTp);
        Check.Equal((byte)10,LocalAutomaticAwakeningRules.FreeLevel(fixedSkill,95,profile));
        Check.Equal((byte)10,LocalAutomaticAwakeningRules.FreeLevel(fixedSkill,95,profile,true));
        Check.Equal((byte)1,LocalAutomaticAwakeningRules.FreeLevel(fixedSkill,50,profile));
        Check.Equal((byte)0,LocalAutomaticAwakeningRules.FreeLevel(fixedSkill,49,profile));
        foreach(byte grow in new byte[]{0x03,0x21,0x22,0x24,0x25})
            Check.Equal((byte)0,LocalAutomaticAwakeningRules.FreeLevel(fixedSkill,95,profile with
                {Progression=profile.Progression with {GrowType=grow}}));
        Check.Equal((byte)10,LocalAutomaticAwakeningRules.FreeLevel(fixedSkill,95,profile with
            {Progression=profile.Progression with {GrowType=0x13}}));
        Check.Equal((byte)0,LocalAutomaticAwakeningRules.FreeLevel(fixedSkill,95,profile with {Initialized=false}));
        var nonfixed=LocalSkillCatalog.Parse(85,FixedSkill.Replace("[fixed level skill]\n","",StringComparison.Ordinal));
        Check.True(!nonfixed.FixedLevel&&nonfixed.OrdinarySp);
        foreach(var unavailable in new[]{nonfixed,fixedSkill with {Active=false},fixedSkill with {FixedLevel=false},
            fixedSkill with {OrdinarySp=true},fixedSkill with {GuildSkill=true},fixedSkill with {ExpertSkill=true},
            fixedSkill with {SecondFitness=[1,2]},fixedSkill with {Costs=[1]},
            fixedSkill with {ThirdAwakeningRequirements=ImmutableDictionary<int,bool>.Empty.Add(1,true).Add(2,false)}})
            Check.Equal((byte)0,LocalAutomaticAwakeningRules.FreeLevel(unavailable,95,profile));
        Check.True(ReferenceEquals(profile,LocalAutomaticAwakeningRules.RestorePage(1,95,profile,catalog)));
        Check.True(profile.Quests.Cleared.IsEmpty); // No third-awakening quest grants this first awakening.
        return Task.CompletedTask;
    }

    private static Task PagesAndBalances()
    {
        var catalog=new Skills();var original=Profile();var account=Account(original,true);
        var restored=LocalAutomaticAwakeningRules.Recover(account,catalog,Now);
        AssertPages(original,restored);
        var character=account.Selected! with {Gameplay=restored};
        LocalAutomaticAwakeningRules.ValidatePlan(account,character,new(Now),catalog);
        Check.Throws<InvalidDataException>(()=>LocalAutomaticAwakeningRules.ValidatePlan(account,character with
            {Gameplay=restored with {Progression=restored.Progression with {Sp=100}}},new(Now),catalog));
        Check.True(ReferenceEquals(restored,LocalAutomaticAwakeningRules.Recover(account with {Selected=character},catalog,Now)));
        var withoutContract=LocalAutomaticAwakeningRules.Recover(Account(original),catalog,Now);
        AssertPages(original,withoutContract);
        Check.Equal((byte)10,Rank(withoutContract));
        return Task.CompletedTask;
    }

    private static void AssertPages(LocalGameplayProfile original,LocalGameplayProfile actual)
    {
        Check.Equal(original.Progression,actual.Progression);Check.Equal(JsonSerializer.Serialize(original.Quests),JsonSerializer.Serialize(actual.Quests));
        Check.Equal(original.CommandLocks,actual.CommandLocks);Check.Equal(original.SkillStyles!.Active,actual.SkillStyles!.Active);
        Check.Equal((byte)10,Rank(actual));Check.Equal((ushort)7,actual.Skills.Single(row=>row.Id==85).Slot);
        Check.Equal((byte)10,actual.SkillStyles.Other.Skills.Single(row=>row.Id==85).Level);
        Check.Equal((ushort)8,actual.SkillStyles.Other.Skills.Single(row=>row.Id==85).Slot);
        Check.Equal((byte)10,actual.DuelSkills!.Skills.Single(row=>row.Id==85).Level);
        Check.Equal((ushort)9,actual.DuelSkills.Skills.Single(row=>row.Id==85).Slot);
        Check.Equal(original.SkillStyles.Other.Sp,actual.SkillStyles.Other.Sp);Check.Equal(original.SkillStyles.Other.Tp,actual.SkillStyles.Other.Tp);
        Check.Equal(original.DuelSkills!.Sp,actual.DuelSkills.Sp);Check.Equal(original.DuelSkills.Tp,actual.DuelSkills.Tp);
        Check.Equal(original.Skills.Single(row=>row.Id==19),actual.Skills.Single(row=>row.Id==19));
        Check.Equal(original.SkillStyles.Other.Skills.Single(row=>row.Id==19),actual.SkillStyles.Other.Skills.Single(row=>row.Id==19));
        Check.Equal(original.DuelSkills.Skills.Single(row=>row.Id==19),actual.DuelSkills.Skills.Single(row=>row.Id==19));
    }

    private sealed record Bootstrap(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand;
    private sealed record InitialState(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"SyntheticOnly";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }
    private sealed class ProjectionTail:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Bootstrap boot)return ValueTask.FromResult(new CommandEffect("SyntheticBootstrap",new InitialState(boot.Account,boot.Assets)));
            var account=context.Snapshot.Get<LocalAccountSnapshot>()!;var assets=context.Snapshot.Get<LocalAssetsSnapshot>()!;
            if(command is LocalAssetsReadCommand)return ValueTask.FromResult(new CommandEffect("SyntheticAssetsRead",
                new LocalAssetsOutcome(LocalAssetsStatus.Projected,account,assets)));
            if(command is LocalMailAlarmCommand)return ValueTask.FromResult(new CommandEffect("SyntheticEmptyMailbox"));
            throw new InvalidOperationException("Unexpected fixed-awakening projection command: "+command.GetType().Name);
        }
    }
    private static async Task StorageAndEntry()
    {
        await using var fixture=await QuestCinematicTests.Fixture.Create("fixed-first-awakening");
        var original=Profile();var catalog=new Skills();
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=fixture.File,Pooling=false}.ToString()))
        {
            db.Open();using var seed=db.CreateCommand();seed.CommandText="UPDATE local_entry_characters SET level=95,gameplay_json=@profile WHERE id=@id";
            seed.Parameters.AddWithValue("@profile",JsonSerializer.Serialize(original));seed.Parameters.AddWithValue("@id",fixture.Account.Selected!.Id);
            Check.Equal(1,seed.ExecuteNonQuery());
        }
        await fixture.Reconnect(Guid.NewGuid());
        var executor=new LocalSkillsExecutor(fixture.AssetsStore,catalog,new LocalGameplayRulesTests.ProgressionCatalog(),new ProjectionTail(),()=>Now);
        string before=await fixture.ReadFactsAsync();
        var discarded=await executor.ExecuteAsync(new LocalAutomaticAwakeningRecoverCommand(),fixture.Context(),default);
        Check.True(discarded.Prepared is not null);using(discarded.Prepared!){}
        Check.Equal(before,await fixture.ReadFactsAsync());Check.Equal((byte)1,Rank(fixture.Account.Selected!.Gameplay));
        fixture.Sql("CREATE TRIGGER fail_fixed_awake BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'synthetic fixed awakening rollback'); END;");
        try
        {
            var failed=await executor.ExecuteAsync(new LocalAutomaticAwakeningRecoverCommand(),fixture.Context(),default);
            Check.True(failed.Prepared is null);var outcome=(LocalGameplayOutcome)failed.Outcome!;
            Check.Equal(LocalGameplayStatus.PersistenceFailure,outcome.Result);Check.True(outcome.StateChanges.IsEmpty);
            Check.Equal(before,await fixture.ReadFactsAsync());
        }
        finally{fixture.Sql("DROP TRIGGER fail_fixed_awake");}

        await using var session=new GameSession(16,executor);
        await fixture.Reconnect(session.Id);await session.SubmitAsync(new Bootstrap(fixture.Account,fixture.Assets));
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(bytes,_)=>
        {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask){Client110Bridge=true,SkillCatalog=catalog};
        var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,120,55,false,[],[]);
        var prior=fixture.Account with {Phase=LocalEntryPhase.Selected};
        await Client110AssetsSkillsModule.ProjectEntryAsync(prior,packet,context,new("LocalEntryTownLoading"),default);
        fixture.Account=session.Snapshot.Get<LocalAccountSnapshot>()!;fixture.Assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        AssertPages(original,fixture.Account.Selected!.Gameplay);
        var notice=frames.Single(frame=>frame.Class==0&&frame.Opcode==19);Check.Equal((ushort)55,notice.Sequence);
        // Independent native protobuf vector: SP/TP, then ordinary19 and fixed85 on each page.
        Check.Bytes(Convert.FromHexString("2E00000008131214086310071A060802101318021A0608071055180A1214081110081A060803101318031A0608081055180A"),notice.Body);
        string saved=await fixture.ReadFactsAsync();
        await Client110AssetsSkillsModule.ProjectEntryAsync(prior,packet,context,new("LocalEntryTownLoading"),default);
        Check.Equal(1,frames.Count(frame=>frame.Class==0&&frame.Opcode==19));Check.Equal(saved,await fixture.ReadFactsAsync());
        await fixture.Reconnect(Guid.NewGuid());AssertPages(original,fixture.Account.Selected!.Gameplay);
    }

    private static Task ActualResources()
    {
        using var provider=new PvfResourceProvider(Environment.GetEnvironmentVariable("DNF110_PVF_PATH")!,
            Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")!,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalSkillCatalog(provider);catalog.Prepare([0]);
        var skill=catalog.Get(0,85)!;Check.True(skill.FixedLevel&&!skill.OrdinarySp);
        Check.True(catalog.AutomaticAwakeningSkills(0).Any(row=>row.Id==85));
        var profile=Profile() with {Skills=[new(19,2,2)],SkillStyles=null,DuelSkills=null};
        var account=Account(profile);Check.Equal((ushort)22,account.Selected!.Id);Check.Equal((byte)0,account.Selected.Job);
        Check.Equal((byte)95,account.Selected.Level);Check.Equal((byte)0x23,profile.Progression.GrowType);
        Check.True(!profile.Quests.Cleared.ContainsKey(6413)&&!profile.Quests.Cleared.ContainsKey(6423));
        var restored=LocalAutomaticAwakeningRules.Recover(account,catalog,Now);
        Check.Equal((byte)10,Rank(restored));Check.Equal(profile.Progression,restored.Progression);Check.Equal(profile.Quests,restored.Quests);
        Check.Equal(profile.Skills.Single(),restored.Skills.Single(row=>row.Id==19));
        return Task.CompletedTask;
    }
}
