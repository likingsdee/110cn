namespace Serve100.Game;

public sealed partial class LocalRaidMechanicsPlanner
{
    internal bool AcceptsInitialization(LocalRaidInitialization prepared)
        =>ReferenceEquals(program,prepared.Program)&&stage==prepared.Before&&before==prepared.Mechanics
        &&before==prepared.Image.Mechanics&&stage.Scope==prepared.Image.Scope
        &&evidence==prepared.Image.EvidenceId&&timestampFrequency==prepared.Image.TimestampFrequency
        &&unixSeconds==prepared.Image.ActivatedAtUtc.ToUnixTimeSeconds();
}
