using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public readonly record struct LocalWeaponJobSkill(byte Job,ushort Skill);

/// <summary>Frozen resource permission. Unknown saved weapons remain projectable, never newly wearable.</summary>
public sealed class LocalWeaponQualification : IEquatable<LocalWeaponQualification>
{
    public static LocalWeaponQualification Unknown { get; } = new(false,[]);
    public static LocalWeaponQualification None { get; } = new(true,[]);
    public bool Verified { get; }
    public ImmutableArray<LocalWeaponJobSkill> Jobs { get; }
    [JsonConstructor]
    public LocalWeaponQualification(bool verified,ImmutableArray<LocalWeaponJobSkill> jobs)
    {Verified=verified;Jobs=jobs;}
    public bool Valid => !Jobs.IsDefault && Jobs.Length<=17 && (Verified || Jobs.IsEmpty)
        && Jobs.All(x=>x.Job<=16 && x.Skill is >0 and <512)
        && Jobs.Select(x=>x.Job).SequenceEqual(Jobs.Select(x=>x.Job).Distinct().Order());
    public bool Allows(byte job,ImmutableArray<LocalLearnedSkill> learned)=>Valid && Verified && job<=16
        && (Jobs.IsEmpty || !learned.IsDefault && Jobs.Any(x=>x.Job==job && learned.Any(s=>s.Level>0 && (s.Id==x.Skill || job==3 && x.Skill==91 && s.Id==364))));
    public bool Equals(LocalWeaponQualification? other)=>other is not null && Verified==other.Verified
        && Jobs.IsDefault==other.Jobs.IsDefault && Jobs.AsSpan().SequenceEqual(other.Jobs.AsSpan());
    public override bool Equals(object? value)=>value is LocalWeaponQualification other && Equals(other);
    public override int GetHashCode(){var hash=new HashCode();hash.Add(Verified);hash.Add(Jobs.IsDefault);if(!Jobs.IsDefault)foreach(var row in Jobs)hash.Add(row);return hash.ToHashCode();}
}
