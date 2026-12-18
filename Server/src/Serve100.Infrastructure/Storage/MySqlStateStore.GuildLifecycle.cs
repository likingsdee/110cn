using System.Collections.Immutable;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalGuildLifecycleStore
{
    public async ValueTask<IPreparedLocalGuildLifecycleWrite> PrepareGuildLifecycleAsync(LocalGuildLifecyclePlan plan,CancellationToken token)
    {
        var changes=LocalGuildLifecycleRules.Changes(plan);MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);
            foreach(var participant in plan.Participants.OrderBy(p=>p.Account.Account,StringComparer.Ordinal))
                await LockLocalAccountAsync(write,participant.Account.Account,token);
            foreach(ushort id in changes.Keys.Append(plan.Actor).Distinct().Order())
            {
                using var command=LocalCommand(write,"SELECT id FROM local_entry_characters WHERE id=@id FOR UPDATE");
                command.Parameters.AddWithValue("@id",(long)id);
                if(await command.ExecuteScalarAsync(token) is null)throw new LocalEntryLeaseException();
            }
            using(var global=LocalCommand(write,"SELECT high_water FROM local_guild_state WHERE singleton=1 FOR UPDATE"))
                if(await global.ExecuteScalarAsync(token) is null)throw new InvalidDataException("Global guild owner is absent");
            var before=ImmutableArray.CreateBuilder<LocalSocialParticipant>();
            foreach(var participant in plan.Participants)before.Add(await ReadSocialLocked(write,participant,token));
            var currentPlan=plan with{Participants=before.ToImmutable()};
            var currentGuild=await ReadGuildCoreAsync(write.Connection,write.Transaction,LocalGuildLifecycleRules.Character(currentPlan,plan.Actor),token);
            if(currentGuild is null||!LocalGuildLifecycleRules.SameGuild(currentGuild,plan.Guild))
                throw new InvalidDataException("Guild roster changed before its membership transaction");
            currentPlan=currentPlan with{Guild=currentGuild};
            var checkedChanges=LocalGuildLifecycleRules.Changes(currentPlan);
            if(!changes.OrderBy(p=>p.Key).SequenceEqual(checkedChanges.OrderBy(p=>p.Key)))
                throw new InvalidDataException("Guild lifecycle proof changed under participant locks");
            if(plan.Operation==LocalGuildLifecycleOperation.Approve)
            {
                using var approve=LocalCommand(write,"DELETE FROM local_guild_applications WHERE guild_id=@guild AND character_id=@character AND request_id=@request");
                approve.Parameters.AddWithValue("@guild",(long)plan.Guild.Id);approve.Parameters.AddWithValue("@character",(long)plan.Target);
                approve.Parameters.AddWithValue("@request",plan.Application.ToByteArray());
                if(await approve.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Guild application was cancelled or replaced");
            }
            else if(plan.Operation==LocalGuildLifecycleOperation.Join)await ClearGuildApplicationsAsync(write,plan.Target,token);
            var after=ImmutableArray.CreateBuilder<LocalSocialParticipant>();
            foreach(var participant in before)
            {
                var characters=participant.Account.Characters.Select(c=>changes.TryGetValue(c.Id,out var membership)
                    ?c with{Revision=checked(c.Revision+1),Gameplay=c.Gameplay with{Guild=membership}}:c).ToImmutableArray();
                var selected=participant.Account.Selected is {} selection?characters.Single(c=>c.Id==selection.Id):null;
                var account=participant.Account with{Characters=characters,Selected=selected};
                var assets=participant.Assets;
                if(assets is not null)
                {
                    assets=BindCarrySnapshot(account,assets with{Revision=selected!.Revision});
                    LocalAssetsRules.Validate(assets,account);
                }
                var next=new LocalSocialParticipant(account,assets);after.Add(next);
                foreach(var character in characters.Where(c=>changes.ContainsKey(c.Id)))
                    await SaveSocialCharacter(write,participant.Account,character,assets,token);
            }
            if(plan.Operation==LocalGuildLifecycleOperation.Dissolve)
            {
                await RequireGuildCargoEmptyForDissolutionAsync(write,plan.Guild.Id,token);
                using(var members=LocalCommand(write,"DELETE FROM local_guild_members WHERE guild_id=@guild"))
                {
                    members.Parameters.AddWithValue("@guild",(long)plan.Guild.Id);
                    if(await members.ExecuteNonQueryAsync(token)!=plan.Guild.Members.Length)throw new LocalEntryLeaseException();
                }
                using var guild=LocalCommand(write,"DELETE FROM local_guilds WHERE id=@guild AND master_id=@master");
                guild.Parameters.AddWithValue("@guild",(long)plan.Guild.Id);guild.Parameters.AddWithValue("@master",(long)plan.Actor);
                await RequireLocalWriteAsync(guild,token);
            }
            else
            {
                foreach(var change in changes)
                {
                    bool existed=plan.Guild.Members.Any(m=>m.Id==change.Key);
                    if(change.Value is null||!existed)
                    {
                        await RemoveGuildMembershipServicesAsync(write,plan.Guild.Id,change.Key,token);
                        await RemoveGuildMemberProgressAsync(write,plan.Guild.Id,change.Key,token);
                    }
                    using var member=LocalCommand(write,change.Value is null
                        ?"DELETE FROM local_guild_members WHERE character_id=@character AND guild_id=@guild"
                        :existed?"UPDATE local_guild_members SET grade=@grade WHERE character_id=@character AND guild_id=@guild"
                        :"INSERT INTO local_guild_members(character_id,guild_id,grade) VALUES(@character,@guild,@grade)");
                    member.Parameters.AddWithValue("@character",(long)change.Key);member.Parameters.AddWithValue("@guild",(long)plan.Guild.Id);
                    if(change.Value is {} membership)member.Parameters.AddWithValue("@grade",(long)membership.Grade);
                    await RequireLocalWriteAsync(member,token);
                }
                if(plan.Operation==LocalGuildLifecycleOperation.Delegate)
                {
                    using var master=LocalCommand(write,"UPDATE local_guilds SET master_id=@target WHERE id=@guild AND master_id=@before");
                    master.Parameters.AddWithValue("@target",(long)plan.Target);master.Parameters.AddWithValue("@guild",(long)plan.Guild.Id);
                    master.Parameters.AddWithValue("@before",(long)plan.Actor);await RequireLocalWriteAsync(master,token);
                }
            }
            foreach(var participant in after)
            {
                var saved=await ReadLocalSnapshot(write.Connection,write.Transaction,token,participant.Account.Account,validateGlobalAssets:false);
                await VerifySocialSaved(write,participant,saved,token);
            }
            LocalGuildSnapshot? result=null;
            if(plan.Operation!=LocalGuildLifecycleOperation.Dissolve)
            {
                ushort remaining=plan.Guild.Members.Select(m=>m.Id).Append(plan.Target).First(id=>!changes.TryGetValue(id,out var membership)||membership is not null);
                // A retained member need not be a transaction participant (for
                // example when the current non-master leaves). Reconstruct the
                // authoritative roster from a retained locked account's profile
                // when available; otherwise use the unchanged original member.
                var retained=after.SelectMany(p=>p.Account.Characters).SingleOrDefault(c=>c.Id==remaining);
                if(retained is null)
                {
                    var member=plan.Guild.Members.Single(m=>m.Id==remaining);
                    var found=await ReadGuildCharacterAsync(write,member.Id,token);
                    retained=found;
                }
                result=await ReadGuildCoreAsync(write.Connection,write.Transaction,retained,token)
                    ??throw new InvalidDataException("Guild membership transaction lost its retained guild");
                if(result.Members.Count(m=>m.Grade==1)!=1)throw new InvalidDataException("Guild requires exactly one master");
            }
            token.ThrowIfCancellationRequested();return new GuildLifecycleWrite(write,after.ToImmutable(),result);
        }
        catch(Exception error)
        {
            DisposeFailedLocalWrite(write,error);token.ThrowIfCancellationRequested();
            if(error is MySqlException)throw new LocalEntryPersistenceException("GuildLifecyclePrepare",error);throw;
        }
    }
    private async Task<LocalCharacter> ReadGuildCharacterAsync(MySqlWriteTransaction write,ushort id,CancellationToken token)
    {
        using var query=LocalCommand(write,"SELECT account FROM local_entry_characters WHERE id=@id");query.Parameters.AddWithValue("@id",(long)id);
        var name=await query.ExecuteScalarAsync(token);
        string account=name is byte[] bytes?StrictUtf8.GetString(bytes):name as string??throw new LocalEntryLeaseException();
        return (await ReadLocalSnapshot(write.Connection,write.Transaction,token,account,validateGlobalAssets:false)).Characters.Single(c=>c.Id==id);
    }
    private sealed class GuildLifecycleWrite(MySqlWriteTransaction write,ImmutableArray<LocalSocialParticipant> participants,LocalGuildSnapshot? guild)
        :IPreparedLocalGuildLifecycleWrite
    {
        public ImmutableArray<LocalSocialParticipant> ProposedParticipants=>participants;
        public LocalGuildSnapshot? Guild=>guild;
        public void Commit()=>write.Commit();
        public void Dispose()=>write.Dispose();
    }
}
