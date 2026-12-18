using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

internal static class LegacyGmReconciliationCommand
{
    private const string StageMode = "--stage-reviewed-legacy-gm";
    private static readonly JsonSerializerOptions ProofJson = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private sealed record Options(string Root, string Frozen, string Proof, string KeyEnvironment,
        string? TemplateHash, string? PvfHash);

    internal static async Task<int> RunAsync(string[] args, TextWriter? output = null)
    {
        output ??= Console.Out;
        bool staging = args.Contains(StageMode, StringComparer.Ordinal);
        var options = ParseArguments(args, staging);
        if (options is null)
            return Report(LegacyGmReconciliationStatus.Unsupported);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        byte[]? key = null;
        try
        {
            string? configuredKey = Environment.GetEnvironmentVariable(options.KeyEnvironment);
            if (!IsDigest(configuredKey))
                return Report(LegacyGmReconciliationStatus.Unsupported);
            key = Convert.FromHexString(configuredKey!);

            byte[]? proofBytes = await ReadBoundedAsync(options.Proof, 4096, token);
            if (proofBytes is null)
                return Report(LegacyGmReconciliationStatus.Unsupported);
            using var document = JsonDocument.Parse(proofBytes);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("FormatVersion", out var version) ||
                version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int format) || format is not (1 or 2))
                return Report(LegacyGmReconciliationStatus.Unsupported);
            LegacyGmFrozenIntentProof? proof = null;
            LegacyGmReviewedProof? reviewed = null;
            if (format == 1)
            {
                if (staging)
                    return Report(LegacyGmReconciliationStatus.Unsupported);
                proof = JsonSerializer.Deserialize<LegacyGmFrozenIntentProof>(proofBytes, ProofJson);
                if (proof?.Binding is null || proof.Kind is not (LegacyGmIntentKind.WebRequest or LegacyGmIntentKind.MailOutbox))
                    return Report(LegacyGmReconciliationStatus.Unsupported);
            }
            else
            {
                reviewed = JsonSerializer.Deserialize<LegacyGmReviewedProof>(proofBytes, LegacyGmReviewedProof.StrictJson);
                if (reviewed is null || !reviewed.HasValidShape())
                    return Report(LegacyGmReconciliationStatus.Unsupported);
            }
            if (!staging && (proof?.Kind ?? reviewed!.Kind) == LegacyGmIntentKind.WebRequest && options.PvfHash is null)
                return Report(LegacyGmReconciliationStatus.Unsupported);

            byte[]? frozen = await ReadBoundedAsync(options.Frozen, 16384, token);
            if (frozen is null)
                return Report(LegacyGmReconciliationStatus.Unsupported);

