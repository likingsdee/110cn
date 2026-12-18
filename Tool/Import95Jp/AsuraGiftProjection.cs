using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    private static void ValidateAsuraProjection(ImmutableArray<LocalItemAsset> equipment,LocalSpecialAssetsState state,long created)
    {
        foreach(var item in equipment)
        {
            var a=item.Attributes;var o=a.Epic110Options;
            var view=new LocalBagItemView(item.Slot,item.Template.TemplateId,a.QualitySeed,a.Durability,item.Raw119.ToArray(),true,
                a.Reinforcement,a.Forge,a.VisibleAmplificationType,a.VisibleAmplificationValue,a.Binding)
            {FusionSource=a.Amalgamation?.SourceTemplateId??0,BanTransportStone=a.BanTransportStone,
                Client110Extension=o is null?null:new(o.OptionExp,o.Option0,o.Option1,o.Option2,o.Option3,o.TransferredMask,o.IsMistGear,o.ExtraFlags)};
            byte[] row=Client110AssetsPackets.ItemRow(view);
            if(row.Length!=188||BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(2))!=item.Template.TemplateId
                ||row[10]!=a.Reinforcement||row[19]!=a.AmplificationType
                ||BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(20))!=a.AmplificationValue
                ||BinaryPrimitives.ReadUInt64LittleEndian(row.AsSpan(167))!=(o?.OptionExp??0))
                throw new InvalidDataException("Gift native188 equipment projection differs from complete saved facts");
        }
        LocalSpecialItemView View(LocalSpecialAsset item)
        {
            var a=item.Attributes;var p=item.Pet;
            return new(item.Slot,item.Template.TemplateId,a.QualitySeed,a.Durability,item.Core153.ToArray(),
                item.Avatar is {} av?new(av.Sockets.ToArray(),av.Colors.ToArray(),av.Option):null,
                p is null?null:new LocalCreatureView(item.Template.TemplateId,p.NativeSerial,p.Name,p.Level,p.Exp,p.Satiety,p.ModeFlag,p.Evolution,p.EvolutionProgress,p.TailFlag),
                a.Reinforcement,a.Forge,a.VisibleAmplificationType,a.VisibleAmplificationValue,a.Binding)
            {RuneStone=item.RuneStone is not null,AvatarLifetimeSeconds=a.ExpiresAt is {} end?checked((int)Math.Max(0,end-created)):0};
        }
        foreach(var item in state.Items)
            if(Client110MallGiftPackets.SpecialItemRow188(View(item)).Length!=188)throw new InvalidDataException("Gift special188 projection differs");
        _=Client110MallGiftPackets.AvatarBag188(state.Items.Where(i=>i.Location==1).Select(View).ToArray(),state.AvatarExpansion);
        _=Client110MallGiftPackets.PetBag188(state.Items.Where(i=>i.Location==7).Select(View).ToArray());
        _=Client110MallGiftPackets.RuneBag188(state.Items.Where(i=>i.Location==46).Select(View).ToArray());
        _=Client110MallGiftPackets.AvatarWorn188(state.Items.Where(i=>i.Location==3&&i.Avatar is not null).Select(View).ToArray());
        _=Client110MallGiftPackets.RuneWorn188(state.Items.Where(i=>i.Location==3&&i.Rune is not null).Select(View).ToArray());
    }
}
