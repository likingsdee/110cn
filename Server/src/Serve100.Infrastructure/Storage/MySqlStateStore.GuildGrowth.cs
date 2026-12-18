using System.Data;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalGuildGrowthStore
{
    private sealed record GuildGrowthReceiptInput(string Policy,uint Guild,ushort Character,string Resources,LocalGuildGrowthCommand Request);
    private sealed record GuildGrowthReceiptResult(ushort Opcode,uint Value,long GuildRevision,ushort CargoCapacity,long CharacterRevision);
    public async ValueTask<LocalGuildGrowthSnapshot> ReadGuildGrowthAsync(LocalAccountSnapshot expected,CancellationToken token)
    {
        var policy=_guildCargoPolicy??throw new InvalidDataException("Guild cargo resource owner is absent");
        try
        {
            await using var db=await _factory.OpenAsync(token);
            await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            var current=await RequireGuildAccountAsync(db,tx,expected,token);
            var guild=await ReadGuildCoreAsync(db,tx,current.Selected!,token)??throw new InvalidDataException("Guild growth requires membership");
            var cargo=await ReadGuildCargoCoreAsync(db,tx,guild.Id,policy,token);
            return new(guild,guild.Progress,cargo);
        }
        catch(MySqlException error){token.ThrowIfCancellationRequested();throw new LocalEntryPersistenceException("GuildGrowthRead",error);}
    }
    public async ValueTask<IPreparedLocalGuildGrowthWrite> PrepareGuildGrowthAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalGuildGrowthSnapshot snapshot,LocalGuildGrowthCommand command,LocalGuildGrowthDefinition definition,CancellationToken token)
    {
        if(_guildGrowthDefinition is null||!SameGuildJson(_guildGrowthDefinition,definition))throw new InvalidDataException("Guild growth policy differs from its frozen resource owner");
        var cargoPolicy=_guildCargoPolicy??throw new InvalidDataException("Guild cargo resource owner is absent");
        string source=LocalGuildGrowthRules.SourceKey(expected,command);MySqlWriteTransaction? write=null;
        try
        {
            write=await BeginLocalAccountWriteAsync(token,expected.Account);
            await LockAssetCharactersAsync(write,expected.Selected!.Id,null,token);await LockGuildOwnerAsync(write,token);
            var current=await ReadSocialLocked(write,new(expected,before),token);
            current=current with{Assets=current.Assets! with{LastMove=before.LastMove}};
            var guild=await ReadGuildCoreAsync(write.Connection,write.Transaction,current.Account.Selected!,token)
                ??throw new InvalidDataException("Guild growth membership changed before commit");
            var cargo=await ReadGuildCargoCoreAsync(write.Connection,write.Transaction,guild.Id,cargoPolicy,token);
            var actual=new LocalGuildGrowthSnapshot(guild,guild.Progress,cargo);
            var input=new GuildGrowthReceiptInput(command.Opcode==346?LocalGuildGrowthRules.LegacyDonationPolicy:"guild-growth-v1",guild.Id,current.Account.Selected!.Id,definition.ResourceHash,
                command with{NativeRequestIsNew=null});
            var prior=await ReadGuildProgressReceiptAsync(write,guild.Id,source,token);
            if(prior is not null)
            {
                if(!GuildReceiptInputMatches(prior,current.Account.Selected.Id,input))throw new InvalidDataException("Guild growth source identifies different complete input");
                var saved=JsonSerializer.Deserialize<GuildGrowthReceiptResult>(prior.Result)
                    ??throw new InvalidDataException("Guild growth committed result is absent");
                if(saved.Opcode!=command.Opcode)throw new InvalidDataException("Guild growth committed command differs");
                return new GuildGrowthWrite(write,current.Account,current.Assets!,guild,cargo,LocalGuildGrowthStatus.Replayed,saved.Value);
            }
            if(command.NativeRequestIsNew==false)throw new InvalidDataException("Old native guild growth request has no committed receipt");
            if(!LocalGuildLifecycleRules.SameGuild(guild,snapshot.Guild)||!LocalGuildGrowthRules.Same(guild.Progress,snapshot.Progress)
                ||!LocalGuildCargoRules.Same(cargo,snapshot.Cargo))throw new LocalEntryLeaseException();
            var plan=LocalGuildGrowthRules.CreatePlan(current.Account,current.Assets!,actual,command,definition);
            LocalAccountSnapshot proposedAccount=current.Account;LocalAssetsSnapshot proposedAssets=current.Assets!;
            bool personal=plan.Character!=current.Account.Selected||!LocalItemRules.SameAssets(plan.Assets,current.Assets!);
            if(personal)
            {
                // The gameplay core owns all durable character fields, including
                // the personal war-point stat used by cargo upgrades. The social
                // transfer writer only persists guild/profile and wallet fields.
                var changed=await PrepareGameplayChangeCore(current.Account,current.Assets!,plan.Character,plan.Assets,null,token,sharedWrite:write);
                proposedAccount=changed.ProposedAccount;proposedAssets=changed.ProposedAssets;
            }
            var proposedCargo=plan.CargoCapacityNext is {} capacity?cargo with{Revision=checked(cargo.Revision+1),Capacity=capacity}:cargo;
            if(plan.CargoCapacityNext is not null)
            {
                await SaveGuildCargoCapacityAsync(write,cargo,proposedCargo,token);
                var savedCargo=await ReadGuildCargoCoreAsync(write.Connection,write.Transaction,guild.Id,cargoPolicy,token);
                if(!LocalGuildCargoRules.Same(savedCargo,proposedCargo))throw new InvalidDataException("Guild expansion changed its complete persisted cargo");
            }
            await SaveGuildProgressCoreAsync(write,guild.Progress,plan.Progress,token);
            var proposedGuild=await ReadGuildCoreAsync(write.Connection,write.Transaction,proposedAccount.Selected!,token)
                ??throw new InvalidDataException("Guild growth lost its committed guild projection");
            const uint resultValue=0;
            var prepared=new GuildGrowthWrite(write,proposedAccount,proposedAssets,proposedGuild,proposedCargo,LocalGuildGrowthStatus.Changed,resultValue);
            LocalGuildGrowthRules.ValidatePrepared(current.Account,current.Assets!,actual,command,definition,prepared);
            await SaveGuildProgressReceiptAsync(write,guild.Id,source,current.Account.Selected.Id,input,
                new GuildGrowthReceiptResult(command.Opcode,resultValue,plan.Progress.Revision,proposedCargo.Capacity,proposedAccount.Selected!.Revision),token);
            token.ThrowIfCancellationRequested();return prepared;
        }
        catch(Exception error)
        {
            DisposeFailedLocalWrite(write,error);token.ThrowIfCancellationRequested();
            if(error is MySqlException)throw new LocalEntryPersistenceException("GuildGrowthPrepare",error);throw;
        }
    }
    private static async Task SaveGuildCargoCapacityAsync(MySqlWriteTransaction write,LocalGuildCargoSnapshot before,
        LocalGuildCargoSnapshot next,CancellationToken token)
    {
        if(next.GuildId!=before.GuildId||next.Revision!=checked(before.Revision+1)||next.Capacity<=before.Capacity
            ||next.Items.Length!=before.Items.Length||!next.Items.All(item=>before.Items.Any(old=>LocalItemRules.Same(old,item))))
            throw new InvalidDataException("Guild cargo expansion changed complete held instances");
        using(var initialize=LocalCommand(write,"INSERT IGNORE INTO local_guild_cargo_state(guild_id,revision,capacity) VALUES(@guild,@revision,@capacity)"))
        {
            initialize.Parameters.AddWithValue("@guild",(long)before.GuildId);initialize.Parameters.AddWithValue("@revision",before.Revision);
            initialize.Parameters.AddWithValue("@capacity",(long)before.Capacity);await initialize.ExecuteNonQueryAsync(token);
        }
        using var update=LocalCommand(write,"UPDATE local_guild_cargo_state SET revision=@next,capacity=@capacity WHERE guild_id=@guild AND revision=@before AND capacity=@old");
        update.Parameters.AddWithValue("@guild",(long)before.GuildId);update.Parameters.AddWithValue("@next",next.Revision);
        update.Parameters.AddWithValue("@capacity",(long)next.Capacity);update.Parameters.AddWithValue("@before",before.Revision);
        update.Parameters.AddWithValue("@old",(long)before.Capacity);await RequireLocalWriteAsync(update,token);
    }
    private sealed class GuildGrowthWrite(MySqlWriteTransaction write,LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalGuildSnapshot guild,LocalGuildCargoSnapshot cargo,LocalGuildGrowthStatus status,uint value):IPreparedLocalGuildGrowthWrite
    {
        public LocalAccountSnapshot ProposedAccount=>account;
        public LocalAssetsSnapshot ProposedAssets=>assets;
        public LocalGuildSnapshot Guild=>guild;
        public LocalGuildProgressState Progress=>guild.Progress;
        public LocalGuildCargoSnapshot Cargo=>cargo;
        public LocalGuildGrowthStatus ResultKind=>status;
        public uint ResultValue=>value;
        public void Commit()=>write.Commit();
        public void Dispose()=>write.Dispose();
    }
}
