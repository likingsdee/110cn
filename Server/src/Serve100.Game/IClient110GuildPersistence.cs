using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

/// <summary>Runs snapshot operations against the authoritative 110CN guild store.</summary>
public interface IClient110GuildPersistence
{
    void Initialize(Func<Client110GuildPersistenceSnapshot> import);
    Client110GuildPersistenceSnapshot Read();
    // The callback works on a detached snapshot within the storage transaction.
    // It must not reenter this store or start other transactions.
    T Mutate<T>(Func<Client110GuildPersistenceSnapshot, T> mutator);
}

public static class Client110GuildSnapshotDocument
{
    private static readonly JsonSerializerOptions Options = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    public static Client110GuildPersistenceSnapshot Read(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("Version", out var version) ||
                version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int value) || value != 1 ||
                !document.RootElement.TryGetProperty("Guilds", out var guilds) || guilds.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Invalid 110CN guild snapshot version or structure.");
            var snapshot = document.Deserialize<Client110GuildPersistenceSnapshot>(Options)
                ?? throw new InvalidDataException("The 110CN guild snapshot is absent.");
            foreach (var (id, guild) in snapshot.Guilds)
            {
                if (id == 0 || guild is null || guild.GuildId != id || guild.Members is null ||
                    guild.Npcs is null || guild.CommonBenefits is null || guild.Hongbaos is null ||
                    guild.TodayAttendedMembers is null || guild.CargoHistory is null || guild.MileageHistory is null ||
                    guild.ChatHistory is null ||
                    guild.Members.Any(row => row.Key == 0 || row.Value is null || row.Value.CharacterId != row.Key ||
                        row.Value.IndividualBenefits is null || row.Value.ClaimedSpecRewards is null))
                    throw new InvalidDataException("Invalid identity or missing collections in the 110CN guild snapshot.");
            }
            return snapshot;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The 110CN guild snapshot could not be decoded without loss.", ex);
        }
    }

    public static byte[] Write(Client110GuildPersistenceSnapshot snapshot)
        => JsonSerializer.SerializeToUtf8Bytes(snapshot, Options);
}
