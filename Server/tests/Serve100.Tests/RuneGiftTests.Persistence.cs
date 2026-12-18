using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class RuneGiftTests
{
    private const uint PersistenceBoxId=870001,PersistenceOldRuneId=100400003,PersistenceRuneId=100400002;
    private static readonly string PersistenceHash=new('A',64);
    private static readonly DateTimeOffset PersistenceNow=DateTimeOffset.FromUnixTimeSeconds(1800000000);

    internal static IEnumerable<(string,Func<Task>)> PersistenceCases()
    {
        yield return("Talisman asset model rejects missing mixed detail worn endpoints and recycled identities",PersistenceModelGuards);
        yield return("Talisman selected gift MySQL source JSON UID rollback replay and cold restoration",()=>PersistenceGift(false));
        yield return("Talisman random gift MySQL source JSON UID rollback replay and cold restoration",()=>PersistenceGift(true));
    }

    private static LocalItemTemplate PersistenceBox=>new(PersistenceBoxId,LocalItemKind.Stackable,65,120,
        ushort.MaxValue,10,0,1,ushort.MaxValue,PersistenceHash){PvfGiftItem=true};
    private static LocalGiftSpecialProduct PersistenceProduct(uint id)=>LocalPvfGiftSpecialResources.Parse(id,RuneText,PersistenceHash);

    private static Task PersistenceModelGuards()
    {
        var product=PersistenceProduct(PersistenceRuneId);var grant=LocalGiftSpecialRewards.Create(product,0,PersistenceNow,1);
        Check.True(!LocalSpecialAssetsRules.ValidTemplate(product.Template with {Rune=null}));
        Check.True(!LocalSpecialAssetsRules.ValidTemplate(product.Template with {WornSlot=0}));
        Check.True(!LocalSpecialAssetsRules.ValidTemplate(product.Template with {MaximumDurability=1}));
        Check.True(!LocalSpecialAssetsRules.ValidTemplate(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar) with {Rune=product.Template.Rune}));
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,[grant with {Rune=null}]));
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,[grant with {Rune=new(Guid.NewGuid())}]));
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,
            [grant with {Avatar=new(Guid.Empty,[],[],0)}]));
        var pending=LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,[grant]);
        var materialized=pending.MaterializeSpecialAssets(Guid.NewGuid,()=>throw new InvalidOperationException("Talisman allocated a pet serial"));
        var saved=materialized.SpecialAssets.Items.Single();
        Check.True(LocalSpecialAssetsRules.FitsWornSlot(saved.Template,34));
        LocalSpecialAssetsRules.Validate(new([saved with {Location=3,Slot=34}]));
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.Validate(new([saved with {Location=3,Slot=33}])));
        Check.True(!LocalSpecialAssetsRules.Same(saved,saved with {Rune=new(Guid.NewGuid())}));
        var repeated=Guid.NewGuid();var corrupt=pending.MaterializeSpecialAssets(()=>repeated,()=>0);
        Check.True(!LocalSpecialAssetsRules.MatchesSpecialMaterialization(pending,corrupt));
        return Task.CompletedTask;
    }

    private sealed class PersistenceItems : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==PersistenceBoxId?PersistenceBox:new CommerceIntegrationTests.Items().Get(id);
    }
    private sealed class PersistenceCatalog(bool random) : ILocalCommerceCatalog
    {
        private readonly ILocalCommerceCatalog _inner=CommerceTests.FixtureCatalog();
        private readonly LocalGiftBoxReward _reward=Reward();
        private static LocalGiftBoxReward Reward()
        {var product=PersistenceProduct(PersistenceRuneId);return new(PersistenceRuneId,1,null){SpecialProduct=product,AttachType=product.AttachType};}
        public int GiftReads {get;private set;}
        public LocalGiftBoxDefinition? FindGiftBox(uint id)
        {
            GiftReads++;
            if(id!=PersistenceBoxId)return _inner.FindGiftBox(id);
            return random?new(PersistenceBox,-1,[]){RandomUse=true,SetDisjointInstanceType=true,SetBanTransportStone=true,
                    RandomPools=[new(1,[new(1,_reward)])]}
                :new(PersistenceBox,1,[new([_reward],[])]){SetDisjointInstanceType=true,SetBanTransportStone=true};
        }
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint id)=>_inner.ResolveNpc(character,npc,shop,id);
        public LocalCashOffer ResolveCash(LocalCharacter character,uint id)=>_inner.ResolveCash(character,id);
        public uint SalePrice(uint id)=>_inner.SalePrice(id);
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint id,Random? random=null)=>_inner.DisassemblyRewards(id,random);
        public void RequireNpc(LocalCharacter character,uint npc)=>_inner.RequireNpc(character,npc);
    }
    private sealed class PersistenceBoundary(MySqlStateStore actual) : ILocalAssetsStore
    {
        public int Preparations {get;private set;}
        public LocalEntryPersistenceException? LastFailure {get;private set;}
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            Preparations++;
            try{return await actual.PrepareGameplayChangeAsync(expected,before,character,next,token);}
            catch(LocalEntryPersistenceException error){LastFailure=error;throw;}
        }
    }
    private static async Task PersistenceEnter(GameSession owner)
    {
        await owner.SubmitAsync(new LocalLoginCommand());await owner.SubmitAsync(new LocalListCommand());
        await owner.SubmitAsync(new LocalSelectCommand(0));await owner.SubmitAsync(new LocalTownSyncCommand());
        await owner.SubmitAsync(new LocalTownSyncCommand());
    }
    private static LocalAccountSnapshot PersistenceAccount(GameSession owner)=>owner.Snapshot.Get<LocalAccountSnapshot>()!;
    private static async Task<LocalCommerceOutcome> PersistenceRun(GameSession owner,LocalCommerceCommand command)
        =>(LocalCommerceOutcome)(await owner.SubmitAsync(command)).Outcome!;
    private static LocalCashPackageOpenCommand PersistenceCommand(bool random,ushort slot,ushort sequence=901)
        =>new(sequence,slot){Selections=random?[]:[new(PersistenceRuneId,0)],RequestOpcode=160,RandomRequest=random};
    private static async Task PersistenceSql(CommerceTestDatabase database,string sql)
    {
        await using var db=await database.Factory.OpenAsync(default);using var command=db.CreateCommand();
        command.CommandText=sql;await command.ExecuteNonQueryAsync();
    }
    private static async Task<ImmutableHashSet<Guid>> PersistenceUids(CommerceTestDatabase database)
    {
        await using var db=await database.Factory.OpenAsync(default);using var command=db.CreateCommand();
        command.CommandText="SELECT uid FROM local_asset_uid_registry";await using var rows=await command.ExecuteReaderAsync();
        var ids=ImmutableHashSet.CreateBuilder<Guid>();
        while(await rows.ReadAsync())ids.Add(new Guid(rows.GetFieldValue<byte[]>(0),bigEndian:true));
        return ids.ToImmutable();
    }
    private static async Task<string> PersistenceFacts(CommerceTestDatabase database)
    {
        await using var db=await database.Factory.OpenAsync(default);await using var transaction=await db.BeginTransactionAsync();
        var tables=new List<List<object?[]>>();
        foreach(string sql in new[]{
            "SELECT id,revision,gold,coin,gameplay_json FROM local_entry_characters ORDER BY id",
            "SELECT account,cera,asset_revision FROM local_entry_accounts ORDER BY account",
            "SELECT instance_id,template_json,`count`,location,slot,attributes_json,raw119,detail FROM local_item_assets ORDER BY instance_id",
            "SELECT uid FROM local_asset_uid_registry ORDER BY uid",
            "SELECT name,`next` FROM local_asset_sequences ORDER BY name"})
        {
            using var command=db.CreateCommand();command.Transaction=transaction;command.CommandText=sql;
            await using var reader=await command.ExecuteReaderAsync();var rows=new List<object?[]>();
            while(await reader.ReadAsync())
            {
                var cells=new object?[reader.FieldCount];
                for(int i=0;i<cells.Length;i++)cells[i]=reader.IsDBNull(i)?null:reader.GetValue(i);
                rows.Add(cells);
            }
            tables.Add(rows);
        }
        await transaction.CommitAsync();return JsonSerializer.Serialize(tables);
    }
    private static async Task<LocalSpecialAssetsState> PersistenceSeed(CommerceTestDatabase database)
    {
        await CommerceIntegrationTests.Seed(database);var store=await database.OpenStoreAsync();LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Selected=account.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default))
        {select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        var avatar=new LocalSpecialTemplate(870002,LocalSpecialItemKind.Avatar,0,45,1,ushort.MaxValue,PersistenceHash);
        var pet=new LocalSpecialTemplate(870003,LocalSpecialItemKind.Pet,26,0,1,ushort.MaxValue,PersistenceHash);
        var profile=LocalSpecialAssetsRules.PlanGrant(account.Selected!.Gameplay,[
            LocalGiftSpecialRewards.Avatar(new(avatar,ImmutableDictionary<byte,ushort>.Empty.Add(0,ushort.MaxValue)),0,PersistenceNow,123),
            LocalGiftSpecialRewards.Pet(pet,PersistenceNow,"KEEP"),
            LocalGiftSpecialRewards.Create(PersistenceProduct(PersistenceOldRuneId),0,PersistenceNow)]);
        var next=LocalAssetMutations.PlanChange(account,before,[],[LocalGiftBoxRules.Grant(PersistenceBox,1,PersistenceNow)],new());
        using(var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected with {Gameplay=profile},next,default))
        {write.Commit();account=write.ProposedAccount;}
        using(var exit=await store.PrepareSaveAsync(account,account with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();

        // Source-owned synthetic existing instances retain bytes the gift creator does not interpret.
        // The fixture is offline here; normal creation above allocated all durable identities.
        await using var db=await database.Factory.OpenAsync(default);using var command=db.CreateCommand();
        command.CommandText="SELECT gameplay_json FROM local_entry_characters";
        var saved=JsonSerializer.Deserialize<LocalGameplayProfile>((byte[])(await command.ExecuteScalarAsync())!)!;
        var preserved=saved with {SpecialAssets=saved.SpecialAssets with {Items=saved.SpecialAssets.Items.Select(row=>
        {
            byte[] core=row.Core153.ToArray();core[130]=77;core[140]=0x5a;core[152]=91;
            return row with {Core153=core.ToImmutableArray(),Avatar=row.Avatar is {} detail?detail with {Sockets=[1,2,3],Colors=[4,5],Option=7}:null};
        }).ToImmutableArray()}};
        LocalSpecialAssetsRules.Validate(preserved.SpecialAssets);
        var json=JsonSerializer.SerializeToNode(preserved)!.AsObject();
        foreach(var item in json["SpecialAssets"]!["Items"]!.AsArray())
            if(item!["Template"]!["Kind"]!.GetValue<int>()!=(int)LocalSpecialItemKind.RuneTotem)item!.AsObject().Remove("Rune");
        json["LegacyRuneExtension"]=JsonNode.Parse("""{"large":18446744073709551615,"note":"保留旧顶层扩展"}""");
        command.CommandText="UPDATE local_entry_characters SET gameplay_json=@json,revision=revision+1";
        command.Parameters.Add("@json",MySqlDbType.LongBlob).Value=JsonSerializer.SerializeToUtf8Bytes(json);
        Check.Equal(1,await command.ExecuteNonQueryAsync());
        return preserved.SpecialAssets;
    }
    private static async Task PersistenceAssertExtension(CommerceTestDatabase database)
    {
        await using var db=await database.Factory.OpenAsync(default);using var command=db.CreateCommand();
        command.CommandText="SELECT gameplay_json FROM local_entry_characters";
        using var json=JsonDocument.Parse((byte[])(await command.ExecuteScalarAsync())!);
        var legacy=json.RootElement.GetProperty("LegacyRuneExtension");
        Check.Equal("18446744073709551615",legacy.GetProperty("large").GetRawText());
        Check.Equal("保留旧顶层扩展",legacy.GetProperty("note").GetString());
    }
    private static async Task PersistenceGift(bool random)
    {
        await using var database=await CommerceTestDatabase.CreateAsync();var oldSpecial=await PersistenceSeed(database);
        var store=await database.RestartStoreAsync();await store.InitializeLocalEntryAsync(default);
        var boundary=new PersistenceBoundary(store);var catalog=new PersistenceCatalog(random);
        GameSession Owner(MySqlStateStore actual,ILocalAssetsStore assets)=>new(8,
            new LocalCommerceExecutor(assets,catalog,new PersistenceItems(),new LocalEntryExecutor(actual,new CommerceIntegrationTests.Characters()),clock:()=>PersistenceNow));
        LocalAccountSnapshot retired;LocalAssetsSnapshot committed;LocalSpecialAssetsState committedSpecial;ushort slot;
        await using(var owner=Owner(store,boundary))
        {
            await PersistenceEnter(owner);var account=PersistenceAccount(owner);var before=await store.ReadAssetsAsync(account,default);
            Check.True(LocalSpecialAssetsRules.SameState(oldSpecial,account.Selected!.Gameplay.SpecialAssets));
            slot=before.Items.Single(row=>row.Template.TemplateId==PersistenceBoxId).Slot;
            var source=before.Items.Single();string original=await PersistenceFacts(database);
            var published=owner.Snapshot.Get<LocalAssetsSnapshot>();
            var priorUids=await PersistenceUids(database);
            // Character JSON and both new GUID registrations have already been written when source deletion fails.
            await PersistenceSql(database,FormattableString.Invariant($"""
                CREATE TRIGGER reject_talisman_source BEFORE DELETE ON local_item_assets FOR EACH ROW
                BEGIN
                    IF NOT EXISTS(SELECT 1 FROM local_entry_characters
                        WHERE id=OLD.character_id AND revision={before.Revision+1}
                        AND JSON_LENGTH(JSON_EXTRACT(CONVERT(gameplay_json USING utf8mb4),'$.SpecialAssets.Items'))=4) THEN
                        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='talisman profile was not staged';
                    END IF;
                    IF (SELECT COUNT(*) FROM local_asset_uid_registry)<>{priorUids.Count+2} THEN
                        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='talisman identities were not staged';
                    END IF;
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='talisman source rollback';
                END
                """));
            var command=PersistenceCommand(random,slot);
            try
            {
                var failed=await PersistenceRun(owner,command);Check.Equal(LocalCommerceStatus.PersistenceFailure,failed.Result);
                Check.Equal("AssetsPrepare",failed.Reason);
                Check.True(boundary.LastFailure?.InnerException is MySqlException {Number:1644,SqlState:"45000",Message:"talisman source rollback"});
                Check.Equal(original,await PersistenceFacts(database));
                Check.True(ReferenceEquals(published,owner.Snapshot.Get<LocalAssetsSnapshot>()));
                Check.True(LocalAssetsRules.SameAccountFacts(account,PersistenceAccount(owner)));
                var cold=await new MySqlStateStore(database.Lease).ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
                Check.True(LocalSpecialAssetsRules.SameState(oldSpecial,cold.Selected!.Gameplay.SpecialAssets));
                Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
            }
            finally{await PersistenceSql(database,"DROP TRIGGER reject_talisman_source");}
            var opened=await PersistenceRun(owner,command);Check.Equal(LocalCommerceStatus.PackageOpened,opened.Result);
            committed=opened.Assets!;committedSpecial=opened.Account.Selected!.Gameplay.SpecialAssets;
            Check.Equal(2,boundary.Preparations);Check.Equal(before.Revision+1,committed.Revision);
            Check.Equal(before.AccountRevision,committed.AccountRevision);
            Check.Equal(before.Gold,committed.Gold);Check.Equal(before.Cera,committed.Cera);Check.Equal(before.Coin,committed.Coin);
            Check.Equal(0,LocalItemRules.All(committed).Length);Check.Equal(oldSpecial.Items.Length+1,committedSpecial.Items.Length);
            foreach(var prior in oldSpecial.Items)
                Check.True(LocalSpecialAssetsRules.Same(prior,committedSpecial.Items.Single(row=>row.InstanceId==prior.InstanceId)));
            var added=opened.GiftSpecialGrants.Single();
            Check.Equal(PersistenceRuneId,added.Template.TemplateId);Check.Equal((byte)46,added.Location);
            Check.True(added.Attributes.DisjointRestricted&&added.Attributes.BanTransportStone);
            Check.True(added.InstanceId!=Guid.Empty && LocalSpecialAssetsRules.DetailIdentity(added)!=Guid.Empty);
            Check.True(added.InstanceId!=LocalSpecialAssetsRules.DetailIdentity(added) && added.InstanceId!=source.InstanceId);
            var ids=committedSpecial.Items.SelectMany(row=>new[]{row.InstanceId,LocalSpecialAssetsRules.DetailIdentity(row)}).ToArray();
            Check.Equal(ids.Length,ids.Distinct().Count());
            var storedUids=await PersistenceUids(database);Check.Equal(priorUids.Count+2,storedUids.Count);
            Check.True(ids.All(storedUids.Contains));Check.True(priorUids.IsSubsetOf(storedUids));
            await PersistenceAssertExtension(database);string saved=await PersistenceFacts(database);int reads=catalog.GiftReads;
            var replay=await PersistenceRun(owner,command);Check.Equal(LocalCommerceStatus.Replayed,replay.Result);
            Check.Equal(2,boundary.Preparations);Check.Equal(reads,catalog.GiftReads);
            Check.Equal(saved,await PersistenceFacts(database));Check.True(LocalItemRules.SameAssets(committed,replay.Assets!));
            Check.True(LocalSpecialAssetsRules.SameState(committedSpecial,PersistenceAccount(owner).Selected!.Gameplay.SpecialAssets));
            Check.Equal(LocalCommerceStatus.Rejected,(await PersistenceRun(owner,PersistenceCommand(random,slot,902))).Result);
            Check.Equal(saved,await PersistenceFacts(database));
            retired=PersistenceAccount(owner);await owner.SubmitAsync(new LocalExitCommand(0));
        }
        var restarted=await database.RestartStoreAsync();await restarted.InitializeLocalEntryAsync(default);
        await using var reconnected=Owner(restarted,restarted);await PersistenceEnter(reconnected);
        var restoredAccount=PersistenceAccount(reconnected);var restored=await restarted.ReadAssetsAsync(restoredAccount,default);
        Check.True(restoredAccount.OwnerGuid!=retired.OwnerGuid);Check.True(restoredAccount.Epoch>retired.Epoch);
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>restarted.ReadAssetsAsync(retired,default));
        Check.True(LocalItemRules.SameAssets(committed,restored));
        Check.True(LocalSpecialAssetsRules.SameState(committedSpecial,restoredAccount.Selected!.Gameplay.SpecialAssets));
        foreach(var prior in oldSpecial.Items)
            Check.True(LocalSpecialAssetsRules.Same(prior,restoredAccount.Selected!.Gameplay.SpecialAssets.Items.Single(row=>row.InstanceId==prior.InstanceId)));
        await PersistenceAssertExtension(database);string coldFacts=await PersistenceFacts(database);
        Check.Equal(LocalCommerceStatus.Rejected,(await PersistenceRun(reconnected,PersistenceCommand(random,slot))).Result);
        Check.Equal(coldFacts,await PersistenceFacts(database));
        await reconnected.SubmitAsync(new LocalExitCommand(0));
    }
}
