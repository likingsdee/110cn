using System.Collections.Immutable;
using System.Data;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : ILocalPlayerMailStore
{
    public async Task<LocalPlayerMailContext> ReadPlayerMailContextAsync(
        LocalAccountSnapshot expected, CancellationToken token)
    {
        try
        {
            await using var db = await _factory.OpenAsync(token);
            await using var transaction = await db.BeginTransactionAsync(
                IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            var current = await ReadLocalSnapshot(db, transaction, token, expected.Account);
            FenceAssets(current, expected);
            if (!LocalAssetsRules.SameAccountFacts(current with
                {
                    EmptyRosterProbe = expected.EmptyRosterProbe,
                    LastSceneTransition = expected.LastSceneTransition
                }, expected))
                throw new LocalEntryLeaseException();

            var assets = await ReadAssets(db, transaction, current, token);
            LocalAssetsRules.Validate(assets, current);
            await transaction.CommitAsync(token);
            return new(current, assets);
        }
        catch (MySqlException error)
        {
            token.ThrowIfCancellationRequested();
            throw new LocalEntryPersistenceException("PlayerMailQuery", error);
        }
    }

    public async Task<ImmutableArray<LocalAbaddonHistory>> ReadAbaddonHistoryAsync(
        LocalAccountSnapshot expected, CancellationToken token)
    {
        try
        {
            await using var db = await _factory.OpenAsync(token);
            await using var transaction = await db.BeginTransactionAsync(
                IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            var current = await ReadLocalSnapshot(db, transaction, token, expected.Account);
            FenceAssets(current, expected);
            var result = ImmutableArray.CreateBuilder<LocalAbaddonHistory>(current.Characters.Length);
            foreach (var character in current.Characters)
            {
                var (receipts, _) = await ReadReceiptJsonAsync(db, transaction, character.Id, token);
                result.Add(new(character.Id, character.Name, receipts
                    .Where(row => row.Key.StartsWith("abaddon-", StringComparison.Ordinal) ||
                        row.Key.StartsWith("dungeon-death:", StringComparison.Ordinal) ||
                        row.Key.StartsWith("dungeon-settlement:", StringComparison.Ordinal))
                    .ToImmutableDictionary()));
            }
            await transaction.CommitAsync(token);
            return result.MoveToImmutable();
        }
        catch (MySqlException error)
        {
            token.ThrowIfCancellationRequested();
            throw new LocalEntryPersistenceException("AbaddonHistory", error);
        }
    }

    public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassCombatAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalBattlePassCombatProof proof,CancellationToken token)
        =>PrepareBattlePassCombatAsync(expected,before,character,next,proof,null,token);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassCombatAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalBattlePassCombatProof proof,LocalPetGrowthPlan? petGrowth,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,character,next,null,token,petGrowth:petGrowth,battlePassCombat:proof,
            deathScope:petGrowth is null?DeathScope(expected,before,character,next):DeathReadScope.Full);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassExperienceItemAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalBattlePassExperienceItemPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,battlePassExperienceItem:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassMissionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalBattlePassMissionPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,expected.Selected!,plan.Assets,null,token,battlePassMission:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassClaimAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalBattlePassPlan plan,ILocalItemTemplates templates,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character??expected.Selected!,plan.Assets,null,token,battlePass:plan,battlePassTemplates:templates);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareCommunicatorAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCommunicatorPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareTeleportAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalTeleportPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,teleport:plan);
    private LocalBattlePassDefinition? _battlePassDefinition;
    private Func<DateTimeOffset> _battlePassClock=()=>DateTimeOffset.UtcNow;
    // Startup binding, before sessions begin. Tests can supply the same frozen clock
    // to the owner and writer; production uses actual UTC with China reset rules.
    public void BindBattlePassDefinition(LocalBattlePassDefinition? definition,Func<DateTimeOffset>? clock=null)
    { _battlePassDefinition=definition;_battlePassClock=clock??(()=>DateTimeOffset.UtcNow); }
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareSkillMasterExpiryAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalSkillMasterExpiry expiry,ILocalSkillCatalog skills,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,character,before,null,token,skillMasterExpiry:expiry,skillCatalog:skills);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAutomaticAwakeningRecoveryAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAutomaticAwakeningRecovery recovery,ILocalSkillCatalog skills,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,character,before,null,token,awakeningRecovery:recovery,skillCatalog:skills);
    public async ValueTask<IPreparedLocalAssetsWrite> PreparePremiumCartAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalPremiumPurchase purchase,ILocalCommerceCatalog catalog,
        ILocalItemTemplates templates,ILocalCashAvatarCatalog? avatars,CancellationToken token)
    {
        // The complete cart proof already revalidates every source, quote and
        // counter. A second free-only proof would inspect normalized counters.
        return await PrepareGameplayChangeCore(expected,before,character,next,null,token,premium:purchase,premiumCatalog:catalog,
            premiumAvatars:avatars,freeTemplates:templates);
    }
    public async ValueTask<IPreparedLocalAssetsWrite> PreparePremiumAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalPremiumPurchase purchase,ILocalCommerceCatalog catalog,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,expected.Selected!,next,null,token,premium:purchase,premiumCatalog:catalog);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareCharacterRenameGrantAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacterRenameGrantPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,characterRename:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PreparePlayerMailAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalPlayerMailPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Sender,plan.Assets,plan,token);
}
