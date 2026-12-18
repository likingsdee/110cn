using System.Text.Json.Serialization;

namespace Serve100.Game;

// Shared persisted shape: contract expiry can preserve/refund existing ordinary
// pages without depending on the purchase or page-switching implementation.
public sealed record LocalSkillStyleState(byte Active,LocalSkillBuild Other);
public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalSkillStyleState? SkillStyles { get; init; }
}
