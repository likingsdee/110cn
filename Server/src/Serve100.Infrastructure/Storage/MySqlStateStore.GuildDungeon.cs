using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalGuildDungeonStore
{
    public async ValueTask<LocalGuildDungeonSnapshot> ReadGuildDungeonAsync(LocalAccountSnapshot expected,CancellationToken token)
    {
        var guild=await ReadGuildAsync(expected,token)??throw new InvalidDataException("Guild dungeon requires durable membership");
        return new(guild,guild.Progress);
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGuildDungeonEntryAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter nextCharacter,LocalAssetsSnapshot next,LocalGuildDungeonEntryPlan plan,CancellationToken token)
        =>PrepareGuildDungeonAsync(expected,before,nextCharacter,next,plan,null,token);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGuildDungeonClearAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter nextCharacter,LocalAssetsSnapshot next,LocalGuildDungeonClearPlan plan,CancellationToken token)
        =>PrepareGuildDungeonAsync(expected,before,nextCharacter,next,null,plan,token);
    private void RequireGuildDungeonResources(LocalGuildDungeonResources resources,uint? points=null)
    {
        if(_guildDungeonResources is null||!SameGuildJson(_guildDungeonResources,resources))
            throw new InvalidDataException("Guild dungeon plan differs from its frozen resource owner");
        if(points is {} supplied&&(_guildGrowthDefinition is null||supplied!=_guildGrowthDefinition.DungeonClearGuildPoints))
            throw new InvalidDataException("Guild clear points differ from the complete current resource policy");
    }
    private static string GuildDungeonSource(string key,ushort character)=>FormattableString.Invariant($"{key}:{character}");
    private sealed record GuildDungeonSaved(string Kind,long CharacterRevision,long GuildRevision,LocalRewardReceipt Receipt);
    private async ValueTask<IPreparedLocalAssetsWrite> PrepareGuildDungeonAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter nextCharacter,LocalAssetsSnapshot next,LocalGuildDungeonEntryPlan? admission,LocalGuildDungeonClearPlan? clear,CancellationToken token)
    {
        var resources=admission?.Resources??clear?.Resources??throw new InvalidDataException("Guild dungeon source plan is absent");
        RequireGuildDungeonResources(resources,clear?.Clear.GuildPoints);
        if((admission is null)==(clear is null))throw new InvalidDataException("Guild dungeon write must have one concrete event");
        LocalAssetsRules.ValidateGameplayPlan(expected,before,nextCharacter,next);
        var eventReceipt=admission is not null?LocalGuildDungeonProgressRules.EntryReceipt(admission):LocalGuildDungeonProgressRules.ClearReceipt(clear!);
        if(!next.Receipts.TryGetValue(eventReceipt.Key,out var supplied)||supplied.Input!=eventReceipt.Input||supplied.Result!=eventReceipt.Result)
            throw new InvalidDataException("Guild dungeon omitted its complete admission or clear qualification");
        MySqlWriteTransaction? write=null;
        try
        {
            write=await BeginLocalAccountWriteAsync(token,expected.Account);
            await LockAssetCharactersAsync(write,expected.Selected!.Id,null,token);await LockGuildOwnerAsync(write,token);
            var current=await ReadSocialLocked(write,new(expected,before),token);
            var guild=await ReadGuildCoreAsync(write.Connection,write.Transaction,current.Account.Selected!,token)
                ??throw new InvalidDataException("Guild dungeon membership changed before commit");
            var snapshot=new LocalGuildDungeonSnapshot(guild,guild.Progress);
            string source=GuildDungeonSource(eventReceipt.Key,nextCharacter.Id);
            object input=admission is not null?admission.Entry:clear!.Clear;
            var prior=await ReadGuildProgressReceiptAsync(write,guild.Id,source,token);
            if(prior is not null)
            {
                if(!GuildReceiptInputMatches(prior,nextCharacter.Id,input))throw new InvalidDataException("Guild dungeon event changed its complete committed input");
                if(!before.Receipts.TryGetValue(eventReceipt.Key,out var committed)||committed.Input!=eventReceipt.Input||committed.Result!=eventReceipt.Result)
                    throw new InvalidDataException("Guild event is committed without its matching character qualification");
                write.Dispose();write=null;
                return new GuildDungeonReadWrite(current.Account,before);
            }
            if(admission is not null)LocalGuildDungeonProgressRules.ValidateEntry(current.Account,snapshot,admission);
            else LocalGuildDungeonProgressRules.ValidateClear(current.Account,before,snapshot,clear!);
            // This core owns actual UID allocation, immutable character receipt
            // materialization, generation seals, rewards and the existing writer.
            var prepared=await PrepareGameplayChangeCore(expected,before,nextCharacter,next,null,token,sharedWrite:write);
            var progress=clear?.Progress??guild.Progress;
            if(clear is not null)await SaveGuildProgressCoreAsync(write,guild.Progress,progress,token);
            var committedReceipt=prepared.ProposedAssets.Receipts[eventReceipt.Key];
            if(!committedReceipt.Grants.IsDefaultOrEmpty||!committedReceipt.SpecialGrants.IsDefaultOrEmpty)
                throw new InvalidDataException("Guild qualification inherited another settlement's reward ownership");
            await SaveGuildProgressReceiptAsync(write,guild.Id,source,nextCharacter.Id,input,
                new GuildDungeonSaved(admission is not null?"admitted":"cleared",prepared.ProposedAccount.Selected!.Revision,progress.Revision,committedReceipt),token);
            token.ThrowIfCancellationRequested();return prepared;
        }
        catch(Exception error)
        {
            DisposeFailedLocalWrite(write,error);token.ThrowIfCancellationRequested();
            if(error is MySqlException)throw new LocalEntryPersistenceException("GuildDungeonPrepare",error);throw;
        }
    }
    private sealed class GuildDungeonReadWrite(LocalAccountSnapshot account,LocalAssetsSnapshot assets):IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount=>account;
        public LocalAssetsSnapshot ProposedAssets=>assets;
        public void Commit(){}
        public void Dispose(){}
    }
}
