using System.Collections.Immutable;
using System.Data;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : IClient110MonsterCollectionStore, IClient110ItemDictionaryBookmarkStore, IClient110BakalRewardStore
{
    private Client110MonsterCollectionCatalog? _client110MonsterCollection;
    private Func<uint, LocalItemTemplate?>? _client110MonsterCollectionItems;

    internal void InitializeClient110MonsterCollection(
        Client110MonsterCollectionCatalog catalog,
        Func<uint, LocalItemTemplate?>? items = null)
    {
        _client110MonsterCollection = catalog;
        _client110MonsterCollectionItems = items;
    }

    private static string MonsterCollectionKey(string account) => "client110-monster-collection:v1:account:" + account;
    private static string ItemDictionaryBookmarkKey(string account) => "client110-item-dict-bookmark:v1:account:" + account;

    public async Task<Client110MonsterCollectionState> ReadMonsterCollectionAsync(
        LocalAccountSnapshot expected, CancellationToken token)
    {
        try
        {
            await using var db = await _factory.OpenAsync(token);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            var current = await ReadLocalSnapshot(db, tx, token, expected.Account, validateGlobalAssets: false);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch || current.Selected?.Id != expected.Selected?.Id)
                throw new LocalEntryLeaseException();
            var state = await ReadReturnValueAsync<Client110MonsterCollectionState>(db, tx, MonsterCollectionKey(expected.Account), token)
                ?? Client110MonsterCollectionState.Empty;
            await tx.CommitAsync(token);
            return state;
        }
        catch (MySqlException error) { throw new LocalEntryPersistenceException("Client110MonsterCollectionRead", error); }
    }

    // Commit the collection and character flip receipt together, including the full-bag overflow mail path.
    public async ValueTask<(IPreparedLocalAssetsWrite Write, Client110MonsterCollectionOutcome Pieces)> PrepareBakalRewardAsync(
        LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter character, LocalAssetsSnapshot next,
        ImmutableArray<int> pieces, LocalContractGrantProof? contract, LocalChannelTownScene? scene, CancellationToken token)
    {
        var catalog = _client110MonsterCollection ?? throw new InvalidDataException("Monster collection catalog unavailable");
        MySqlWriteTransaction? write = null;
        try
        {
            write = await BeginLocalAccountWriteAsync(token, expected.Account);
            await LockAssetCharactersAsync(write, character.Id, null, token);
            var key = MonsterCollectionKey(expected.Account);
            var previous = await ReadReturnValueAsync<Client110MonsterCollectionState>(write.Connection, write.Transaction, key, token)
                ?? Client110MonsterCollectionState.Empty;
            var result = Client110MonsterCollectionRules.ApplyBakalReward(catalog, previous, pieces);
            if (!ReferenceEquals(previous, result.State))
                await SaveReturnValueAsync(write, key, result.State, token);
            var assets = await PrepareGameplayChangeCore(expected, before, character, next, null, token,
                sharedWrite: write, contractGrant: contract, townScene: scene);
            return (assets, result);
        }
        catch (Exception error)
        {
            DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("BakalMonsterCollection", error);
            throw;
        }
    }

    public ValueTask<IPreparedCommandEffect> PrepareMonsterCollectionConvertAsync(
        LocalAccountSnapshot expected,
        Client110MonsterCollectionConvertCommand request,
        CancellationToken token)
        => PrepareMonsterStateMutationAsync(expected, requireTownReady: true, token, (catalog, previous, _, _, _) =>
        {
            var (next, resultFlag, returned, deltas) = Client110MonsterCollectionRules.ApplyConversion(
                catalog, previous, request.Mode, request.CollectionNo, request.PieceNo, request.Count);
            return (next, new Client110MonsterCollectionOutcome(
                0, next, UpdatedCollectionNo: request.CollectionNo,
                ConversionResultFlag: resultFlag, ReturnedPieceCount: returned, PieceDeltas: deltas), null);
        });

    public ValueTask<IPreparedCommandEffect> PrepareMonsterCollectionUpgradeAsync(
        LocalAccountSnapshot expected,
        Client110MonsterCollectionUpgradeCommand request,
        CancellationToken token)
        => PrepareMonsterStateMutationAsync(expected, requireTownReady: true, token, (catalog, previous, _, _, _) =>
        {
            var next = Client110MonsterCollectionRules.ApplyUpgrade(catalog, previous, request.CollectionNo);
            return (next, new Client110MonsterCollectionOutcome(0, next, UpdatedCollectionNo: request.CollectionNo), null);
        });

    public ValueTask<IPreparedCommandEffect> PrepareMonsterPieceGrantAsync(
        LocalAccountSnapshot expected,
        Client110MonsterPieceGrantCommand request,
        CancellationToken token)
        => PrepareMonsterStateMutationAsync(expected, requireTownReady: false, token, (catalog, previous, _, _, _) =>
        {
            var (next, added, overflow, colNo) = Client110MonsterCollectionRules.ApplyGrantPiece(
                catalog, previous, request.PieceNo, request.Count);
            ImmutableArray<Client110MonsterPieceDelta> deltas = added > 0
                ? [new(colNo, request.PieceNo, added, request.SourceType)]
                : ImmutableArray<Client110MonsterPieceDelta>.Empty;
            return (next, new Client110MonsterCollectionOutcome(
                0, next,
                UpdatedCollectionNo: added > 0 ? colNo : 0,
                PieceDeltas: deltas,
                FailedPieceNo: overflow > 0 ? request.PieceNo : 0,
                FailedPieceCount: overflow), null);
        });

    public async ValueTask<IPreparedCommandEffect> PrepareMonsterCollectionGroupRewardAsync(
        LocalAccountSnapshot expected,
        Client110MonsterCollectionGroupRewardCommand request,
        CancellationToken token)
    {
        var catalog = _client110MonsterCollection ?? throw new LocalMonsterCollectionRefusal(3, "Monster collection catalog unavailable");
        MySqlWriteTransaction? write = null;
        IPreparedLocalAssetsWrite? assetsWrite = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, expected.Account, token);
            await LockAssetCharactersAsync(write, expected.Selected?.Id ?? throw new LocalEntryLeaseException(), null, token);
            var current = await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account, validateGlobalAssets: false);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch
                || current.Phase != LocalEntryPhase.TownReady || current.Selected?.Id != expected.Selected?.Id)
                throw new LocalEntryLeaseException();

            var previous = await ReadReturnValueAsync<Client110MonsterCollectionState>(write.Connection, write.Transaction, MonsterCollectionKey(current.Account), token)
                ?? Client110MonsterCollectionState.Empty;
            var (nextState, step) = Client110MonsterCollectionRules.ApplyGroupReward(catalog, previous, request.GroupNo, request.RewardStep);

            var before = await ReadAssets(write.Connection, write.Transaction, current, token);
            var now = _clock.GetUtcNow();
            bool sentByMail = false;
            var targetCharacter = current.Selected!;

            if (_client110MonsterCollectionItems?.Invoke(step.ItemId) is { } template)
            {
                var grant = LocalGiftBoxRules.Grant(template, step.Count, now);
                try
                {
                    var proposed = LocalAssetMutations.PlanChange(current, before, [], [grant], new());
                    assetsWrite = await PrepareGameplayChangeCore(current, before, targetCharacter, proposed, null, token, sharedWrite: write);
                }
                catch (InvalidDataException)
                {
                    // Bag full fallback: deliver atomically via system mail
                    string mailKey = $"monster-collection-reward:{current.Account}:{request.GroupNo}:{step.Step}";
                    var draft = new LocalSystemMailDraft("怪物图鉴", "怪物图鉴区域奖励", "背包已满，怪物图鉴奖励已通过邮件发放。", 0, [new(template, step.Count, new(0, 0))]);
                    var delivery = LocalMailboxRules.Deliver(targetCharacter.Id, targetCharacter.Gameplay.Mailbox, mailKey, draft, checked((uint)now.ToUnixTimeSeconds()));
                    var updatedChar = targetCharacter with { Gameplay = targetCharacter.Gameplay with { Mailbox = delivery.Next } };
                    assetsWrite = await PrepareGameplayChangeCore(current, before, updatedChar, before, null, token, sharedWrite: write);
                    sentByMail = true;
                }
            }

            await SaveReturnValueAsync(write, MonsterCollectionKey(current.Account), nextState, token);
            return new PreparedMonsterCollectionWrite(
                write,
                assetsWrite,
                new Client110MonsterCollectionOutcome(
                    0,
                    nextState,
                    UpdatedGroupNo: request.GroupNo,
                    Account: assetsWrite?.ProposedAccount ?? current,
                    BeforeAssets: before,
                    Assets: assetsWrite?.ProposedAssets ?? before,
                    SentByMail: sentByMail));
        }
        catch (Exception error)
        {
            if (assetsWrite is not null) assetsWrite.Dispose();
            else DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("Client110MonsterCollectionGroupReward", error);
            throw;
        }
    }

    public async ValueTask<IPreparedCommandEffect> PrepareMonsterPieceUseItemAsync(
        LocalAccountSnapshot expected,
        Client110MonsterPieceUseItemCommand request,
        CancellationToken token)
    {
        var catalog = _client110MonsterCollection ?? throw new LocalMonsterCollectionRefusal(3, "Monster collection catalog unavailable");
        MySqlWriteTransaction? write = null;
        IPreparedLocalAssetsWrite? assetsWrite = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, expected.Account, token);
            await LockAssetCharactersAsync(write, expected.Selected?.Id ?? throw new LocalEntryLeaseException(), null, token);
            var current = await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account, validateGlobalAssets: false);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch
                || current.Phase != LocalEntryPhase.TownReady || current.Selected?.Id != expected.Selected?.Id)
                throw new LocalEntryLeaseException();

            var before = await ReadAssets(write.Connection, write.Transaction, current, token);
            var item = before.Items.FirstOrDefault(row => row.Location == 0 && row.Slot == request.Slot && row.Count > 0)
                ?? throw new LocalMonsterCollectionRefusal(0x72, $"Monster piece item not found in slot {request.Slot}");
            if (!catalog.StackableToPieceNo.TryGetValue(item.Template.TemplateId, out int pieceNo))
                throw new LocalMonsterCollectionRefusal(3, $"Item {item.Template.TemplateId} is not a monster collection piece");

            var previous = await ReadReturnValueAsync<Client110MonsterCollectionState>(write.Connection, write.Transaction, MonsterCollectionKey(current.Account), token)
                ?? Client110MonsterCollectionState.Empty;
            var (nextState, added, overflow, colNo) = Client110MonsterCollectionRules.ApplyGrantPiece(catalog, previous, pieceNo, 1);
            if (added <= 0)
                throw new LocalMonsterCollectionRefusal(3, $"Monster piece {pieceNo} reached capacity");

            var consume = ImmutableArray.Create(new LocalAssetDebit(item.InstanceId, 1, item));
            var proposed = LocalAssetMutations.PlanChange(current, before, consume, [], new());
            assetsWrite = await PrepareGameplayChangeCore(current, before, current.Selected!, proposed, null, token, sharedWrite: write);

            await SaveReturnValueAsync(write, MonsterCollectionKey(current.Account), nextState, token);
            return new PreparedMonsterCollectionWrite(
                write,
                assetsWrite,
                new Client110MonsterCollectionOutcome(
                    0,
                    nextState,
                    UpdatedCollectionNo: colNo,
                    PieceDeltas: [new(colNo, pieceNo, added, 3)],
                    FailedPieceNo: overflow > 0 ? pieceNo : 0,
                    FailedPieceCount: overflow,
                    Account: assetsWrite.ProposedAccount,
                    BeforeAssets: before,
                    Assets: assetsWrite.ProposedAssets));
        }
        catch (Exception error)
        {
            if (assetsWrite is not null) assetsWrite.Dispose();
            else DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("Client110MonsterPieceUseItem", error);
            throw;
        }
    }

    private async ValueTask<IPreparedCommandEffect> PrepareMonsterStateMutationAsync(
        LocalAccountSnapshot expected,
        bool requireTownReady,
        CancellationToken token,
        Func<Client110MonsterCollectionCatalog, Client110MonsterCollectionState, LocalAccountSnapshot, MySqlWriteTransaction, DateTimeOffset, (Client110MonsterCollectionState Next, Client110MonsterCollectionOutcome Outcome, IPreparedLocalAssetsWrite? AssetsWrite)> mutator)
    {
        var catalog = _client110MonsterCollection ?? throw new LocalMonsterCollectionRefusal(3, "Monster collection catalog unavailable");
        MySqlWriteTransaction? write = null;
        IPreparedLocalAssetsWrite? assetsWrite = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, expected.Account, token);
            var current = await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account, validateGlobalAssets: false);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch
                || current.Selected?.Id != expected.Selected?.Id
                || (requireTownReady && current.Phase != LocalEntryPhase.TownReady))
                throw new LocalEntryLeaseException();

            var previous = await ReadReturnValueAsync<Client110MonsterCollectionState>(write.Connection, write.Transaction, MonsterCollectionKey(current.Account), token)
                ?? Client110MonsterCollectionState.Empty;
            var (nextState, outcome, maybeAssets) = mutator(catalog, previous, current, write, _clock.GetUtcNow());
            assetsWrite = maybeAssets;
            if (!ReferenceEquals(nextState, previous))
                await SaveReturnValueAsync(write, MonsterCollectionKey(current.Account), nextState, token);
            return new PreparedMonsterCollectionWrite(write, assetsWrite, outcome);
        }
        catch (Exception error)
        {
            if (assetsWrite is not null) assetsWrite.Dispose();
            else DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("Client110MonsterCollectionWrite", error);
            throw;
        }
    }

    public async Task<Client110ItemDictionaryBookmarkState> ReadItemDictionaryBookmarksAsync(
        LocalAccountSnapshot expected, CancellationToken token)
    {
        try
        {
            await using var db = await _factory.OpenAsync(token);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            var current = await ReadLocalSnapshot(db, tx, token, expected.Account, validateGlobalAssets: false);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch || current.Selected?.Id != expected.Selected?.Id)
                throw new LocalEntryLeaseException();
            var state = await ReadReturnValueAsync<Client110ItemDictionaryBookmarkState>(db, tx, ItemDictionaryBookmarkKey(expected.Account), token)
                ?? Client110ItemDictionaryBookmarkState.Empty;
            await tx.CommitAsync(token);
            return state;
        }
        catch (MySqlException error) { throw new LocalEntryPersistenceException("Client110ItemDictionaryBookmarkRead", error); }
    }

    public async Task<Client110ItemDictionaryBookmarkState> UpdateItemDictionaryBookmarksAsync(
        LocalAccountSnapshot expected, byte operation, short category, uint itemId, CancellationToken token)
    {
        MySqlWriteTransaction? write = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, expected.Account, token);
            var current = await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account, validateGlobalAssets: false);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch || current.Selected?.Id != expected.Selected?.Id)
                throw new LocalEntryLeaseException();
            var previous = await ReadReturnValueAsync<Client110ItemDictionaryBookmarkState>(write.Connection, write.Transaction, ItemDictionaryBookmarkKey(current.Account), token)
                ?? Client110ItemDictionaryBookmarkState.Empty;
            var next = previous.Apply(operation, category, itemId);
            if (!ReferenceEquals(next, previous))
                await SaveReturnValueAsync(write, ItemDictionaryBookmarkKey(current.Account), next, token);
            write.Commit();
            return next;
        }
        catch (MySqlException error)
        {
            DisposeFailedLocalWrite(write, error);
            throw new LocalEntryPersistenceException("Client110ItemDictionaryBookmarkWrite", error);
        }
        catch (Exception error)
        {
            DisposeFailedLocalWrite(write, error);
            throw;
        }
    }

    private sealed class PreparedMonsterCollectionWrite(
        MySqlWriteTransaction write,
        IPreparedLocalAssetsWrite? assets,
        Client110MonsterCollectionOutcome outcome) : IPreparedCommandEffect
    {
        public CommandEffect Success { get; } = new("Client110MonsterCollection", outcome);

        public CommandEffect? Commit()
        {
            try
            {
                if (assets is not null) assets.Commit();
                else write.Commit();
                return null;
            }
            catch (MySqlException error) { throw new LocalEntryPersistenceException("Client110MonsterCollectionCommit", error); }
        }

        public void Dispose()
        {
            if (assets is not null) assets.Dispose();
            else write.Dispose();
        }
    }
}
