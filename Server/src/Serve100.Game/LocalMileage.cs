namespace Serve100.Game;

public sealed record LocalMileageWallet(int Balance=0,int ByCashshop=0,int Today=0)
{
    public static LocalMileageWallet Empty {get;}=new();
}
public sealed partial record LocalAccountSnapshot
{
    public LocalMileageWallet Mileage {get;init;}=LocalMileageWallet.Empty;
}
public sealed partial record LocalAssetsSnapshot
{
    public LocalMileageWallet Mileage {get;init;}=LocalMileageWallet.Empty;
}
public static class LocalMileageRules
{
    public static void Validate(LocalMileageWallet wallet)
    {
        if(wallet is null||wallet.Balance<0||wallet.ByCashshop<0||wallet.Today<0)
            throw new InvalidDataException("Mileage wallet is invalid");
    }
    public static LocalMileageWallet AddItem(LocalMileageWallet wallet,int amount)
    {
        Validate(wallet);
        if(amount<=0||wallet.Balance>int.MaxValue-amount)throw new InvalidDataException("Mileage item credit exceeds the wallet range");
        return wallet with {Balance=wallet.Balance+amount};
    }
    public static LocalMileageWallet AddPurchase(LocalMileageWallet wallet,uint award,uint? limit)
    {
        Validate(wallet);
        if(limit is 0 or >int.MaxValue)throw new InvalidDataException("Mileage purchase-source cap is invalid");
        long credit=limit is uint cap?Math.Min(award,Math.Max(0L,(long)cap-wallet.ByCashshop)):award;
        if(credit>int.MaxValue-wallet.Balance)throw new InvalidDataException("Purchase mileage credit exceeds the wallet range");
        // 累计来源仅做统计。到达存档和协议的整数上限后仍按实际金额增加可用余额。
        int total=(int)Math.Min(int.MaxValue,wallet.ByCashshop+credit);
        return wallet with {Balance=wallet.Balance+(int)credit,ByCashshop=total};
    }
    public static LocalMileageWallet Spend(LocalMileageWallet wallet,uint amount)
    {
        Validate(wallet);
        if(amount>wallet.Balance)throw new InvalidDataException("Insufficient mileage for the complete purchase");
        return wallet with {Balance=wallet.Balance-(int)amount};
    }
    public static uint PurchaseAward(uint price,uint percent)
    {
        if(price>int.MaxValue||percent>100)throw new InvalidDataException("Mileage purchase price or rate is invalid");
        return checked((uint)((float)price*percent*0.01f+0.5f));
    }
}
