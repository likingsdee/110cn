using System.Collections.Immutable;
using System.Data;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    public async ValueTask<LocalGuildApplicationView> ReadApplicationsAsync(LocalAccountSnapshot expected,ushort opcode,CancellationToken token)
    {
        try
        {
            await using var db=await _factory.OpenAsync(token);
            await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            var account=await RequireGuildAccountAsync(db,tx,expected,token);
            if(opcode==352)
            {
                var guild=await RequireApplicationManagerAsync(db,tx,account,token);
                return new(Rows:await GuildApplicantsAsync(db,tx,guild,token));
            }
            if(opcode==736)
            {
                using var query=new MySqlCommand("""
                    SELECT c.name,g.name FROM local_entry_characters c
                    JOIN local_guild_applications a ON a.character_id=c.id JOIN local_guilds g ON g.id=a.guild_id
                    WHERE c.account=@account ORDER BY c.storage_slot,c.id
                    """,db,tx);
                query.Parameters.AddWithValue("@account",account.Account);
                var applications=ImmutableArray.CreateBuilder<LocalAccountGuildApplication>();
                await using var rows=await query.ExecuteReaderAsync(token);
                while(await rows.ReadAsync(token))applications.Add(new(rows.GetString(0),rows.GetString(1)));
                return new(AccountRows:applications.ToImmutable());
            }
            if(opcode!=365)throw new InvalidDataException("Unknown guild application query");
            using var pending=new MySqlCommand("SELECT "+GuildDirectoryFields+GuildDirectoryFrom+"""
                 JOIN local_guild_applications a ON a.guild_id=g.id WHERE a.character_id=@character
                """,db,tx);
            pending.Parameters.AddWithValue("@character",(long)account.Selected!.Id);
            await using var row=await pending.ExecuteReaderAsync(token);
            return new(await row.ReadAsync(token)?DirectoryEntry(row):null);
        }
        catch(MySqlException error){token.ThrowIfCancellationRequested();throw new LocalEntryPersistenceException("GuildApplicationRead",error);}
    }

    private async Task<uint> RequireApplicationManagerAsync(MySqlConnection db,MySqlTransaction tx,LocalAccountSnapshot account,CancellationToken token)
    {
        var guild=await ReadGuildCoreAsync(db,tx,account.Selected!,token);
        if(guild is null||account.Selected!.Gameplay.Guild?.Grade is not(1 or 2))throw new InvalidDataException("Guild applications require a master or deputy");
        return guild.Id;
    }

    private static async Task<ImmutableArray<LocalGuildApplicant>> GuildApplicantsAsync(MySqlConnection db,MySqlTransaction tx,uint guild,CancellationToken token)
    {
        using var query=new MySqlCommand("""
            SELECT c.id,c.name,c.job,COALESCE(JSON_VALUE(CONVERT(c.gameplay_json USING utf8mb4),'$.Progression.GrowType' RETURNING UNSIGNED),0),
                c.level,a.message,a.created,a.request_id FROM local_guild_applications a
            JOIN local_entry_characters c ON c.id=a.character_id WHERE a.guild_id=@guild ORDER BY a.created,a.character_id LIMIT 256
            """,db,tx);
        query.Parameters.AddWithValue("@guild",(long)guild);
        await using var rows=await query.ExecuteReaderAsync(token);
        var result=ImmutableArray.CreateBuilder<LocalGuildApplicant>();
        while(await rows.ReadAsync(token))
            result.Add(new(checked((ushort)rows.GetInt64(0)),rows.GetString(1),checked((byte)rows.GetInt64(2)),
                checked((byte)rows.GetUInt64(3)),checked((byte)rows.GetInt64(4)),rows.GetString(5),rows.GetUInt32(6),new Guid(rows.GetFieldValue<byte[]>(7))));
        if(result.Count>255)throw new InvalidDataException("Guild application limit exceeded");
        return result.ToImmutable();
    }

    public async ValueTask<IPreparedGuildApplication> PrepareApplicationAsync(LocalAccountSnapshot expected,LocalGuildApplicationCommand request,CancellationToken token,
        LocalAssetsSnapshot? expectedAssets=null)
    {
        MySqlWriteTransaction? write=null;
        try
        {
            write=await BeginLocalAccountWriteAsync(token,expected.Account);
            await LockAssetCharactersAsync(write,expected.Selected?.Id??throw new LocalEntryLeaseException(),null,token);
            await LockGuildOwnerAsync(write,token);
            var account=await RequireGuildAccountAsync(write.Connection,write.Transaction,expected,token);
            LocalEquipmentCraftRules.RequireTown(account);
            var actor=account.Selected!;
            if(request.Opcode==348)
            {
                if(!LocalGuildRules.ValidName(request.Name)||!LocalGuildServicesRules.TextFits(request.Message,160)||request.Message.Length>80)
                    throw new InvalidDataException("Guild applicant identity or message is invalid");
                LocalGuildDirectoryEntry guild;
                using(var target=LocalCommand(write,"SELECT "+GuildDirectoryFields+GuildDirectoryFrom+" WHERE g.name_key=@key"))
                {
                    target.Parameters.AddWithValue("@key",StrictUtf8.GetBytes(LocalEntryRules.NameKey(request.Name)));
                    await using var row=await target.ExecuteReaderAsync(token);
                    if(!await row.ReadAsync(token))throw new InvalidDataException("Application guild no longer exists");
                    guild=DirectoryEntry(row);
                }
                var membership=await ReadGuildCoreAsync(write.Connection,write.Transaction,actor,token);
                if(membership is not null)
                {
                    if(membership.Id==guild.Id&&guild.RecruitmentMode==LocalGuildRecruitment.FreeJoin)
                        return new GuildApplicationWrite(write,new(guild,JoinedGuild:membership));
                    throw new InvalidDataException("Character already belongs to a guild");
                }
                if(guild.RecruitmentMode==LocalGuildRecruitment.FreeJoin)
                    return await PrepareFreeGuildJoinAsync(write,expected,guild,expectedAssets,token);
                bool exists;
                using(var prior=LocalCommand(write,"SELECT guild_id,message FROM local_guild_applications WHERE character_id=@character"))
                {
                    prior.Parameters.AddWithValue("@character",(long)actor.Id);
                    await using var row=await prior.ExecuteReaderAsync(token);exists=await row.ReadAsync(token);
                    if(exists&&(row.GetInt64(0)!=guild.Id||row.GetString(1)!=request.Message))
                        throw new InvalidDataException("Cancel the current application before submitting another");
                }
                if(!exists)
                {
                    var progress=await ReadGuildProgressCoreAsync(write.Connection,write.Transaction,guild.Id,token);
                    if(guild.MemberCount>=progress.MemberCapacity)throw new InvalidDataException("Guild is full");
                    using var insert=LocalCommand(write,"""
                        INSERT INTO local_guild_applications(character_id,guild_id,request_id,message,created)
                        SELECT @character,@guild,@request,@message,UNIX_TIMESTAMP() FROM DUAL
                        WHERE (SELECT COUNT(*) FROM local_guild_applications WHERE guild_id=@guild)<255
                        """);
                    insert.Parameters.AddWithValue("@character",(long)actor.Id);insert.Parameters.AddWithValue("@guild",(long)guild.Id);
                    insert.Parameters.AddWithValue("@request",Guid.NewGuid().ToByteArray());insert.Parameters.AddWithValue("@message",request.Message);
                    await RequireLocalWriteAsync(insert,token);
                }
                return new GuildApplicationWrite(write,new(guild));
            }
            uint guildId;ushort applicant;
            if(request.Opcode==349){guildId=request.Reference;applicant=actor.Id;}
            else if(request.Opcode==351&&request.Server==1&&request.Application!=Guid.Empty)
            {guildId=await RequireApplicationManagerAsync(write.Connection,write.Transaction,account,token);applicant=checked((ushort)request.Reference);}
            else throw new InvalidDataException("Invalid guild application decision");
            using var remove=LocalCommand(write,"DELETE FROM local_guild_applications WHERE guild_id=@guild AND character_id=@character"
                +(request.Opcode==351?" AND request_id=@request":""));
            if(request.Opcode==351)remove.Parameters.AddWithValue("@request",request.Application.ToByteArray());
            remove.Parameters.AddWithValue("@guild",(long)guildId);remove.Parameters.AddWithValue("@character",(long)applicant);
            if(await remove.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Guild application is absent");
            return new GuildApplicationWrite(write,new());
        }
        catch(Exception error)
        {
            DisposeFailedLocalWrite(write,error);token.ThrowIfCancellationRequested();
            if(error is MySqlException)throw new LocalEntryPersistenceException("GuildApplicationPrepare",error);throw;
        }
    }
    private async Task<GuildApplicationWrite> PrepareFreeGuildJoinAsync(MySqlWriteTransaction write,LocalAccountSnapshot account,
        LocalGuildDirectoryEntry guild,LocalAssetsSnapshot? expectedAssets,CancellationToken token)
    {
        var progress=await ReadGuildProgressCoreAsync(write.Connection,write.Transaction,guild.Id,token);
        if(progress.Recruitment?.Mode!=LocalGuildRecruitment.FreeJoin||guild.MemberCount>=progress.MemberCapacity)
            throw new InvalidDataException("Guild no longer accepts free membership or is full");

        var assets=await ReadAssets(write.Connection,write.Transaction,account,token);
        if(expectedAssets is not null&&!LocalItemRules.SameAssets(assets,expectedAssets))throw new LocalEntryLeaseException();
        var actor=account.Selected!;
        var character=actor with{Revision=checked(actor.Revision+1),
            Gameplay=actor.Gameplay with{Guild=new(guild.Id,guild.Name,4,guild.Mark)}};
        var next=account with{Selected=character,Characters=account.Characters.Select(c=>c.Id==character.Id?character:c).ToImmutableArray()};
        var updatedAssets=BindCarrySnapshot(next,assets with{Revision=character.Revision});
        LocalAssetsRules.Validate(updatedAssets,next);

        await ClearGuildApplicationsAsync(write,character.Id,token);
        await RemoveGuildMembershipServicesAsync(write,guild.Id,character.Id,token);
        await RemoveGuildMemberProgressAsync(write,guild.Id,character.Id,token);
        using(var member=LocalCommand(write,"INSERT INTO local_guild_members(character_id,guild_id,grade) VALUES(@character,@guild,4)"))
        {
            member.Parameters.AddWithValue("@character",(long)character.Id);
            member.Parameters.AddWithValue("@guild",(long)guild.Id);
            await RequireLocalWriteAsync(member,token);
        }
        await SaveSocialCharacter(write,account,character,updatedAssets,token);
        var participant=new LocalSocialParticipant(next,updatedAssets);
        var saved=await ReadLocalSnapshot(write.Connection,write.Transaction,token,account.Account,validateGlobalAssets:false);
        await VerifySocialSaved(write,participant,saved,token);
        var joined=await ReadGuildCoreAsync(write.Connection,write.Transaction,saved.Selected!,token)
            ??throw new InvalidDataException("Free guild join lost its durable membership");
        return new GuildApplicationWrite(write,new(guild with{MemberCount=checked((ushort)joined.Members.Length)},JoinedGuild:joined),participant);
    }
    private static async Task ClearGuildApplicationsAsync(MySqlWriteTransaction write,ushort character,CancellationToken token)
    {
        using var remove=LocalCommand(write,"DELETE FROM local_guild_applications WHERE character_id=@character");
        remove.Parameters.AddWithValue("@character",(long)character);await remove.ExecuteNonQueryAsync(token);
    }
    private sealed class GuildApplicationWrite(MySqlWriteTransaction write,LocalGuildApplicationView result,LocalSocialParticipant? joined=null):IPreparedGuildApplication
    {
        public LocalGuildApplicationView View=>result;
        public LocalSocialParticipant? JoinedParticipant=>joined;
        public void Commit()=>write.Commit();
        public void Dispose()=>write.Dispose();
    }
}
