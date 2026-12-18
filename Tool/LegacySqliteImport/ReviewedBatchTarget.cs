using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using MySqlConnector;
using Serve100.Infrastructure.Storage;

namespace Serve100.LegacySqliteImport;

internal sealed class ReviewedBatchTarget
{
    private static readonly JsonSerializerOptions ReviewJson = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private sealed record Manifest(string? Format, Guid ServerUuid, uint Port, string? Database, Guid DatabaseId,
        string? Modules, string? OriginalSha256, string? NormalizedSha256, string? User, string? ConnectionVariable);
    internal sealed record Review(BatchDatabaseIdentity Identity, string Modules, string OriginalSha256, string NormalizedSha256,
        string User, string ConnectionVariable, string Sha256);

    internal MySqlConnectionFactory Factory { get; }
    internal Guid DatabaseId { get; }
    internal string Modules { get; }
    internal string OriginalSha256 { get; }
    internal string NormalizedSha256 { get; }
    internal string ReviewSha256 { get; }
    internal string User { get; }
    internal string NativeHost { get; }

    private ReviewedBatchTarget(Review review, MySqlConnectionFactory factory, string nativeHost)
    {
        Factory = factory;
        DatabaseId = review.Identity.DatabaseId;
        Modules = review.Modules;
        OriginalSha256 = review.OriginalSha256;
        NormalizedSha256 = review.NormalizedSha256;
        ReviewSha256 = review.Sha256;
        User = review.User;
        NativeHost = nativeHost;
    }

    internal static async Task<ReviewedBatchTarget> ReadAsync(string path, string reviewedSha256, CancellationToken token) =>
        Connect(await ReadReviewAsync(path, reviewedSha256, token));

    internal static async Task<Review> ReadReviewAsync(string path, string reviewedSha256, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(path) || !IsHash(reviewedSha256) ||
            (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException("Use a regular absolute target review file and its reviewed SHA-256.");
        using var input = File.OpenRead(path);
        if (input.Length is <= 0 or > 65_536)
            throw new InvalidDataException("Invalid reviewed target file size.");
        byte[] bytes = new byte[checked((int)input.Length)];
        await input.ReadExactlyAsync(bytes, token);
        if (input.ReadByte() != -1 || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), Convert.FromHexString(reviewedSha256)))
            throw new InvalidDataException("The target review file differs from its approved digest.");
        Manifest? manifest;
        try { manifest = JsonSerializer.Deserialize<Manifest>(bytes, ReviewJson); }
        catch (JsonException) { throw new InvalidDataException("The reviewed import target is malformed."); }
        if (manifest is null || manifest.Format != "S9A1-ReviewedBatchTarget/v1" ||
            manifest.DatabaseId == Guid.Empty || manifest.ServerUuid == Guid.Empty || manifest.Port is < 1 or > 65_535 ||
            !IsIdentifier(manifest.Database, 64) || !IsIdentifier(manifest.User, 32) ||
            !IsIdentifier(manifest.ConnectionVariable, 128) ||
            manifest.Modules is not ("foundation" or "foundation,counter" or "foundation,counter,adjustment" or
                "foundation,local-entry" or "foundation,counter,local-entry" or "foundation,counter,adjustment,local-entry") ||
            !IsHash(manifest.OriginalSha256) || !IsHash(manifest.NormalizedSha256))
            throw new InvalidDataException("The reviewed import target lacks its exact endpoint, modules or source identities.");
        return new(new(manifest.ServerUuid, manifest.Port, manifest.Database!, manifest.DatabaseId), manifest.Modules!,
            manifest.OriginalSha256!.ToUpperInvariant(), manifest.NormalizedSha256!.ToUpperInvariant(), manifest.User!,
            manifest.ConnectionVariable!, reviewedSha256.ToUpperInvariant());
    }

    internal static ReviewedBatchTarget Connect(Review review)
    {
        string? secret = Environment.GetEnvironmentVariable(review.ConnectionVariable);
        if (string.IsNullOrWhiteSpace(secret))
            throw new InvalidOperationException("The reviewed import target connection is unavailable.");
        var factory = new MySqlConnectionFactory(secret, review.Identity.Database, review.Identity.ServerUuid);
        if (factory.Port != review.Identity.Port)
            throw new InvalidDataException("The configured import port differs from the reviewed endpoint.");
        string host = new MySqlConnectionStringBuilder(secret).Server == "::1" ? "::1" : "127.0.0.1";
        return new(review, factory, host);
    }

    internal async Task RequireGrantAsync(MySqlConnection db, CancellationToken token, bool readOnly = false)
    {
        using var query = new MySqlCommand("SELECT CURRENT_USER(),CURRENT_ROLE(),@@partial_revokes", db);
        string account;
        bool partialRevokes;
        await using (var identity = await query.ExecuteReaderAsync(token))
        {
            if (!await identity.ReadAsync(token) || identity.GetString(1) != "NONE")
                throw new InvalidOperationException("The reviewed import account must have no active roles.");
            account = identity.GetString(0);
            partialRevokes = identity.GetBoolean(2);
        }
        if (account != User + "@localhost" && account != User + "@127.0.0.1" && account != User + "@::1")
            throw new InvalidOperationException("The authenticated import account differs from the reviewed identity.");
        query.CommandText = "SHOW GRANTS";
        var grants = new List<string>(2);
        await using var rows = await query.ExecuteReaderAsync(token);
        while (await rows.ReadAsync(token))
        {
            if (grants.Count == 2)
                throw new InvalidOperationException("The reviewed import account has additional privileges or roles.");
            grants.Add(rows.GetString(0));
        }
        if (!HasExactGrant(grants, Factory.Database, account, partialRevokes, Modules.Contains("local-entry", StringComparison.Ordinal), readOnly))
            throw new InvalidOperationException("The reviewed import account requires direct grants on only the literal target schema.");
    }

    internal static bool HasExactGrant(IReadOnlyList<string> grants, string database, string account,
        bool partialRevokes, bool localEntry, bool readOnly = false)
    {
        int at = account.IndexOf('@');
        if (at <= 0 || at == account.Length - 1)
            return false;
        string recipient = $" TO `{account[..at]}`@`{account[(at + 1)..]}`";
        string global = "GRANT USAGE ON *.*" + recipient;
        if (grants.Count != 2 || !grants.Contains(global, StringComparer.Ordinal))
            return false;
        string scope = partialRevokes ? database : database.Replace("_", "\\_", StringComparison.Ordinal);
        string suffix = $" ON `{scope}`.*" + recipient;
        string direct = grants[0] == global ? grants[1] : grants[0];
        if (direct.Length <= 6 + suffix.Length || !direct.StartsWith("GRANT ", StringComparison.Ordinal) ||
            !direct.EndsWith(suffix, StringComparison.Ordinal))
            return false;
        var permissions = direct[6..^suffix.Length].Split(", ").Order(StringComparer.Ordinal);
        string[] expected = (localEntry, readOnly) switch
        {
            (true, true) => ["SELECT", "TRIGGER"],
            (false, true) => ["SELECT"],
            (true, false) => ["INSERT", "SELECT", "TRIGGER", "UPDATE"],
            _ => ["INSERT", "SELECT", "UPDATE"]
        };
        return permissions.SequenceEqual(expected);
    }

    private static bool IsHash(string? value) => value?.Length == 64 && value.All(Uri.IsHexDigit);

    private static bool IsIdentifier(string? value, int limit) => value is { Length: > 0 } && value.Length <= limit &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
}
