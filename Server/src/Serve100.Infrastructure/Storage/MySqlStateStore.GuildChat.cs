using System.Collections.Immutable;
using System.Data;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    public async ValueTask<ImmutableArray<ushort>> ReadGuildChatMembersAsync(LocalAccountSnapshot expected,CancellationToken token)
    {
        if(expected.Selected is not {} selected||expected.OwnerGuid==Guid.Empty)throw new LocalEntryLeaseException();
        try
        {
            await using var db=await _factory.OpenAsync(token);
            await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            uint guild,mark;string name;ushort master,capacity;
            using(var query=new MySqlCommand("""
                SELECT g.id,g.name,g.mark,g.master_id,m.grade,
                    COALESCE(JSON_VALUE(CONVERT(p.state_json USING utf8mb4),'$.MemberCapacity' RETURNING UNSIGNED),300),
                    p.guild_id,JSON_TYPE(JSON_EXTRACT(CONVERT(p.state_json USING utf8mb4),'$.MemberCapacity'))
                FROM local_entry_accounts a
                JOIN local_entry_characters c ON c.account=a.account AND c.id=a.selected_id
                LEFT JOIN local_guild_members m ON m.character_id=c.id
                LEFT JOIN local_guilds g ON g.id=m.guild_id
                LEFT JOIN local_guild_progress p ON p.guild_id=g.id
                WHERE a.account=@account AND a.owner=@owner AND a.epoch=@epoch AND a.phase=@phase
                    AND a.selected_id=@character AND a.asset_revision=@assets AND c.revision=@revision
                """,db,tx))
            {
                query.Parameters.AddWithValue("@account",expected.Account);query.Parameters.AddWithValue("@owner",OwnerBytes(expected.OwnerGuid));
                query.Parameters.AddWithValue("@epoch",expected.Epoch);query.Parameters.AddWithValue("@phase",(int)expected.Phase);
                query.Parameters.AddWithValue("@character",selected.Id);query.Parameters.AddWithValue("@assets",expected.AssetRevision);
                query.Parameters.AddWithValue("@revision",selected.Revision);
                await using var row=await query.ExecuteReaderAsync(token);
                if(!await row.ReadAsync(token))throw new LocalEntryLeaseException();
                if(row.IsDBNull(0))
                {
                    if(selected.Gameplay.Guild is not null)throw new InvalidDataException("Chat guild projection has no durable membership");
                    return [];
                }
                guild=checked((uint)row.GetInt64(0));name=row.GetString(1);mark=checked((uint)row.GetInt64(2));
                master=checked((ushort)row.GetInt64(3));
                if(!row.IsDBNull(6)&&(row.IsDBNull(7)||row.GetString(7)!="INTEGER"))
                    throw new InvalidDataException("Saved chat guild capacity is not an integer");
                ulong limit=row.GetUInt64(5);
                if(limit is <LocalGuildGrowthRules.InitialMemberCapacity or >LocalGuildGrowthRules.MaximumMemberCapacity)
                    throw new InvalidDataException("Chat guild capacity is invalid");
                capacity=(ushort)limit;
                if(selected.Gameplay.Guild!=new LocalGuildMembership(guild,name,checked((byte)row.GetInt64(4)),mark))
                    throw new InvalidDataException("Chat guild identity differs from the selected projection");
            }
            // Only the membership subdocument crosses the wire. No skills,
            // quests, inventory, services or unrelated account roster is loaded.
            using var members=new MySqlCommand("""
                SELECT c.id,m.grade,JSON_EXTRACT(CONVERT(c.gameplay_json USING utf8mb4),'$.Guild')
                FROM local_guild_members m JOIN local_entry_characters c ON c.id=m.character_id
                WHERE m.guild_id=@guild ORDER BY c.id LIMIT 1001
                """,db,tx);
            members.Parameters.AddWithValue("@guild",(long)guild);
            var ids=ImmutableArray.CreateBuilder<ushort>();int masters=0;bool hasMaster=false;
            await using(var rows=await members.ExecuteReaderAsync(token))
                while(await rows.ReadAsync(token))
                {
                    ushort id=checked((ushort)rows.GetInt64(0));byte grade=checked((byte)rows.GetInt64(1));
                    var projection=rows.IsDBNull(2)?null:JsonSerializer.Deserialize<LocalGuildMembership>(rows.GetString(2));
                    if(projection!=new LocalGuildMembership(guild,name,grade,mark))
                        throw new InvalidDataException("Chat member projection differs from the durable membership");
                    if(grade==1){masters++;hasMaster|=id==master;}
                    ids.Add(id);
                }
            if(capacity is <LocalGuildGrowthRules.InitialMemberCapacity or >LocalGuildGrowthRules.MaximumMemberCapacity
                ||ids.Count<1||ids.Count>capacity||masters!=1||!hasMaster||!ids.Contains(selected.Id))
                throw new InvalidDataException("Chat guild member capacity or unique master differs");
            await tx.CommitAsync(token);
            return ids.ToImmutable();
        }
        catch(MySqlException error){token.ThrowIfCancellationRequested();throw new LocalEntryPersistenceException("GuildChatRead",error);}
    }
}
