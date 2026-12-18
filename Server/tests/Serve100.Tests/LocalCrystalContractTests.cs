using System.Collections.Immutable;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Tests;

// Synthetic account97 entitlement and materials in an isolated MySQL fixture.
// Character preference and new-selection gates are the explicit reference policy,
// not a claim that the matched 100 client exposes an original server DB schema.
internal static class LocalCrystalContractTests
{
    private static readonly DateTimeOffset Now=DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Crystal selection Game current initialized owner expiry material and proof boundaries",Rules);
        yield return("Crystal selection MySQL exact preference rollback forged writer and cold reconnect",Storage);
        yield return("Crystal selection expired material-free origin1 replay never prepares and FF close persists",ReplayAndClose);
        yield return("Crystal selection MySQL character preferences remain independent across switches",CharacterScope);
        yield return("Crystal selection known MySQL pre-COMMIT failure preserves owner publication and permits retry",CommitFailure);
    }

    private static LocalItemTemplate Crystal(uint id)=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,
        uint.MaxValue,0,1,1,new string('A',64));
    private static async Task<QuestCinematicTests.Fixture> Seed(bool materials=true)
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();
        try
        {
            if(materials)
            {
                var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,
                    new LocalAssetGrant(Crystal(3033),3,new(0,0)),new LocalAssetGrant(Crystal(3262),2,new(0,0)));
                using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
                write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
            }
            await f.ExecuteMySqlAsync("INSERT INTO local_account_premium(account,premium_type,expires_at) VALUES('local',97,1800003600)");
            await f.Reconnect(Guid.NewGuid());
            Check.Equal((byte)255,f.Account.Selected!.Gameplay.CrystalContractSelection);
            Check.Equal(1_800_003_600L,f.Account.Premium.CrystalExpiresAt);
            return f;
        }
        catch{await f.DisposeAsync();throw;}
    }

    private static async Task Rules()
    {
        await using var f=await Seed();var account=f.Account;var before=f.Assets;
        foreach(byte selection in new byte[]{0,5})
        {
            var plan=LocalCrystalContractRules.Plan(account,before,0,selection,Now);
            Check.Equal(selection,plan.Character.Gameplay.CrystalContractSelection);
            Check.True(ReferenceEquals(before,plan.Assets));LocalCrystalContractRules.ValidatePlan(account,before,plan);
            Check.True(LocalItemRules.SameProfile(account.Selected!.Gameplay,
                LocalCrystalContractRules.RestoreSelection(plan.Character,account.Selected).Gameplay));
        }
        Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.Plan(account,before,0,1,Now));
        Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.Plan(account,before,0,0,Now.AddHours(1)));
        Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.Plan(account,before,0,0,Now.AddHours(2)));
        foreach(byte selection in new byte[]{6,254})
            Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.Plan(account,before,0,selection,Now));
        Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.Plan(account,before,2,0,Now));
        Check.Throws<LocalEntryLeaseException>(()=>LocalCrystalContractRules.Plan(account,before with {Epoch=before.Epoch+1},0,0,Now));
        var uninitialized=account with {Selected=account.Selected! with {Gameplay=account.Selected!.Gameplay with {Initialized=false}}};
        Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.Plan(uninitialized,before,0,0,Now));
        var plan0=LocalCrystalContractRules.Plan(account,before,0,0,Now);
        Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.ValidatePlan(account,before,plan0 with {Selection=5}));
        Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.ValidatePlan(account,before,plan0 with {Assets=before with {Gold=before.Gold+1}}));
        Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.ValidatePlan(account,before,
            plan0 with {Character=plan0.Character with {Level=23}}));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,before,plan0.Character,before));
        Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.Validate(account.Selected!.Gameplay with {CrystalContractSelection=6}));
        string facts=await Facts(f);
        var wrongOwner=await new LocalCrystalContractExecutor(f.AssetsStore,new FoundationExecutor(),()=>Now).ExecuteAsync(
            new LocalCrystalSelectionCommand(0,0),new CommandContext(Guid.NewGuid(),f.Context().Snapshot),default);
        Check.Equal(LocalCrystalSelectionStatus.LeaseLost,((LocalCrystalSelectionOutcome)wrongOwner.Outcome!).Result);
        Check.True(wrongOwner.Prepared is null);Check.True(((LocalCrystalSelectionOutcome)wrongOwner.Outcome!).StateChanges.IsEmpty);
        Check.Equal(facts,await Facts(f));
    }

    private static async Task Storage()
    {
        await using var f=await Seed();var before=f.Assets;var plan=LocalCrystalContractRules.Plan(f.Account,before,0,0,Now);
        string facts=await Facts(f);
        using(var abandoned=await f.AssetsStore.PrepareCrystalSelectionAsync(f.Account,before,plan,default)){}
        Check.Equal(facts,await Facts(f));
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var write=await f.AssetsStore.PrepareCrystalSelectionAsync(f.Account,before,plan with {Assets=before with {Gold=before.Gold+1}},default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var write=await f.AssetsStore.PrepareCrystalSelectionAsync(f.Account,before,plan with {Character=plan.Character with {Level=23}},default);});
        Check.Equal(facts,await Facts(f));
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER fail_crystal_selection BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN IF NOT (NEW.gameplay_json <=> OLD.gameplay_json) THEN
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='crystal selection rollback';
            END IF; END
            """);
        try
        {
            bool rejected=false;
            try
            {
                using var write=await f.AssetsStore.PrepareCrystalSelectionAsync(f.Account,before,plan,default);
                write.Commit();
            }
            catch(LocalEntryPersistenceException error) when(error.InnerException is MySqlException sql)
            {
                Check.Equal("AssetsPrepare",error.Phase);Check.Equal(1644,sql.Number);Check.Equal("crystal selection rollback",sql.Message);
                rejected=true;
            }
            Check.True(rejected,"Crystal write did not reach the native gameplay UPDATE fault");
            Check.Equal(facts,await Facts(f));
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_crystal_selection");}
        long revision=f.Account.Selected!.Revision;long accountRevision=f.Account.AssetRevision;
        using(var write=await f.AssetsStore.PrepareCrystalSelectionAsync(f.Account,before,plan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal((byte)0,f.Account.Selected!.Gameplay.CrystalContractSelection);
        Check.Equal(revision+1,f.Account.Selected.Revision);Check.Equal(accountRevision,f.Account.AssetRevision);
        Check.True(LocalItemRules.SameAssets(before,f.Assets));Check.Equal(3u,f.Assets.Items.Single(r=>r.Template.TemplateId==3033).Count);
        var stale=f.Account;await f.Reconnect(Guid.NewGuid());
        Check.Equal((byte)0,f.Account.Selected!.Gameplay.CrystalContractSelection);
        Check.Equal(revision+1,f.Account.Selected.Revision);
        var cold=await f.ColdMySqlStoreAsync();
        var loaded=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal((byte)0,loaded.Selected!.Gameplay.CrystalContractSelection);
        Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(loaded,default)));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{await cold.ReadAssetsAsync(stale,default);});
    }

    private static async Task ReplayAndClose()
    {
        await using var empty=await Seed(materials:false);var emptyStore=new TrackedStore(empty.AssetsStore);
        string emptyFacts=await Facts(empty);
        var refused=await Execute(empty,emptyStore,0,0);
        Check.Equal(LocalCrystalSelectionStatus.Rejected,refused.Result);Check.Equal(0,emptyStore.Prepares);
        Check.Equal("The selected crystal is unavailable",refused.Reason);Check.Equal(emptyFacts,await Facts(empty));

        await using var f=await Seed();var tracked=new TrackedStore(f.AssetsStore);
        Check.Equal(LocalCrystalSelectionStatus.Selected,(await Execute(f,tracked,0,0)).Result);
        Check.Equal(1,tracked.Prepares);Check.Equal(1,tracked.Commits);
        var materials=f.Assets.Items;
        string uids=string.Join(',',materials.Select(item=>item.InstanceId.ToString("N").ToUpperInvariant()).Order(StringComparer.Ordinal));
        const string registry="SELECT GROUP_CONCAT(HEX(uid) ORDER BY uid SEPARATOR ',') FROM local_asset_uid_registry";
        const string positions="SELECT COUNT(*) FROM local_asset_position_registry";
        Check.Equal(uids,(string?)await f.ReadMySqlScalarAsync(registry));
        long positionCount=await Number(f,positions);long assetRevision=f.Account.AssetRevision;
        var removed=LocalAssetMutations.PlanChange(f.Account,f.Assets,
            materials.Select(item=>new LocalAssetDebit(item.InstanceId,item.Count,item)).ToImmutableArray(),[],new());
        using(var consume=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,removed,default))
        {consume.Commit();f.Account=consume.ProposedAccount;f.Assets=consume.ProposedAssets;}
        Check.Equal(assetRevision+1,f.Account.AssetRevision);
        Check.Equal(0L,await Number(f,"SELECT COUNT(*) FROM local_shared_material_assets"));
        // Consumed identities remain issued. Ordinary shared material slots do not occupy vault positions.
        Check.Equal(uids,(string?)await f.ReadMySqlScalarAsync(registry));
        Check.Equal(positionCount,await Number(f,positions));
        await f.ExecuteMySqlAsync("UPDATE local_account_premium SET expires_at=1 WHERE account='local' AND premium_type=97");
        await f.Reconnect(Guid.NewGuid());Check.True(f.Assets.Items.IsEmpty);
        Check.Equal((byte)0,f.Account.Selected!.Gameplay.CrystalContractSelection);
        string facts=await Facts(f);long revision=f.Account.Selected.Revision;
        foreach(byte origin in new byte[]{1,1,0})
        {
            Check.Equal(LocalCrystalSelectionStatus.Replay,(await Execute(f,tracked,origin,0)).Result);
            Check.Equal(facts,await Facts(f));Check.Equal(revision,f.Account.Selected!.Revision);
            Check.Equal(1,tracked.Prepares);Check.Equal(1,tracked.Commits);
        }
        var rejected=await Execute(f,tracked,0,5);
        Check.Equal(LocalCrystalSelectionStatus.Rejected,rejected.Result);Check.Equal("Crystal contract is inactive",rejected.Reason);
        Check.Equal(facts,await Facts(f));Check.Equal(1,tracked.Prepares);
        var before=f.Assets;
        Check.Equal(LocalCrystalSelectionStatus.Selected,(await Execute(f,tracked,0,255)).Result);
        Check.Equal((byte)255,f.Account.Selected!.Gameplay.CrystalContractSelection);
        Check.Equal(revision+1,f.Account.Selected.Revision);Check.Equal(2,tracked.Prepares);Check.Equal(2,tracked.Commits);
        Check.True(LocalItemRules.SameAssets(before,f.Assets));Check.Equal(1L,f.Account.Premium.CrystalExpiresAt);
        await f.Reconnect(Guid.NewGuid());Check.Equal((byte)255,f.Account.Selected!.Gameplay.CrystalContractSelection);
        facts=await Facts(f);Check.Equal(LocalCrystalSelectionStatus.Replay,(await Execute(f,tracked,1,255)).Result);
        Check.Equal(facts,await Facts(f));Check.Equal(2,tracked.Prepares);Check.Equal(2,tracked.Commits);
    }

    private static async Task CharacterScope()
    {
        await using var f=await Seed();var tracked=new TrackedStore(f.AssetsStore);ushort first=f.Account.Selected!.Id;
        Check.Equal(LocalCrystalSelectionStatus.Selected,(await Execute(f,tracked,0,0)).Result);
        await Select(f,null);
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        using(var create=await f.EntryStore.PrepareCreateAsync(f.Account,"CrystalAlt",template,1,default))
        {create.Commit();f.Account=create.Proposed;}
        ushort second=f.Account.Characters.Single(c=>c.Id!=first).Id;
        await Select(f,second);Check.Equal((byte)255,f.Account.Selected!.Gameplay.CrystalContractSelection);
        Check.Equal(1_800_003_600L,f.Account.Premium.CrystalExpiresAt);
        Check.Equal(LocalCrystalSelectionStatus.Selected,(await Execute(f,tracked,0,5)).Result);
        await Select(f,first);Check.Equal((byte)0,f.Account.Selected!.Gameplay.CrystalContractSelection);
        await Select(f,second);Check.Equal((byte)5,f.Account.Selected!.Gameplay.CrystalContractSelection);
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        var cold=await f.ColdMySqlStoreAsync();
        await Select(f,first);Check.Equal((byte)0,(await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!.Gameplay.CrystalContractSelection);
        await Select(f,second);Check.Equal((byte)5,(await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!.Gameplay.CrystalContractSelection);
        Check.Equal(3u,f.Assets.Items.Single(r=>r.Template.TemplateId==3033).Count);
        Check.Equal(2u,f.Assets.Items.Single(r=>r.Template.TemplateId==3262).Count);
    }

    private static async Task CommitFailure()
    {
        await using var f=await Seed();var tracked=new TrackedStore(f.AssetsStore);
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalCrystalContractExecutor(tracked,new FoundationExecutor(),()=>Now)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("CrystalBoot"));
        var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        await f.ExecuteMySqlAsync("""
            CREATE TABLE crystal_commit_witness(character_id BIGINT NOT NULL,revision BIGINT NOT NULL,gameplay_json LONGBLOB NOT NULL,
                PRIMARY KEY(character_id,revision)) ENGINE=InnoDB;
            CREATE TRIGGER crystal_commit_observe AFTER UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN IF NOT (NEW.gameplay_json <=> OLD.gameplay_json) THEN
                INSERT INTO crystal_commit_witness VALUES(NEW.id,NEW.revision,NEW.gameplay_json);
            END IF; END
            """);
        string facts=await Facts(f);
        tracked.RejectNextBeforeCommit=true;
        var failed=await owner.SubmitAsync(new LocalCrystalSelectionCommand(0,0));
        Check.Equal(LocalCrystalSelectionStatus.PersistenceFailure,((LocalCrystalSelectionOutcome)failed.Outcome!).Result);
        Check.Equal(facts,await Facts(f));Check.Equal(1,tracked.Prepares);Check.Equal(1,tracked.Commits);Check.Equal(1,tracked.Disposals);
        Check.Equal((byte?)0,tracked.PreparedSelection);Check.Equal(0,tracked.StorageCommits);
        Check.Equal(0L,await Number(f,"SELECT COUNT(*) FROM crystal_commit_witness"));
        Check.True(ReferenceEquals(account,owner.Snapshot.Get<LocalAccountSnapshot>()));
        Check.True(ReferenceEquals(assets,owner.Snapshot.Get<LocalAssetsSnapshot>()));
        Check.True(owner.Snapshot.Active);Check.True(owner.UncertainCommit is null);
        // The same trigger also runs on retry, binding the witness to the committed mutation.
        var retry=await owner.SubmitAsync(new LocalCrystalSelectionCommand(0,0));
        Check.Equal(LocalCrystalSelectionStatus.Selected,((LocalCrystalSelectionOutcome)retry.Outcome!).Result);
        Check.Equal((byte)0,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.CrystalContractSelection);
        Check.True(LocalItemRules.SameAssets(assets,owner.Snapshot.Get<LocalAssetsSnapshot>()!));Check.Equal(2,tracked.Commits);
        Check.Equal(2,tracked.Prepares);Check.Equal(2,tracked.Disposals);Check.Equal(1,tracked.StorageCommits);
        Check.Equal(1L,await Number(f,"SELECT COUNT(*) FROM crystal_commit_witness"));
        Check.Equal(1L,await Number(f,"""
            SELECT COUNT(*) FROM crystal_commit_witness w JOIN local_entry_characters c
                ON c.id=w.character_id AND c.revision=w.revision AND c.gameplay_json=w.gameplay_json
            """));
    }

    private static async Task Select(QuestCinematicTests.Fixture f,ushort? id)
    {
        if(f.Account.Selected is not null)
        {
            using var list=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default);
            list.Commit();f.Account=list.Proposed;
        }
        if(id is null)return;
        using(var select=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with
            {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(c=>c.Id==id)},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
    }

    private static async Task<LocalCrystalSelectionOutcome> Execute(QuestCinematicTests.Fixture f,TrackedStore store,byte origin,byte selection)
    {
        var effect=await new LocalCrystalContractExecutor(store,new FoundationExecutor(),()=>Now)
            .ExecuteAsync(new LocalCrystalSelectionCommand(origin,selection),f.Context(),default);
        using var prepared=effect.Prepared;
        var publication=prepared is null?effect:prepared.Commit()??prepared.Success;
        var outcome=(LocalCrystalSelectionOutcome)publication.Outcome!;
        if(outcome.Result is LocalCrystalSelectionStatus.Selected or LocalCrystalSelectionStatus.Replay)
        {f.Account=outcome.Account;f.Assets=outcome.Assets!;}
        else Check.True(outcome.StateChanges.IsEmpty);
        return outcome;
    }

    private static async Task<string> Facts(QuestCinematicTests.Fixture f)
    {
        await using var db=await f.OpenMySqlAsync();
        var facts=new List<string>();
        foreach(string table in new[]{"local_entry_accounts","local_entry_characters","local_account_premium",
            "local_character_receipts","local_shared_material_assets","local_item_assets","local_weapon_assets",
            "local_asset_sequences","local_asset_uid_registry","local_asset_position_registry"})
        {
            using var query=db.CreateCommand();query.CommandText="SELECT * FROM "+table;
            await using var rows=await query.ExecuteReaderAsync();var values=new List<string>();
            while(await rows.ReadAsync())values.Add(JsonSerializer.Serialize(Enumerable.Range(0,rows.FieldCount)
                .Select(i=>rows.IsDBNull(i)?null:rows.GetValue(i)).ToArray()));
            facts.Add(table+":"+string.Join('\n',values.Order(StringComparer.Ordinal)));
        }
        return string.Join('\n',facts);
    }

    private static async Task<long> Number(QuestCinematicTests.Fixture f,string sql)=>Convert.ToInt64(await f.ReadMySqlScalarAsync(sql));

    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"SyntheticCrystalState";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"CrystalBoot"}
                ?ValueTask.FromResult(new CommandEffect("SyntheticCrystalState",new Boot(f.Account,f.Assets)))
                :inner.ExecuteAsync(command,context,token);
    }
    private sealed class TrackedStore(ILocalAssetsStore actual):ILocalAssetsStore
    {
        public int Prepares,Commits,Disposals,StorageCommits;
        public bool RejectNextBeforeCommit;
        public byte? PreparedSelection;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalAssetsSnapshot next,CancellationToken token)=>actual.PrepareAssetsAsync(expected,before,next,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)=>actual.PrepareGameplayChangeAsync(expected,before,character,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareCrystalSelectionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalCrystalSelectionPlan plan,CancellationToken token)
        {
            var write=await actual.PrepareCrystalSelectionAsync(expected,before,plan,token);Prepares++;
            PreparedSelection=write.ProposedAccount.Selected!.Gameplay.CrystalContractSelection;
            return new TrackedWrite(this,write);
        }
        private sealed class TrackedWrite(TrackedStore owner,IPreparedLocalAssetsWrite actual):IPreparedLocalAssetsWrite
        {
            private int _disposed;
            public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public LocalBattlePassGameplayProgress? BattlePassProgress=>actual.BattlePassProgress;
            public void Commit()
            {
                owner.Commits++;
                if(owner.RejectNextBeforeCommit)
                {
                    owner.RejectNextBeforeCommit=false;
                    throw new LocalEntryPersistenceException("Commit",new IOException("Fixture stopped before MySQL COMMIT"));
                }
                actual.Commit();owner.StorageCommits++;
            }
            public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0){owner.Disposals++;actual.Dispose();}}
        }
    }
}
