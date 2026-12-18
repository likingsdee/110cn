namespace Serve100.Game;

public static class LocalMileagePurchaseRules
{
    // These are account purchase counters, independent of the three-field currency wallet.
    // The five matched purchasing-limit products use the explicitly defined annual account policy.
    public static uint Counter(uint commodity)=>commodity is >0 and <0x10000000?0x60000000|commodity:
        throw new InvalidDataException("Mileage product identity exceeds its reserved purchase-counter range");
    public static bool IsCounter(uint value)=>(value&0xF0000000)==0x60000000;
}
