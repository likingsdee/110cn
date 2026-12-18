using System.Collections.Immutable;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    private static async Task<GameplayFixture> Seed(string name,bool initialized,LocalGameplayProfile? initialProfile=null)
    {
        var database=await MySqlTestDatabase.CreateAsync();
        MySqlWriteLease? lease=null;
        try
        {
            lease=await MySqlLocalEntryTests.Activate(database);
            var store=new MySqlStateStore(lease);
            await store.InitializeLocalEntryAsync(default);
            LocalAccountSnapshot account;
            using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
            using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
            var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {SourceHash=new string('A',64)};
            if(initialized)template=template with {Gameplay=initialProfile??Profile()};
            using(var write=await store.PrepareCreateAsync(account,name,template,1,default)){write.Commit();account=write.Proposed;}
            using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected,Selected=account.Characters.Single()},false,default)){write.Commit();account=write.Proposed;}
            return new(database,lease,store,account);
        }
        catch
        {
            try {if(lease is not null)await lease.DisposeAsync();}
            finally {await database.DisposeAsync();}
            throw;
        }
    }

    private sealed class GameplayFixture(MySqlTestDatabase database,MySqlWriteLease lease,
        MySqlStateStore store,LocalAccountSnapshot account) : IAsyncDisposable
    {
        public MySqlStateStore Store=>store;
        public LocalAccountSnapshot Account=>account;
        public MySqlConnection Open()=>database.Factory.OpenAsync(default).GetAwaiter().GetResult();
        public async Task<MySqlStateStore> ReopenAsync()
        {
            await database.Factory.ClearPoolAsync();
            return new MySqlStateStore(lease);
        }
        public string Facts(string sql)
        {
            using var db=Open();
            using var command=new MySqlCommand(sql,db);
            using var rows=command.ExecuteReader();
            var facts=new List<object[]>();
            while(rows.Read())
            {
                var values=new object[rows.FieldCount];rows.GetValues(values);facts.Add(values);
            }
            // BLOB/JSON columns stay byte arrays. JSON serialization preserves
            // their exact bytes without invoking MySQL JSON normalization.
            return JsonSerializer.Serialize(facts);
        }
        public async ValueTask DisposeAsync()
        {
            try {await lease.DisposeAsync();}
            finally {await database.DisposeAsync();}
        }
    }

    private sealed class NpcRangeCommitStore(MySqlStateStore actual) : ILocalEntryStore,ILocalAssetsStore
    {
        private bool _armed;
        public void Arm()=>_armed=true;
        public Task InitializeLocalEntryAsync(CancellationToken token)=>actual.InitializeLocalEntryAsync(token);
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)=>actual.ReadLocalEntryAsync(owner,epoch,token);
        public Task<bool> IsLocalNameAvailableAsync(LocalAccountSnapshot expected,string name,CancellationToken token)=>actual.IsLocalNameAvailableAsync(expected,name,token);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>actual.PrepareLoginAsync(owner,token);
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>actual.PrepareCreateAsync(expected,name,template,created,token);
        public async ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)
        {
            var write=await actual.PrepareSaveAsync(expected,next,releaseOwner,token);
            if(!_armed)return write;
            _armed=false;return new EntryFailure(write);
        }
        public async ValueTask<IPreparedLocalEntryWrite> PrepareTownArrivalAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,ImmutableArray<LocalQuestDefinition> definitions,CancellationToken token)
        {
            var write=await actual.PrepareTownArrivalAsync(expected,next,definitions,token);
            if(!_armed)return write;
            _armed=false;return new EntryFailure(write);
        }
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>actual.ReleaseOwnerAsync(owner,token);
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            var write=await actual.PrepareGameplayChangeAsync(expected,before,character,next,token);
            if(!_armed)return write;
            _armed=false;return new AssetsFailure(write);
        }
        private sealed class EntryFailure(IPreparedLocalEntryWrite write) : IPreparedLocalEntryWrite
        {
            public LocalAccountSnapshot Proposed=>write.Proposed;
            public void Commit()=>throw DefiniteFailure();
            public void Dispose()=>write.Dispose();
        }
        private sealed class AssetsFailure(IPreparedLocalAssetsWrite write) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>write.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>write.ProposedAssets;
            public void Commit()=>throw DefiniteFailure();
            public void Dispose()=>write.Dispose();
        }
        private static LocalEntryPersistenceException DefiniteFailure()=>new("Commit",new IOException("Synthetic failure before sending MySQL COMMIT"));
    }
}
