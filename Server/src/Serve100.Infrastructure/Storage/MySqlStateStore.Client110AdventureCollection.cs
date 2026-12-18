using System.Collections.Immutable;
using System.Data;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : IClient110AdventureCollectionStore
{
    private Client110AdventureCollectionCatalog? _client110AdventureCollection;
    private Func<uint, LocalItemTemplate?>? _client110AdventureCollectionItems;

    internal void InitializeClient110AdventureCollection(
        Client110AdventureCollectionCatalog catalog,
        Func<uint, LocalItemTemplate?>? items = null)
    {
        _client110AdventureCollection = catalog;
        _client110AdventureCollectionItems = items;
    }

    private static string AdventureCollectionKey(string account) => "client110-adv-collection:v1:account:" + account;

    public async Task<Client110AdventureCollectionState> ReadAdventureCollectionAsync(
        LocalAccountSnapshot expected, CancellationToken token)
    {
        try
        {
            await using var db = await _factory.OpenAsync(token);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            var current = await ReadLocalSnapshot(db, tx, token, expected.Account, validateGlobalAssets: false);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch || current.Selected?.Id != expected.Selected?.Id)
                throw new LocalEntryLeaseException();
            var state = await ReadReturnValueAsync<Client110AdventureCollectionState>(db, tx, AdventureCollectionKey(expected.Account), token)
                ?? Client110AdventureCollectionState.Empty;
            await tx.CommitAsync(token);
            return state;
        }
        catch (MySqlException error) { throw new LocalEntryPersistenceException("Client110AdventureCollectionRead", error); }
    }

    public async ValueTask<IPreparedCommandEffect> PrepareAdventureCollectionRegisterAsync(
        LocalAccountSnapshot expected,
        Client110AdventureCollectionRegisterCommand request,
        CancellationToken token)
    {
        var catalog = _client110AdventureCollection ?? throw new LocalAdventureCollectionRefusal(3, "Adventure collection catalog unavailable");
        var section = catalog.Section(request.CollectionType) ?? throw new LocalAdventureCollectionRefusal(3, "Unsupported adventure collection type");
        if (request.Slot < 0 || request.Slot > ushort.MaxValue)
            throw new LocalAdventureCollectionRefusal(3, "Invalid inventory slot");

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
            byte location = request.InventoryLocation switch
            {
                0 => 0,
                12 => 12,
                _ => throw new LocalAdventureCollectionRefusal(3, $"Unsupported collection inventory location {request.InventoryLocation}")
            };

            ushort slot = checked((ushort)request.Slot);
            var item = before.Items.FirstOrDefault(row => row.Location == location && row.Slot == slot && row.Count > 0);
            if (item is null)
                throw new LocalAdventureCollectionRefusal(0x72, "Target item not found in slot");

            uint canonicalId = section.CanonicalItemId(item.Template.TemplateId);
            if (!section.Accepts(canonicalId))
                throw new LocalAdventureCollectionRefusal(3, $"Item {item.Template.TemplateId} is not part of collection type {request.CollectionType}");

            var previous = await ReadReturnValueAsync<Client110AdventureCollectionState>(write.Connection, write.Transaction, AdventureCollectionKey(current.Account), token)
                ?? Client110AdventureCollectionState.Empty;
            var (existingItems, existingGroups) = previous.ForType(request.CollectionType);
            if (existingItems.Contains(canonicalId))
                throw new LocalAdventureCollectionRefusal(0xd6, $"Item {canonicalId} is already registered");

            var nextItems = existingItems.Add(canonicalId);
            var nextGroups = existingGroups;
            var newRewards = new List<Client110AdventureCollectionReward>();

            if (section.ItemToGroups.TryGetValue(canonicalId, out var affectedGroups))
            {
                foreach (uint groupId in affectedGroups)
                {
                    if (nextGroups.Contains(groupId) || !section.Groups.TryGetValue(groupId, out var group))
                        continue;
                    int matched = group.NeedItemIds.Count(id => nextItems.Contains(id));
                    if (matched >= group.NeedCount)
                    {
                        nextGroups = nextGroups.Add(groupId);
                        newRewards.AddRange(group.ItemRewards);
                    }
                }
            }

            var nextState = previous.WithType(request.CollectionType, nextItems, nextGroups);

            var now = _clock.GetUtcNow();
            var consume = catalog.DeleteMaterialItem
                ? ImmutableArray.Create(new LocalAssetDebit(item.InstanceId, 1, item))
                : ImmutableArray<LocalAssetDebit>.Empty;
            var grants = ImmutableArray.CreateBuilder<LocalAssetGrant>();
            var rewardTemplates = new List<(LocalItemTemplate Template, uint Count)>();
            foreach (var reward in newRewards)
            {
                if (_client110AdventureCollectionItems?.Invoke(reward.ItemId) is { } template)
                {
                    grants.Add(LocalGiftBoxRules.Grant(template, reward.Count, now));
                    rewardTemplates.Add((template, reward.Count));
                }
            }

            bool touchedOrdinaryBag = false;
            bool touchedAccountCargo = false;
            bool sentRewardsByMail = false;
            if (!consume.IsEmpty || grants.Count > 0)
            {
                try
                {
                    var proposed = LocalAssetMutations.PlanChange(current, before, consume, grants.ToImmutable(), new());
                    assetsWrite = await PrepareGameplayChangeCore(current, before, current.Selected!, proposed, null, token, sharedWrite: write);
                    touchedOrdinaryBag = location == 0 || grants.Count > 0;
                    touchedAccountCargo = location == 12;
                }
                catch (InvalidDataException) when (grants.Count > 0)
                {
                    // Bag full fallback: consume source item and deliver group rewards atomically via system mail.
                    var proposedAfterConsume = consume.IsEmpty
                        ? before
                        : LocalAssetMutations.PlanChange(current, before, consume, [], new());
                    var targetChar = current.Selected!;
                    var mailbox = targetChar.Gameplay.Mailbox;
                    int idx = 0;
                    foreach (var (tpl, cnt) in rewardTemplates)
                    {
                        string mailKey = $"adv-collection-reward:{current.Account}:{request.CollectionType}:{canonicalId}:{idx++}";
                        var draft = new LocalSystemMailDraft("冒险图鉴", "冒险图鉴收集奖励", "背包已满，冒险图鉴奖励已通过邮件发放。", 0, [new(tpl, cnt, new(0, 0))]);
                        var delivery = LocalMailboxRules.Deliver(targetChar.Id, mailbox, mailKey, draft, checked((uint)now.ToUnixTimeSeconds()));
                        mailbox = delivery.Next;
                    }
                    var updatedChar = targetChar with { Gameplay = targetChar.Gameplay with { Mailbox = mailbox } };
                    assetsWrite = await PrepareGameplayChangeCore(current, before, updatedChar, proposedAfterConsume, null, token, sharedWrite: write);
                    touchedOrdinaryBag = location == 0 && !consume.IsEmpty;
                    touchedAccountCargo = location == 12 && !consume.IsEmpty;
                    sentRewardsByMail = true;
                }
            }

            await SaveReturnValueAsync(write, AdventureCollectionKey(current.Account), nextState, token);
            return new PreparedAdventureCollectionWrite(
                write,
                assetsWrite,
                new Client110AdventureCollectionOutcome(
                    0,
                    nextState,
                    request.CollectionType,
                    canonicalId,
                    assetsWrite?.ProposedAccount ?? current,
                    before,
                    assetsWrite?.ProposedAssets ?? before,
                    touchedOrdinaryBag,
                    touchedAccountCargo,
                    sentRewardsByMail));
        }
        catch (Exception error)
        {
            if (assetsWrite is not null) assetsWrite.Dispose();
            else DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("Client110AdventureCollectionWrite", error);
            throw;
        }
    }

    private sealed class PreparedAdventureCollectionWrite(
        MySqlWriteTransaction write,
        IPreparedLocalAssetsWrite? assets,
        Client110AdventureCollectionOutcome outcome) : IPreparedCommandEffect
    {
        public CommandEffect Success { get; } = new("Client110AdventureCollection", outcome);

        public CommandEffect? Commit()
        {
            try
            {
                if (assets is not null) assets.Commit();
                else write.Commit();
                return null;
            }
            catch (MySqlException error) { throw new LocalEntryPersistenceException("Client110AdventureCollectionCommit", error); }
        }

        public void Dispose()
        {
            if (assets is not null) assets.Dispose();
            else write.Dispose();
        }
    }
}
