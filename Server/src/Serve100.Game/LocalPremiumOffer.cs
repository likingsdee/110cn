namespace Serve100.Game;

// Shared quote shape; registration and execution belong to each service.
public sealed record LocalPremiumOffer(byte Type,uint Seconds,string ResourceHash);
