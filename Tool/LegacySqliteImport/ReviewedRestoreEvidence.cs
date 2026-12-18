using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Serve100.Infrastructure.Storage;

namespace Serve100.LegacySqliteImport;

internal sealed record BatchDatabaseIdentity(Guid ServerUuid, uint Port, string Database, Guid DatabaseId)
{
    internal static BatchDatabaseIdentity FromFactory(MySqlConnectionFactory factory, Guid databaseId) =>
        new(factory.ServerUuid, factory.Port, factory.Database, databaseId);
}

internal sealed class ReviewedRestoreEvidence
{
    internal const string ComparisonProfile = "mysqldump-primary-key/v1";
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal BatchDatabaseIdentity Origin { get; }
    internal BatchDatabaseIdentity Target { get; }
    internal string Modules { get; }
    internal string BackupManifestSha256 { get; }
    internal string BackupSha256 { get; }
    internal long BackupBytes { get; }
    internal string StandaloneProofSha256 { get; }

    private ReviewedRestoreEvidence(BatchDatabaseIdentity origin, BatchDatabaseIdentity target, string modules,
        string manifestSha, string payloadSha, long backupBytes, string proofSha)
    {
        Origin = origin;
        Target = target;
        Modules = modules;
        BackupManifestSha256 = manifestSha;
        BackupSha256 = payloadSha;
        BackupBytes = backupBytes;
        StandaloneProofSha256 = proofSha;
    }

    private sealed record BackupManifest(string? Format, string? RecoveryMode, string? ComparisonProfile,
        Guid DatabaseId, Guid ServerUuid, string? ServerVersion, uint Port, string? Database, string? Modules,
        string? Phase, long? WriterGeneration, DateTimeOffset StartedUtc, DateTimeOffset FinishedUtc,
        string? Payload, long Bytes, string? Sha256, string? CandidateRoot, string? CandidateSourceDigest);

    private sealed record StandaloneProof(string? Format, string? Outcome, string? Verification, string? RecoveryMode,
        string? ComparisonProfile, Guid SourceServerUuid, uint SourcePort, string? SourceDatabase,
        Guid TargetServerUuid, uint TargetPort, string? TargetDatabase, Guid DatabaseId, string? Modules, string? Phase,
        long? WriterGeneration, bool? WriteAdmissionOpened, string? ManifestSha256, string? BackupSha256,
        long Bytes, string? RestoredSha256, DateTimeOffset VerifiedUtc);