            using var config = EffectiveConfiguration.Load(options.Root);
            var factory = MySqlRuntimeConfiguration.LoadMaintenanceFactory(config.Settings, out var databaseId);
            if (databaseId is not Guid expected)
                return Report(LegacyGmReconciliationStatus.Unavailable);
            var disposition = staging
                ? await StageAsync(config, factory, expected, reviewed!, frozen, key, token)
                : proof is not null
                ? await LegacyGmReceiptReconciler.ReconcileAsync(factory, expected, proof, frozen, key,
                    options.TemplateHash, options.PvfHash, token)
                : await LegacyGmReceiptReconciler.ReconcileReviewedAsync(factory, expected, reviewed!, frozen, key,
                    options.TemplateHash, options.PvfHash, token);
            return Report(disposition.Status, disposition.ResourceMatch, disposition.QueuePublication);
        }
        catch (JsonException)
        {
            return Report(LegacyGmReconciliationStatus.Unsupported);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or FormatException or NotSupportedException or OperationCanceledException or System.Security.SecurityException)
        {
            // Exception details can contain supplied paths or private configuration values.
            return Report(LegacyGmReconciliationStatus.Unavailable);
        }
        finally
        {
            if (key is not null)
                CryptographicOperations.ZeroMemory(key);
        }

        int Report(LegacyGmReconciliationStatus status, LegacyGmResourceMatch match = LegacyGmResourceMatch.Unverified,
            LegacyGmQueuePublication publication = LegacyGmQueuePublication.None)
        {
            if (staging)
                output.WriteLine(JsonSerializer.Serialize(new
                {
                    status = publication == LegacyGmQueuePublication.Confirmed ? "Queued" : status.ToString(),
                    resourceMatch = match.ToString(), queuePublication = publication.ToString()
                }));
            else
                output.WriteLine(JsonSerializer.Serialize(new { status = status.ToString(), resourceMatch = match.ToString() }));
            if (publication == LegacyGmQueuePublication.Confirmed)
                return 0;
            return status switch
            {
                LegacyGmReconciliationStatus.Ready => 0,
                LegacyGmReconciliationStatus.Absent => 2,
                LegacyGmReconciliationStatus.Mismatch => 3,
                LegacyGmReconciliationStatus.Unsupported => 4,
                _ => 5
            };
        }
    }

    private static async Task<LegacyGmReconciliation> StageAsync(EffectiveConfiguration config, MySqlConnectionFactory factory,
        Guid databaseId, LegacyGmReviewedProof proof, byte[] frozen, byte[] key, CancellationToken token)
    {
        var outbox = new LocalGmMailOutbox(config.Root, databaseId);
        FileStream? pvfLease = null;
        try
        {
            return await LegacyGmReceiptReconciler.StageReviewedAsync(factory, databaseId, proof, frozen, key,
                new LegacyGmQueueStage(ReadResourcesAsync, Publish), token);
        }
        finally { pvfLease?.Dispose(); }

        async Task<LegacyGmStageResources> ReadResourcesAsync(LocalGmMailGrantCommand intent, CancellationToken ct)
        {
            string? pvfSha = null;
            try
            {
                string pvf = config.PvfPath;
                pvfLease = File.OpenRead(pvf);
                pvfSha = Convert.ToHexString(await SHA256.HashDataAsync(pvfLease, ct));
                using var provider = new PvfResourceProvider(pvf, config.ClientProfilePath, sourceSha256: pvfSha, stableSource: true);
                var items = new LocalPvfItemTemplates(provider);
                items.PrepareGm(intent.TemplateId);
                var template = items.GetGm(intent.TemplateId);
                var accounts = config.Settings.GetSection("Gameplay:GmAccounts").Get<string[]>() ?? [];
                bool eligible = config.Settings.GetValue<bool>("Gameplay:LocalAccountEnabled") &&
                    accounts.All(account => account == LocalAccountSnapshot.LocalAccount) &&
                    new LocalGmPolicy(accounts).CanUse(intent.Account) && template is not null &&
                    template.TemplateId == intent.TemplateId && LocalItemRules.ValidTemplate(template) &&
                    intent.Count <= template.StackLimit && (template.Kind == LocalItemKind.Stackable || intent.Count == 1);
                return new(template?.ResourceHash, pvfSha, eligible);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
                ArgumentException or UnauthorizedAccessException)
            {
                ct.ThrowIfCancellationRequested();
                return new(null, pvfSha, false);
            }
        }

        Task<LocalGmMailOutbox.Entry> Publish(LocalGmMailGrantCommand intent, string hash, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(outbox.EnqueueReviewed(intent, hash));
        }
    }

    private static Options? ParseArguments(string[] args, bool staging)
    {
        if (staging ? args.Length != 9 : args.Length is not (11 or 13))
            return null;
        string mode = staging ? StageMode : "--reconcile-legacy-gm";
        bool seenMode = false;
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i++)
        {
            string name = args[i];
            if (name == mode && !seenMode)
            {
                seenMode = true;
                continue;
            }
            if (name is not ("--root" or "--frozen" or "--proof" or "--key-env" or "--template-sha256" or "--pvf-sha256") ||
                ++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal) ||
                !options.TryAdd(name, args[i]))
                return null;
        }

        options.TryGetValue("--pvf-sha256", out string? pvf);
        if (!seenMode || !options.TryGetValue("--root", out string? root) || !options.TryGetValue("--frozen", out string? frozen) ||
            !options.TryGetValue("--proof", out string? proof) || !options.TryGetValue("--key-env", out string? variable) ||
            variable.Length > 128 || !variable.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            return null;
        if (staging)
            return Path.IsPathFullyQualified(root) && Path.IsPathFullyQualified(frozen) && Path.IsPathFullyQualified(proof)
                ? new(root, frozen, proof, variable, null, null) : null;
        if (!options.TryGetValue("--template-sha256", out string? template) || !IsDigest(template) ||
            (pvf is not null && !IsDigest(pvf)))
            return null;
        return new(root, frozen, proof, variable, template.ToUpperInvariant(), pvf);
    }

    private static bool IsDigest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static async Task<byte[]?> ReadBoundedAsync(string path, int limit, CancellationToken token)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        long size = file.Length;
        if (size is <= 0 || size > limit)
            return null;
        byte[] content = new byte[(int)size];
        await file.ReadExactlyAsync(content, token);
        return file.Length == size ? content : null;
    }
}
