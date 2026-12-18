using Serve100.Game;
using Serve100.Protocol;
using System.Collections.Immutable;

namespace Serve100.Host;

/// <summary>Included inside LocalRevivalModule's existing shared projection gate.</summary>
public static class LocalDungeonDropsModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:43})yield return route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,43),new Handler());
    }
    public static LocalDungeonWireDrop Wire(LocalDungeonGroundDrop drop)
    {
        uint itemId=drop.Reward.Template?.TemplateId??drop.Reward.Artifact?.TemplateId??0;
        bool stackable=drop.Reward.Template?.Kind is LocalItemKind.Stackable or LocalItemKind.WeiyangCompass;
        int? wireExpiresAt=drop.Reward.ExpiresAt is {} expiry
            ? checked((int)expiry)
            : (!drop.Reward.IsGold&&stackable&&LocalFixedExpirationPolicy.ShouldExtendFixedExpiryOnWire(itemId)
                ? checked((int)LocalFixedExpirationPolicy.Client110ExtendedFixedExpirySeconds)
                : null);
        var wire=new LocalDungeonWireDrop(drop.ObjectKey,drop.SceneSlot,
        itemId,drop.Reward.IsGold?drop.Reward.Gold:drop.Reward.ItemCount,
        drop.Reward.IsGold,drop.Reward.QualitySeed,drop.Reward.Durability)
        {IsStackable=stackable,Reinforcement=drop.Reward.Reinforcement,
            AmplificationType=LocalItemAmplificationRules.VisibleType(drop.Reward.AmplificationType),
            AmplificationValue=LocalItemAmplificationRules.VisibleValue(drop.Reward.AmplificationType,drop.Reward.AmplificationValue),
            ExpiresAt=wireExpiresAt,
            Binding=drop.Reward.Template?.InitialSealed==true||drop.Reward.Artifact?.InitialSealed==true?(byte)1:(byte)0};
        if(drop.Reward.Weiyang is null&&drop.Reward.Template is not {Kind:LocalItemKind.WeiyangOdd or LocalItemKind.WeiyangCompass})return wire;
        // Ground is a frozen recipe, not an inventory instance. Use its
        // complete typed grant without allocating or inventing an item UID.
        var grant=LocalWeiyangGroundRewards.ToGrant(drop.Reward);var attributes=grant.Attributes;
        if(LocalWeiyangGroundRewards.IsFragment(grant.Template))return wire;
        bool compass=grant.Template.Kind==LocalItemKind.WeiyangCompass;
        byte[] prefix=LocalAssetsPackets.ItemPrefix(new(drop.SceneSlot,grant.Template.TemplateId,
            compass?grant.Count:attributes.QualitySeed,attributes.Durability,grant.Raw119.ToArray(),Equipment:!compass,Binding:attributes.Binding));
        byte[] raw;
        if(compass)
        {
            var state=attributes.WeiyangCompass??throw new ProtocolException("Ground compass omitted its complete native state");
            raw=LocalWeiyangPackets.FreshCompassRaw(prefix,state.BuffIds().AsSpan(),state.Native8,state.NormalMonsterCount,state.Native10,state.Native12);
        }
        else
        {
            var state=attributes.WeiyangOdd??throw new ProtocolException("Ground odd omitted its complete native state");
            var options=new[]{state.First,state.Second,state.Third,state.Fourth};
            raw=LocalWeiyangPackets.FreshOddRaw(prefix,options.Select(o=>o?.TypeId??0).ToArray(),
                options.Select(o=>unchecked((byte)(o?.Value??0))).ToArray());
        }
        return wire with {Binding=attributes.Binding,NativeItemRaw=raw.ToImmutableArray()};
    }
    internal static ValueTask<RouteResult> ProjectPickupAsync(WirePacket packet,RouteContext context,LocalDungeonPickupOutcome outcome,CancellationToken token,
        LocalAssetsSnapshot? before=null)=>Handler.ProjectAsync(packet,context,outcome,token,before);
    private sealed class Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            // Parsing the first request still precedes collection. A malformed
            // frame cannot consume later requests or become a transaction member.
            _=LocalDungeonDropPackets.ReadPickup(packet.Body);
            if(context.Session.Snapshot.Get<LocalDungeonState>()?.WeiyangEntry is not null)
            {
                var pickup=LocalDungeonDropPackets.ReadPickup(packet.Body);
                var effect=await context.Session.SubmitAsync(new LocalDungeonPickupCommand(pickup.ObjectKey,pickup.CompleteBody),token);
                var outcome=effect.Outcome as LocalDungeonPickupOutcome??throw new ProtocolException("Unexpected Weiyang pickup owner result");
                return await ProjectAsync(packet,context,outcome,token);
            }
            IReadOnlyList<WirePacket> packets=context.DungeonPickups is {} dispatch?await dispatch.CollectAsync():[packet];
            var commands=packets.Select(frame=>LocalDungeonDropPackets.ReadPickup(frame.Body))
                .Select(dto=>new LocalDungeonPickupCommand(dto.ObjectKey,dto.CompleteBody)).ToImmutableArray();
            var before=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var result=await context.Session.SubmitAsync(new LocalDungeonPickupBatchCommand(commands),token);
            var batch=result.Outcome as LocalDungeonPickupBatchOutcome??throw new ProtocolException("Unexpected ground pickup batch owner result");
            if(batch.Items.Length!=packets.Count)throw new ProtocolException("Pickup batch omitted a request result");
            RouteResult? completed=null;
            for(int index=0;index<packets.Count;index++)
            {
                var frame=packets[index];var outcome=batch.Items[index];
                completed=context.DungeonPickups is {} projection
                    ?await projection.ProjectAsync(index,outcome.Assets,()=>ProjectAsync(frame,context,outcome,token,before))
                    :await ProjectAsync(frame,context,outcome,token,before);
                if(outcome.Result!=LocalDungeonPickupStatus.Rejected&&outcome.Assets is {} projected)before=projected;
            }
            return completed!;
        }
        public static async ValueTask<RouteResult> ProjectAsync(WirePacket packet,RouteContext context,
            LocalDungeonPickupOutcome outcome,CancellationToken token,LocalAssetsSnapshot? before=null)
        {
            var dto=LocalDungeonDropPackets.ReadPickup(packet.Body);
            await context.RecordResultAsync("LocalDungeonPickup"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
            {
                outcome.Run.RunId,dto.ObjectKey,outcome.Reason,Revision=outcome.Account.Selected?.Revision,
                Template=outcome.Drop?.Reward.Template?.TemplateId??outcome.Drop?.Reward.Artifact?.TemplateId,Gold=outcome.Drop?.Reward.Gold,Count=outcome.Drop?.Reward.ItemCount,
                Instance=outcome.Granted?.InstanceId??outcome.SpecialGranted?.InstanceId,Slot=outcome.Granted?.Slot??outcome.SpecialGranted?.Slot,UI="NOT_OBSERVED"
            }));
            if(outcome.Result==LocalDungeonPickupStatus.Rejected)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,43,packet.Sequence,
                    LocalDungeonDropPackets.PickupRejected()),token);
                return new("LocalDungeonPickupRejected",outcome.Reason);
            }
            if(outcome.Assets is not {} assets||outcome.Drop is not {} drop)
                throw new ProtocolException("Pickup omitted its committed asset projection");
            // If a duplicate arrives after that item was moved/sold, do not
            // resurrect its historical inventory row. Always replace with the
            // current complete bag following the ground-object acknowledgement.
            bool personalDrop=outcome.Result==LocalDungeonPickupStatus.Accepted&&drop.Reward.Weiyang is not null;
            bool ordinaryDelta=outcome.Result==LocalDungeonPickupStatus.Accepted&&before?.BelongsTo(outcome.Account)==true
                &&before.Revision<=assets.Revision&&before.AccountRevision<=assets.AccountRevision
                &&drop.Reward.Weiyang is null&&drop.Reward.Template is {AccountCommonInventory:false} ordinary
                &&(ordinary.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment or LocalItemKind.Stackable)
                &&!outcome.GrantedRows.IsDefaultOrEmpty&&outcome.GrantedRows.All(row=>row.Location==0)
                &&LocalItemRules.BagLocation(ordinary)==0;
            var identities=outcome.GrantedRows.Select(row=>row.InstanceId).ToHashSet();
            var packets=new List<(byte Class,ushort Opcode,byte[] Body)>{(1,43,LocalDungeonDropPackets.PickupAccepted())};
            // NOTI39 is an increment/ground feedback, not an absolute snapshot.
            // Once the native object is gone, its gold reader falls back to a
            // 19-byte absent-object branch. Do not replay a55-byte gold update.
            if(outcome.Result==LocalDungeonPickupStatus.Accepted)
            {
                // The native pickup acknowledgement reports the ordinary
                // category's first slot if a legacy committed stack remains
                // in a client quick position (3..8). The inventory delta
                // below still carries the committed real slot.
                ushort destination=outcome.Granted?.Slot??outcome.SpecialGranted?.Slot??0;
                if(outcome.Granted is {} granted&&drop.Reward.Template is {Kind:LocalItemKind.Stackable,AccountCommonInventory:false} stackTemplate
                    &&granted.Slot<LocalItemRules.BagFirstSlot(stackTemplate))
                    destination=LocalItemRules.BagFirstSlot(stackTemplate);
                packets.Add((0,39,LocalDungeonDropPackets.PickupResult(Wire(drop),outcome.Account.Selected!.Id,destination)));
            }
            if(ordinaryDelta)
            {
                // Include every split stack and any old quick slot removed by
                // canonical pickup placement, including relocated unchanged stacks.
                foreach(var body in LocalInventoryAcquisitionModule.Delta(before!,assets,refreshWallets:false))
                    packets.Add((0,14,body));
            }
            else if(!personalDrop)
            {
                var updates=LocalItemRules.All(assets).Where(row=>row.Location==0&&identities.Contains(row.InstanceId))
                    .OrderBy(row=>row.Slot).Select(LocalAssetsModule.ItemView).ToArray();
                packets.Add((0,14,LocalAssetsPackets.OrdinaryBagUpdate(drop.Reward.IsGold?checked((uint)assets.Gold):null,updates)));
            }
            if(drop.Reward.Artifact is not null)
                packets.Add((0,13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,assets)));
            if(drop.Reward.Template is {} template&&LocalMedalInventory.IsMedal(template))
            {
                packets.Add((0,14,LocalMedalPackets.Inventory(assets.Items.Where(row=>row.Location==LocalMedalInventory.Location
                    &&identities.Contains(row.InstanceId)).Select(LocalAssetsModule.ItemView).ToArray())));
                packets.Add((0,13,LocalAssetsModule.MedalPacket(assets)));
            }
            if(drop.Reward.Template is {Kind:LocalItemKind.WeiyangOdd or LocalItemKind.WeiyangCompass} item)
            {
                byte location=LocalWeiyangAssetRules.Inventory(item);
                var changed=personalDrop?assets.Items.Where(row=>row.Location==location&&row.Template==item
                    &&identities.Contains(row.InstanceId)&&LocalWeiyangGroundRewards.GrantDestination(item,location,row.Slot))
                    .OrderBy(row=>row.Slot).ToArray():[];
                bool odd=item.Kind==LocalItemKind.WeiyangOdd;
                if(changed.Length>0&&changed.Length==outcome.GrantedRows.Length)
                {
                    var rows=changed.Select(row=>odd?LocalWeiyangProjection.OddRow(row):LocalWeiyangProjection.CompassRow(row)).ToArray();
                    packets.Add((0,14,LocalWeiyangPackets.ItemRows(location,rows)));
                }
                else
                {
                    packets.Add((0,13,odd?LocalWeiyangProjection.OddInventory(assets):LocalWeiyangProjection.CompassInventory(assets)));
                    if(odd&&LocalWeiyangProjection.HasWorn(assets))
                    {
                        packets.Add((0,2,LocalActorProjection.Mode1(context,LocalEntryModule.View(outcome.Account.Selected!),true,assets)));
                        foreach(var row in LocalSpecialAssetsModule.RuneRefresh(outcome.Account.Selected!))packets.Add((0,row.Opcode,row.Body));
                    }
                }
            }
            if(drop.Reward.Template is {} fragment&&LocalWeiyangGroundRewards.IsFragment(fragment))
                packets.Add((0,13,LocalAssetsModule.CommonInventoryPacket(assets)));
            // Gold changes only its absolute wallet row. Replacing the entire
            // ordinary bag here destroys and recreates unrelated client items.
            // Replay retains the complete current projection for recovery.
            if(!personalDrop&&!ordinaryDelta&&(outcome.Result!=LocalDungeonPickupStatus.Accepted||!drop.Reward.IsGold))
                packets.Add((0,13,LocalAssetsModule.BagPacket(assets)));
            var frames=packets.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            return new("LocalDungeonPickup"+outcome.Result,outcome.Reason);
        }
    }
}
