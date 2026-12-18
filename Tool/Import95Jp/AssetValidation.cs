using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    private static void AssetPacketTest(AssetSupplement plan)
    {
        foreach(var c in plan.Placed.Where(c=>c.Ordinary is not null))
        {
            var r=c.Ordinary!;var a=r.Attributes;
            var view=new LocalBagItemView(r.Slot,r.Template.TemplateId,r.Template.Kind==LocalItemKind.Stackable?r.Count:a.QualitySeed,a.Durability,r.Raw119.ToArray(),
                r.Template.Kind!=LocalItemKind.Stackable,a.Reinforcement,a.Forge,a.VisibleAmplificationType,a.VisibleAmplificationValue,a.Binding)
                {Emblem=LocalEmblemRules.IsEmblem(r.Template),EpicExchangeInstance=a.EpicExchangeInstance,DisjointRestricted=a.DisjointRestricted};
            if(Client110AssetsPackets.ItemRow(view).Length!=188)throw new InvalidDataException("Ordinary 110 row size differs");
        }
        LocalSpecialItemView View(LocalSpecialAsset r)
        {
            var a=r.Attributes;var p=r.Pet;
            return new(r.Slot,r.Template.TemplateId,a.QualitySeed,a.Durability,r.Core153.ToArray(),
                r.Avatar is {} av?new(av.Sockets.ToArray(),av.Colors.ToArray(),av.Option):null,
                p is null?null:new LocalCreatureView(r.Template.TemplateId,p.NativeSerial,p.Name,p.Level,p.Exp,p.Satiety,p.ModeFlag,p.Evolution,p.EvolutionProgress,p.TailFlag),
                a.Reinforcement,a.Forge,a.VisibleAmplificationType,a.VisibleAmplificationValue,a.Binding)
                {RuneStone=r.RuneStone is not null,AvatarLifetimeSeconds=a.ExpiresAt is {} end?checked((int)Math.Max(0,end-plan.Created)):0};
        }
        foreach(var u in plan.Updates.Where(u=>u.After.Table=="local_entry_characters"))
        {
            var state=JsonSerializer.Deserialize<LocalGameplayProfile>(Blob(u.After,"gameplay_json"))!.SpecialAssets;
            foreach(var r in state.Items)if(Client110MallGiftPackets.SpecialItemRow188(View(r)).Length!=188)throw new InvalidDataException("Special 110 row size differs");
            _=Client110MallGiftPackets.AvatarBag188(state.Items.Where(r=>r.Location==1).Select(View).ToArray(),state.AvatarExpansion);
            _=Client110MallGiftPackets.PetBag188(state.Items.Where(r=>r.Location==7).Select(View).ToArray());
            _=Client110MallGiftPackets.RuneBag188(state.Items.Where(r=>r.Location==46).Select(View).ToArray());
            _=Client110MallGiftPackets.AvatarWorn188(state.Items.Where(r=>r.Location==3&&r.Avatar is not null).Select(View).ToArray());
            _=Client110MallGiftPackets.RuneWorn188(state.Items.Where(r=>r.Location==3&&r.Rune is not null).Select(View).ToArray());
        }
        try{ValidateSupplement(plan with {Placed=plan.Placed.Concat([plan.Placed[0]]).ToList()});throw new Exception("Duplicate UID accepted");}
        catch(InvalidDataException){}
        var character=plan.Updates.First(u=>u.Before.Table=="local_entry_characters");
        var corrupt=character with {After=Replace(character.After,("gold",Number(character.After,"gold")+1))};
        try{ValidateSupplement(plan with {Updates=plan.Updates.Select(u=>u==character?corrupt:u).ToList()});throw new Exception("Unrelated wallet change accepted");}
        catch(InvalidDataException){}
        Console.WriteLine($"PASS {plan.Placed.Count} complete instances, actual 110 row/container packet builders, preserved gameplay/mail, duplicate UID and unrelated wallet rejection");
    }
}
