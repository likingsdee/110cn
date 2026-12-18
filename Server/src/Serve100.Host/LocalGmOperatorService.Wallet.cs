using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    // Serializes journal identity, owner submission, readback and terminal publication per account.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> accountWalletGates = new(StringComparer.Ordinal);
    private readonly LocalGmWalletOutbox walletOutbox = new(root, databaseId);
    private Guid? walletPumpAfter;

    public Task<LocalGmOperatorReply> GrantWalletAsync(LocalGmWalletGrantCommand intent, CancellationToken token)
        => GrantWalletCoreAsync(intent, token, preverifiedTargets: null, preverifiedError: null);

    public async Task<LocalGmWalletBatchReply> GrantWalletBatchAsync(LocalGmWalletBatchCommand batch, CancellationToken token)
    {
        if (batch.WalletItems is null || batch.WalletItems.Length is 0 or > 100)
            throw new InvalidDataException("Wallet batch must contain between 1 and 100 intents");

        HashSet<(string Account, ushort CharacterId)>? preverifiedTargets = null;
        (string Status, string Reason)? preverifiedError = null;
        if (policy.OperatorAllAccounts)
            (preverifiedTargets, preverifiedError) = await LoadVerifiedWalletTargetsAsync(token);

        var replies = new LocalGmOperatorReply[batch.WalletItems.Length];
        var groups = batch.WalletItems
            .Select((intent, index) => (Intent: intent, Index: index))
            .GroupBy(row => row.Intent?.Account ?? string.Empty, StringComparer.Ordinal)
            .ToArray();
        using var concurrency = new SemaphoreSlim(8, 8);
        var tasks = groups.Select(async group =>
        {
            await concurrency.WaitAsync(token);
            try
            {
                foreach (var item in group)
                {
                    token.ThrowIfCancellationRequested();
                    if (item.Intent is null)
                    {
                        replies[item.Index] = new("Rejected", Guid.Empty, "Wallet intent is absent");
                        continue;
                    }
                    try { replies[item.Index] = await GrantWalletCoreAsync(item.Intent, token, preverifiedTargets, preverifiedError); }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        string status = error is JsonException or InvalidDataException ? "Rejected" : "Unconfirmed";
                        string reason = error.Message.Length <= 512 ? error.Message : error.Message[..512];
                        replies[item.Index] = new(status, item.Intent.OperationId, reason);
                    }
                }
            }
            finally { concurrency.Release(); }
        });
        await Task.WhenAll(tasks);
        return new(replies);
    }

    public static async Task<LocalGmWalletBatchReply> CallWalletBatchAsync(string root, LocalGmWalletBatchCommand batch,
        CancellationToken token, Guid databaseId = default)
    {
        using var pipe = new NamedPipeClientStream(".", PipeName(root, databaseId), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await pipe.ConnectAsync(2000, token); }
        catch (Exception error) when (error is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return new(batch.WalletItems.Select(intent => new LocalGmOperatorReply("NotConnected", intent.OperationId, "未连接到服务端；请求尚未发送。")).ToArray());
        }
        await WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(batch, Json), token);
        return JsonSerializer.Deserialize<LocalGmWalletBatchReply>(await ReadFrameAsync(pipe, token), Json)
            ?? throw new InvalidDataException("Wallet batch response is absent");
    }

    private async Task<LocalGmOperatorReply> GrantWalletCoreAsync(LocalGmWalletGrantCommand intent, CancellationToken token,
        HashSet<(string Account, ushort CharacterId)>? preverifiedTargets, (string Status, string Reason)? preverifiedError)
    {
        string accountKey = intent.Account ?? string.Empty;
        var gate = accountWalletGates.GetOrAdd(accountKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(token);
        bool submitted = false;
        try
        {
            if (!policy.CanOperate(accountKey))
            {
                var denied = new LocalGmOperatorReply("Forbidden", intent.OperationId, "Account is not authorized for operator wallet grants");
                if (walletOutbox.Read(intent.OperationId) is { State: "Queued" } blocked && blocked.Intent == intent)
                    walletOutbox.Complete(intent, "Rejected", JsonSerializer.Serialize(denied));
                return denied;
            }
            LocalGmWalletOutbox.Validate(intent);
            var saved = walletOutbox.Read(intent.OperationId);
            if (saved is not null && saved.Intent != intent)
                return new("Rejected", intent.OperationId, "Wallet operation conflicts with its saved intent");
            if (saved is { State: not "Queued" }) return WalletReply(saved);
            // Keep the established local CLI semantics unless durable operator delivery is explicitly enabled.
            if (!policy.OperatorAllAccounts && saved is null)
            {
                var legacyOwners = WalletOwners(intent);
                if (legacyOwners.Length != 1)
                    return new("Rejected", intent.OperationId, "Exactly one selected online owner is required for the target");
                submitted = true;
                return await ExecuteWalletAsync(legacyOwners[0], intent, token);
            }
            if (saved is null)
            {
                LocalGmOperatorReply? verified;
                if (preverifiedError is { } batchError)
                    verified = new(batchError.Status, intent.OperationId, batchError.Reason);
                else if (preverifiedTargets is not null)
                    verified = preverifiedTargets.Contains((accountKey, intent.Character))
                        ? null
                        : new("Rejected", intent.OperationId, "Character does not belong to the requested account in this database");
                else
                    verified = await VerifyWalletTargetAsync(intent, token);
                if (verified is not null) return verified;
                // Publish durable intent before any owner mutation, including immediate online delivery.
                saved = walletOutbox.Enqueue(intent);
            }
            var owners = WalletOwners(intent);
            if (owners.Length == 0 || owners.Length == 1 && owners[0].Snapshot.Get<LocalAccountSnapshot>()!.Phase != LocalEntryPhase.TownReady)
            {
                if (!policy.OperatorAllAccounts || offlineStore is null) return WalletReply(saved);
                submitted = true;
                var offline = OfflineReply(await offlineStore.GrantWalletAsync(intent, token), accountKey,
                    intent.Character, intent.OperationId, wallet: intent);
                if (offline is null) return WalletReply(saved);
                if (offline.ReadBack && offline.Status is ("Granted" or "Replay") && offline.WalletGrant is not null)
                    walletOutbox.Complete(intent, "Delivered", JsonSerializer.Serialize(offline));
                else if (IsPermanentOperatorRejection(offline))
                    walletOutbox.Complete(intent, "Rejected", JsonSerializer.Serialize(offline));
                return offline;
            }
            submitted = owners.Length == 1;
            var reply = submitted ? await ExecuteWalletAsync(owners[0], intent, token)
                : new LocalGmOperatorReply("Rejected", intent.OperationId, "Selected operator owner is ambiguous");
            if (reply.ReadBack && reply.Status is ("Granted" or "Replay") && reply.WalletGrant is not null)
                walletOutbox.Complete(intent, "Delivered", JsonSerializer.Serialize(reply));
            else if (IsPermanentOperatorRejection(reply))
                walletOutbox.Complete(intent, "Rejected", JsonSerializer.Serialize(reply));
            else if (reply.Status == "Unconfirmed") return reply;
            else return WalletReply(saved);
            return reply;
        }
        catch (Exception error) when (error is InvalidDataException or JsonException)
        { return new(submitted ? "Unconfirmed" : "Rejected", intent.OperationId, error.Message); }
        finally { gate.Release(); }
    }
    private GameSession[] WalletOwners(LocalGmWalletGrantCommand intent) => _sessions.Values.Where(session => session.Snapshot.Active
        && session.Snapshot.Get<LocalAccountSnapshot>() is { } account && LocalEntryRules.Owns(account, session.Id)
        && account.Account == intent.Account && account.Selected?.Id == intent.Character).ToArray();

    private async Task<(HashSet<(string Account, ushort CharacterId)>? Targets, (string Status, string Reason)? Error)>
        LoadVerifiedWalletTargetsAsync(CancellationToken token)
    {
        using var effective = EffectiveConfiguration.Load(root);
        var storage = MySqlRuntimeConfiguration.Load(effective.Settings);
        if (storage.DatabaseId != databaseId || databaseId == Guid.Empty)
            return (null, ("Rejected", "Wallet target database identity differs"));
        var directory = await new MySqlCharacterDirectory(storage.Factory, storage.DatabaseId).ReadAsync(token);
        if (directory.Status != CharacterDirectoryStatus.Ready)
            return (null, ("Unconfirmed", "Character directory is unavailable; wallet intent was not saved"));
        var set = new HashSet<(string Account, ushort CharacterId)>(directory.Characters.Length);
        foreach (var role in directory.Characters)
            set.Add((role.Account, role.CharacterId));
        return (set, null);
    }

    private async Task<LocalGmOperatorReply?> VerifyWalletTargetAsync(LocalGmWalletGrantCommand intent, CancellationToken token)
    {
        using var effective = EffectiveConfiguration.Load(root);
        var storage = MySqlRuntimeConfiguration.Load(effective.Settings);
        if (storage.DatabaseId != databaseId || databaseId == Guid.Empty)
            return new("Rejected", intent.OperationId, "Wallet target database identity differs");
        var directory = await new MySqlCharacterDirectory(storage.Factory, storage.DatabaseId).ReadAsync(token, intent.Character);
        if (directory.Status != CharacterDirectoryStatus.Ready)
            return new("Unconfirmed", intent.OperationId, "Character directory is unavailable; wallet intent was not saved");
        if (!directory.Characters.Any(role => role.Account == intent.Account && role.CharacterId == intent.Character))
            return new("Rejected", intent.OperationId, "Character does not belong to the requested account in this database");
        return null;
    }
    private static LocalGmOperatorReply WalletReply(LocalGmWalletOutbox.Entry entry)
    {
        if (entry.State == "Queued") return new("Queued", entry.Intent.OperationId,
            "Wallet intent is durably queued; awaiting safe delivery or receipt verification", ReadBack: true);
        var reply = JsonSerializer.Deserialize<LocalGmOperatorReply>(entry.Result!)
            ?? throw new InvalidDataException("Wallet terminal result is absent");
        if (reply.OperationId != entry.Intent.OperationId || entry.State == "Delivered"
            && (!reply.ReadBack || reply.Status is not ("Granted" or "Replay") || reply.WalletGrant is null))
            throw new InvalidDataException("Wallet terminal confirmation is invalid");
        return entry.State == "Delivered" ? reply with { Status = "Replay" } : reply;
    }
    private async Task<LocalGmOperatorReply> ExecuteWalletAsync(GameSession session, LocalGmWalletGrantCommand intent, CancellationToken token)
    {
        var first = (await session.SubmitAsync(intent, token)).Outcome as LocalGmOutcome
            ?? throw new InvalidDataException("Unexpected wallet owner result");
        if (first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay)) return new(first.Status, intent.OperationId, first.Reason);
        var read = (await session.SubmitAsync(intent, token)).Outcome as LocalGmOutcome
            ?? throw new InvalidDataException("Unexpected wallet readback result");
        if (read.Result != LocalGmStatus.Replay || read.Assets is not { } assets)
            return new("Unconfirmed", intent.OperationId, "Wallet owner reported a completed grant but cold readback was not confirmed");
        if (!assets.Receipts.TryGetValue($"gm-wallet:{intent.OperationId:N}", out var receipt))
            throw new InvalidDataException("Committed wallet receipt is absent");
        var result = JsonSerializer.Deserialize<LocalGmWalletAuditResult>(receipt.Result)
            ?? throw new InvalidDataException("Committed wallet result is absent");
        log.LogInformation("OperatorWalletResult {OperationId} {Account} {Character} {CeraAmount} {GoldAmount} {Status} {Cera} {Gold}",
            intent.OperationId, intent.Account, intent.Character, intent.CeraAmount, intent.GoldAmount, first.Status, assets.Cera, assets.Gold);
        return new(first.Status, intent.OperationId, CurrentCera: assets.Cera, CharacterRevision: assets.Revision,
            AccountRevision: assets.AccountRevision, ReadBack: true, CurrentGold: assets.Gold, WalletGrant: result);
    }
    private async Task PumpWalletAsync(CancellationToken token)
    {
        var targets = _sessions.Values.Where(s => s.Snapshot.Active).Select(s => (Session: s, Account: s.Snapshot.Get<LocalAccountSnapshot>()))
            .Where(row => row.Account is { Phase: LocalEntryPhase.TownReady, Selected.Gameplay.Initialized: true }
                && LocalEntryRules.Owns(row.Account, row.Session.Id))
            .Select(row => (row.Account!.Account, row.Account.Selected!.Id)).ToHashSet();
        var pending = walletOutbox.Pending().Where(e => policy.OperatorAllAccounts && offlineStore is not null
            || targets.Contains((e.Intent.Account, e.Intent.Character)));
        foreach (var entry in PendingWindow(pending, e => e.Intent.OperationId, walletPumpAfter))
        {
            token.ThrowIfCancellationRequested();
            walletPumpAfter = entry.Intent.OperationId;
            await GrantWalletAsync(entry.Intent, token);
        }
    }
}
