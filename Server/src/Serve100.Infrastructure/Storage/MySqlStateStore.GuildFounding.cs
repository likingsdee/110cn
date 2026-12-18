using Serve100.Game;
using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalGuildFoundingStore
{
    public async ValueTask<IPreparedLocalGuildFoundingWrite> PrepareGuildFoundingAsync(LocalGuildFoundingPlan plan,CancellationToken token)
    {
        LocalGuildFoundingRules.RequirePair(plan);
        if(_guildDefinition!=plan.Definition)throw new InvalidDataException("Guild founding fee differs from the frozen startup resource");
        MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);
            foreach(var person in new[]{plan.Creator,plan.Witness}.OrderBy(person=>person.Account.Account,StringComparer.Ordinal))
                await LockLocalAccountAsync(write,person.Account.Account,token);
            foreach(ushort characterId in new[]{plan.Creator.Account.Selected!.Id,plan.Witness.Account.Selected!.Id}.Order())
            {
                using var actor=LocalCommand(write,"SELECT id FROM local_entry_characters WHERE id=@id FOR UPDATE");
                actor.Parameters.AddWithValue("@id",(long)characterId);
                if(await actor.ExecuteScalarAsync(token) is null)throw new LocalEntryLeaseException();
            }
            long high;
            using(var sequence=LocalCommand(write,"SELECT high_water FROM local_guild_state WHERE singleton=1 FOR UPDATE"))
                high=await sequence.ExecuteScalarAsync(token) is long value?value:throw new InvalidDataException("Guild sequence owner is absent");
            if(high<0||high>=uint.MaxValue-1L)throw new InvalidDataException("Guild sequence is invalid or exhausted");
            var creator=await ReadSocialLocked(write,plan.Creator,token);
            var witness=await ReadSocialLocked(write,plan.Witness,token);
            creator=creator with{Assets=creator.Assets! with{LastMove=plan.Creator.Assets!.LastMove}};
            witness=witness with{Assets=witness.Assets! with{LastMove=plan.Witness.Assets!.LastMove}};
            var current=plan with{Creator=creator,Witness=witness};LocalGuildFoundingRules.RequirePair(current);
            foreach(var person in new[]{creator,witness})
                if(await ReadGuildCoreAsync(write.Connection,write.Transaction,person.Account.Selected!,token) is not null)
                    throw new InvalidDataException("Guild founder already has durable membership");
            if(await GuildNameTakenAsync(write.Connection,write.Transaction,plan.Name,token))throw new LocalEntryNameTakenException();
            uint id=checked((uint)(high+1));var proposed=LocalGuildFoundingRules.Propose(current,id);
            LocalSocialParticipant Bind(LocalSocialParticipant person)=>person with{Assets=BindCarrySnapshot(person.Account,person.Assets!)};
            var prepared=new GuildFoundingWrite(write,Bind(proposed.Creator),Bind(proposed.Witness),proposed.Guild);
            LocalGuildFoundingRules.ValidatePrepared(current,prepared);
            LocalAssetCarryingRules.ValidateTransition(creator.Account,creator.Assets!,prepared.ProposedCreator.Assets!,prepared.ProposedCreator.Account.Selected);
            LocalAssetCarryingRules.ValidateTransition(witness.Account,witness.Assets!,prepared.ProposedWitness.Assets!,prepared.ProposedWitness.Account.Selected);
            using(var insert=LocalCommand(write,"INSERT INTO local_guilds(id,name,name_key,master_id,mark,created) VALUES(@id,@name,@key,@master,1,@created)"))
            {
                insert.Parameters.AddWithValue("@id",(long)id);insert.Parameters.AddWithValue("@name",plan.Name);
                insert.Parameters.AddWithValue("@key",StrictUtf8.GetBytes(LocalEntryRules.NameKey(plan.Name)));
                insert.Parameters.AddWithValue("@master",(long)creator.Account.Selected!.Id);
                insert.Parameters.AddWithValue("@created",DateTimeOffset.UtcNow.ToUnixTimeSeconds());await RequireLocalWriteAsync(insert,token);
            }
            foreach(var person in new[]{prepared.ProposedCreator,prepared.ProposedWitness})
            {
                await ClearGuildApplicationsAsync(write,person.Account.Selected!.Id,token);
                using var member=LocalCommand(write,"INSERT INTO local_guild_members(character_id,guild_id,grade) VALUES(@character,@guild,@grade)");
                member.Parameters.AddWithValue("@character",(long)person.Account.Selected!.Id);member.Parameters.AddWithValue("@guild",(long)id);
                member.Parameters.AddWithValue("@grade",(long)person.Account.Selected.Gameplay.Guild!.Grade);await RequireLocalWriteAsync(member,token);
            }
            using(var advance=LocalCommand(write,"UPDATE local_guild_state SET high_water=@next WHERE singleton=1 AND high_water=@before"))
            {advance.Parameters.AddWithValue("@next",(long)id);advance.Parameters.AddWithValue("@before",high);await RequireLocalWriteAsync(advance,token);}
            await SaveSocialCharacter(write,creator.Account,prepared.ProposedCreator.Account.Selected!,prepared.ProposedCreator.Assets,token);
            await SaveSocialCharacter(write,witness.Account,prepared.ProposedWitness.Account.Selected!,prepared.ProposedWitness.Assets,token);
            if(plan.Introduction.Length!=0)
                await SaveGuildServicesCoreAsync(write,LocalGuildServicesState.Empty(id),LocalGuildServicesRules.State(proposed.Guild),token);
            foreach(var person in new[]{prepared.ProposedCreator,prepared.ProposedWitness})
            {
                var account=await ReadLocalSnapshot(write.Connection,write.Transaction,token,person.Account.Account,validateGlobalAssets:false);
                await VerifySocialSaved(write,person,account,token);
            }
            var saved=await ReadGuildCoreAsync(write.Connection,write.Transaction,prepared.ProposedCreator.Account.Selected!,token)
                ??throw new InvalidDataException("Guild founding lost its complete persisted guild");
            var result=new GuildFoundingWrite(write,prepared.ProposedCreator,prepared.ProposedWitness,saved);
            LocalGuildFoundingRules.ValidatePrepared(current,result);token.ThrowIfCancellationRequested();return result;
        }
        catch(Exception error)
        {
            DisposeFailedLocalWrite(write,error);token.ThrowIfCancellationRequested();
            if(error is MySqlException)throw new LocalEntryPersistenceException("GuildFoundingPrepare",error);throw;
        }
    }
    private sealed class GuildFoundingWrite(MySqlWriteTransaction write,LocalSocialParticipant creator,
        LocalSocialParticipant witness,LocalGuildSnapshot guild):IPreparedLocalGuildFoundingWrite
    {
        public LocalSocialParticipant ProposedCreator=>creator;
        public LocalSocialParticipant ProposedWitness=>witness;
        public LocalGuildSnapshot Guild=>guild;
        public void Commit()=>write.Commit();
        public void Dispose()=>write.Dispose();
    }
}
