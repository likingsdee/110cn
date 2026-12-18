using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private LocalMileagePurchasePolicy? _mileagePolicy;
    public uint MileagePurchaseLimit {get;private set;}
    public uint PurchaseMileage(uint commodity,uint cera)=>LocalServerActivities.Current.Contains(LocalServerActivities.MileageEvent)
        &&_mileagePolicy is {} policy?policy.Award(commodity,cera):0;
    private void PrepareMileage(HashSet<uint> supported,bool isClient110=false)
    {
        string? text=_resources.OptionalText("etc/mileageshop_chn.etc");
        if(text is null)return; // This catalog has no mileage shop or purchase-award owner.
        var policy=LocalMileagePurchasePolicy.Parse(_resources.Text("etc/(r)cerashop.etc"));
        _giftBoxes??=new(_resources);
        LocalItemTemplate Resolve(uint id)
        {
            _giftBoxes.Prepare([id]);
            if(_giftBoxes.Templates.TryGetValue(id,out var template))return template;
            if(isClient110&&TryBuildClient110StackableTemplate(id,allowCashPackage:false) is {} fallback)
            {
                _client110CashTemplates[id]=fallback;
                return fallback;
            }
            throw new InvalidDataException("Mileage product acquisition is incomplete: "+id);
        }
        var catalog=LocalMileageShopCatalog.Parse(text,Resolve,isClient110);
        // Atomic commit: never leave _mileagePolicy active while MileagePurchaseLimit remains 0.
        _mileagePolicy=policy;
        MileagePurchaseLimit=catalog.PurchaseSourceLimit;
        foreach(var offer in catalog.Offers)
        {
            if(_cash.TryAdd(offer.Commodity,offer))supported.Add(offer.TemplateId);
        }
    }
}