    internal static async Task<ReviewedRestoreEvidence> ReadAsync(string backupDirectory, string backupManifestSha256,
        string proofPath, string proofSha256, CancellationToken token)
    {
        string directory = RequireRegularPath(backupDirectory, directory: true);
        string manifestSha = RequiredHash(backupManifestSha256), proofSha = RequiredHash(proofSha256);
        var backup = await ReadPinnedAsync<BackupManifest>(Path.Combine(directory, "manifest.json"), manifestSha, token);
        if (backup.Format != "S9A1-MySqlBackup/v1" || backup.RecoveryMode != "FullSnapshot" ||
            backup.ComparisonProfile != ComparisonProfile || backup.Phase != "Validated" || backup.WriterGeneration != 0 ||
            backup.DatabaseId == Guid.Empty || !IsEndpoint(backup.ServerUuid, backup.Port, backup.Database) ||
            !Regex.IsMatch(backup.ServerVersion ?? "", @"\A8\.4\.[0-9]+(?:-log)?\z", RegexOptions.CultureInvariant) ||
            !IsModules(backup.Modules) || backup.Payload != "backup.sql" || backup.Bytes <= 0 || !IsHash(backup.Sha256) ||
            backup.StartedUtc == default || backup.FinishedUtc < backup.StartedUtc ||
            (backup.CandidateRoot is null ? backup.CandidateSourceDigest is not null :
                string.IsNullOrWhiteSpace(backup.CandidateRoot) || !IsHash(backup.CandidateSourceDigest)))
            throw new InvalidDataException("The reviewed backup is not a supported closed deterministic backup.");

        string payloadSha = backup.Sha256!.ToUpperInvariant();
        var proof = await ReadPinnedAsync<StandaloneProof>(proofPath, proofSha, token);
        if (proof.Format != "S9A1-MySqlStandaloneRestoreProof/v1" || proof.Outcome != "Verified" ||
            proof.Verification != "ReviewedSnapshotAndCanonicalRedump" || proof.RecoveryMode != backup.RecoveryMode ||
            proof.ComparisonProfile != ComparisonProfile || proof.Phase != backup.Phase || proof.WriterGeneration != 0 ||
            proof.WriteAdmissionOpened != false || proof.DatabaseId != backup.DatabaseId || proof.Modules != backup.Modules ||
            proof.SourceServerUuid != backup.ServerUuid || proof.SourcePort != backup.Port || proof.SourceDatabase != backup.Database ||
            !IsEndpoint(proof.TargetServerUuid, proof.TargetPort, proof.TargetDatabase) || !IsDisposableSchema(proof.TargetDatabase!) ||
            proof.TargetServerUuid == backup.ServerUuid && string.Equals(proof.TargetDatabase, backup.Database, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(proof.ManifestSha256, manifestSha, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(proof.BackupSha256, payloadSha, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(proof.RestoredSha256, payloadSha, StringComparison.OrdinalIgnoreCase) ||
            proof.Bytes != backup.Bytes || proof.VerifiedUtc == default)
            throw new InvalidDataException("The reviewed standalone restore proof differs from the backup or disposable target.");

        using var payload = File.OpenRead(RequireRegularPath(Path.Combine(directory, "backup.sql"), directory: false));
        if (payload.Length != backup.Bytes ||
            !CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(payload, token), Convert.FromHexString(payloadSha)))
            throw new InvalidDataException("The backup payload differs from the reviewed manifest.");

        return new(new(backup.ServerUuid, backup.Port, backup.Database!, backup.DatabaseId),
            new(proof.TargetServerUuid, proof.TargetPort, proof.TargetDatabase!, proof.DatabaseId),
            backup.Modules!, manifestSha, payloadSha, backup.Bytes, proofSha);
    }

    internal static async Task<T> ReadPinnedAsync<T>(string path, string expectedSha, CancellationToken token,
        JsonSerializerOptions? options = null) where T : class
    {
        using var file = File.OpenRead(RequireRegularPath(path, directory: false));
        if (file.Length is <= 0 or > 65_536)
            throw new InvalidDataException("The reviewed recovery evidence file has an invalid size.");
        byte[] bytes = new byte[checked((int)file.Length)];
        await file.ReadExactlyAsync(bytes, token);
        if (file.ReadByte() != -1 ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), Convert.FromHexString(expectedSha)))
            throw new InvalidDataException("The recovery evidence file differs from its reviewed SHA-256.");
        try { return JsonSerializer.Deserialize<T>(bytes, options ?? Json) ?? throw new JsonException(); }
        catch (JsonException) { throw new InvalidDataException("The reviewed recovery evidence is malformed."); }
    }

    internal static string RequireRegularPath(string path, bool directory)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException("Use absolute recovery evidence paths.");
        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        for (string? part = fullPath; part is not null; part = Path.GetDirectoryName(part))
        {
            var attributes = File.GetAttributes(part);
            bool expectedDirectory = part != fullPath || directory;
            if ((attributes & FileAttributes.ReparsePoint) != 0 ||
                attributes.HasFlag(FileAttributes.Directory) != expectedDirectory)
                throw new InvalidDataException("Use regular recovery evidence paths without reparse points.");
        }
        return fullPath;
    }

    internal static string RequiredHash(string? value) => IsHash(value) ? value!.ToUpperInvariant()
        : throw new ArgumentException("A reviewed SHA-256 is required for each recovery evidence file.");

    private static bool IsHash(string? value) => value?.Length == 64 && value.All(char.IsAsciiHexDigit);

    private static bool IsEndpoint(Guid uuid, uint port, string? database) =>
        uuid != Guid.Empty && port is >= 1 and <= 65535 && database is { Length: >= 1 and <= 64 } &&
        database.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');

    private static bool IsDisposableSchema(string database) =>
        database.StartsWith("s9a1_test_", StringComparison.Ordinal) && database.Length == 42 &&
        database.AsSpan(10).IndexOfAnyExcept("0123456789abcdef") < 0 &&
        Guid.TryParseExact(database.AsSpan(10), "N", out Guid suffix) && suffix != Guid.Empty;

    private static bool IsModules(string? modules) => modules is
        "foundation" or "foundation,counter" or "foundation,counter,adjustment" or "foundation,local-entry" or
        "foundation,counter,local-entry" or "foundation,counter,adjustment,local-entry";
}
