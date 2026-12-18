using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalGuildFoundingPlan(LocalSocialParticipant Creator,LocalSocialParticipant Witness,
    string Name,string Introduction,LocalGuildDefinition Definition);
public sealed record LocalGuildFoundingResult(LocalSocialParticipant Creator,LocalSocialParticipant Witness,LocalGuildSnapshot Guild);
public interface ILocalGuildFoundingStore
{
    ValueTask<IPreparedLocalGuildFoundingWrite> PrepareGuildFoundingAsync(LocalGuildFoundingPlan plan,CancellationToken token);
}
public interface IPreparedLocalGuildFoundingWrite:IDisposable
{
    LocalSocialParticipant ProposedCreator {get;}
    LocalSocialParticipant ProposedWitness {get;}
    LocalGuildSnapshot Guild {get;}
    void Commit();
}
public static class LocalGuildFoundingRules
{
    public const byte WitnessGrade=5;
    public const string Policy="local-86-guild-founding-witness-grade5/v1";
    public static bool ValidIntroduction(string? text)=>text is {Length:<=80}&&LocalGuildServicesRules.TextFits(text,255,true);
    public static void RequirePair(LocalGuildFoundingPlan plan)
    {
        if(plan.Creator is null||plan.Witness is null||!LocalGuildRules.ValidName(plan.Name)||!ValidIntroduction(plan.Introduction)
            ||plan.Definition is not {CreationGold:>0,ResourceHash.Length:64}||!plan.Definition.ResourceHash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Guild founding name introduction or frozen cost is invalid");
        foreach(var person in new[]{plan.Creator,plan.Witness})
        {
            var account=person.Account;
            if(!LocalAccountIdentity.IsValid(account.Account)||!LocalEntryRules.Owns(account,account.OwnerGuid)
                ||account.Phase!=LocalEntryPhase.TownReady||account.Selected is not {} actor||actor.Gameplay.Guild is not null
                ||person.Assets is null||!person.Assets.Current(account))
                throw new InvalidDataException("Guild founding requires two complete selected town owners without membership");
            LocalEquipmentCraftRules.RequireTown(account);LocalAssetsRules.Validate(person.Assets,account);
        }
        if(plan.Creator.Account.Account==plan.Witness.Account.Account||plan.Creator.Account.OwnerGuid==plan.Witness.Account.OwnerGuid
            ||plan.Creator.Account.Selected!.Id==plan.Witness.Account.Selected!.Id
            ||plan.Creator.Assets!.Gold<plan.Definition.CreationGold)
            throw new InvalidDataException("Guild founding requires different real owners and the creator's complete creation fee");
        static IEnumerable<Guid> Identities(LocalSocialParticipant person)=>LocalItemRules.All(person.Assets!).Select(row=>row.InstanceId)
            .Concat(person.Account.Characters.SelectMany(actor=>actor.Gameplay.ReservedAssets()).Select(row=>row.InstanceId));
        if(Identities(plan.Creator).Intersect(Identities(plan.Witness)).Any())
            throw new InvalidDataException("Guild founding participants share an owned item identity");
    }
    public static LocalGuildFoundingResult Propose(LocalGuildFoundingPlan plan,uint guildId)
    {
        RequirePair(plan);
        var creation=LocalGuildRules.Create(plan.Creator.Account,plan.Creator.Assets!,plan.Name,plan.Definition,guildId);
        LocalSocialParticipant Next(LocalSocialParticipant before,LocalCharacter character,LocalAssetsSnapshot assets)
        {
            character=character with{Revision=checked(character.Revision+1)};
            var account=before.Account with{Selected=character,Characters=before.Account.Characters.Select(actor=>actor.Id==character.Id?character:actor).ToImmutableArray()};
            assets=assets with{Revision=character.Revision};LocalAssetsRules.Validate(assets,account);
            return new(account,assets);
        }
        var creator=Next(plan.Creator,creation.Character,creation.Assets);
        var witness=Next(plan.Witness,plan.Witness.Account.Selected! with{Gameplay=plan.Witness.Account.Selected!.Gameplay with
            {Guild=new(guildId,plan.Name,WitnessGrade,1)}},plan.Witness.Assets!);
        var members=new[]{creator.Account.Selected!,witness.Account.Selected!}.OrderBy(actor=>actor.Id)
            .Select(actor=>new LocalGuildMember(actor.Id,actor.Name,actor.Job,actor.Gameplay.Progression.GrowType,actor.Level,actor.Gameplay.Guild!.Grade)).ToImmutableArray();
        var guild=new LocalGuildSnapshot(guildId,plan.Name,1,members)
            {Notice=plan.Introduction,ServicesRevision=plan.Introduction.Length==0?0:1};
        return new(creator,witness,guild);
    }
    public static void ValidatePrepared(LocalGuildFoundingPlan plan,IPreparedLocalGuildFoundingWrite write)
    {
        var expected=Propose(plan,write.Guild.Id);
        if(!SameParticipant(expected.Creator,write.ProposedCreator)||!SameParticipant(expected.Witness,write.ProposedWitness)
            ||!LocalGuildLifecycleRules.SameGuild(expected.Guild,write.Guild)
            ||!LocalGuildServicesRules.Same(LocalGuildServicesRules.State(expected.Guild),LocalGuildServicesRules.State(write.Guild))
            ||!LocalGuildGrowthRules.Same(expected.Guild.Progress,write.Guild.Progress))
            throw new InvalidDataException("Guild founding writer differs from the complete two-owner membership and fee proof");
    }
    public static bool SameParticipant(LocalSocialParticipant expected,LocalSocialParticipant actual)
        =>LocalAssetsRules.SameAccountFacts(expected.Account,actual.Account)&&expected.Assets is {} first&&actual.Assets is {} second
            &&first.Owner==second.Owner&&first.Epoch==second.Epoch&&first.CharacterId==second.CharacterId&&first.Revision==second.Revision
            &&first.LastMove==second.LastMove&&LocalItemRules.SameAssets(first,second);
}
