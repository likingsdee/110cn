using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class LocalGuildMembershipMySqlTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Guild MySQL join grade delegation offline expulsion and multi-account dissolution roll back atomically",Transactions);
        yield return("Guild application format4 migration preserves accounts, resumes empty DDL, and fences lost or unmarked records",ApplicationMigration);
        yield return("Guild applications rollback, replacement, offline approval and cold recovery preserve real membership",Applications);
        yield return("Guild free join serializes recruitment changes and rolls back pending-row and membership changes together",FreeJoin);
        yield return("Guild same account unselected delegation and expulsion preserve the selected character assets",SameAccount);
    }
    private static async Task ApplicationMigration()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using(var writer=await MySqlLocalEntryTests.Activate(fixture))
        {
            var store=Store(writer);
            var master=await Create(store,Guid.NewGuid(),"cloud:713","MigrateMaster",token);
            var applicant=await Create(store,Guid.NewGuid(),"cloud:714","MigratePlayer",token);
            using(var guild=await store.PrepareGuildCreateAsync(master.Account,master.Assets!,"Migrate",Definition,token))guild.Commit();
            using var application=await store.PrepareApplicationAsync(applicant.Account,new(348,"Migrate","Retain"),token);
            application.Commit();
        }
        await using var db=await fixture.Factory.OpenAsync(token);
        using var sql=db.CreateCommand();
        var state=(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",token))!;
        Task<MySqlStorageState> Upgrade()=>MySqlSchemaMigrations.PrepareAsync(fixture.Factory,state.Modules.Split(','),token,state.DatabaseId,activeCloudOnly:true);
        async Task Execute(string text){sql.CommandText=text;await sql.ExecuteNonQueryAsync(token);}
        async Task<long> Scalar(string text){sql.CommandText=text;return Convert.ToInt64(await sql.ExecuteScalarAsync(token));}
        const string markOld="UPDATE s9a1_storage_state SET format_version=4 WHERE singleton=1";
        await Execute(markOld);
        await Check.ThrowsAsync<InvalidDataException>(async()=>await Upgrade());
        Check.Equal(1L,await Scalar("SELECT COUNT(*) FROM local_guild_applications WHERE message='Retain'"));
        Check.Equal(4L,await Scalar("SELECT format_version FROM s9a1_storage_state"));
        await Execute("DROP TABLE local_guild_applications,local_account_adventure");
        await Check.ThrowsAsync<InvalidDataException>(async()=>await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db,state.Modules,token));
        Check.Equal(state,await Upgrade());
        await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.GuildApplications,token);
        await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.Adventure,token);
        Check.Equal(0L,await Scalar("SELECT COUNT(*) FROM local_guild_applications"));
        Check.Equal(2L,await Scalar("SELECT COUNT(*) FROM local_entry_characters WHERE name IN ('MigrateMaster','MigratePlayer')"));
        await Execute(markOld);
        Check.Equal(state,await Upgrade());
        Check.Equal((long)MySqlSchemaMigrations.FormatVersion,await Scalar("SELECT format_version FROM s9a1_storage_state"));
        await Execute("DROP TABLE local_guild_applications");
        await Check.ThrowsAsync<InvalidDataException>(async()=>await Upgrade());
    }
    private static async Task Applications()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=Store(lease);
        var master=await Create(store,Guid.NewGuid(),"cloud:711","ApplyMaster",token);
        var applicant=await Create(store,Guid.NewGuid(),"cloud:712","ApplyTarget",token);
        var managerId=master.Account.Selected!.Id;
        var targetId=applicant.Account.Selected!.Id;
        using(var founding=await store.PrepareGuildCreateAsync(master.Account,master.Assets!,"ApplyGuild",Definition,token))
        {founding.Commit();master=new(founding.ProposedAccount,founding.ProposedAssets);}
        var guild=(await store.ReadGuildAsync(master.Account,token))!;
        var apply=new LocalGuildApplicationCommand(348,guild.Name,"Please join");
        using(var abandoned=await store.PrepareApplicationAsync(applicant.Account,apply,token)){}
        Check.True((await store.ReadApplicationsAsync(applicant.Account,365,token)).Guild is null);
        await Change(applicant,apply);
        var old=(await store.ReadApplicationsAsync(master.Account,352,token)).Rows.Single();
        await Change(applicant,apply);
        Check.Equal(old,(await store.ReadApplicationsAsync(master.Account,352,token)).Rows.Single());
        await Check.ThrowsAsync<InvalidDataException>(()=>Change(applicant,apply with{Message="Changed"}));
        await Check.ThrowsAsync<InvalidDataException>(()=>Change(master,apply));
        await Check.ThrowsAsync<InvalidDataException>(()=>Change(applicant,new(349,Reference:guild.Id+1)));
        await Change(applicant,new(349,Reference:guild.Id));
        await Change(applicant,apply);
        var current=(await store.ReadApplicationsAsync(master.Account,352,token)).Rows.Single();
        Check.True(current.Request!=old.Request);
        await Check.ThrowsAsync<InvalidDataException>(()=>Change(master,new(351,Reference:targetId,Server:1){Application=old.Request}));
        await store.ReleaseOwnerAsync(applicant.Account.OwnerGuid,token);
        applicant=await store.ReadSocialParticipantAsync((await store.FindSocialCharacterAsync("ApplyTarget",token))!.Account,token);
        Check.True(applicant.Account.OwnerGuid==Guid.Empty&&applicant.Account.Selected is null);
        var approve=new LocalGuildLifecyclePlan(guild,managerId,targetId,LocalGuildLifecycleOperation.Approve,0,[master,applicant]){Application=current.Request};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var stale=await store.PrepareGuildLifecycleAsync(approve with{Application=old.Request},token);});
        using(var abandoned=await store.PrepareGuildLifecycleAsync(approve,token)){}
        await using(var db=await database.Factory.OpenAsync(token))
        {
            using var sql=db.CreateCommand();
            sql.CommandText="CREATE TRIGGER refuse_application BEFORE INSERT ON local_guild_members FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='approval rollback'";
            await sql.ExecuteNonQueryAsync(token);
            try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var rolledBack=await store.PrepareGuildLifecycleAsync(approve,token);});}
            finally{sql.CommandText="DROP TRIGGER refuse_application";await sql.ExecuteNonQueryAsync(token);}
        }
        Check.Equal(current,(await store.ReadApplicationsAsync(master.Account,352,token)).Rows.Single());
        Check.True((await store.FindSocialCharacterAsync("ApplyTarget",token))!.Character.Gameplay.Guild is null);
        using(var write=await store.PrepareGuildLifecycleAsync(approve,token))
        {write.Commit();master=write.ProposedParticipants.Single(p=>p.Account.Account==master.Account.Account);}
        await database.Factory.ClearPoolAsync();
        var cold=Store(lease);
        Check.True((await cold.ReadApplicationsAsync(master.Account,352,token)).Rows.IsEmpty);
        var restored=(await cold.FindSocialCharacterAsync("ApplyTarget",token))!;
        Check.Equal(new LocalGuildMembership(guild.Id,guild.Name,4,guild.Mark),restored.Character.Gameplay.Guild);
        Check.Equal(2,(await cold.ReadGuildAsync(master.Account,token))!.Members.Length);
        async Task Change(LocalSocialParticipant actor,LocalGuildApplicationCommand command)
        {using var write=await store.PrepareApplicationAsync(actor.Account,command,token);write.Commit();}
    }
    private static async Task FreeJoin()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=Store(lease);
        var master=await Create(store,Guid.NewGuid(),"cloud:719","FreeMaster",token);
        var player=await Create(store,Guid.NewGuid(),"cloud:720","FreePlayer",token);
        using(var founding=await store.PrepareGuildCreateAsync(master.Account,master.Assets!,"FreeGuild",Definition,token))
        {
            founding.Commit();
            master=new(founding.ProposedAccount,founding.ProposedAssets);
        }
        var guild=(await store.ReadGuildAsync(master.Account,token))!;
        var apply=new LocalGuildApplicationCommand(348,guild.Name,"Original application");
        using(var pending=await store.PrepareApplicationAsync(player.Account,apply,token))
            pending.Commit();
        var original=(await store.ReadApplicationsAsync(master.Account,352,token)).Rows.Single();
        var plan=LocalGuildServicesRules.Plan(master.Account,guild,new(732,"",new(2,false,0,1)));
        using(var mode=await store.PrepareGuildServicesAsync(master.Account,plan,token))
        {
            // Start C348 while C732 holds the global guild lock. Once C732 is
            // committed, C348 must observe the free mode in its own transaction.
            var joining=store.PrepareApplicationAsync(player.Account,apply,token,player.Assets).AsTask();
            mode.Commit();
            using var rolledBack=await joining;
            Check.Equal(guild.Id,rolledBack.JoinedParticipant!.Account.Selected!.Gameplay.Guild!.Id);
            Check.Equal(2,rolledBack.View.JoinedGuild!.Members.Length);
        }
        Check.Equal(original,(await store.ReadApplicationsAsync(master.Account,352,token)).Rows.Single());
        Check.True((await store.ReadSocialParticipantAsync(player.Account,token)).Account.Selected!.Gameplay.Guild is null);

        await using(var db=await database.Factory.OpenAsync(token))
        {
            using var sql=db.CreateCommand();
            sql.CommandText="CREATE TRIGGER refuse_free_join BEFORE INSERT ON local_guild_members FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='free join rollback'";
            await sql.ExecuteNonQueryAsync(token);
            try
            {
                await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
                {
                    using var write=await store.PrepareApplicationAsync(player.Account,apply,token,player.Assets);
                });
            }
            finally {sql.CommandText="DROP TRIGGER refuse_free_join";await sql.ExecuteNonQueryAsync(token);}
        }
        Check.Equal(original,(await store.ReadApplicationsAsync(master.Account,352,token)).Rows.Single());
        using(var write=await store.PrepareApplicationAsync(player.Account,apply,token,player.Assets))
        {
            write.Commit();
            player=write.JoinedParticipant!;
        }
        Check.True((await store.ReadApplicationsAsync(master.Account,352,token)).Rows.IsEmpty);
        var saved=await store.ReadSocialParticipantAsync(player.Account,token);
        Check.Equal(guild.Id,saved.Account.Selected!.Gameplay.Guild!.Id);
        Check.True(LocalItemRules.SameAssets(player.Assets!,saved.Assets!));
        using var retry=await store.PrepareApplicationAsync(player.Account,apply,token,player.Assets);
        Check.True(retry.JoinedParticipant is null);
        Check.Equal(2,retry.View.JoinedGuild!.Members.Length);
        retry.Commit();
    }

    private static async Task SameAccount()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=Store(lease);var first=await Create(store,Guid.NewGuid(),"cloud:75","GuildSameFirst",token);
        var second=await Create(store,Guid.NewGuid(),"cloud:76","GuildSameSecond",token);
        using(var create=await store.PrepareGuildCreateAsync(first.Account,first.Assets!,"SameGuild",Definition,token))
        {create.Commit();first=new(create.ProposedAccount,create.ProposedAssets);}
        var guild=(await store.ReadGuildAsync(first.Account,token))!;ushort original=first.Account.Selected!.Id,other=second.Account.Selected!.Id;
        async Task Apply(LocalGuildLifecycleOperation operation,ushort actor,ushort target,byte grade=0)
        {
            using var write=await store.PrepareGuildLifecycleAsync(new(guild,actor,target,operation,grade,[first,second]),token);write.Commit();
            first=write.ProposedParticipants.Single(p=>p.Account.Account==first.Account.Account);
            second=write.ProposedParticipants.Single(p=>p.Account.Account==second.Account.Account);guild=write.Guild!;
        }
        await Apply(LocalGuildLifecycleOperation.Join,original,other);await Apply(LocalGuildLifecycleOperation.Grade,original,other,2);
        var stats=first.Account.Selected!.Stats;
        using(var roster=await store.PrepareSaveAsync(first.Account,first.Account with{Phase=LocalEntryPhase.CharacterList,Selected=null},false,token))
        {roster.Commit();first=new(roster.Proposed,null);}
        using(var create=await store.PrepareCreateAsync(first.Account,"GuildSameAlt",new(0,stats,new string('A',64)),1,token))
        {create.Commit();first=new(create.Proposed,null);}
        ushort alternate=first.Account.Characters.Last().Id;await Select(alternate);
        var living=first.Account.Selected! with{Gameplay=first.Account.Selected!.Gameplay with
            {Initialized=true,Progression=first.Account.Selected.Gameplay.Progression with{Hp=100,Mp=80}}};
        using(var ready=await store.PrepareGameplayChangeAsync(first.Account,first.Assets!,living,first.Assets!,token))
        {ready.Commit();first=new(ready.ProposedAccount,ready.ProposedAssets);}
        await Apply(LocalGuildLifecycleOperation.Join,other,alternate);Check.Equal(3,guild.Members.Length);
        await Select(original);await Apply(LocalGuildLifecycleOperation.Grade,original,alternate,2);
        await Apply(LocalGuildLifecycleOperation.Delegate,original,alternate);
        Check.Equal(original,first.Account.Selected!.Id);Check.Equal((byte)1,first.Account.Characters.Single(c=>c.Id==alternate).Gameplay.Guild!.Grade);
        await Select(alternate);var selectedAssets=first.Assets!;
        await Apply(LocalGuildLifecycleOperation.Kick,alternate,original);
        Check.True(first.Account.Characters.Single(c=>c.Id==original).Gameplay.Guild is null);
        Check.Equal(alternate,first.Account.Selected!.Id);Check.True(LocalItemRules.SameAssets(selectedAssets,first.Assets!));
        await store.ReleaseOwnerAsync(second.Account.OwnerGuid,token);
        second=await store.ReadSocialParticipantAsync((await store.FindSocialCharacterAsync("GuildSameSecond",token))!.Account,token);
        await Apply(LocalGuildLifecycleOperation.Dissolve,alternate,alternate);
        Check.True(first.Account.Characters.All(c=>c.Gameplay.Guild is null)&&second.Account.Characters.All(c=>c.Gameplay.Guild is null));
        async Task Select(ushort id)
        {
            if(first.Account.Selected is {} current&&current.Id!=id)
            {
                using var roster=await store.PrepareSaveAsync(first.Account,first.Account with{Phase=LocalEntryPhase.CharacterList,Selected=null},false,token);
                roster.Commit();first=new(roster.Proposed,null);
            }
            using var select=await store.PrepareSaveAsync(first.Account,first.Account with{Phase=LocalEntryPhase.TownReady,
                Selected=first.Account.Characters.Single(c=>c.Id==id)},false,token);
            select.Commit();first=new(select.Proposed,await store.ReadAssetsAsync(select.Proposed,token));
        }
    }
    private static async Task Transactions()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=Store(lease);var first=await Create(store,Guid.NewGuid(),"cloud:71","GuildFirst",token);
        var second=await Create(store,Guid.NewGuid(),"cloud:72","GuildSecond",token);
        using(var create=await store.PrepareGuildCreateAsync(first.Account,first.Assets!,"Alpha",Definition,token))
        {create.Commit();first=new(create.ProposedAccount,create.ProposedAssets);}
        var guild=(await store.ReadGuildAsync(first.Account,token))!;ushort a=first.Account.Selected!.Id,b=second.Account.Selected!.Id;
        LocalGuildLifecyclePlan Plan(LocalGuildLifecycleOperation operation,ushort actor,ushort target,byte grade=0)
            =>new(guild,actor,target,operation,grade,[first,second]);
        async Task Apply(LocalGuildLifecyclePlan plan)
        {
            using var write=await store.PrepareGuildLifecycleAsync(plan,token);write.Commit();
            first=write.ProposedParticipants.Single(p=>p.Account.Account==first.Account.Account);
            second=write.ProposedParticipants.Single(p=>p.Account.Account==second.Account.Account);
            guild=write.Guild!;
        }
        var join=Plan(LocalGuildLifecycleOperation.Join,a,b);string before=await Facts();
        using(var abandoned=await store.PrepareGuildLifecycleAsync(join,token)){}
        Check.Equal(before,await Facts());
        await Sql("CREATE TRIGGER reject_guild_join BEFORE INSERT ON local_guild_members FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='guild join rollback'");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await store.PrepareGuildLifecycleAsync(join,token);});
            Check.Equal(before,await Facts());
        }
        finally{await Sql("DROP TRIGGER reject_guild_join");}
        await Apply(join);Check.Equal(2,guild.Members.Length);Check.Equal((byte)4,second.Account.Selected!.Gameplay.Guild!.Grade);
        using(var memo=await store.PrepareGuildServicesAsync(second.Account,
            LocalGuildServicesRules.Plan(second.Account,guild,new(224,"old memo")),token))
        {memo.Commit();guild=memo.Guild;}
        Check.Equal("old memo",guild.MemberMemos[b]);
        await Apply(Plan(LocalGuildLifecycleOperation.Leave,b,b));Check.True(!guild.MemberMemos.ContainsKey(b));
        await Apply(Plan(LocalGuildLifecycleOperation.Join,a,b));Check.True(!guild.MemberMemos.ContainsKey(b));
        await Sql("UPDATE local_guilds SET master_id="+b+" WHERE id="+guild.Id);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{await store.ReadGuildAsync(first.Account,token);});
        await Sql("UPDATE local_guilds SET master_id="+a+" WHERE id="+guild.Id);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await store.PrepareGuildLifecycleAsync(join,token);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var forbidden=await store.PrepareGuildLifecycleAsync(Plan(LocalGuildLifecycleOperation.Leave,a,a),token);});
        await Apply(Plan(LocalGuildLifecycleOperation.Grade,a,b,2));await Apply(Plan(LocalGuildLifecycleOperation.Delegate,a,b));
        Check.Equal((byte)1,second.Account.Selected!.Gameplay.Guild!.Grade);Check.Equal((byte)2,first.Account.Selected!.Gameplay.Guild!.Grade);
        Check.Equal(1,guild.Members.Count(m=>m.Grade==1));
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var forbidden=await store.PrepareGuildLifecycleAsync(Plan(LocalGuildLifecycleOperation.Kick,a,b),token);});
        await store.ReleaseOwnerAsync(first.Account.OwnerGuid,token);
        first=await store.ReadSocialParticipantAsync((await store.FindSocialCharacterAsync("GuildFirst",token))!.Account,token);
        Check.True(first.Assets is null&&first.Account.OwnerGuid==Guid.Empty);
        await Apply(Plan(LocalGuildLifecycleOperation.Kick,b,a));Check.True(first.Account.Characters.Single().Gameplay.Guild is null);
        Check.Equal(1,guild.Members.Length);
        // Bring the first member back, then leave it offline for dissolution.
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),first.Account.Account,token)){login.Commit();first=new(login.Proposed,null);}
        using(var select=await store.PrepareSaveAsync(first.Account,first.Account with{Phase=LocalEntryPhase.TownReady,Selected=first.Account.Characters.Single()},false,token))
        {select.Commit();first=new(select.Proposed,await store.ReadAssetsAsync(select.Proposed,token));}
        await Apply(Plan(LocalGuildLifecycleOperation.Join,b,a));
        await store.ReleaseOwnerAsync(first.Account.OwnerGuid,token);
        first=await store.ReadSocialParticipantAsync((await store.FindSocialCharacterAsync("GuildFirst",token))!.Account,token);
        var dissolve=Plan(LocalGuildLifecycleOperation.Dissolve,b,b);before=await Facts();
        using(var abandoned=await store.PrepareGuildLifecycleAsync(dissolve,token)){}Check.Equal(before,await Facts());
        await Sql("CREATE TRIGGER reject_guild_delete BEFORE DELETE ON local_guilds FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='guild dissolve rollback'");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await store.PrepareGuildLifecycleAsync(dissolve,token);});
            Check.Equal(before,await Facts());
        }
        finally{await Sql("DROP TRIGGER reject_guild_delete");}
        await Apply(dissolve);Check.True(guild is null);Check.True(first.Account.Characters.Single().Gameplay.Guild is null);
        Check.True(second.Account.Selected!.Gameplay.Guild is null);
        var cold=Store(lease);Check.True((await cold.ReadSocialParticipantAsync(second.Account,token)).Account.Selected!.Gameplay.Guild is null);
        await using(var db=await database.Factory.OpenAsync(token))
        {
            using var query=db.CreateCommand();query.CommandText="SELECT (SELECT COUNT(*) FROM local_guilds)+(SELECT COUNT(*) FROM local_guild_members)";
            Check.Equal(0L,Convert.ToInt64(await query.ExecuteScalarAsync(token)));
            query.CommandText="SELECT gold FROM local_entry_characters WHERE name='GuildFirst'";
            Check.Equal(700000L,Convert.ToInt64(await query.ExecuteScalarAsync(token)));
        }
        async Task<string> Facts()=>JsonSerializer.Serialize(new{First=await store.ReadSocialParticipantAsync(first.Account,token),Second=await store.ReadSocialParticipantAsync(second.Account,token),Guild=await store.ReadGuildAsync(second.Account.Selected?.Gameplay.Guild is not null?second.Account:first.Account,token)});
        async Task Sql(string sql)
        {await using var db=await database.Factory.OpenAsync(token);using var command=db.CreateCommand();command.CommandText=sql;await command.ExecuteNonQueryAsync(token);}
    }
    internal static LocalGuildDefinition Definition=>new(300000,new string('A',64));
    internal static MySqlStateStore Store(MySqlWriteLease lease)
    {var store=new MySqlStateStore(lease);store.BindAssetCarryPolicy(new LocalAuctionTests.Policy());store.BindGuildDefinition(Definition);return store;}
    internal static async Task<LocalSocialParticipant> Create(MySqlStateStore store,Guid owner,string identity,string name,CancellationToken token)
    {
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(owner,identity,token)){login.Commit();account=login.Proposed;}
        using(var roster=await store.PrepareSaveAsync(account,account with{Phase=LocalEntryPhase.CharacterList},false,token)){roster.Commit();account=roster.Proposed;}
        var values=new[]{"hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"}
            .ToImmutableDictionary(k=>k,k=>k=="hp_max"?100L:k=="mp_max"?80L:k=="inventory_limit"?100000L:1L);
        using(var create=await store.PrepareCreateAsync(account,name,new(0,new(values),new string('A',64)),1,token)){create.Commit();account=create.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with{Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,token)){select.Commit();account=select.Proposed;}
        var assets=await store.ReadAssetsAsync(account,token);
        var character=account.Selected! with{Level=10,Gameplay=account.Selected!.Gameplay with{Initialized=true,Progression=account.Selected.Gameplay.Progression with{Hp=100,Mp=80}}};
        using var seed=await store.PrepareGameplayChangeAsync(account,assets,character,LocalAssetsRules.PlanChange(account,assets,[],[],new(Gold:1000000-assets.Gold)),token);
        seed.Commit();return new(seed.ProposedAccount,seed.ProposedAssets);
    }
}
