using System.Collections.Immutable;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalGuildServicesStore
{
    private static async Task<LocalGuildServicesState> ReadGuildServicesCoreAsync(MySqlConnection db,MySqlTransaction tx,uint guild,CancellationToken token)
    {
        using var command=new MySqlCommand("SELECT revision,notice,memos_json FROM local_guild_services WHERE guild_id=@guild",db,tx);
        command.Parameters.AddWithValue("@guild",(long)guild);await using var rows=await command.ExecuteReaderAsync(token);
        if(!await rows.ReadAsync(token))return LocalGuildServicesState.Empty(guild);
        var memos=JsonSerializer.Deserialize<ImmutableDictionary<ushort,string>>(rows.GetFieldValue<byte[]>(2))
            ??throw new InvalidDataException("Guild services memo document is absent");
        var state=new LocalGuildServicesState(guild,rows.GetInt64(0),rows.GetString(1),memos);LocalGuildServicesRules.Validate(state);return state;
    }
    public async ValueTask<IPreparedLocalGuildServicesWrite> PrepareGuildServicesAsync(LocalAccountSnapshot expected,LocalGuildServicesPlan plan,CancellationToken token)
    {
        var before=LocalGuildServicesRules.State(plan.Guild);LocalGuildServicesRules.Validate(before);
        var requested=LocalGuildServicesRules.Plan(expected,plan.Guild,plan.Request);
        if(!LocalGuildServicesRules.Same(requested.State,plan.State)||requested.Changed!=plan.Changed||requested.Recruitment!=plan.Recruitment)
            throw new InvalidDataException("Guild services writer differs from its exact notice or own memo plan");
        if(!plan.Changed)
        {
            var read=await ReadGuildAsync(expected,token)??throw new InvalidDataException("Guild service membership is absent");
            if(!LocalGuildServicesRules.Same(before,LocalGuildServicesRules.State(read))||!LocalGuildLifecycleRules.SameGuild(read,plan.Guild))throw new LocalEntryLeaseException();
            return new UnchangedGuildServicesWrite(read);
        }
        MySqlWriteTransaction? write=null;
        try
        {
            write=await BeginLocalAccountWriteAsync(token,expected.Account);
            await LockAssetCharactersAsync(write,expected.Selected!.Id,null,token);
            using(var global=LocalCommand(write,"SELECT high_water FROM local_guild_state WHERE singleton=1 FOR UPDATE"))
                if(await global.ExecuteScalarAsync(token) is null)throw new InvalidDataException("Guild global owner is absent");
            var current=await RequireGuildAccountAsync(write.Connection,write.Transaction,expected,token);
            var guild=await ReadGuildCoreAsync(write.Connection,write.Transaction,current.Selected!,token)
                ??throw new InvalidDataException("Guild membership changed before services commit");
            if(!LocalGuildLifecycleRules.SameGuild(guild,plan.Guild)||!LocalGuildServicesRules.Same(before,LocalGuildServicesRules.State(guild)))throw new LocalEntryLeaseException();
            var verified=LocalGuildServicesRules.Plan(current,guild,plan.Request);
            if(verified.Changed!=plan.Changed||verified.Recruitment!=plan.Recruitment||!LocalGuildServicesRules.Same(verified.State,plan.State))throw new InvalidDataException("Guild services plan changed under its global owner");
            if(plan.Request.Opcode==732)
                await SaveGuildProgressCoreAsync(write,guild.Progress,guild.Progress with{Recruitment=plan.Recruitment,Revision=checked(guild.Progress.Revision+1)},token);
            else await SaveGuildServicesCoreAsync(write,before,plan.State,token);
            var saved=await ReadGuildCoreAsync(write.Connection,write.Transaction,current.Selected!,token)
                ??throw new InvalidDataException("Guild service writer lost membership");
            if(!LocalGuildServicesRules.Same(plan.State,LocalGuildServicesRules.State(saved)))throw new InvalidDataException("Guild services readback differs from its exact write");
            token.ThrowIfCancellationRequested();return new GuildServicesWrite(write,saved);
        }
        catch(Exception ex)
        {
            DisposeFailedLocalWrite(write,ex);token.ThrowIfCancellationRequested();
            if(ex is MySqlException)throw new LocalEntryPersistenceException("GuildServicesPrepare",ex);throw;
        }
    }
    private static async Task SaveGuildServicesCoreAsync(MySqlWriteTransaction write,LocalGuildServicesState before,LocalGuildServicesState next,CancellationToken token)
    {
        LocalGuildServicesRules.Validate(next);byte[] memos=JsonSerializer.SerializeToUtf8Bytes(next.Memos);
        if(next.GuildId!=before.GuildId||next.Revision!=checked(before.Revision+1)||memos.Length>131072)throw new InvalidDataException("Guild services revision or complete memo budget differs");
        using(var initialize=LocalCommand(write,"INSERT IGNORE INTO local_guild_services(guild_id,revision,notice,memos_json) VALUES(@guild,0,'',X'7B7D')"))
        {initialize.Parameters.AddWithValue("@guild",(long)next.GuildId);await initialize.ExecuteNonQueryAsync(token);}
        using var update=LocalCommand(write,"UPDATE local_guild_services SET revision=@next,notice=@notice,memos_json=@memos WHERE guild_id=@guild AND revision=@before");
        update.Parameters.AddWithValue("@guild",(long)next.GuildId);update.Parameters.AddWithValue("@next",next.Revision);
        update.Parameters.AddWithValue("@notice",next.Notice);update.Parameters.AddWithValue("@memos",memos);update.Parameters.AddWithValue("@before",before.Revision);
        await RequireLocalWriteAsync(update,token);
    }
    private static async Task RemoveGuildMembershipServicesAsync(MySqlWriteTransaction write,uint guildId,ushort characterId,CancellationToken token)
    {
        var before=await ReadGuildServicesCoreAsync(write.Connection,write.Transaction,guildId,token);
        if(!before.Memos.ContainsKey(characterId))return;
        var next=before with{Revision=checked(before.Revision+1),Memos=before.Memos.Remove(characterId)};
        await SaveGuildServicesCoreAsync(write,before,next,token);
    }
    private sealed class GuildServicesWrite(MySqlWriteTransaction write,LocalGuildSnapshot guild):IPreparedLocalGuildServicesWrite
    {
        public LocalGuildSnapshot Guild=>guild;
        public void Commit()=>write.Commit();
        public void Dispose()=>write.Dispose();
    }
    private sealed class UnchangedGuildServicesWrite(LocalGuildSnapshot guild):IPreparedLocalGuildServicesWrite
    {
        public LocalGuildSnapshot Guild=>guild;
        public void Commit(){}
        public void Dispose(){}
    }
}
