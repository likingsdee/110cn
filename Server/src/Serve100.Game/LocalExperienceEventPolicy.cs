namespace Serve100.Game;

/// <summary>Applies an event rate to the final ordinary experience award.</summary>
public sealed class LocalExperienceEventPolicy
{
    public LocalExperienceEventPolicy(int multiplier=1)
    {
        if(multiplier is <1 or >100)
            throw new ArgumentOutOfRangeException(nameof(multiplier),multiplier,"Experience event multiplier must be between 1 and 100");
        Multiplier=multiplier;
    }

    public int Multiplier { get; }

    public uint Apply(uint ordinaryReward)
    {
        ulong reward=(ulong)ordinaryReward*(uint)Multiplier;
        return (uint)Math.Min(reward,uint.MaxValue);
    }
}
