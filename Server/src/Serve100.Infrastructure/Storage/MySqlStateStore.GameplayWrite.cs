using System.Runtime.CompilerServices;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    // LocalSpecialAssetsState is immutable and often dominates gameplay_json (100~250 KB).
    // Caching its serialized UTF-8 bytes avoids re-serializing unchanged avatars/pets/runes
    // on dungeon entry/clear/quest writes, and placing SpecialAssets at the tail enables
    // byte-level short-circuiting in next_asset_identity_5_update.
    private static readonly ConditionalWeakTable<LocalSpecialAssetsState, byte[]> SpecialAssetsJsonCache = new();
    private readonly ConditionalWeakTable<LocalGameplayProfile, object> _noUnknownRootFieldsProfiles = new();
    private static readonly object NoUnknownRootFieldsMarker = new();

    private void MarkNoUnknownRootFields(LocalGameplayProfile profile)
    {
        if (!ReferenceEquals(profile, LocalGameplayProfile.Empty))
            _noUnknownRootFieldsProfiles.AddOrUpdate(profile, NoUnknownRootFieldsMarker);
    }

    private bool HasNoUnknownRootFields(LocalGameplayProfile profile)
        => (_gameplayBlobDigests.TryGetValue(profile, out var digest) && digest.NoUnknownRootFields)
           || _noUnknownRootFieldsProfiles.TryGetValue(profile, out _);

    private Task<byte[]> SerializeGameplayAsync(MySqlConnection db, MySqlTransaction tx,
        ushort character, LocalGameplayProfile prior, LocalGameplayProfile next, CancellationToken token, bool forceRowMailbox = false)
    {
        if (_fastRuntimePath && _gameplayBlobDigests.TryGetValue(prior, out var digest) && digest.NoUnknownRootFields)
        {
            byte[] direct = SerializeGameplayDirect(next, forceRowMailbox || digest.RowMailbox, unknown: null, token);
            MarkNoUnknownRootFields(next);
            return Task.FromResult(direct);
        }
        return SerializeGameplayWithReadAsync(db, tx, character, next, token, forceRowMailbox);
    }

    private async Task<byte[]> SerializeGameplayWithReadAsync(MySqlConnection db, MySqlTransaction tx,
        ushort character, LocalGameplayProfile profile, CancellationToken token, bool forceRowMailbox = false)
    {
        using var read = db.CreateCommand();
        read.Transaction = tx;
        read.CommandText = "SELECT gameplay_json FROM local_entry_characters WHERE id=@id";
        read.Parameters.AddWithValue("@id", character);
        byte[] saved = await read.ExecuteScalarAsync(token) as byte[] ?? throw new LocalEntryLeaseException();
        byte[] result = SerializeGameplay(saved, profile, token, forceRowMailbox, out bool noUnknownRootFields);
        if (noUnknownRootFields)
            MarkNoUnknownRootFields(profile);
        return result;
    }

    // Reuse the locked account transaction. Only the typed root fields belong to
    // the caller's mutable profile, so preserve unknown root fields from storage.
    private static async Task<byte[]> SerializeGameplayAsync(MySqlConnection db, MySqlTransaction tx,
        ushort character, LocalGameplayProfile profile, CancellationToken token, bool forceRowMailbox = false)
    {
        using var read = db.CreateCommand();
        read.Transaction = tx;
        read.CommandText = "SELECT gameplay_json FROM local_entry_characters WHERE id=@id";
        read.Parameters.AddWithValue("@id", character);
        byte[] saved = await read.ExecuteScalarAsync(token) as byte[] ?? throw new LocalEntryLeaseException();
        return SerializeGameplay(saved, profile, token, forceRowMailbox, out _);
    }

    private static byte[] SerializeGameplay(byte[] saved, LocalGameplayProfile profile, CancellationToken token,
        bool forceRowMailbox = false)
        => SerializeGameplay(saved, profile, token, forceRowMailbox, out _);

    private static byte[] SerializeGameplay(byte[] saved, LocalGameplayProfile profile, CancellationToken token,
        bool forceRowMailbox, out bool noUnknownRootFields)
    {
        using var original = JsonDocument.Parse(saved);
        if (original.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Saved gameplay must be an object.");
        var known = JsonSerializerOptions.Default.GetTypeInfo(typeof(LocalGameplayProfile)).Properties;
        var unknown = original.RootElement.EnumerateObject()
            .Where(field => !known.Any(property => property.Get is not null && property.Name == field.Name)).ToArray();
        token.ThrowIfCancellationRequested();
        bool rows = forceRowMailbox || original.RootElement.TryGetProperty("Mailbox", out var box) && box.ValueKind == JsonValueKind.Object
            && box.TryGetProperty("RowsVersion", out var marker) && marker.GetInt32() == 1;
        noUnknownRootFields = unknown.Length == 0;
        return SerializeGameplayDirect(profile, rows, unknown.Length == 0 ? null : unknown, token);
    }

    private static byte[] SerializeGameplayDirect(LocalGameplayProfile profile, bool rows,
        JsonProperty[]? unknown, CancellationToken token)
    {
        var special = profile.SpecialAssets ?? LocalSpecialAssetsState.Empty;
        byte[] specialBytes = SpecialAssetsJsonCache.GetValue(special, static s => JsonSerializer.SerializeToUtf8Bytes(s));
        var headProfile = (rows ? profile with { Mailbox = LocalMailboxState.Empty } : profile) with
        {
            SpecialAssets = LocalSpecialAssetsState.Empty
        };
        byte[] headSerialized = JsonSerializer.SerializeToUtf8Bytes(headProfile);
        using var current = JsonDocument.Parse(headSerialized);
        using var buffer = new MemoryStream(headSerialized.Length + specialBytes.Length + 64);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            // Replace known roots wholesale so removed quests and claimed
            // attachments cannot be restored by merging old nested values.
            // Always emit SpecialAssets as the final root property so unchanged
            // avatar/pet/rune payloads match as an identical trailing byte slice.
            foreach (var field in current.RootElement.EnumerateObject())
            {
                if (field.NameEquals("SpecialAssets"))
                    continue;
                if (!rows || !field.NameEquals("Mailbox"))
                {
                    field.WriteTo(writer);
                    continue;
                }
                writer.WriteStartObject("Mailbox");
                foreach (var property in field.Value.EnumerateObject())
                    property.WriteTo(writer);
                writer.WriteNumber("RowsVersion", 1);
                writer.WriteEndObject();
            }
            if (unknown is not null)
            {
                foreach (var field in unknown)
                    field.WriteTo(writer);
            }
            writer.WritePropertyName("SpecialAssets");
            writer.WriteRawValue(specialBytes, skipInputValidation: true);
            writer.WriteEndObject();
        }
        token.ThrowIfCancellationRequested();
        return buffer.ToArray();
    }
}
