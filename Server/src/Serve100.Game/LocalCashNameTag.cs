using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalNameTagState? NameTag { get; init; }
}

// Native0374B1C0 consumes the template and absolute Core56-compatible deadline.
// This character service has neither a bag slot nor an instance/detail identity.
public sealed record LocalNameTagState(uint TemplateId,long ExpiresAt,string ResourceHash);
public sealed record LocalNameTagVisual(string Image,ImmutableArray<int> ImageIndices,
    ImmutableArray<int> Offset,int BarHeightRate,int BarAlpha,ImmutableArray<int> BarOffset);
public sealed record LocalNameTagEffects(int PhysicalAttack,int PhysicalDefense,int MagicalAttack,
    int MagicalDefense,int AttackSpeed,int CastSpeed,int MoveSpeed);
public sealed record LocalNameTagTemplate(uint TemplateId,string ResourceHash,byte MinimumLevel,ushort UsableJobs,
    LocalNameTagVisual Visual,LocalNameTagEffects Effects,ImmutableArray<string> UnavailableModules);
public sealed record LocalCashNameTagOffer(uint Commodity,LocalNameTagTemplate Template,uint Days,uint Cera);

public interface ILocalCashNameTagCatalog
{
    LocalNameTagTemplate? FindTemplate(uint templateId);
    LocalCashNameTagOffer Resolve(LocalCharacter character,uint commodity,byte avatarFlag,byte abilityId,byte purchaseModel);
}

public static class LocalCashNameTagRules
{
    public const byte NativeEquipmentType=30,NativeEquipmentSubtype=1;
    public static readonly LocalNameTagEffects VerifiedEffects=new(3,3,3,3,10,10,10);
    public static ImmutableArray<string> UnavailableModules { get; }=["[pvp type]","[pvp]","[fair pvp]"];

    private static bool Hash(string value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    private static bool Triple(ImmutableArray<int> values)=>!values.IsDefault&&values.Length==3;
    public static void RequireTemplate(LocalNameTagTemplate template)
    {
        if(template.TemplateId is 0 or uint.MaxValue||!Hash(template.ResourceHash)
            ||template.MinimumLevel!=1||template.UsableJobs!=ushort.MaxValue
            ||template.Effects!=VerifiedEffects||template.UnavailableModules.IsDefault
            ||!template.UnavailableModules.SequenceEqual(UnavailableModules)
            ||template.Visual is not {} visual||string.IsNullOrWhiteSpace(visual.Image)||visual.Image.Length>512
            ||!Triple(visual.ImageIndices)||visual.ImageIndices.Any(i=>i<0)
            ||!Triple(visual.Offset)||!Triple(visual.BarOffset)||visual.BarHeightRate!=1||visual.BarAlpha is <0 or >255)
            throw new InvalidDataException("Name tag template has no complete supported resource proof");
    }
    public static void RequireOffer(LocalCashNameTagOffer offer)
    {
        RequireTemplate(offer.Template);
        if(offer.Commodity is 0 or uint.MaxValue||offer.Days is not (7 or 30)||offer.Cera is 0 or >int.MaxValue)
            throw new InvalidDataException("Name tag price or period is unsupported");
    }
    public static void RequireBuyer(LocalCharacter character,LocalCashNameTagOffer offer)
    {
        RequireOffer(offer);
        if(character.Level<offer.Template.MinimumLevel
            ||!LocalItemRules.PermitsJob(offer.Template.UsableJobs,character.Job))
            throw new InvalidDataException("Name tag buyer does not meet the template qualification");
    }
    public static void RequireState(LocalNameTagState? state)
    {
        if(state is not null&&(state.TemplateId is 0 or uint.MaxValue||state.ExpiresAt is <=0 or >int.MaxValue||!Hash(state.ResourceHash)))
            throw new InvalidDataException("Name tag saved state is invalid");
    }
    public static LocalNameTagState? Project(LocalGameplayProfile profile,long now)
    {
        if(now<=0)throw new InvalidDataException("Name tag projection time is invalid");
        RequireState(profile.NameTag);
        return profile.NameTag is {} state&&state.ExpiresAt>now?state:null;
    }
    public static LocalNameTagState? Project(LocalGameplayProfile profile,DateTimeOffset now)=>Project(profile,now.ToUnixTimeSeconds());
    public static void ValidateTransition(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next)
    {
        var previous=account.Selected??throw new InvalidDataException("Name tag transition requires a selected character");
        RequireState(previous.Gameplay.NameTag);RequireState(character.Gameplay.NameTag);
        if(previous.Gameplay.NameTag==character.Gameplay.NameTag)return;
        // Expiry is a read-time projection. The saved historical fact is retained;
        // this purchase path never clears a service without a payment.
        // The checkout owner enforces the native single-purchase gate; this
        // shared validator checks the persisted transition after that plan.
        if(character.Gameplay.NameTag is null||next.Cera>=before.Cera
            ||!LocalItemRules.SameAssets(before,next with {Cera=before.Cera})
            ||!LocalItemRules.SameProfile(character.Gameplay with {NameTag=previous.Gameplay.NameTag},previous.Gameplay)
            ||(character with {Gameplay=previous.Gameplay,Revision=previous.Revision,Stats=previous.Stats})!=previous
            ||!character.Stats.Values.OrderBy(x=>x.Key).SequenceEqual(previous.Stats.Values.OrderBy(x=>x.Key)))
            throw new InvalidDataException("Name tag purchase must debit CERA and preserve unrelated character identity, level and stats");
    }

    public static LocalGameplayProfile Append(LocalGameplayProfile before,ImmutableArray<LocalCashNameTagOffer> offers,DateTimeOffset purchaseTime)
    {
        long now=purchaseTime.ToUnixTimeSeconds();
        if(now is <=0 or >int.MaxValue||offers.IsDefaultOrEmpty||offers.Length>255)
            throw new InvalidDataException("Name tag purchase batch or time is invalid");
        RequireState(before.NameTag);var state=before.NameTag;
        foreach(var offer in offers)
        {
            RequireOffer(offer);long start=now;
            if(state is not null&&state.TemplateId==offer.Template.TemplateId&&state.ExpiresAt>now)
            {
                if(!string.Equals(state.ResourceHash,offer.Template.ResourceHash,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Active name tag differs from its frozen resource version");
                start=state.ExpiresAt;
            }
            // All matching PVF definitions explicitly extend the same style and replace
            // another style. max(now,same expiry)+days is this server's interpretation;
            // the native consumer only installs the resulting absolute deadline.
            long expires=start+offer.Days*86400L;
            if(expires>int.MaxValue)throw new InvalidDataException("Name tag deadline exceeds the native signed Core56 range");
            state=new(offer.Template.TemplateId,expires,offer.Template.ResourceHash);
        }
        return before with {NameTag=state};
    }
}
