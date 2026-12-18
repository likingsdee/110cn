using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // One immutable, derived value per store, bounded to1 MiB of UTF-16 source
    // plus its parsed profile. It never substitutes for an actual SQL read,
    // lease/revision fence or COMMIT. A changed byte or template catalog misses.
    private const int GameplayJsonCharacterLimit=512*1024;
    private sealed record GameplayJsonMemo(string Json,ILocalItemTemplates? Templates,LocalGameplayProfile Profile);
    private GameplayJsonMemo? _gameplayJson;
    private LocalGameplayProfile ReadGameplayJson(string json)
    {
        var templates=Volatile.Read(ref _weaponTemplates);var memo=Volatile.Read(ref _gameplayJson);
        if(memo is not null&&ReferenceEquals(memo.Templates,templates)&&memo.Json==json)return memo.Profile;
        var profile=json=="{}"?LocalGameplayProfile.Empty:JsonSerializer.Deserialize<LocalGameplayProfile>(json)
            ??throw new InvalidDataException("Gameplay aggregate is absent");
        return RememberGameplayJson(json,profile,templates);
    }
    private LocalGameplayProfile RememberGameplayJson(string json,LocalGameplayProfile profile,ILocalItemTemplates? templates)
    {
        // Mapping an empty reservation set only cloned equal mailbox records.
        // Reuse the immutable profile itself when there is nothing to restore.
        var restored=profile.ReservedAssets().IsEmpty?profile:profile.MapReservedAssets(RestoreReservedWeapon);
        Volatile.Write(ref _gameplayJson,json.Length<=GameplayJsonCharacterLimit?new(json,templates,restored):null);
        return restored;
    }

    // The caller already owns this connection/transaction and has fenced the
    // character. Unknown root fields stay opaque in storage, not mutable session state.
    private async Task<string> SerializeGameplayAsync(SqliteConnection db,SqliteTransaction transaction,
        ushort character,LocalGameplayProfile profile,CancellationToken token)
    {
        using var read=db.CreateCommand();read.Transaction=transaction;
        read.CommandText="SELECT gameplay_json FROM local_entry_characters WHERE id=$id";
        read.Parameters.AddWithValue("$id",character);
        string saved=await read.ExecuteScalarAsync(token) as string??throw new LocalEntryLeaseException();
        using var original=JsonDocument.Parse(saved);
        if(original.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Saved gameplay must be an object");
        var known=JsonSerializerOptions.Default.GetTypeInfo(typeof(LocalGameplayProfile)).Properties;
        var unknown=original.RootElement.EnumerateObject()
            .Where(field=>!known.Any(property=>property.Get is not null&&property.Name==field.Name)).ToArray();
        token.ThrowIfCancellationRequested();
        string serialized=JsonSerializer.Serialize(profile);
        if(unknown.Length==0)
        {RememberGameplayJson(serialized,profile,Volatile.Read(ref _weaponTemplates));return serialized;}
        using var current=JsonDocument.Parse(serialized);
        using var buffer=new MemoryStream();
        using(var writer=new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            // Replace each known root wholesale. Recursively merging old dictionaries
            // could revive removed quests, claimed attachments or cleared optional state.
            foreach(var field in current.RootElement.EnumerateObject())field.WriteTo(writer);
            foreach(var field in unknown)field.WriteTo(writer);
            writer.WriteEndObject();
        }
        token.ThrowIfCancellationRequested();
        string result=Encoding.UTF8.GetString(buffer.GetBuffer(),0,checked((int)buffer.Length));
        RememberGameplayJson(result,profile,Volatile.Read(ref _weaponTemplates));return result;
    }
}
