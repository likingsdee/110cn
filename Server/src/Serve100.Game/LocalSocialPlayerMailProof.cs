using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalSocialPlayerMailProof(LocalPlayerMailPlan Mail) : LocalSocialTransferProof
{
    public override void Validate(LocalSocialTransferPlan plan, ILocalPlayerMailPolicy policy)
    {
        var source=plan.Sender.Assets??throw new InvalidDataException("Player mail sender assets are missing");
        var verified=LocalPlayerMailRules.PlanToRecipient(plan.Sender.Account,source,plan.Recipient.Account,
            Mail.Recipient.Id,Mail.Request,policy,Mail.PlannedAt,Mail.Operation);
        if(!LocalItemRules.SameAssets(verified.Assets,Mail.Assets)
            ||!SameCharacter(verified.Sender,Mail.Sender)||!SameCharacter(verified.Recipient,Mail.Recipient)
            ||verified.Fee!=Mail.Fee||verified.MailId!=Mail.MailId
            ||!SameCharacter(Mail.Sender,plan.SenderNext.Character)||!SameCharacter(Mail.Recipient,plan.RecipientNext.Character)
            ||plan.SenderNext.Assets is not {} next||!LocalItemRules.SameAssets(Mail.Assets,next)
            ||!SameAssets(plan.Recipient.Assets,plan.RecipientNext.Assets))
            throw new InvalidDataException("Cross account mail differs from its complete frozen transfer proof");
        LocalPlayerMailValidation.ValidatePlan(Combined(plan.Sender.Account,plan.Recipient.Account.Characters.Single(c=>c.Id==Mail.Recipient.Id)),source,Mail);
    }

    public override void ValidateMaterialized(LocalSocialTransferPlan plan,IPreparedLocalSocialTransferWrite prepared)
    {
        var before=Combined(plan.Sender.Account,plan.Recipient.Account.Characters.Single(c=>c.Id==Mail.Recipient.Id));
        var after=Combined(prepared.ProposedSender.Account,prepared.ProposedRecipientCharacter);
        LocalPlayerMailValidation.ValidatePrepared(before,plan.Sender.Assets!,Mail,after,prepared.ProposedSender.Assets!);
        var actual=prepared.ProposedRecipient.Account;
        var expected=plan.Recipient.Account with
        {
            Characters=plan.Recipient.Account.Characters.Select(c=>c.Id==Mail.Recipient.Id?prepared.ProposedRecipientCharacter:c).ToImmutableArray(),
            Selected=plan.Recipient.Account.Selected?.Id==Mail.Recipient.Id?prepared.ProposedRecipientCharacter:plan.Recipient.Account.Selected
        };
        if(!LocalAssetsRules.SameAccountFacts(actual,expected))throw new InvalidDataException("Cross account mail changed unrelated recipient account facts");
        var expectedAssets=plan.Recipient.Assets;
        if(expectedAssets?.CharacterId==Mail.Recipient.Id)expectedAssets=expectedAssets with {Revision=checked(expectedAssets.Revision+1)};
        if(!SameAssets(expectedAssets,prepared.ProposedRecipient.Assets))throw new InvalidDataException("Cross account mail changed recipient inventory or wallets");
    }

    private static LocalAccountSnapshot Combined(LocalAccountSnapshot sender,LocalCharacter recipient)
        =>sender with {Characters=sender.Characters.Where(c=>c.Id!=recipient.Id).Append(recipient).ToImmutableArray()};
    private static bool SameAssets(LocalAssetsSnapshot? first,LocalAssetsSnapshot? second)
        =>first is null?second is null:second is not null&&LocalItemRules.SameAssets(first,second);
    private static bool SameCharacter(LocalCharacter first,LocalCharacter second)
        =>LocalAssetsRules.SameAccountFacts(new("local",Guid.Empty,0,LocalEntryPhase.Exited,[first],null),new("local",Guid.Empty,0,LocalEntryPhase.Exited,[second],null));
}
