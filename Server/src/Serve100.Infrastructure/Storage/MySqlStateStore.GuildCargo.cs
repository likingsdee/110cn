using System.Collections.Immutable;
using System.Data;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalGuildCargoStore
{
    private ILocalGuildCargoPolicy? _guildCargoPolicy;
    internal void BindGuildCargoPolicy(ILocalGuildCargoPolicy policy)
    {
        if(_guildCargoPolicy is not null&&!ReferenceEquals(_guildCargoPolicy,policy))throw new InvalidOperationException("Guild cargo resource owner is already frozen");
        _guildCargoPolicy=policy;
    }
    public async ValueTask<LocalGuildCargoSnapshot> ReadGuildCargoAsync(LocalAccountSnapshot expected,CancellationToken token)
    {
        var policy=_guildCargoPolicy??throw new InvalidDataException("Guild cargo resource owner is absent");
        try
        {
            await using var db=await _factory.OpenAsync(token);
            await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            var current=await RequireGuildAccountAsync(db,tx,expected,token);
            var guild=await ReadGuildCoreAsync(db,tx,current.Selected!,token)??throw new InvalidDataException("Character has no guild");
            LocalGuildCargoRules.RequireMember(current,guild.Id);
            return await ReadGuildCargoCoreAsync(db,tx,guild.Id,policy,token);
        }
        catch(MySqlException ex){token.ThrowIfCancellationRequested();throw new LocalEntryPersistenceException("GuildCargoRead",ex);}
    }
    private static async Task<LocalGuildCargoSnapshot> ReadGuildCargoCoreAsync(MySqlConnection db,MySqlTransaction tx,uint guildId,
        ILocalGuildCargoPolicy policy,CancellationToken token)
    {
        long revision=0;ushort capacity=policy.InitialCapacity;bool exists=false;
        using(var command=new MySqlCommand("SELECT revision,capacity FROM local_guild_cargo_state WHERE guild_id=@guild",db,tx))
        {
            command.Parameters.AddWithValue("@guild",(long)guildId);await using var rows=await command.ExecuteReaderAsync(token);
            if(await rows.ReadAsync(token)){revision=rows.GetInt64(0);capacity=checked((ushort)rows.GetInt64(1));exists=true;}
        }
        var items=ImmutableArray.CreateBuilder<LocalItemAsset>();
        using(var command=new MySqlCommand("SELECT uid,slot,item_json FROM local_guild_cargo_items WHERE guild_id=@guild ORDER BY slot",db,tx))
        {
            command.Parameters.AddWithValue("@guild",(long)guildId);await using var rows=await command.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))
            {
                var item=JsonSerializer.Deserialize<LocalItemAsset>(rows.GetFieldValue<byte[]>(2))??throw new InvalidDataException("Guild cargo item JSON is absent");
                if(!exists||item.InstanceId!=new Guid(rows.GetFieldValue<byte[]>(0),bigEndian:true)||item.Slot!=rows.GetInt64(1))
                    throw new InvalidDataException("Guild cargo complete instance differs from its durable key");
                items.Add(item);
            }
        }
        var cargo=new LocalGuildCargoSnapshot(guildId,revision,capacity,items.ToImmutable());LocalGuildCargoRules.ValidateCargo(cargo,policy);return cargo;
    }
    public async ValueTask<IPreparedLocalGuildCargoWrite> PrepareGuildCargoAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalGuildCargoSnapshot cargo,LocalGuildCargoPlan plan,ILocalGuildCargoPolicy policy,CancellationToken token)
    {
        if(!ReferenceEquals(_guildCargoPolicy,policy))throw new InvalidDataException("Guild cargo policy differs from its frozen owner");
        LocalGuildCargoRules.ValidatePlan(expected,before,cargo,plan,policy);MySqlWriteTransaction? write=null;
        try
        {
            write=await BeginLocalAccountWriteAsync(token,expected.Account);
            await LockAssetCharactersAsync(write,expected.Selected!.Id,null,token);
            using(var global=LocalCommand(write,"SELECT high_water FROM local_guild_state WHERE singleton=1 FOR UPDATE"))
                if(await global.ExecuteScalarAsync(token) is null)throw new InvalidDataException("Guild global owner is absent");
            var current=await ReadSocialLocked(write,new(expected,before),token);
            var guild=await ReadGuildCoreAsync(write.Connection,write.Transaction,current.Account.Selected!,token)
                ??throw new InvalidDataException("Guild membership changed before transfer");
            if(guild.Id!=cargo.GuildId)throw new InvalidDataException("Guild cargo owner changed before transfer");
            var actual=await ReadGuildCargoCoreAsync(write.Connection,write.Transaction,guild.Id,policy,token);
            if(!LocalGuildCargoRules.Same(actual,cargo))throw new LocalEntryLeaseException();
            LocalGuildCargoRules.ValidatePlan(current.Account,current.Assets!,actual,plan,policy);
            var allocated = new HashSet<Guid>();
            Guid Allocate()
            {
                Guid id;
                do { id = Guid.NewGuid(); } while (!allocated.Add(id));
                return id;
            }
            var changed=MaterializeSocial(current,new(current.Account.Selected!,plan.Assets),Allocate);
            var materialized=plan.Cargo with{Items=plan.Cargo.Items.Select(r=>r.InstanceId==Guid.Empty?r with{InstanceId=Allocate()}:r).ToImmutableArray()};
            var prepared=new GuildCargoWrite(write,changed.Participant.Account,changed.Participant.Assets!,materialized,plan.DestinationSlot);
            LocalGuildCargoRules.ValidatePrepared(expected,before,cargo,plan,prepared);
            await RegisterAssetUidsAsync(write,allocated,token);
            // Source removal and destination insertion are one transaction. The
            // global guild owner prevents another member observing a half move.
            await SaveAssetRows(write.Connection,write.Transaction,before,changed.Participant.Assets!,token,expected.Account);
            await SaveGuildCargoCoreAsync(write,actual,materialized,token);
            await SaveSocialCharacter(write,expected,changed.Character,changed.Participant.Assets,token);
            var saved=await ReadLocalSnapshot(write.Connection,write.Transaction,token,expected.Account);
            await VerifySocialSaved(write,changed.Participant,saved,token);
            var savedCargo=await ReadGuildCargoCoreAsync(write.Connection,write.Transaction,guild.Id,policy,token);
            if(!LocalGuildCargoRules.Same(savedCargo,materialized))throw new InvalidDataException("Guild cargo persisted a different complete transfer");
            token.ThrowIfCancellationRequested();return prepared;
        }
        catch(Exception ex)
        {
            DisposeFailedLocalWrite(write,ex);token.ThrowIfCancellationRequested();
            if(ex is MySqlException)throw new LocalEntryPersistenceException("GuildCargoPrepare",ex);throw;
        }
    }
    private static async Task SaveGuildCargoCoreAsync(MySqlWriteTransaction write,LocalGuildCargoSnapshot before,LocalGuildCargoSnapshot next,CancellationToken token)
    {
        using(var initialize=LocalCommand(write,"INSERT IGNORE INTO local_guild_cargo_state(guild_id,revision,capacity) VALUES(@guild,0,@capacity)"))
        {initialize.Parameters.AddWithValue("@guild",(long)before.GuildId);initialize.Parameters.AddWithValue("@capacity",(long)before.Capacity);await initialize.ExecuteNonQueryAsync(token);}
        using(var update=LocalCommand(write,"UPDATE local_guild_cargo_state SET revision=@next WHERE guild_id=@guild AND revision=@before AND capacity=@capacity"))
        {
            update.Parameters.AddWithValue("@next",next.Revision);update.Parameters.AddWithValue("@guild",(long)before.GuildId);
            update.Parameters.AddWithValue("@before",before.Revision);update.Parameters.AddWithValue("@capacity",(long)before.Capacity);await RequireLocalWriteAsync(update,token);
        }
        using(var remove=LocalCommand(write,"DELETE FROM local_guild_cargo_items WHERE guild_id=@guild"))
        {remove.Parameters.AddWithValue("@guild",(long)before.GuildId);await remove.ExecuteNonQueryAsync(token);}
        foreach(var item in next.Items)
        {
            byte[] json=JsonSerializer.SerializeToUtf8Bytes(item);if(json.Length>131072)throw new InvalidDataException("Guild cargo item exceeds its complete snapshot budget");
            using var insert=LocalCommand(write,"INSERT INTO local_guild_cargo_items(uid,guild_id,slot,item_json) VALUES(@uid,@guild,@slot,@json)");
            insert.Parameters.AddWithValue("@uid",item.InstanceId.ToByteArray(bigEndian:true));insert.Parameters.AddWithValue("@guild",(long)next.GuildId);
            insert.Parameters.AddWithValue("@slot",(long)item.Slot);insert.Parameters.AddWithValue("@json",json);await RequireLocalWriteAsync(insert,token);
        }
    }
    private static async Task RequireGuildCargoEmptyForDissolutionAsync(MySqlWriteTransaction write,uint guildId,CancellationToken token)
    {
        using(var count=LocalCommand(write,"SELECT EXISTS(SELECT 1 FROM local_guild_cargo_items WHERE guild_id=@guild)"))
        {count.Parameters.AddWithValue("@guild",(long)guildId);if(Convert.ToInt64(await count.ExecuteScalarAsync(token))!=0)throw new InvalidDataException("Guild cargo must be empty before dissolution");}
        using var remove=LocalCommand(write,"DELETE FROM local_guild_cargo_state WHERE guild_id=@guild");
        remove.Parameters.AddWithValue("@guild",(long)guildId);await remove.ExecuteNonQueryAsync(token);
        using var services=LocalCommand(write,"DELETE FROM local_guild_services WHERE guild_id=@guild");
        services.Parameters.AddWithValue("@guild",(long)guildId);await services.ExecuteNonQueryAsync(token);
        using var progress=LocalCommand(write,"DELETE FROM local_guild_progress WHERE guild_id=@guild");
        progress.Parameters.AddWithValue("@guild",(long)guildId);await progress.ExecuteNonQueryAsync(token);
    }
    private sealed class GuildCargoWrite(MySqlWriteTransaction write,LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalGuildCargoSnapshot cargo,ushort destination):IPreparedLocalGuildCargoWrite
    {
        public LocalAccountSnapshot ProposedAccount=>account;
        public LocalAssetsSnapshot ProposedAssets=>assets;
        public LocalGuildCargoSnapshot Cargo=>cargo;
        public ushort DestinationSlot=>destination;
        public void Commit()=>write.Commit();
        public void Dispose()=>write.Dispose();
    }
}
