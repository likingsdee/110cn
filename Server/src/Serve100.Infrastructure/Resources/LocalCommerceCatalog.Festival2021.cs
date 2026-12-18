using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private bool _festival2021Prepared;

    /// <summary>Bind the restored annual quotes before sessions are admitted.</summary>
    public int Prepare2021FestivalBonuses()
    {
        Ready();
        if(_festival2021Prepared)return _cash.Values.Count(offer=>offer.FestivalBonus is not null);
        var spring=ImmutableArray.CreateBuilder<LocalFestivalPurchaseBonusThreshold>();
        spring.Add(new(1,[new(490708001,1)]));
        for(uint round=0;round<3;round++)
            for(uint purchase=2;purchase<=10;purchase++)
                spring.Add(new(round*10+purchase,[new(490708000+purchase,1)]));
        var springDefinition=new LocalFestivalPurchaseBonusDefinition(20211,spring.ToImmutable())
            {Tail=new(31,[new(490708019,1)])};
        var labor=Enumerable.Range(1,6).Select(number=>new LocalFestivalPurchaseBonusThreshold((uint)number,
            [new((uint)(490708659+number),1)])).ToImmutableArray();
        // Six distinct purchase rewards survive. Their outer boxes retain the
        // original treasure-box grants; no unproved second cycle is invented.
        var laborDefinition=new LocalFestivalPurchaseBonusDefinition(20215,labor);
        var summerDefinition=new LocalFestivalPurchaseBonusDefinition(20217,[new(1,[new(490709188,1)])]);
        var autumn=Enumerable.Range(1,10).Select(number=>new LocalFestivalPurchaseBonusThreshold((uint)number,
            [new((uint)(490709641+number),1)])).ToImmutableArray();
        var autumnDefinition=new LocalFestivalPurchaseBonusDefinition(20219,autumn)
            {Tail=new(11,[new(490709629,100)])};
        var bySource=new Dictionary<uint,LocalFestivalPurchaseBonusDefinition>
        {
            [490708020]=springDefinition,[490708021]=springDefinition,
            [490708666]=laborDefinition,[490709151]=summerDefinition,[490709585]=autumnDefinition
        };
        var applicable=_cash.Values.Where(offer=>bySource.ContainsKey(offer.TemplateId)).ToArray();
        uint[] rewards=applicable.Select(offer=>bySource[offer.TemplateId]).Distinct()
            .SelectMany(definition=>definition.Thresholds.SelectMany(row=>row.Rewards)
                .Concat(definition.Tail?.Rewards??[])).Select(reward=>reward.TemplateId).Distinct().ToArray();
        _giftBoxes??=new(_resources);
        _giftBoxes.Prepare(rewards);
        foreach(uint id in rewards)
            if(!_giftBoxes.Templates.TryGetValue(id,out var template)||!LocalItemRules.ValidTemplate(template))
                throw new InvalidDataException($"Annual2021 purchase reward {id} has no complete acquisition template");
        foreach(var offer in applicable)
        {
            var updated=offer with {FestivalBonus=bySource[offer.TemplateId]};
            LocalFestivalPurchaseBonusRules.RequireOffer(updated);
            _cash[offer.Commodity]=updated;
        }
        _festival2021Prepared=true;
        return applicable.Length;
    }
}
