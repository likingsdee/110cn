using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalBackgroundStore
{
    private static readonly JsonSerializerOptions BackgroundJson=new(){UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};
    private static byte[] BackgroundBytes(LocalBackgroundState state)
    {
        LocalBackgroundRules.ValidateState(state);byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(state.Owned,BackgroundJson);
        if(bytes.Length>4096)throw new InvalidDataException("Background account directory exceeds its storage budget");return bytes;
    }
    private static LocalBackgroundState ReadBackgroundState(ImmutableArray<byte> bytes,byte group,ushort id)
    {
        if(bytes.IsDefaultOrEmpty||bytes.Length>4096)throw new InvalidDataException("Background account directory is absent or oversized");
        try
        {
            var state=new LocalBackgroundState(JsonSerializer.Deserialize<ImmutableArray<LocalBackgroundEntitlement>>(bytes.AsSpan(),BackgroundJson),group,id);
            LocalBackgroundRules.ValidateState(state);return state;
        }
        catch(JsonException error){throw new InvalidDataException("Background account directory JSON is invalid",error);}
    }
    private static void AddBackgroundParameters(MySqlCommand command,LocalBackgroundState state,string prefix)
    {
        command.Parameters.AddWithValue("@"+prefix+"Backgrounds",BackgroundBytes(state));
        command.Parameters.AddWithValue("@"+prefix+"BackgroundGroup",state.SelectedGroup);command.Parameters.AddWithValue("@"+prefix+"BackgroundId",state.SelectedId);
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareBackgroundUnlockAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalBackgroundUnlockPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,plan.Character,plan.Assets,null,token,backgroundUnlock:plan);
    public ValueTask<IPreparedLocalEntryWrite> PrepareBackgroundSelectionAsync(LocalAccountSnapshot expected,byte group,ushort id,ILocalBackgroundCatalog catalog,CancellationToken token)
    {
        _=LocalBackgroundRules.Select(expected,group,id,catalog);
        return PrepareLocalWriteAsync(async write=>
        {
            var current=await ReadLocalSnapshot(write.Connection,write.Transaction,token,expected.Account);Fence(current,expected);
            var state=LocalBackgroundRules.Select(current,group,id,catalog);
            if(LocalBackgroundRules.Same(current.Backgrounds,state))throw new InvalidDataException("Background selection is unchanged");
            using var command=LocalCommand(write,"""
                UPDATE local_entry_accounts SET backgrounds_json=@Backgrounds,background_group=@BackgroundGroup,background_id=@BackgroundId,asset_revision=asset_revision+1
                WHERE account=@account AND owner=@owner AND epoch=@epoch AND phase=@phase AND selected_id IS NULL AND asset_revision=@oldRevision
                    AND backgrounds_json=@oldBackgrounds AND background_group=@oldBackgroundGroup AND background_id=@oldBackgroundId
                """);
            AddLocalExpected(command,expected);command.Parameters.AddWithValue("@oldRevision",current.AssetRevision);
            AddBackgroundParameters(command,state,"");AddBackgroundParameters(command,current.Backgrounds,"old");
            await RequireLocalWriteAsync(command,token);
            var proposed=await ReadLocalSnapshot(write.Connection,write.Transaction,token,expected.Account);
            if(!SameSharedAccount(current with {Backgrounds=state,AssetRevision=checked(current.AssetRevision+1)},proposed)
                ||proposed.OwnerGuid!=current.OwnerGuid||proposed.Epoch!=current.Epoch||proposed.Phase!=current.Phase||proposed.Selected is not null)
                throw new InvalidDataException("Background selection changed unrelated account facts");
            return proposed;
        },token,expected.Account);
    }
}
