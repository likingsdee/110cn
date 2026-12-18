namespace Serve100.Game;

// Assets describe the account's current selected character, which need not be
// the character receiving a letter. An offline/unselected account has no Assets.
public sealed record LocalSocialParticipant(LocalAccountSnapshot Account, LocalAssetsSnapshot? Assets);
public sealed record LocalSocialCharacter(LocalAccountSnapshot Account, LocalCharacter Character);
public sealed record LocalSocialCharacterChange(LocalCharacter Character, LocalAssetsSnapshot? Assets)
{
    // Only a registered auction purchase may alter this account-scoped wallet.
    public long? AccountCera {get;init;}
}
public sealed record LocalSocialTransferPlan(LocalSocialParticipant Sender, LocalSocialParticipant Recipient,
    LocalSocialCharacterChange SenderNext, LocalSocialCharacterChange RecipientNext, LocalSocialTransferProof Proof);

public abstract record LocalSocialTransferProof
{
    public abstract void Validate(LocalSocialTransferPlan plan, ILocalPlayerMailPolicy policy);
    public abstract void ValidateMaterialized(LocalSocialTransferPlan plan, IPreparedLocalSocialTransferWrite prepared);
}

public interface IPreparedLocalSocialTransferWrite : IDisposable
{
    LocalSocialParticipant ProposedSender { get; }
    LocalSocialParticipant ProposedRecipient { get; }
    LocalCharacter ProposedSenderCharacter { get; }
    LocalCharacter ProposedRecipientCharacter { get; }
    // A single commit covers both participants. Unknown commit errors retain
    // their original exception and require both session owners to retire.
    void Commit();
}

public interface ILocalSocialTransferStore
{
    Task<LocalSocialCharacter?> FindSocialCharacterAsync(string name, CancellationToken token);
    Task<LocalSocialParticipant> ReadSocialParticipantAsync(LocalAccountSnapshot expected, CancellationToken token);
    ValueTask<IPreparedLocalSocialTransferWrite> PrepareSocialTransferAsync(LocalSocialTransferPlan plan, CancellationToken token);
}
