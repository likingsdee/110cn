using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    private static async Task SaveSocialAssetRows(MySqlWriteTransaction write,LocalSocialParticipant firstBefore,
        LocalSocialParticipant firstAfter,LocalSocialParticipant secondBefore,LocalSocialParticipant secondAfter,CancellationToken token)
    {
        var previous=Rows(firstBefore).Concat(Rows(secondBefore)).ToDictionary(r=>r.Row.InstanceId);
        var after=Rows(firstAfter).Concat(Rows(secondAfter)).ToDictionary(r=>r.Row.InstanceId);
        var keys=new Dictionary<Guid,byte[]>();int temporarySlot=0;
        foreach(var source in previous.Values)
        {
            var target=after.GetValueOrDefault(source.Row.InstanceId);
            if(target.Row is not null&&source.Account==target.Account&&LocalItemRules.Same(source.Row,target.Row))continue;
            string table=AssetRowTable(source.Row);
            if(target.Row is not null&&AssetRowTable(target.Row)!=table)throw new InvalidDataException("Social transfers cannot replace an instance category");
            byte[] key=await ReadAssetRowKey(write.Connection,write.Transaction,source.Character,table,source.Row,token,source.Account);
            keys.Add(source.Row.InstanceId,key);
            // Shared materials have a fixed account slot and no location column.
            // A same-account retained stack updates in place; a whole-stack cross-account
            // transfer removes the source row first so the destination INSERT keeps its exact UID.
            if(table==SharedMaterialAssetTable&&target.Row is not null)
            {
                if(source.Row.Slot!=target.Row.Slot)
                    throw new InvalidDataException("Social settlement cannot move a fixed shared material stack");
                if(source.Account==target.Account)continue;
                using var removeShared=LocalCommand(write,$"DELETE FROM {table} WHERE account=@account AND instance_id=@uid");
                removeShared.Parameters.AddWithValue("@account",source.Account);removeShared.Parameters.AddWithValue("@uid",key);
                await RequireLocalWriteAsync(removeShared,token);
                continue;
            }
            using var command=LocalCommand(write,target.Row is null
                ?$"DELETE FROM {table} WHERE account=@account AND instance_id=@uid"
                :$"UPDATE {table} SET location=255,slot=@temporary WHERE account=@account AND instance_id=@uid");
            command.Parameters.AddWithValue("@account",source.Account);command.Parameters.AddWithValue("@uid",key);
            if(target.Row is not null)command.Parameters.AddWithValue("@temporary",checked((ushort)temporarySlot++));
            await RequireLocalWriteAsync(command,token);
        }
        // All outgoing rows have been removed or staged before any destination
        // is filled. Whole-instance account transfers use UPDATE and retain the
        // exact original ASCII key, full typed template, raw core and detail.
        foreach(var target in after.Values)
        {
            var source=previous.GetValueOrDefault(target.Row.InstanceId);
            if(source.Row is not null&&source.Account==target.Account&&LocalItemRules.Same(source.Row,target.Row))continue;
            string table=AssetRowTable(target.Row);
            bool update=source.Row is not null&&!(table==SharedMaterialAssetTable&&source.Account!=target.Account);
            byte[] key=keys.GetValueOrDefault(target.Row.InstanceId)??StrictUtf8.GetBytes(target.Row.InstanceId.ToString("N"));
            using var command=AssetRowWriteCommand(write.Connection,write.Transaction,target.Character,table,target.Row,key,update,target.Account);
            if(update&&source.Account!=target.Account)
            {
                command.CommandText=command.CommandText.Replace(" SET "," SET account=@account,",StringComparison.Ordinal)
                    .Replace("WHERE account=@account AND instance_id=@uid","WHERE account=@oldAccount AND instance_id=@uid",StringComparison.Ordinal);
                command.Parameters.AddWithValue("@oldAccount",source.Account);
            }
            await RequireLocalWriteAsync(command,token);
        }

        static IEnumerable<(string Account,ushort Character,LocalItemAsset Row)> Rows(LocalSocialParticipant participant)
            =>participant.Assets is {} assets?LocalItemRules.All(assets).Select(r=>(participant.Account.Account,assets.CharacterId,r)):[];
    }
}
