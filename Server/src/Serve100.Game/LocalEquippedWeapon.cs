namespace Serve100.Game;

/// <summary>One provisioned, unmodified weapon in native actor slot12. No bag or move rules.</summary>
public sealed record LocalEquippedWeapon(Guid InstanceId,uint TemplateId,uint QualitySeed,ushort Durability,
    ushort MaximumDurability,byte MinimumLevel,ushort UsableJobs,string ResourceHash)
{
    public LocalWeaponQualification Qualification { get; init; } = LocalWeaponQualification.Unknown;
    public bool IsValidFor(byte job,byte level)=>InstanceId!=Guid.Empty && TemplateId is >0 and <uint.MaxValue
        && QualitySeed is >0 and <999_999_999 && Durability<=MaximumDurability
        && MinimumLevel>0 && level>=MinimumLevel && (job<16 ? (UsableJobs & (1<<job))!=0 : job==16 && (UsableJobs!=0 || Qualification.Jobs.Any(x=>x.Job==16)))
        && ResourceHash is {Length:64} && ResourceHash.All(Uri.IsHexDigit) && Qualification is {Valid:true};
}
