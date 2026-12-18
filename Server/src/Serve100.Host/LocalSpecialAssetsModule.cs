using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalSpecialAssetsModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,Action<IEnumerable<uint>>? prepareClones=null)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:19}
                ?new(route.Key,new MoveHandler(route.Value,prepareClones)):route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:143 or 120}
                    ?new(route.Key,new ProjectionHandler(route.Value)):route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1651),new RuneSocketHandler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1652),new RuneSocketHandler());
    }
    // Pure adapter: root builds ordinary/stat facts first. This method never calls root View and cannot recurse.
    public static LocalCharacterView Decorate(LocalCharacter c,LocalCharacterView basic)
    {
        var state=c.Gameplay.SpecialAssets;LocalSpecialAssetsRules.Validate(state);
        var ordinary=basic.Worn.Where(r=>r.Slot>11 && r.Slot is not (>=27 and <=29)).ToList();
        if(ordinary.Count==0)ordinary.AddRange(c.Worn.Select(LocalAssetsModule.EquipmentView));
        if(ordinary.All(r=>r.Slot!=12) && basic.Weapon is {} weapon)ordinary.Add(new(12,weapon.TemplateId,weapon.QualitySeed,weapon.Durability,new byte[119]));
        var worn=state.Items.Where(r=>r.Location==3 && r.Template.Kind!=LocalSpecialItemKind.Pet).Select(EquipmentView);
        uint[]? equippedRunes=null;
        foreach(var row in state.Items)
        {
            if(row.Location==46 && row.Slot is >=320 and <=328 && row.Template.Kind==LocalSpecialItemKind.RuneStone)
            {
                if(equippedRunes is null)
                {
                    equippedRunes=new uint[9];
                    Array.Fill(equippedRunes,uint.MaxValue);
                }
                equippedRunes[row.Slot-320]=row.Template.TemplateId;
            }
        }
        var pet=state.Items.SingleOrDefault(r=>r.Location==3 && r.Slot==26 && r.Template.Kind==LocalSpecialItemKind.Pet);
        var skin=state.Items.SingleOrDefault(r=>r.Location==3 && r.Slot==33 && r.Template.Kind==LocalSpecialItemKind.Pet);
        return basic with {Worn=ordinary.Concat(worn).OrderBy(r=>r.Slot).ToArray(),EquippedRunes=equippedRunes??[],Pet=pet is null?null:CreatureView(pet,true),
            PetSkin=skin is null?null:CreatureView(skin),
            Skills=LocalSkillStyles.Page(c.Gameplay,0).Skills.Select(s=>new LocalActorSkillView(s.Slot,s.Id,s.Level)).ToArray(),
            SecondSkills=c.Gameplay.SkillStyles is null?null:LocalSkillStyles.Page(c.Gameplay,1).Skills.Select(s=>new LocalActorSkillView(s.Slot,s.Id,s.Level)).ToArray(),
            SkillStyle=LocalSkillStyles.NativeIndex(c.Gameplay),
            NameTag=LocalCashNameTagRules.Project(c.Gameplay,DateTimeOffset.UtcNow) is {} tag
                ?new LocalNameTagView(tag.TemplateId,checked((uint)tag.ExpiresAt)):null};
    }
    private static byte[] ProjectedCore153(LocalSpecialAsset row)
    {
        var raw=row.Core153.ToArray();
        bool suppressed=LocalFixedExpirationPolicy.IsLegacyFixedExpiry(row);
        if(suppressed&&raw.Length>=60)Array.Clear(raw,56,4);
        if(raw.Length>=60)
        {
            uint current=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(56,4));
            uint resolved=LocalFixedExpirationPolicy.ResolveWireExpiry(row.Template.TemplateId,current,suppressed);
            if(resolved!=current)
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(56,4),resolved);
        }
        return raw;
    }
    public static LocalEquipmentView EquipmentView(LocalSpecialAsset row)=>EquipmentView(row,DateTimeOffset.UtcNow);
    public static LocalEquipmentView EquipmentView(LocalSpecialAsset row,DateTimeOffset now)
    {
        if(row.Template.Kind==LocalSpecialItemKind.Pet)throw new InvalidDataException("Creature belongs to the dedicated actor endpoint");
        return new(checked((byte)row.Slot),row.Template.TemplateId,row.Attributes.QualitySeed,DisplayDurability(row),ProjectedCore153(row).AsSpan(0,119).ToArray())
        {Reinforcement=row.Attributes.Reinforcement,Forge=row.Attributes.Forge,AmplificationType=row.Attributes.VisibleAmplificationType,
            AmplificationValue=row.Attributes.VisibleAmplificationValue,AvatarSockets=row.Avatar?.Sockets.ToArray()??[],AvatarColors=row.Avatar?.Colors.ToArray()??[],
            AvatarLifetimeSeconds=row.Avatar is null?0:AvatarRemainingSeconds(row,now.ToUnixTimeSeconds()),
            LinkedTemplateId=row.Template.WornSlot<=10&&row.Avatar is {Option:<uint.MaxValue} avatar?avatar.Option:0};
    }
    // Native038EECA7 ->03AEA491/4D9 ->03ACAE35 treats artifact Core0B as a period,
    // not ordinary durability. Only complete permanent facts may suppress that display.
    private static ushort DisplayDurability(LocalSpecialAsset row)=>row.Template.Kind==LocalSpecialItemKind.PetArtifact
        &&row.Artifact is not null&&LocalFixedExpirationPolicy.EffectiveExpiry(row) is null&&LocalFixedExpirationPolicy.EffectiveResourceExpiration(row.Template) is null
        &&(LocalFixedExpirationPolicy.DisableAllItemExpirations||row.Template.RelativeLifetimeSeconds==0&&!row.Template.DailyDeletion&&row.Template.WeeklyDeletionDay is null)
        &&row.Core153.Length==153&&(LocalFixedExpirationPolicy.IsLegacyFixedExpiry(row)||System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(row.Core153.AsSpan(56,4))==0)
            ?(ushort)0:row.Attributes.Durability;
    public static LocalCreatureView CreatureView(LocalSpecialAsset row,bool display=false,ILocalPetNameCatalog? names=null)
    {
        var p=row.Pet??throw new InvalidDataException("Creature lacks its complete typed detail");
        int remaining=LocalFixedExpirationPolicy.EffectiveExpiry(row) is {} expiry
            ?checked((int)Math.Clamp(expiry-DateTimeOffset.UtcNow.ToUnixTimeSeconds(),0,int.MaxValue)):-1;
        // TownDisplay in the legacy snapshot has no request owner and defaults false for every account.
        // Project the equipped, unexpired creature; never turn that dormant field into a universal hide switch.
        string nickname=names?.DefaultName(row.Template.TemplateId,row.Template.ResourceHash) is {} defaultName && p.Name==defaultName?"":p.Name;
        return new(row.Template.TemplateId,p.NativeSerial,nickname,p.Level,p.Exp,p.Satiety,p.ModeFlag,p.Evolution,p.EvolutionProgress,p.TailFlag,
            display&&remaining!=0,ProjectedCore153(row).AsSpan(0,119).ToArray(),remaining);
    }
    public static LocalSpecialItemView ItemView(LocalSpecialAsset row)=>ItemView(row,DateTimeOffset.UtcNow);
    public static int AvatarRemainingSeconds(LocalSpecialAsset row,long now)=>LocalFixedExpirationPolicy.EffectiveExpiry(row) is {} expiry
        ?expiry<=now?-1:checked((int)Math.Min(expiry-now,int.MaxValue)):0;
    public static LocalSpecialItemView ItemView(LocalSpecialAsset row,DateTimeOffset now)=>new(row.Slot,row.Template.TemplateId,row.Attributes.QualitySeed,DisplayDurability(row),ProjectedCore153(row),
        row.Avatar is {} avatar?new(avatar.Sockets.ToArray(),avatar.Colors.ToArray(),avatar.Option):null,row.Pet is null?null:CreatureView(row),
        row.Attributes.Reinforcement,row.Attributes.Forge,row.Attributes.VisibleAmplificationType,row.Attributes.VisibleAmplificationValue,row.Attributes.Binding)
        {RuneStone=row.Template.Kind==LocalSpecialItemKind.RuneStone,AvatarLifetimeSeconds=row.Avatar is null?0:AvatarRemainingSeconds(row,now.ToUnixTimeSeconds())};
    // Every body is built before sending. Root can compose this with ordinary assets, actor, skills and scene restoration.
    public static byte[] PetBagPacket(LocalCharacter c,LocalAssetsSnapshot assets)=>LocalSpecialAssetsPackets.PetBag(
        c.Gameplay.SpecialAssets.Items.Where(r=>r.Location==7).Select(ItemView).ToArray(),
        assets.Items.Where(r=>r.Location==7&&r.Template.PetConsumable).Select(LocalAssetsModule.ItemView).ToArray());
    public static byte[] RuneBagPacket(LocalCharacter c)=>LocalRuneAssetsPackets.Bag(c.Gameplay.SpecialAssets.Items
        .Where(r=>r.Location==46 && r.Template.Kind is LocalSpecialItemKind.RuneTotem or LocalSpecialItemKind.RuneStone).Select(ItemView).ToArray());
    public static byte[] RuneWornPacket(LocalCharacter c)=>LocalRuneAssetsPackets.Worn(c.Gameplay.SpecialAssets.Items
        .Where(r=>r.Location==3&&r.Template.Kind==LocalSpecialItemKind.RuneTotem).Select(ItemView).ToArray());
    public static bool HasRuneRows(LocalCharacter c)=>c.Gameplay.SpecialAssets.Items.Any(r=>r.Rune is not null||r.RuneStone is not null);
    // The launcher suppresses the actor rune vector; the native actor reader then
    // rebuilds talisman associations from an empty vector. Reapply the committed
    // list46/socket rows after every actor update so skill effects stay bound.
    // These packets have no actor ID and may only be sent to the character's owner.
    public static (ushort Opcode,byte[] Body)[] RuneRefresh(LocalCharacter c)=>HasRuneRows(c)
        ?[(13,RuneBagPacket(c)),(14,RuneWornPacket(c))]:[];
    private static byte[] AvatarBag(LocalSpecialAssetsState state)=>LocalSpecialAssetsPackets.AvatarBag(
        state.Items.Where(r=>r.Location==1).Select(ItemView).ToArray(),state.AvatarExpansion);
    private static byte[] AvatarWorn(LocalSpecialAssetsState state)=>LocalSpecialAssetsPackets.AvatarWorn(
        state.Items.Where(r=>r.Location==3&&r.Avatar is not null).Select(ItemView).ToArray());
    private static byte[] Creatures(LocalSpecialAssetsState state,ILocalPetNameCatalog? names)=>LocalSpecialAssetsPackets.Creatures(
        state.Items.Where(r=>r.Pet is not null).Select(r=>CreatureView(r,state.TownDisplay,names)).ToArray());
    private static byte[] ArtifactWorn(LocalSpecialAssetsState state)=>LocalSpecialAssetsPackets.ArtifactWorn(
        state.Items.Where(r=>r.Location==3&&r.Artifact is not null).Select(ItemView).ToArray());
    public static byte[] PetWornPacket(LocalCharacter c)
    {
        var rows=c.Gameplay.SpecialAssets.Items;
        var pet=rows.SingleOrDefault(r=>r.Location==3&&r.Slot==26&&r.Pet is not null);
        var skin=rows.SingleOrDefault(r=>r.Location==3&&r.Slot==33&&r.Pet is not null);
        return LocalSpecialAssetsPackets.PetWorn(pet is null?null:ItemView(pet),skin is null?null:ItemView(skin),c.Gameplay.PetSkinUnlocked);
    }
    public static (ushort Opcode,byte[] Body)[] BuildProjection(LocalCharacter c,LocalAssetsSnapshot assets,ILocalPetNameCatalog? names=null)
    {
        var state=c.Gameplay.SpecialAssets;LocalSpecialAssetsRules.Validate(state);
        (ushort Opcode,byte[] Body)[] packets=[(13,AvatarBag(state)),(13,PetBagPacket(c,assets)),(105,Creatures(state,names)),
            (14,ArtifactWorn(state)),(14,PetWornPacket(c)),(14,AvatarWorn(state))];
        return state.Items.Any(r=>r.Rune is not null||r.RuneStone is not null)?packets.Concat(new (ushort Opcode,byte[] Body)[]
            {(13,RuneBagPacket(c)),(14,RuneWornPacket(c))}).ToArray():packets;
    }
    private sealed class ProjectionHandler(IFrameHandler inner) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot.Get<LocalAccountSnapshot>();var result=await inner.HandleAsync(packet,context,token);var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(before is not {Phase:LocalEntryPhase.Selected,Selected:{} prior}
                || account is not {Selected:{} character} || before.OwnerGuid!=account.OwnerGuid || before.Epoch!=account.Epoch || prior.Id!=character.Id)return result;
            if(!LocalAssetsModule.IsInitialInventoryProjection(result,account,context.Session.Snapshot.Get<LocalChannelState>()))return result;
            var read=await context.Session.SubmitAsync(new LocalSpecialAssetsReadCommand(),token);
            if(read.Outcome is not LocalSpecialAssetsOutcome {Result:LocalSpecialAssetsStatus.Projected,Assets:{} assets} projected)throw new ProtocolException("Special town projection lost its account lease");
            account=projected.Account;character=account.Selected!;
            foreach(var body in BuildProjection(character,assets,context.PetNames))await Notice(context,packet.Sequence,body.Opcode,body.Body,token);
            if((prior.Gameplay.SpecialAssets.Items.Any(r=>r.Rune is not null||r.RuneStone is not null)
                ||account.Characters.Any(c=>c.Gameplay.SpecialAssets.Items.Any(r=>r.Rune is not null||r.RuneStone is not null)))
                &&!character.Gameplay.SpecialAssets.Items.Any(r=>r.Rune is not null||r.RuneStone is not null))
            {
                await Notice(context,packet.Sequence,13,RuneBagPacket(character),token);
                await Notice(context,packet.Sequence,14,RuneWornPacket(character),token);
            }
            await LocalCommerceModule.ProjectMailboxAsync(context,packet.Sequence,account,token,reset:true);
            return result;
        }
    }
    private sealed class RuneSocketHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalRuneSocketCommand command;
            if(packet.Opcode==1651)
            {var dto=LocalRuneSocketPackets.ReadEquip(packet.Body);command=new LocalRuneEquipCommand(packet.Sequence,dto.Socket,dto.SourceSlot,dto.TemplateId);}
            else command=new LocalRuneUnequipCommand(packet.Sequence,LocalRuneSocketPackets.ReadUnequip(packet.Body));
            var effect=await context.Session.SubmitAsync(command,token);
            var outcome=effect.Outcome as LocalSpecialAssetsOutcome??throw new ProtocolException("Rune socket owner omitted its result");
            await context.RecordResultAsync("LocalRuneSocket"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {packet.Opcode,command.Socket,outcome.Reason,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalSpecialAssetsStatus.LeaseLost)throw new ProtocolException("Rune socket owner is retired");
            bool accepted=outcome.Result is LocalSpecialAssetsStatus.Moved or LocalSpecialAssetsStatus.Replayed;
            if(!accepted&&outcome.Result is not (LocalSpecialAssetsStatus.Rejected or LocalSpecialAssetsStatus.PersistenceFailure))
                throw new ProtocolException("Unexpected rune socket outcome");
            if(accepted)
            {
                var c=outcome.Account.Selected??throw new ProtocolException("Rune socket omitted its committed character");
                // Native ACK refreshes effects from the authoritative329-slot inventory and releases pending.
                var bag=RuneBagPacket(c);var worn=RuneWornPacket(c);
                await Notice(context,packet.Sequence,13,bag,token);await Notice(context,packet.Sequence,14,worn,token);
            }
            byte[] reply=accepted?(packet.Opcode==1651?LocalRuneSocketPackets.Equipped(command.Socket):LocalRuneSocketPackets.Unequipped(command.Socket))
                :LocalRuneSocketPackets.Rejected();
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,reply),token);
            return new("LocalRuneSocket"+outcome.Result,outcome.Reason);
        }
    }
    private sealed class MoveHandler(IFrameHandler ordinary,Action<IEnumerable<uint>>? prepareClones) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalAssetsPackets.ReadMove(packet.Body);var request=new LocalAssetMove(packet.Sequence,dto.SourceList,dto.SourceSlot,dto.SourceInstance,dto.Count,
                dto.DestinationList,dto.DestinationSlot,dto.DestinationInstance,dto.DestinationStack,dto.ActorIndex,dto.State0,dto.State1);
            if(!LocalSpecialMoveRules.IsSpecialRoute(request))return await ordinary.HandleAsync(packet,context,token);
            if(prepareClones is not null)
            {
                var rows=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.SpecialAssets.Items??[];
                var endpoints=rows.Where(x=>x.Avatar is not null&&x.Template.WornSlot<=10&&
                    (x.Location==(request.SourceList==17?3:request.SourceList)&&x.Slot==request.SourceSlot
                    ||x.Location==(request.DestinationList==17?3:request.DestinationList)&&x.Slot==request.DestinationSlot)).ToArray();
                var ids=endpoints.SelectMany(x=>new[]{x.Template.TemplateId,x.Avatar!.Option}).Where(x=>x!=0).Distinct().ToArray();
                try{await Task.Run(()=>prepareClones(ids),token);}
                catch(InvalidDataException ex)
                {await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,19,packet.Sequence,LocalAssetsPackets.MoveRejected(dto.SourceList,dto.DestinationList)),token);return new("LocalSpecialAssetsRejected",ex.Message);}
            }
            var prior=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
            var effect=await context.Session.SubmitAsync(new LocalSpecialAssetsMoveCommand(request),token);
            var result=effect.Outcome as LocalSpecialAssetsOutcome??throw new ProtocolException("Special owner returned an unexpected result");
            await context.RecordResultAsync("LocalSpecialAssets"+result.Result,System.Text.Json.JsonSerializer.Serialize(new{result.Reason,
                Character=result.Account.Selected?.Id,Revision=result.Account.Selected?.Revision,request.SourceList,request.SourceSlot,request.DestinationList,request.DestinationSlot,ClientUI="NOT_OBSERVED"}));
            if(result.Result==LocalSpecialAssetsStatus.LeaseLost)throw new ProtocolException("Special asset owner is retired");
            if(result.Result is LocalSpecialAssetsStatus.Rejected or LocalSpecialAssetsStatus.PersistenceFailure)
            {await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,19,packet.Sequence,LocalAssetsPackets.MoveRejected(dto.SourceList,dto.DestinationList)),token);return new("LocalSpecialAssets"+result.Result,result.Reason);}
            if(result.Result is not (LocalSpecialAssetsStatus.Moved or LocalSpecialAssetsStatus.Replayed) || result.Move is not {} move || result.Assets is not {} assets)
                throw new ProtocolException("Special move omitted its committed complete projection");
            var c=result.Account.Selected!;var state=c.Gameplay.SpecialAssets;
            if(move.SourceList==move.DestinationList&&move.SourceList is 1 or 7 or 46)
            {
                byte[] bag=move.SourceList switch
                {
                    1=>AvatarBag(state),
                    7=>PetBagPacket(c,assets),
                    _=>RuneBagPacket(c)
                };
                await Ack();
                await Notice(context,packet.Sequence,13,bag,token);
                if(move.SourceList==46)await Notice(context,packet.Sequence,14,RuneWornPacket(c),token);
                if(move.SourceList==7)await Notice(context,packet.Sequence,105,Creatures(state,context.PetNames),token);
                return new("LocalSpecialAssets"+result.Result);
            }
            var view=LocalEntryModule.View(c);
            bool rune=move.SourceList==46||move.DestinationList==46||move.SourceList==3&&move.SourceSlot is >=34 and <=36
                ||move.DestinationList==3&&move.DestinationSlot is >=34 and <=36;
            // A talisman move does not change the ordinary bag. Rebuilding list0 here
            // invalidates native consumable references while the move callback is pending.
            var notices=new List<(ushort Opcode,byte[] Body)>();
            if(!rune)notices.Add((13,LocalAssetsModule.BagPacket(assets)));
            bool pet=move.SourceList==3&&move.SourceSlot is 26 or 33 || move.DestinationList==3&&move.DestinationSlot is 26 or 33;
            bool avatar=move.SourceList==1||move.DestinationList==1
                ||move.SourceList is 3 or 17&&move.SourceSlot<=11||move.DestinationList is 3 or 17&&move.DestinationSlot<=11;
            if(pet||move.SourceList==7||move.DestinationList==7)
            {
                notices.Add((13,PetBagPacket(c,assets)));notices.Add((14,ArtifactWorn(state)));
                notices.Add((14,PetWornPacket(c)));notices.Add((105,Creatures(state,context.PetNames)));
            }
            if(avatar){notices.Add((13,AvatarBag(state)));notices.Add((14,AvatarWorn(state)));}
            notices.Add((2,LocalActorProjection.Mode1(context,view,true)));
            if(rune||HasRuneRows(c))
            {notices.Add((13,RuneBagPacket(c)));notices.Add((14,RuneWornPacket(c)));}
            await Ack();
            foreach(var body in notices)await Notice(context,packet.Sequence,body.Opcode,body.Body,token);
            if(avatar||pet)await LocalTownAppearance.SendMoveAsync(context,request,prior,view,result.Result==LocalSpecialAssetsStatus.Replayed,token);
            return new("LocalSpecialAssets"+result.Result);
            ValueTask Ack()=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,19,packet.Sequence,
                LocalAssetsPackets.MoveAccepted(move.SourceList,move.SourceSlot,move.Count,move.DestinationList,move.DestinationSlot)),token);
        }
    }
    private static ValueTask Notice(RouteContext context,ushort sequence,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
}
