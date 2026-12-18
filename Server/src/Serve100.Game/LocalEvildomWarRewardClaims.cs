using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalEvildomWarRewardClaimCommand : SessionCommand;
public sealed record LocalEvildomWarRewardClaimInput(string Policy,Guid ChallengeId,Guid PartyGeneration,long PartyVersion,
    Guid Owner,long Epoch,ushort Character,long SelectionGeneration,byte Slot,long SourceRevision,long SourceAccountRevision,
    Guid Scene,string ClearReceipt,string ClearInputHash,string ClearResultHash,string BundleHash,string ResourceHash);
public sealed record LocalEvildomWarRewardClaimResult(uint ElapsedMilliseconds,ImmutableArray<LocalEvildomWarRewardCard> Cards);
public sealed record LocalEvildomWarRewardOutcome(string Status,LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,
    LocalDungeonState Run,LocalEvildomWarMemberState MemberState,LocalEvildomWarRewardBundle Bundle,uint ElapsedMilliseconds,bool Apply=true) : IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Apply?[Account,Assets,Run,MemberState]:[];
}
public sealed record LocalEvildomWarRewardClaimMember(LocalAccountSnapshot Expected,LocalAssetsSnapshot Before,
    LocalEvildomWarModeDefinition Mode,LocalEvildomWarProgress Progress,LocalDungeonState Run,byte Slot,long SelectionGeneration,
    LocalCharacter Character,LocalAssetsSnapshot Assets,LocalEvildomWarRewardBundle Bundle)
{
    private LocalEvildomWarRewardClaimMember? _qualification;
    internal static LocalEvildomWarRewardClaimMember Freeze(LocalEvildomWarRewardClaimMember source)=>source with {_qualification=source};
    public void ValidateQualification()
    {
        var source=_qualification;
        if(source is null||!ReferenceEquals(source.Expected,Expected)||!ReferenceEquals(source.Before,Before)||!ReferenceEquals(source.Mode,Mode)
            ||!ReferenceEquals(source.Progress,Progress)||!ReferenceEquals(source.Run,Run)||source.Slot!=Slot||source.SelectionGeneration!=SelectionGeneration
            ||!ReferenceEquals(source.Character,Character)||!ReferenceEquals(source.Assets,Assets)||!ReferenceEquals(source.Bundle,Bundle))
            throw new InvalidDataException("Evildom reward writer requires the unchanged complete Game-planned claim");
    }
}
public static partial class LocalEvildomWarRewardClaimRules
{
    public const string Policy="evildom-reward-claim:committed-final-clear:v1";
    public static string Key(Guid challenge)=>$"evildom-reward:v1:{challenge:N}";
    public static void ProbeCapacity(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEvildomWarRewardBundle bundle)
    {
        var character=WithSpecials(account.Selected!,bundle);
        _=LocalAssetMutations.PlanChange(account,before,[],bundle.Grants,bundle.Wallet,nextCharacter:character);
    }
    private static LocalCharacter WithSpecials(LocalCharacter character,LocalEvildomWarRewardBundle bundle)=>bundle.Specials.IsEmpty?character:
        character with {Gameplay=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,bundle.Specials)};
    public static LocalEvildomWarRewardClaimMember Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEvildomWarModeDefinition mode,LocalEvildomWarProgress progress,LocalDungeonState run,byte slot,long selectionGeneration)
    {
        var (admission,clear)=RequireClear(account,before,mode,progress,run,slot,selectionGeneration);
        var bundle=admission.Rewards!;string key=Key(progress.ChallengeId);
        if(before.Receipts.ContainsKey(key))throw new InvalidDataException("Evildom complete reward already has its permanent claim");
        var character=WithSpecials(account.Selected!,bundle);
        var added=character.Gameplay.SpecialAssets.Items.Where(row=>row.InstanceId==Guid.Empty).ToImmutableArray();
        var receipt=new LocalRewardReceipt(key,JsonSerializer.Serialize(Input(account,before,admission,progress,run,slot,selectionGeneration,clear)),
            JsonSerializer.Serialize(new LocalEvildomWarRewardClaimResult(progress.CompletedElapsedMilliseconds,bundle.Cards)))
            {SpecialGrants=added.IsEmpty?default:added};
        var assets=LocalAssetMutations.PlanChange(account,before,[],bundle.Grants,bundle.Wallet,receipt,character);
        return LocalEvildomWarRewardClaimMember.Freeze(new(account,before,mode,progress,run,slot,selectionGeneration,character,assets,bundle));
    }
    public static void ValidateMembers(ImmutableArray<LocalEvildomWarRewardClaimMember> members)
    {
        if(members.IsDefaultOrEmpty||members.Length!=members[0].Mode.MemberCount||members.Length>4
            ||members.Select(m=>m.Expected.OwnerGuid).Distinct().Count()!=members.Length||members.Select(m=>m.Slot).Distinct().Count()!=members.Length)
            throw new InvalidDataException("Evildom rewards require every actual admitted member exactly once");
        var first=members[0];
        foreach(var member in members)
        {
            member.ValidateQualification();
            if(member.Mode!=first.Mode||member.Progress!=first.Progress||member.Run.RunId!=first.Run.RunId)
                throw new InvalidDataException("Evildom rewards cannot combine distinct frozen completions");
            var expected=Plan(member.Expected,member.Before,member.Mode,member.Progress,member.Run,member.Slot,member.SelectionGeneration);
            if(!LocalItemRules.SameAssets(expected.Assets,member.Assets)||JsonSerializer.Serialize(expected.Character)!=JsonSerializer.Serialize(member.Character))
                throw new InvalidDataException("Evildom reward writer differs from the complete frozen acquisitions");
        }
    }
    public static LocalEvildomWarRewardBundle ReadCommitted(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalEvildomWarModeDefinition mode,LocalEvildomWarProgress progress,LocalDungeonState run,byte slot,long selectionGeneration)
    {
        var (admission,clear)=RequireClear(account,assets,mode,progress,run,slot,selectionGeneration);
        string key=Key(progress.ChallengeId);
        if(!assets.Receipts.TryGetValue(key,out var receipt)||receipt.Key!=key||receipt.Revision<=0||receipt.Revision>assets.Revision)
            throw new InvalidDataException("Evildom reward claim is not durably committed");
        var input=JsonSerializer.Deserialize<LocalEvildomWarRewardClaimInput>(receipt.Input)??throw new InvalidDataException("Evildom reward claim source is absent");
        var source=Input(account,assets,admission,progress,run,slot,selectionGeneration,clear) with
            {SourceRevision=input.SourceRevision,SourceAccountRevision=input.SourceAccountRevision};
        if(input.SourceRevision<0||receipt.Revision!=input.SourceRevision+1||input.SourceAccountRevision<0||input.SourceAccountRevision>assets.AccountRevision
            ||JsonSerializer.Serialize(source)!=receipt.Input||receipt.Result!=JsonSerializer.Serialize(new LocalEvildomWarRewardClaimResult(progress.CompletedElapsedMilliseconds,admission.Rewards!.Cards)))
            throw new InvalidDataException("Evildom committed reward differs from its actual final clear and frozen lottery");
        return admission.Rewards!;
    }
    private static (LocalEvildomWarAdmissionReceipt Admission,LocalRewardReceipt Clear) RequireClear(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalEvildomWarModeDefinition mode,LocalEvildomWarProgress progress,LocalDungeonState run,byte slot,long selectionGeneration,bool pending=false)
    {
        var admission=LocalEvildomWarAdmissionRules.Committed(account,assets,progress.ChallengeId);
        var final=progress.Dungeons.SingleOrDefault(route=>route.Attribute==LocalEvildomWarDungeonAttribute.Final);
        if(!progress.Completed||final is not {Cleared:true,ClearReceipt:{}}||final.ClearedScene!=run.RunId||slot>3
            ||progress.Dungeons.Any(route=>route.Attribute is LocalEvildomWarDungeonAttribute.Key or LocalEvildomWarDungeonAttribute.Seal&&!route.Cleared)
            ||run is not {Phase:LocalDungeonPhase.Ready,DungeonCleared:true,EvildomWarProof:{}}||!run.Current(account)
            ||run.Definition?.Id!=final.ActualDungeonId||run.Definition.Id!=mode.Dungeons.Single(d=>d.RawFlag==1).DungeonId
            ||run.EvildomWarProof.ChallengeId!=progress.ChallengeId||run.EvildomWarProof.SelectionGeneration!=selectionGeneration
            ||run.SharedPartyGeneration!=admission.PartyGeneration||admission.SelectionGeneration!=selectionGeneration||admission.Mode!=mode.Mode
            ||admission.ResourceHash!=mode.SourceHash||progress.ResourceHash!=mode.SourceHash||admission.Rewards is null
            ||!assets.Receipts.TryGetValue(final.ClearReceipt,out var clear)
            ||(pending?clear.Revision!=0:clear.Revision<=0||clear.Revision>assets.Revision))
            throw new InvalidDataException("Evildom reward needs the actual committed final scene and complete unlocked challenge");
        LocalEvildomWarRewardRules.Validate(admission.Rewards,mode);
        var death=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(clear.Input)??throw new InvalidDataException("Evildom final death source is absent");
        if(death.RunId!=run.RunId||death.Dungeon!=run.Definition.Id||death.EvildomParty?.ChallengeId!=progress.ChallengeId
            ||!pending&&!LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,run.Scene!,death.Actor).DungeonCleared
            ||clear.Key!=LocalDungeonCombatRules.DeathKey(run,run.Scene!,death.Actor))
            throw new InvalidDataException("Evildom reward lacks the complete confirmed final death receipt");
        return(admission,clear);
    }
    private static LocalEvildomWarRewardClaimInput Input(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEvildomWarAdmissionReceipt admission,LocalEvildomWarProgress progress,LocalDungeonState run,byte slot,long generation,LocalRewardReceipt clear)
        =>new(Policy,progress.ChallengeId,admission.PartyGeneration,admission.PartyVersion,account.OwnerGuid,account.Epoch,account.Selected!.Id,generation,slot,
            before.Revision,before.AccountRevision,run.RunId,clear.Key,Hash(clear.Input),Hash(clear.Result),Hash(JsonSerializer.Serialize(admission.Rewards)),admission.ResourceHash);
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
