using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalEvildomChallengeContext(Guid RunId,ushort PartyId,Guid PartyGeneration,long PartyVersion,
    uint Seed,string ResourceHash,ImmutableArray<LocalEvildomWarAdmissionPartyMember> Members);
public sealed record LocalEvildomChallengeEntryReceipt(string Policy,Guid Owner,long Epoch,ushort CharacterId,
    long SelectionGeneration,long SourceRevision,long SourceAccountRevision,LocalEvildomChallengeContext Context);
public sealed record LocalEvildomChallengeEntryMember(LocalAccountSnapshot Expected,LocalAssetsSnapshot Before,
    LocalDungeonDefinition Definition,LocalEvildomChallengeContext Context,long SelectionGeneration,LocalAssetsSnapshot Assets);
public interface ILocalEvildomChallengeStore
{
    ValueTask<IPreparedLocalPartyDungeonWrite> PrepareEntryAsync(ImmutableArray<LocalEvildomChallengeEntryMember> members,CancellationToken token);
    ValueTask<IPreparedLocalPartyDungeonWrite> PrepareCombatAsync(ImmutableArray<LocalEvildomChallengeCombatMember> members,CancellationToken token);
    ValueTask<IPreparedLocalPartyDungeonWrite> PrepareLifeAsync(LocalEvildomChallengeLifeMember member,CancellationToken token);
    ValueTask<IPreparedLocalPartyDungeonWrite> PrepareReturnAsync(ImmutableArray<LocalEvildomChallengeLifeMember> members,CancellationToken token);
}
public static class LocalEvildomChallengeEntryRules
{
    public const string Policy="CNChallengeNativeEntry/v1";
    public static string Key(Guid run)=>"cn-challenge:entry:v1:"+run.ToString("N");
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalDungeonDefinition definition,
        LocalEvildomChallengeContext context,long selectionGeneration)
    {
        LocalAssetsRules.Validate(before,account);ValidateContext(account,definition,context,selectionGeneration);
        if(before.Receipts.ContainsKey(Key(context.RunId)))throw new InvalidDataException("CN challenge run already entered");
        var receipt=new LocalEvildomChallengeEntryReceipt(Policy,account.OwnerGuid,account.Epoch,account.Selected!.Id,selectionGeneration,
            before.Revision,before.AccountRevision,context);
        return LocalAssetMutations.PlanChange(account,before,[],[],new(),new(Key(context.RunId),JsonSerializer.Serialize(receipt),"entered"));
    }
    public static LocalEvildomChallengeEntryReceipt Committed(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonDefinition definition,LocalEvildomChallengeContext context,long selectionGeneration)
    {
        ValidateContext(account,definition,context,selectionGeneration,false);
        if(!assets.BelongsTo(account)||assets.Revision<account.Selected!.Revision||assets.Revision>checked(account.Selected.Revision+1)
            ||!assets.Receipts.TryGetValue(Key(context.RunId),out var saved)||saved.Key!=Key(context.RunId)||saved.Result!="entered"
            ||saved.Revision<=0||saved.Revision>assets.Revision||!saved.Grants.IsEmpty||!saved.SpecialGrants.IsDefaultOrEmpty)
            throw new InvalidDataException("CN challenge lacks its committed zero-cost entry");
        var receipt=JsonSerializer.Deserialize<LocalEvildomChallengeEntryReceipt>(saved.Input)??throw new InvalidDataException("CN entry source is absent");
        if(receipt.Policy!=Policy||receipt.Owner!=account.OwnerGuid||receipt.Epoch!=account.Epoch||receipt.CharacterId!=account.Selected.Id
            ||receipt.SelectionGeneration!=selectionGeneration||saved.Revision!=receipt.SourceRevision+1
            ||receipt.SourceAccountRevision>assets.AccountRevision||JsonSerializer.Serialize(receipt)!=saved.Input
            ||JsonSerializer.Serialize(receipt.Context)!=JsonSerializer.Serialize(context))
            throw new InvalidDataException("CN entry differs from its complete actual cohort");
        return receipt;
    }
    public static void ValidateMembers(ImmutableArray<LocalEvildomChallengeEntryMember> members)
    {
        if(members.IsDefault||members.Length!=4)throw new InvalidDataException("CN challenge entry requires four actual members");
        var source=members[0];string context=JsonSerializer.Serialize(source.Context);
        if(members.Select(m=>m.Expected.OwnerGuid).Distinct().Count()!=4||members.Select(m=>m.Expected.Account).Distinct(StringComparer.Ordinal).Count()!=4)
            throw new InvalidDataException("CN challenge entry duplicates an actual member");
        foreach(var member in members)
        {
            if(member.Definition!=source.Definition||JsonSerializer.Serialize(member.Context)!=context
                ||!LocalItemRules.SameAssets(Plan(member.Expected,member.Before,member.Definition,member.Context,member.SelectionGeneration),member.Assets))
                throw new InvalidDataException("CN entry changed its frozen zero-cost plan");
            LocalAssetsRules.ValidateGameplayPlan(member.Expected,member.Before,member.Expected.Selected!,member.Assets);
        }
    }
    private static void ValidateContext(LocalAccountSnapshot account,LocalDungeonDefinition definition,LocalEvildomChallengeContext context,long selection,bool living=true)
    {
        definition.EvildomChallenge?.Validate(definition);
        if(definition.EvildomChallenge is null||!LocalEntryRules.Owns(account,account.OwnerGuid)
            ||account is not {Phase:LocalEntryPhase.Selected,Selected:{Level:>=95,Gameplay.Initialized:true} character}
            ||living&&character.Gameplay.Progression.Hp==0||LocalTutorialRules.Pending(character)||context.RunId==Guid.Empty
            ||context.PartyId==0||context.PartyGeneration==Guid.Empty||context.PartyVersion<=0||selection<=0
            ||context.ResourceHash!=definition.ResourceHash||context.Members.IsDefault||context.Members.Length!=4
            ||context.Members.Select(m=>m.Owner).Distinct().Count()!=4||context.Members.Select(m=>m.Account).Distinct(StringComparer.Ordinal).Count()!=4
            ||context.Members.Select(m=>m.CharacterId).Distinct().Count()!=4
            ||context.Members.Any(m=>m.Owner==Guid.Empty||m.Epoch<=0||m.CharacterId==0||m.SelectionGeneration<=0||!LocalAccountIdentity.IsValid(m.Account))
            ||!context.Members.Contains(new(account.Account,account.OwnerGuid,account.Epoch,character.Id,selection)))
            throw new InvalidDataException("CN challenge entry lost its native four-member level95 selection");
    }
}
