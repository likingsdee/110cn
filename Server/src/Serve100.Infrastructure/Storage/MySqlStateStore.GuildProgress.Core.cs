using System.Text.Json;
using System.Text.Json.Serialization;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    private static readonly JsonSerializerOptions GuildProgressJson=new()
        {UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,RespectRequiredConstructorParameters=true};
    private LocalGuildGrowthDefinition? _guildGrowthDefinition;
    private LocalGuildDungeonResources? _guildDungeonResources;
    internal void BindGuildGrowthDefinition(LocalGuildGrowthDefinition definition)
    {
        if(_guildGrowthDefinition is not null&&!SameGuildJson(_guildGrowthDefinition,definition))
            throw new InvalidOperationException("Guild growth resource owner is already frozen");
        _guildGrowthDefinition=definition;
    }
    internal void BindGuildDungeonResources(LocalGuildDungeonResources resources)
    {
        LocalGuildDungeonRules.Validate(resources);
        if(_guildDungeonResources is not null&&!SameGuildJson(_guildDungeonResources,resources))
            throw new InvalidOperationException("Guild dungeon resource owner is already frozen");
        _guildDungeonResources=resources;
    }
    private static bool SameGuildJson<T>(T first,T second)
    {
        using var a=JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(first));
        using var b=JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(second));
        return JsonElement.DeepEquals(a.RootElement,b.RootElement);
    }
    private static async Task LockGuildOwnerAsync(MySqlWriteTransaction write,CancellationToken token)
    {
        using var command=LocalCommand(write,"SELECT high_water FROM local_guild_state WHERE singleton=1 FOR UPDATE");
        if(await command.ExecuteScalarAsync(token) is null)throw new InvalidDataException("Guild global owner is absent");
    }
    private static async Task<LocalGuildProgressState> ReadGuildProgressCoreAsync(MySqlConnection db,MySqlTransaction tx,
        uint guildId,CancellationToken token)
    {
        using var command=new MySqlCommand("SELECT revision,state_json FROM local_guild_progress WHERE guild_id=@guild",db,tx);
        command.Parameters.AddWithValue("@guild",(long)guildId);
        await using var reader=await command.ExecuteReaderAsync(token);
        if(!await reader.ReadAsync(token))return LocalGuildProgressState.Empty(guildId);
        LocalGuildProgressState state;
        try{state=JsonSerializer.Deserialize<LocalGuildProgressState>(reader.GetFieldValue<byte[]>(1),GuildProgressJson)
            ??throw new InvalidDataException("Guild progress document is absent");}
        catch(JsonException error){throw new InvalidDataException("Guild progress document is incomplete or unsupported",error);}
        LocalGuildGrowthRules.Validate(state);
        if(state.GuildId!=guildId||state.Revision!=reader.GetInt64(0))throw new InvalidDataException("Guild progress document differs from its durable owner");
        return state;
    }
    private static async Task SaveGuildProgressCoreAsync(MySqlWriteTransaction write,LocalGuildProgressState before,
        LocalGuildProgressState next,CancellationToken token)
    {
        LocalGuildGrowthRules.Validate(before);LocalGuildGrowthRules.Validate(next);
        if(next.GuildId!=before.GuildId||next.Revision!=checked(before.Revision+1))
            throw new InvalidDataException("Guild progress must advance its current owner exactly once");
        byte[] previous=JsonSerializer.SerializeToUtf8Bytes(before),json=JsonSerializer.SerializeToUtf8Bytes(next);
        if(json.Length>262144||previous.Length>262144)throw new InvalidDataException("Guild progress exceeds its complete state budget");
        using(var initialize=LocalCommand(write,"INSERT IGNORE INTO local_guild_progress(guild_id,revision,state_json) VALUES(@guild,@revision,@state)"))
        {
            initialize.Parameters.AddWithValue("@guild",(long)before.GuildId);initialize.Parameters.AddWithValue("@revision",before.Revision);
            initialize.Parameters.AddWithValue("@state",previous);await initialize.ExecuteNonQueryAsync(token);
        }
        using var update=LocalCommand(write,"UPDATE local_guild_progress SET revision=@next,state_json=@state WHERE guild_id=@guild AND revision=@before");
        update.Parameters.AddWithValue("@guild",(long)next.GuildId);update.Parameters.AddWithValue("@next",next.Revision);
        update.Parameters.AddWithValue("@state",json);update.Parameters.AddWithValue("@before",before.Revision);
        await RequireLocalWriteAsync(update,token);
        var actual=await ReadGuildProgressCoreAsync(write.Connection,write.Transaction,next.GuildId,token);
        if(!LocalGuildGrowthRules.Same(actual,next))throw new InvalidDataException("Guild progress persisted different complete facts");
    }
    private sealed record GuildProgressReceipt(ushort Character,long Created,byte[] Input,byte[] Result);
    private static byte[] GuildProgressSourceKey(string source)
    {
        byte[] bytes=StrictUtf8.GetBytes(source);
        if(bytes.Length is 0 or >192||source.Any(char.IsControl))throw new InvalidDataException("Guild event source key is invalid");
        return bytes;
    }
    private static async Task<GuildProgressReceipt?> ReadGuildProgressReceiptAsync(MySqlWriteTransaction write,uint guild,
        string source,CancellationToken token)
    {
        using var command=LocalCommand(write,"SELECT character_id,created,input_json,result_json FROM local_guild_progress_receipts WHERE guild_id=@guild AND source_key=@source");
        command.Parameters.AddWithValue("@guild",(long)guild);command.Parameters.AddWithValue("@source",GuildProgressSourceKey(source));
        await using var rows=await command.ExecuteReaderAsync(token);
        return await rows.ReadAsync(token)?new(checked((ushort)rows.GetInt64(0)),rows.GetInt64(1),rows.GetFieldValue<byte[]>(2),rows.GetFieldValue<byte[]>(3)):null;
    }
    private static bool GuildReceiptInputMatches<T>(GuildProgressReceipt receipt,ushort actor,T input)
    {
        using var actual=JsonDocument.Parse(receipt.Input);using var expected=JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(input));
        return receipt.Character==actor&&JsonElement.DeepEquals(actual.RootElement,expected.RootElement);
    }
    private static async Task SaveGuildProgressReceiptAsync<TInput,TResult>(MySqlWriteTransaction write,uint guild,string source,
        ushort actor,TInput input,TResult result,CancellationToken token)
    {
        byte[] inputJson=JsonSerializer.SerializeToUtf8Bytes(input),resultJson=JsonSerializer.SerializeToUtf8Bytes(result);
        if(actor==0||inputJson.Length>262144||resultJson.Length>262144)throw new InvalidDataException("Guild event exceeds its complete receipt budget");
        using var command=LocalCommand(write,"INSERT INTO local_guild_progress_receipts(guild_id,source_key,character_id,created,input_json,result_json) VALUES(@guild,@source,@character,@created,@input,@result)");
        command.Parameters.AddWithValue("@guild",(long)guild);command.Parameters.AddWithValue("@source",GuildProgressSourceKey(source));
        command.Parameters.AddWithValue("@character",(long)actor);command.Parameters.AddWithValue("@created",DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        command.Parameters.AddWithValue("@input",inputJson);command.Parameters.AddWithValue("@result",resultJson);await RequireLocalWriteAsync(command,token);
    }
    private static async Task RemoveGuildMemberProgressAsync(MySqlWriteTransaction write,uint guild,ushort character,CancellationToken token)
    {
        var before=await ReadGuildProgressCoreAsync(write.Connection,write.Transaction,guild,token);
        if(!before.Members.ContainsKey(character))return;
        var next=before with{Revision=checked(before.Revision+1),Members=before.Members.Remove(character)};
        await SaveGuildProgressCoreAsync(write,before,next,token);
    }
}
