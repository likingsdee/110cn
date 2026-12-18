using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class LocalGuildFoundingMySqlTests
{
    internal static LocalGuildDefinition Definition=>new(300000,new('A',64));
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Guild founding SQL commits creator-only fee master and witness together and cold-restores complete owned facts",Success);
        yield return("Guild founding SQL abandonment second-member failure insufficient fee stale owner and repeated C68 preserve all facts",Failures);
        yield return("Guild founding lost COMMIT preserves the original error and cold-recovers both committed or both uncommitted owners",UnknownCommit);
    }
    internal sealed class Fixture(MySqlTestDatabase database,MySqlWriteLease lease,MySqlStateStore store,CancellationToken token):IAsyncDisposable
    {
        public MySqlTestDatabase Database=>database;
        public MySqlWriteLease Lease=>lease;
        public MySqlStateStore Store=>store;
        public LocalSocialParticipant Creator {get;set;}=null!;
        public LocalSocialParticipant Witness {get;set;}=null!;
        public LocalGuildFoundingPlan Plan=>new(Creator,Witness,"Founders","初始公告\r\n共同建会",Definition);
        public ILocalGuildFoundingStore Founding=>(object)store as ILocalGuildFoundingStore??throw new NotSupportedException("The actual SQL store has no two-owner guild founding implementation");
        public async Task Sql(string text)
        {await using var db=await database.Factory.OpenAsync(token);using var sql=db.CreateCommand();sql.CommandText=text;await sql.ExecuteNonQueryAsync(token);}
        public async Task<long> Number(string text)
        {await using var db=await database.Factory.OpenAsync(token);using var sql=db.CreateCommand();sql.CommandText=text;return Convert.ToInt64(await sql.ExecuteScalarAsync(token));}
        public async Task<string> Facts()=>JsonSerializer.Serialize(new
        {
            Creator=await store.ReadSocialParticipantAsync(await store.ReadLocalEntryAsync(Creator.Account.OwnerGuid,Creator.Account.Epoch,token),token),
            Witness=await store.ReadSocialParticipantAsync(await store.ReadLocalEntryAsync(Witness.Account.OwnerGuid,Witness.Account.Epoch,token),token),
            Guilds=await Number("SELECT COUNT(*) FROM local_guilds"),Members=await Number("SELECT COUNT(*) FROM local_guild_members"),
            Sequence=await Number("SELECT high_water FROM local_guild_state WHERE singleton=1"),Services=await Number("SELECT COUNT(*) FROM local_guild_services")
        });
        public async ValueTask DisposeAsync(){await lease.DisposeAsync();await database.DisposeAsync();}
        internal static MySqlStateStore NewStore(MySqlWriteLease lease)
        {var store=new MySqlStateStore(lease);store.BindGuildDefinition(Definition);return store;}
        public static async Task<Fixture> Create(CancellationToken token,Guid? creatorOwner=null,Guid? witnessOwner=null)
        {
            var database=await MySqlTestDatabase.CreateAsync(token);MySqlWriteLease? lease=null;
            try
            {
                var state=await MySqlSchemaMigrations.PrepareAsync(database.Factory,["foundation","local-entry"],token);
                await using(var db=await database.Factory.OpenAsync(token))
                {
                    using var sql=db.CreateCommand();sql.CommandText="""
                        INSERT INTO local_entry_accounts(account,phase) VALUES('local',5);
                        INSERT INTO local_character_id_sequence(account,high_water) VALUES('local',0);
                        INSERT INTO local_asset_sequences(name,`next`) VALUES('pet_serial',1);
                        UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1
                        """;await sql.ExecuteNonQueryAsync(token);
                }
                lease=await MySqlWriteLease.AcquireAsync(database.Factory,state.DatabaseId,token);var store=NewStore(lease);
                var fixture=new Fixture(database,lease,store,token);
                fixture.Creator=await Person(store,creatorOwner??Guid.NewGuid(),"cloud:901","Founder",token);
                fixture.Witness=await Person(store,witnessOwner??Guid.NewGuid(),"cloud:902","Witness",token);
                return fixture;
            }
            catch{if(lease is not null)await lease.DisposeAsync();await database.DisposeAsync();throw;}
        }
        private static async Task<LocalSocialParticipant> Person(MySqlStateStore store,Guid owner,string identity,string name,CancellationToken token)
        {
            LocalAccountSnapshot account;
            using(var login=await store.PrepareLoginAsync(owner,identity,token)){login.Commit();account=login.Proposed;}
            using(var roster=await store.PrepareSaveAsync(account,account with{Phase=LocalEntryPhase.CharacterList},false,token)){roster.Commit();account=roster.Proposed;}
            var stats=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty.Add("hp_max",100).Add("mp_max",80).Add("founding_unrelated",777));
            using(var create=await store.PrepareCreateAsync(account,name,new(0,stats,new('A',64)),1,token)){create.Commit();account=create.Proposed;}
            using(var select=await store.PrepareSaveAsync(account,account with{Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,token)){select.Commit();account=select.Proposed;}
            var before=await store.ReadAssetsAsync(account,token);var actor=account.Selected! with{Gameplay=account.Selected!.Gameplay with
                {Initialized=true,Progression=account.Selected.Gameplay.Progression with{Hp=100,Mp=80}}};
            var item=new LocalItemTemplate(110,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('B',64))
                {WeaponQualification=LocalWeaponQualification.None};
            var next=LocalAssetsRules.PlanChange(account,before,[],[LocalGiftBoxRules.Grant(item,5,DateTimeOffset.UtcNow)],new(Gold:1000000,Coin:27),
                new("founding-fixture:"+actor.Id,"source","retained"),actor);
            using var seed=await store.PrepareGameplayChangeAsync(account,before,actor,next,token);seed.Commit();
            var assets=seed.ProposedAssets;var row=assets.Items.Single();var move=new LocalAssetMove(1,0,row.Slot,110,1,0,(ushort)(row.Slot+1),0,0,uint.MaxValue,0,0);
            return new(seed.ProposedAccount,assets with{LastMove=new(move,new(0,row.Slot,1,0,(ushort)(row.Slot+1)),assets.Revision)});
        }
    }
    private static async Task Success()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var f=await Fixture.Create(token);var plan=f.Plan;LocalGuildSnapshot guild;
        using(var prepared=await f.Founding.PrepareGuildFoundingAsync(plan,token))
        {
            LocalGuildFoundingRules.ValidatePrepared(plan,prepared);prepared.Commit();guild=prepared.Guild;
            f.Creator=prepared.ProposedCreator;f.Witness=prepared.ProposedWitness;
        }
        Check.Equal(700000L,f.Creator.Assets!.Gold);Check.Equal(1000000L,f.Witness.Assets!.Gold);
        Check.Equal(2L,await f.Number("SELECT COUNT(*) FROM local_guild_members"));Check.Equal(1L,await f.Number("SELECT high_water FROM local_guild_state WHERE singleton=1"));
        Check.Equal((byte)1,f.Creator.Account.Selected!.Gameplay.Guild!.Grade);Check.Equal((byte)5,f.Witness.Account.Selected!.Gameplay.Guild!.Grade);
        Check.Equal<LocalAssetMoveReceipt?>(null,f.Creator.Assets.LastMove);Check.Equal(plan.Witness.Assets!.LastMove,f.Witness.Assets.LastMove);
        await f.Database.Factory.ClearPoolAsync();var cold=Fixture.NewStore(f.Lease);
        foreach(var participant in new[]{f.Creator,f.Witness})
        {
            var current=await cold.ReadSocialParticipantAsync(participant.Account,token);
            Check.True(LocalAssetsRules.SameAccountFacts(participant.Account,current.Account));Check.True(LocalItemRules.SameAssets(participant.Assets!,current.Assets!));
            var read=(await cold.ReadGuildAsync(current.Account,token))!;
            Check.True(LocalGuildLifecycleRules.SameGuild(guild,read));Check.Equal(plan.Introduction,read.Notice);Check.Equal(1L,read.ServicesRevision);
        }
        string facts=await f.Facts();
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var repeat=await f.Founding.PrepareGuildFoundingAsync(plan,token);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var repeat=await f.Founding.PrepareGuildFoundingAsync(f.Plan,token);});
        Check.Equal(facts,await f.Facts());
    }
    private static async Task Failures()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var f=await Fixture.Create(token);string before=await f.Facts();
        using(var abandoned=await f.Founding.PrepareGuildFoundingAsync(f.Plan,token)){}
        Check.Equal(before,await f.Facts());
        await f.Sql("CREATE TRIGGER founding_second_member_fail BEFORE INSERT ON local_guild_members FOR EACH ROW BEGIN IF NEW.grade=5 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='second founder failure'; END IF; END");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await f.Founding.PrepareGuildFoundingAsync(f.Plan,token);});Check.Equal(before,await f.Facts());}
        finally{await f.Sql("DROP TRIGGER founding_second_member_fail");}
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var noGold=await f.Founding.PrepareGuildFoundingAsync(f.Plan with
            {Creator=f.Creator with{Assets=f.Creator.Assets! with{Gold=299999}}},token);});
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var old=await f.Founding.PrepareGuildFoundingAsync(f.Plan with
            {Witness=f.Witness with{Account=f.Witness.Account with{Epoch=f.Witness.Account.Epoch+1},Assets=f.Witness.Assets! with{Epoch=f.Witness.Account.Epoch+1}}},token);});
        Check.Equal(before,await f.Facts());
        var reduced=LocalAssetsRules.PlanChange(f.Creator.Account,f.Creator.Assets!,[],[],new(Gold:299999-f.Creator.Assets!.Gold));
        using(var payment=await f.Store.PrepareGameplayChangeAsync(f.Creator.Account,f.Creator.Assets!,f.Creator.Account.Selected!,reduced,token))
        {payment.Commit();f.Creator=new(payment.ProposedAccount,payment.ProposedAssets);}
        before=await f.Facts();
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var noGold=await f.Founding.PrepareGuildFoundingAsync(f.Plan,token);});
        Check.Equal(before,await f.Facts());
    }
    private static async Task UnknownCommit()
    {
        foreach(bool committed in new[]{false,true})
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
            await using var f=await Fixture.Create(token);var plan=f.Plan;
            var prepared=await f.Founding.PrepareGuildFoundingAsync(plan,token);
            var write=(MySqlWriteTransaction)prepared.GetType().GetFields(BindingFlags.Instance|BindingFlags.NonPublic)
                .Single(field=>field.FieldType==typeof(MySqlWriteTransaction)).GetValue(prepared)!;
            if(committed)write.Transaction.Commit();else write.Transaction.Rollback();
            Exception? observed=null;try{prepared.Commit();}catch(Exception error){observed=error;}
            Check.True(observed is not null&&observed is not LocalEntryPersistenceException);
            Check.True(ReferenceEquals(observed,typeof(MySqlWriteTransaction).GetField("_commitFailure",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(write)));
            prepared.Dispose();await f.Database.Factory.ClearPoolAsync();var cold=Fixture.NewStore(f.Lease);
            foreach(var person in new[]{plan.Creator,plan.Witness})
            {
                var account=await cold.ReadLocalEntryAsync(person.Account.OwnerGuid,person.Account.Epoch,token);
                var restored=await cold.ReadSocialParticipantAsync(account,token);
                Check.Equal(committed&&person==plan.Creator?700000L:1000000L,restored.Assets!.Gold);
                Check.Equal(committed,account.Selected!.Gameplay.Guild is not null);
                Check.True(LocalItemRules.SameAssets(person.Assets!,restored.Assets with{Gold=person.Assets!.Gold}));
                var expected=committed?(person==plan.Creator?prepared.ProposedCreator:prepared.ProposedWitness):person;
                Check.True(LocalAssetsRules.SameAccountFacts(expected.Account,account));
            }
            Check.Equal(committed?1L:0L,await f.Number("SELECT COUNT(*) FROM local_guilds"));
            Check.Equal(committed?2L:0L,await f.Number("SELECT COUNT(*) FROM local_guild_members"));
            Check.Equal(committed?1L:0L,await f.Number("SELECT high_water FROM local_guild_state WHERE singleton=1"));
            Check.Equal(committed?1L:0L,await f.Number("SELECT COUNT(*) FROM local_guild_services"));
        }
    }
}
