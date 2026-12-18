namespace Serve100.Game;

public sealed record LocalExperienceBookCommand(ushort Sequence,ushort Slot):SessionCommand;

// Explicit compatibility policy for the six native C30 books. Their PVF has
// no increase-status payload; the advertised fixed amounts are not parsed from text.
public static class LocalExperienceBookRules
{
    public static uint Amount(uint template)=>template switch
    {1034=>100,1035=>1000,1036=>10000,1037=>100000,1231=>1000000,1232=>10000000,_=>0};
}
