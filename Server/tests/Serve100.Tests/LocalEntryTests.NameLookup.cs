using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private static async Task NameLookupFallback()
    {
        var owner=Guid.NewGuid();
        var before=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.CharacterList,[],null);
        var character=new LocalCharacter(1,0,"ÉAlpha",0,1,100,0,new(ImmutableDictionary<string,long>.Empty),38,1,450,234,5,3,new string('a',64));
        var legacy=new LegacyNameStore(before with {Characters=[character]});
        ILocalEntryStore store=legacy;
        Check.True(!await store.IsLocalNameAvailableAsync(before,"ÉALPHA",default));
        Check.Equal(1,legacy.Reads);
        Check.True(await store.IsLocalNameAvailableAsync(before,"éAlpha",default));
        foreach(var stale in new[]{before with {Account="cloud:1"},before with {OwnerGuid=Guid.NewGuid()},
            before with {Epoch=2},before with {Phase=LocalEntryPhase.Authenticated}})
            await Check.ThrowsAsync<LocalEntryLeaseException>(()=>store.IsLocalNameAvailableAsync(stale,"Unused",default));
        var executor=new LocalEntryExecutor(store,new SyntheticTemplates());
        async Task<LocalEntryStatus> Run(LocalAccountSnapshot state,string name)
        {
            var context=new CommandContext(owner,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),state)));
            var effect=await executor.ExecuteAsync(new LocalNameCheckCommand(name),context,default);
            Check.True(effect.Prepared is null);
            return ((LocalEntryOutcome)effect.Outcome!).Status;
        }
        Check.Equal(LocalEntryStatus.NameTaken,await Run(before,"ÉALPHA"));
        Check.Equal(LocalEntryStatus.NameAvailable,await Run(before,"éAlpha"));
        Check.Equal(LocalEntryStatus.Invalid,await Run(before,"BAD NAME"));
        Check.Equal(LocalEntryStatus.InvalidPhase,await Run(before with {Phase=LocalEntryPhase.Selected},"Unused"));
        legacy.Current=legacy.Current with {OwnerGuid=Guid.NewGuid()};
        Check.Equal(LocalEntryStatus.LeaseLost,await Run(before,"Unused"));
        Check.Equal(LocalEntryStatus.LeaseLost,await Run(before,"BAD NAME"));
    }

    private static async Task NameLookupTcp()
    {
        NameLookupProbe? probe=null;
        await using var f=await Fixture.Create(storeFactory:store=>probe=new(store));
        using var socket=await Open(f);await List(socket);
        await Create(socket,"AlphaCase",2);
        Sql(f.Database,"INSERT INTO local_name_reservations(name_key,character_id,expires_at) VALUES('reserved',1,4102444800),('expired',1,1)");
        var before=f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!;
        var rows=DatabaseRows(f.Database);
        foreach(var (name,expected) in new (string,byte[])[]{("alphaCASE",[0,20]),("Reserved",[0,20]),("Expired",[1]),("Unused",[1]),("Unused",[1])})
        {
            probe!.Reads=0;probe.Commands=[];
            await Send(socket,692,NameBody(name),3);
            Check.Bytes(expected,(await ReadExpected(socket,1,692,3)).Body);
            Check.Equal(0,probe.Reads);
            var sql=probe.Commands.Where(command=>command.Contains("local_name_reservations",StringComparison.Ordinal)).ToArray();
            Check.Equal(1,sql.Length);
            Check.True(!probe.Commands.Any(command=>new[]{"gameplay_json","local_weapon_assets","local_item_assets","local_asset_uid_registry"}
                .Any(table=>command.Contains(table,StringComparison.Ordinal))),"Name lookup must not materialize roster profiles or global assets");
        }
        Console.WriteLine("Name lookup TCP: 5 requests, 5 name SELECTs, 0 full roster reads, 0 asset/profile queries");
        Check.Equal(rows,DatabaseRows(f.Database));
        Check.True(ReferenceEquals(before,f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()));
        await Send(socket,692,NameBody("BAD NAME"),4);Check.Bytes([0,23],(await ReadExpected(socket,1,692,4)).Body);
        foreach(var invalid in new[]{before with {Account="cloud:999"},before with {OwnerGuid=Guid.NewGuid()},
            before with {Epoch=before.Epoch+1},before with {Phase=LocalEntryPhase.Authenticated},
            before with {Selected=before.Characters.Single()}})
            await Check.ThrowsAsync<LocalEntryLeaseException>(()=>f.Store.IsLocalNameAvailableAsync(invalid,"Unused",default));
        await Send(socket,4,[0,0],5);await ReadExpected(socket,1,4,5);await ReadExpected(socket,0,1378,5);
        var selected=f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!;
        Check.True(await f.Store.IsLocalNameAvailableAsync(selected,"Unused",default));
        Sql(f.Database,"UPDATE local_entry_accounts SET epoch=epoch+1 WHERE account='local'");
        await Send(socket,692,NameBody("Unused"),7);await Eof(socket);
        Check.Equal(1L,Scalar(f.Database,"SELECT COUNT(*) FROM local_entry_characters"));
    }

    // Deliberately implements only the pre-existing required methods. The
    // interface fallback must read current names and validate the durable lease.
    private sealed class LegacyNameStore(LocalAccountSnapshot current):ILocalEntryStore
    {
        public LocalAccountSnapshot Current=current;
        public int Reads;
        public Task InitializeLocalEntryAsync(CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {Reads++;return Task.FromResult(Current);}
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>Task.CompletedTask;
    }

    private sealed class NameLookupProbe(ILocalEntryStore inner):ILocalEntryStore
    {
        public int Reads;
        public string[] Commands=[];
        public Task InitializeLocalEntryAsync(CancellationToken token)=>inner.InitializeLocalEntryAsync(token);
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {Interlocked.Increment(ref Reads);return inner.ReadLocalEntryAsync(owner,epoch,token);}
        public Task ValidateLocalOwnerAsync(LocalAccountSnapshot expected,CancellationToken token)=>inner.ValidateLocalOwnerAsync(expected,token);
        public async Task<bool> IsLocalNameAvailableAsync(LocalAccountSnapshot expected,string name,CancellationToken token)
        {
            var result=await MySqlSnapshotBatchTests.TraceSnapshot(()=>inner.IsLocalNameAvailableAsync(expected,name,token));
            Commands=result.Commands;return result.Snapshot;
        }
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>inner.PrepareLoginAsync(owner,token);
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>inner.PrepareCreateAsync(expected,name,template,created,token);
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)=>inner.PrepareSaveAsync(expected,next,releaseOwner,token);
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>inner.ReleaseOwnerAsync(owner,token);
    }
}
