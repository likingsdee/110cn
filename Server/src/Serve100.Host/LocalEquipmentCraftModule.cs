using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalEquipmentCraftModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(Action<IEnumerable<uint>>? prepare=null)
    {
        foreach(ushort opcode in new ushort[]{80,430,272,205,1734,1538,1722,1847,1902,LocalEpicExchangePackets.Opcode,LocalEquipmentAmalgamationPackets.Opcode,
            LocalEquipmentAttributeChangePackets.Opcode,LocalEquipmentSeparationPackets.Opcode,1854,1855,1921,1922,LocalMythologyTransformPackets.Opcode})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(opcode,prepare));
    }
    private sealed class Handler(ushort opcode,Action<IEnumerable<uint>>? prepare) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalEquipmentCraftCommand command;
            try{command=Parse(packet);}catch(ProtocolException ex)
            {await Send(1,opcode,Rejected(Error()));return new("LocalEquipmentCraftRejected",ex.Message);}
            if(opcode is 1847 or 1902 or LocalEquipmentAttributeChangePackets.Opcode or LocalEquipmentInheritancePackets.Opcode or LocalMythologyTransformPackets.Opcode or LocalEpicExchangePackets.Opcode)
                command=command with {NativeRequestPosition=context.NativeRequestPosition,NativeRequestIsNew=context.NativeRequestIsNew};
            if(opcode==272 && command.Method==LocalEquipmentCraftMethod.Enchant
                && (command.List==7 || command.List==3&&command.Slot==26))
            {
                var snapshot=context.Session.Snapshot;var snapshotAssets=snapshot.Get<LocalAssetsSnapshot>();
                if(prepare is not null && snapshotAssets is not null
                    && LocalItemRules.All(snapshotAssets).FirstOrDefault(row=>row.Location==0&&row.Slot==command.SourceSlot) is {} source)
                {
                    try{token.ThrowIfCancellationRequested();prepare([source.Template.TemplateId]);token.ThrowIfCancellationRequested();}
                    catch(Exception ex) when(ex is InvalidDataException or IOException)
                    {await Send(1,opcode,Rejected(Error()));return new("LocalPetEnchantRejected",ex.Message);}
                }
                var use=new LocalPetEnchantCommand(command.Sequence,command.List,command.Slot,command.SourceList,command.SourceSlot,command.Selection);
                var petEffect=await context.Session.SubmitAsync(use,token);
                var petOutcome=petEffect.Outcome as LocalPetEnchantOutcome??throw new ProtocolException("Pet enchant owner omitted its result");
                await context.RecordResultAsync("LocalPetEnchant"+petOutcome.Status,System.Text.Json.JsonSerializer.Serialize(new
                    {command.List,command.Slot,command.SourceList,command.SourceSlot,petOutcome.Reason,
                        Character=petOutcome.Account.Selected?.Id,Revision=petOutcome.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
                if(petOutcome.Result==LocalPetEnchantStatus.LeaseLost)throw new ProtocolException("Pet enchant owner is retired");
                if(petOutcome.Result is not (LocalPetEnchantStatus.Used or LocalPetEnchantStatus.Replay)
                    || petOutcome.Assets is not {} petAssets || petOutcome.Account.Selected is not {} petCharacter)
                {await Send(1,opcode,Rejected(Error()));return new("LocalPetEnchantRejected",petOutcome.Reason);}
                byte[] ordinaryBag=LocalAssetsModule.BagPacket(petAssets);
                byte[] petProjection=command.List==7?LocalSpecialAssetsModule.PetBagPacket(petCharacter,petAssets)
                    :LocalSpecialAssetsModule.PetWornPacket(petCharacter);
                byte[]? actorProjection=command.List==3?LocalActorProjection.Mode1(context,LocalEntryModule.View(petCharacter),true):null;
                await Send(0,13,ordinaryBag);await Send(0,command.List==7?(ushort)13:(ushort)14,petProjection);
                if(actorProjection is not null)await Send(0,2,actorProjection);
                if(actorProjection is not null)
                    foreach(var row in LocalSpecialAssetsModule.RuneRefresh(petCharacter))await Send(0,row.Opcode,row.Body);
                await Send(1,opcode,LocalEquipmentCraftPackets.BeadSucceeded(command.List,command.Slot));
                return new("LocalPetEnchant"+petOutcome.Status);
            }
            if(opcode==1855&&context.Session.Snapshot.Get<LocalEquipmentSelectionPending>() is {} pending
                &&pending.Slot==command.Slot&&pending.TemplateId==command.TemplateId)
                command=command with {List=pending.List};
            if(prepare is not null)
            {
                var snapshot=context.Session.Snapshot;
                var account=snapshot.Get<LocalAccountSnapshot>();var snapshotAssets=snapshot.Get<LocalAssetsSnapshot>();
                var townScene=account is not null&&command.Method is LocalEquipmentCraftMethod.MythologyTransform or LocalEquipmentCraftMethod.Texture
                    ?LocalChannelTownScene.CaptureTown(new(context.Session.Id,snapshot),account):null;
                if(account is {Selected:{} character}&&(account.Phase==LocalEntryPhase.TownReady||townScene is not null)
                    && character.Gameplay.Initialized && character.Gameplay.Progression.Hp>0
                    && LocalEntryRules.Owns(account,context.Session.Id) && snapshotAssets is not null && snapshotAssets.Current(account))
                {
                    var rows=LocalItemRules.All(snapshotAssets);
                    var target=rows.FirstOrDefault(row=>row.Location==command.List && row.Slot==command.Slot);
                    // Never load a resource named only by the client. The owner later
                    // rereads assets and revalidates identities before any debit.
                    if(target is not null && (command.TemplateId==0 || command.TemplateId==target.Template.TemplateId))
                    {
                        var ids=new List<uint>{target.Template.TemplateId};
                        if(command.Method==LocalEquipmentCraftMethod.Texture)
                        {
                            if(target.Attributes.Amalgamation is {} textureFusion)ids.Add(textureFusion.SourceTemplateId);
                            if(command.PortableTemplateId>=0)
                            {
                                uint portableId=checked((uint)command.PortableTemplateId);
                                if(rows.Any(row=>row.Location==0&&row.Template.TemplateId==portableId))ids.Add(portableId);
                            }
                        }
                        if(command.Method==LocalEquipmentCraftMethod.MythologyTransform&&rows.FirstOrDefault(row=>
                            row.Location==0&&row.Slot==command.SourceSlot) is {} voucher)ids.Add(voucher.Template.TemplateId);
                        if(command.Method is LocalEquipmentCraftMethod.Amalgamation or LocalEquipmentCraftMethod.Inheritance&&rows.FirstOrDefault(row=>
                            row.Location==0&&row.Slot==command.SourceSlot&&row.Template.TemplateId==command.MaterialTemplateId) is {} donor)
                            ids.Add(donor.Template.TemplateId);
                        if(command.Method==LocalEquipmentCraftMethod.AmalgamationSeparate&&target.Attributes.Amalgamation is {} fusion)
                            ids.Add(fusion.SourceTemplateId);
                        if(command.Method==LocalEquipmentCraftMethod.Selection)
                        {
                            ids.AddRange(rows.Where(row=>row.Location==3).Select(row=>row.Template.TemplateId));
                            byte sourceList=command.SelectionOperation==3?command.SourceList:(byte)0;
                            if(rows.FirstOrDefault(row=>row.Location==sourceList&&row.Slot==command.SourceSlot) is {} selectionSource)
                                ids.Add(selectionSource.Template.TemplateId);
                        }
                        if(command.MaterialSlot>=0 && rows.FirstOrDefault(row=>row.Location==0 && row.Slot==command.MaterialSlot) is {} material)
                            ids.Add(material.Template.TemplateId);
                        if(command.ProtectionSlot>=0 && rows.FirstOrDefault(row=>row.Location==0 && row.Slot==command.ProtectionSlot) is {} protection)
                            ids.Add(protection.Template.TemplateId);
                        if(command.Method==LocalEquipmentCraftMethod.Enchant && command.SourceList==0
                            && rows.FirstOrDefault(row=>row.Location==0 && row.Slot==command.SourceSlot) is {} bead)
                            ids.Add(bead.Template.TemplateId);
                        try{token.ThrowIfCancellationRequested();prepare(ids.Distinct());token.ThrowIfCancellationRequested();}
                        catch(Exception ex) when(ex is InvalidDataException or IOException)
                        {await Send(1,opcode,Rejected(Error()));return new("LocalEquipmentCraftRejected",ex.Message);}
                    }
                }
            }
            var effect=await context.Session.SubmitAsync(command,token);
            var outcome=effect.Outcome as LocalEquipmentCraftOutcome??throw new ProtocolException("Crafting owner omitted its result");
            var enchantSource=command.Method==LocalEquipmentCraftMethod.Enchant && outcome.BeforeAssets is {} sourceSnapshot
                ?LocalItemRules.All(sourceSnapshot).SingleOrDefault(row=>row.Location==command.SourceList&&row.Slot==command.SourceSlot):null;
            await context.RecordResultAsync("LocalEquipmentCraft"+outcome.Status,System.Text.Json.JsonSerializer.Serialize(new
                {Opcode=opcode,Method=command.Method.ToString(),command.List,command.Slot,command.TemplateId,command.MaterialSlot,command.Npc,
                    command.SourceList,command.SourceSlot,command.Selection,SourceTemplateId=enchantSource?.Template.TemplateId,
                    SourceResourceHash=enchantSource?.Template.ResourceHash,
                    SourceSnapshotRevision=command.Method==LocalEquipmentCraftMethod.Enchant?outcome.BeforeAssets?.Revision:null,
                    outcome.Reason,Character=outcome.Account.Selected?.Id,
                    Revision=outcome.Assets?.Revision,Result=outcome.Result,ClientUI="NOT_OBSERVED"}));
            if(outcome.LeaseLost)throw new ProtocolException("Equipment crafting account owner is retired");
            if(outcome.Result is not {} result || outcome.Assets is not {} assets)
            {await Send(1,opcode,Rejected(outcome.ErrorCode??Error()));return new("LocalEquipmentCraftRejected",outcome.Reason);}
            if(command.Method==LocalEquipmentCraftMethod.RaidItemConvert)
            {
                ushort slot=checked((ushort)result.MaterialSlot);
                var ackBody=outcome.Replayed?Rejected(0):opcode==1902?LocalOzmaPatternConverterPackets.Success(slot,result.MaterialId)
                    :LocalSirocoConverterPackets.Success(slot,result.MaterialId,checked((ushort)command.Selection));
                await Send(0,13,LocalAssetsModule.BagPacket(assets));
                await Send(1,opcode,ackBody);
                return new("LocalRaidItemConverted");
            }
            byte[] ack;
            if(command.Method==LocalEquipmentCraftMethod.MythologyTransform)
            {
                byte[] mythologyBag=LocalAssetsModule.BagPacket(assets);
                await Send(0,13,mythologyBag);
                await Send(1,opcode,outcome.Replayed?LocalEquipmentCraftPackets.Rejected(0):LocalMythologyTransformPackets.Succeeded(command.Slot));
                return new("LocalMythologyTransformCompleted");
            }
            if(command.Method is LocalEquipmentCraftMethod.Selection or LocalEquipmentCraftMethod.Amalgamation or LocalEquipmentCraftMethod.AmalgamationReroll or LocalEquipmentCraftMethod.AmalgamationSeparate)
            {
                var before=outcome.BeforeAssets??throw new ProtocolException("Craft omitted its committed payment input");
                var oldRows=LocalItemRules.All(before).Where(row=>row.Location==0).ToDictionary(row=>row.Slot);
                var newRows=LocalItemRules.All(assets).Where(row=>row.Location==0).ToDictionary(row=>row.Slot);
                var changes=newRows.Values.Where(row=>!oldRows.TryGetValue(row.Slot,out var old)||!LocalItemRules.Same(old,row))
                    .Select(LocalAssetsModule.ItemView).ToArray();
                byte[] delta=LocalAssetsPackets.OrdinaryBagDelta(checked((uint)assets.Gold),changes,oldRows.Keys.Except(newRows.Keys).ToArray());
                if(command.Method is LocalEquipmentCraftMethod.Amalgamation or LocalEquipmentCraftMethod.AmalgamationReroll or LocalEquipmentCraftMethod.AmalgamationSeparate)
                {
                    var success=command.Method==LocalEquipmentCraftMethod.AmalgamationSeparate
                        ?LocalEquipmentSeparationPackets.Succeeded(command.Slot,command.TemplateId,checked((ushort)result.MaterialSlot),result.MaterialId)
                        :command.Method==LocalEquipmentCraftMethod.AmalgamationReroll
                        ?LocalEquipmentAttributeChangePackets.Succeeded()
                        :LocalEquipmentAmalgamationPackets.Succeeded(command.Slot,command.TemplateId);
                    await Send(0,14,delta);
                    await Send(1,opcode,success);
                    return new(command.Method==LocalEquipmentCraftMethod.AmalgamationReroll
                        ?"LocalEquipmentAttributeChangeCompleted":command.Method==LocalEquipmentCraftMethod.AmalgamationSeparate
                            ?"LocalEquipmentSeparationCompleted":"LocalEquipmentAmalgamationCompleted");
                }
                var selection=result.SelectionResult??throw new ProtocolException("Selection omitted its committed result");
                var selectionWorn=assets.Worn.Where(row=>before.Worn.SingleOrDefault(old=>old.InstanceId==row.InstanceId) is not {} old
                    ||!LocalItemRules.Same(old,row)).Select(row=>(row.Slot,Body:LocalAssetsPackets.OrdinaryWornUpdate(row.Slot,LocalAssetsModule.ItemView(row)))).ToArray();
                var state=selection.Candidate;
                byte[] abilities=state is null?new byte[4]:[state.First,state.Second,state.Third,state.Fourth];
                byte[] selectionAck=opcode switch
                {
                    1854=>LocalEquipmentSelectionPackets.RandomSucceeded(abilities,command.Mode),
                    1855=>LocalEquipmentSelectionPackets.ApplySucceeded(),
                    _=>LocalEquipmentSelectionPackets.MutationSucceeded()
                };
                byte[]? selectionActor=selectionWorn.Length>0?LocalActorProjection.Mode1(context,LocalEntryModule.View(outcome.Account.Selected!),true):null;
                string? notice=selection.AnnounceMaximum?"装备圣者遴选属性已适用，当前属性已达到最高档位。":selection.Notice;
                byte[]? announcement=!outcome.Replayed && notice is not null?LocalServerNoticePackets.Announcement(notice):null;
                await Send(0,14,delta);
                foreach(var row in selectionWorn)await Send(0,14,row.Body);
                await Send(1,opcode,selectionAck);
                if(selectionActor is not null)await Send(0,2,selectionActor);
                if(selectionActor is not null)
                    foreach(var row in LocalSpecialAssetsModule.RuneRefresh(outcome.Account.Selected!))await Send(0,row.Opcode,row.Body);
                if(announcement is not null)await Send(0,LocalServerNoticePackets.Opcode,announcement);
                return new("LocalEquipmentSelectionCompleted");
            }
            if(opcode==1722)
            {
                var before=outcome.BeforeAssets??throw new ProtocolException("Inheritance omitted its committed input");
                var oldRows=LocalItemRules.All(before).Where(row=>row.Location==0).ToDictionary(row=>row.Slot);
                var newRows=LocalItemRules.All(assets).Where(row=>row.Location==0).ToDictionary(row=>row.Slot);
                var changes=newRows.Values.Where(row=>!oldRows.TryGetValue(row.Slot,out var old)||!LocalItemRules.Same(old,row)).Select(LocalAssetsModule.ItemView).ToArray();
                byte[] delta=LocalAssetsPackets.OrdinaryBagDelta(checked((uint)assets.Gold),changes,oldRows.Keys.Except(newRows.Keys).ToArray());
                byte[] success=LocalEquipmentInheritancePackets.Succeeded(command.SourceSlot,command.MaterialTemplateId,command.Slot,command.TemplateId);
                await Send(0,14,delta);await Send(1,opcode,success);
                return new("LocalEquipmentInheritanceCompleted");
            }
            if(opcode==LocalEpicExchangePackets.Opcode)
            {
                byte[] exchangeBag=LocalAssetsModule.BagPacket(assets);
                await Send(0,13,exchangeBag);await Send(1,opcode,LocalEpicExchangePackets.Succeeded(command.Mode));
                return new("LocalEpicExchangeCompleted");
            }
            if(opcode==1538)
            {
                // A texture result changes the template of the existing UID.
                // Rebuild the ordinary inventory before the native UI result callback.
                byte[] textureBag=LocalAssetsModule.BagPacket(assets);
                await Send(0,13,textureBag);await Send(1,opcode,LocalEquipmentCraftPackets.TextureSucceeded());
                return new("LocalEquipmentCrafted");
            }
            if(opcode is 80 or 1734)
            {
                var receipt=assets.Receipts[$"equipment-craft:{assets.CharacterId}:{assets.Revision}"];
                byte method=command.Method switch{LocalEquipmentCraftMethod.Reinforce=>(byte)0,
                    LocalEquipmentCraftMethod.Amplify=>(byte)1,LocalEquipmentCraftMethod.Ticket=>command.RawMethod,_=>(byte)0};
                // The early consumable slot opens notice 35068. The terminal pair updates
                // the protection ticket using its absolute count (zero clears the slot).
                short protectionSlot=result.ConsumedProtectionSlot??-1;
                uint protectionRemaining=protectionSlot<0?0:
                    LocalItemRules.All(assets).SingleOrDefault(row=>row.Location==0 && row.Slot==protectionSlot)?.Count??0;
                ack=LocalEquipmentCraftPackets.Upgraded(new(method,
                    command.List,command.Slot,result.MaterialSlot,result.MaterialRemaining,-1,0,result.PreviousLevel,result.ResultCode,result.NewLevel)
                {
                    ProtectionSlot=protectionSlot,ProtectionRemaining=protectionRemaining,
                    Rewards=result.ResultCode==3?receipt.Grants.Select(grant=>new LocalEquipmentUpgradeReward(checked((short)grant.Slot),grant.TemplateId,grant.Granted)).ToArray():[]
                });
            }
            else if(opcode==205)
            {
                var target=LocalItemRules.All(assets).SingleOrDefault(row=>row.Location==0 && row.Slot==command.Slot);
                ack=LocalEquipmentCraftPackets.AmplifyBooked(command.RawMethod,result.MaterialSlot,result.MaterialRemaining,
                    checked((short)command.Slot),target?.Attributes.AmplificationType??0,result.NewLevel);
            }
            else ack=opcode==430?command.Mode==1
                ?LocalEquipmentCraftPackets.ForgedTicket(command.List,command.Slot,result.MaterialSlot,result.MaterialRemaining,result.PreviousLevel,result.NewLevel,result.Succeeded)
                :LocalEquipmentCraftPackets.Forged(command.List,command.Slot,result.MaterialSlot,result.MaterialRemaining,result.PreviousLevel,result.Succeeded,result.NewLevel)
                :LocalEquipmentCraftPackets.BeadSucceeded(command.List,command.Slot);
            // Prepare every projection before sending; no post-commit retry may draw
            // another outcome or charge the click again if a socket write fails.
            if(opcode is 80 or 205 or 430 or 1734)
            {
                var before=outcome.BeforeAssets??throw new ProtocolException("Upgrade omitted its committed inventory input");
                var oldRows=LocalItemRules.All(before).Where(row=>row.Location==0)
                    .ToDictionary(row=>row.Slot,row=>LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(row)));
                var current=LocalItemRules.All(assets).Where(row=>row.Location==0).ToDictionary(row=>row.Slot);
                var changes=current.Values.Select(LocalAssetsModule.ItemView)
                    .Where(row=>!oldRows.TryGetValue(row.Slot,out var old) || !old.AsSpan().SequenceEqual(LocalAssetsPackets.ItemRow(row))).ToArray();
                byte[] delta=LocalAssetsPackets.OrdinaryBagDelta(checked((uint)assets.Gold),changes,oldRows.Keys.Except(current.Keys).ToArray());
                byte[]? wornDelta=null,actorDelta=null,appearanceDelta=null;
                if(command.List==3)
                {
                    var target=assets.Worn.SingleOrDefault(row=>row.Slot==command.Slot);
                    wornDelta=LocalAssetsPackets.OrdinaryWornUpdate(command.Slot,target is null?null:LocalAssetsModule.ItemView(target));
                    actorDelta=LocalActorProjection.Mode1(context,LocalEntryModule.View(outcome.Account.Selected!),true);
                    if(command.Slot==12)appearanceDelta=LocalActorProjection.Mode0(context,LocalEntryModule.View(outcome.Account.Selected!));
                }
                // Upgrade and forge ACKs change the existing native item. NOTI13
                // would destroy that object and invalidate the still-open window.
                await Send(1,opcode,ack);await Send(0,14,delta);
                if(wornDelta is not null)await Send(0,14,wornDelta);
                if(actorDelta is not null)await Send(0,2,actorDelta);
                if(actorDelta is not null)
                    foreach(var row in LocalSpecialAssetsModule.RuneRefresh(outcome.Account.Selected!))await Send(0,row.Opcode,row.Body);
                if(appearanceDelta is not null)await Send(0,2,appearanceDelta);
                return new("LocalEquipmentCrafted");
            }
            byte[] bag=LocalAssetsModule.BagPacket(assets),worn=LocalAssetsModule.WornPacket(assets);
            byte[] actor=LocalActorProjection.Mode1(context,LocalEntryModule.View(outcome.Account.Selected!),true);
            byte[]? appearance=command.List==3 && command.Slot==12?LocalActorProjection.Mode0(context,LocalEntryModule.View(outcome.Account.Selected!)):null;
            if(opcode!=272)await Send(1,opcode,ack);
            await Send(0,13,bag);await Send(0,14,worn);await Send(0,2,actor);
            foreach(var row in LocalSpecialAssetsModule.RuneRefresh(outcome.Account.Selected!))await Send(0,row.Opcode,row.Body);
            if(appearance is not null)await Send(0,2,appearance);
            if(opcode==272)await Send(1,opcode,ack);
            return new("LocalEquipmentCrafted");
            // Native205 reports the shared inventory rejection code; C1538 error17 selects
            // the native cannot-convert dialog instead of silent error19. The other paths keep their reference error.
            byte[] Rejected(ushort error)=>opcode==LocalEpicExchangePackets.Opcode?LocalEpicExchangePackets.Rejected(error,packet.Body.Length==16?System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(12)):3):LocalEquipmentCraftPackets.Rejected(error);
            ushort Error()=>opcode is 1847 or 1902?(ushort)0:opcode==LocalEpicExchangePackets.Opcode?(ushort)0:opcode is LocalEquipmentAmalgamationPackets.Opcode or LocalEquipmentAttributeChangePackets.Opcode or LocalEquipmentSeparationPackets.Opcode?(ushort)23:opcode is 1854 or 1855 or 1921 or 1922?(ushort)0:opcode is LocalEquipmentCraftPackets.AmplifyBookOpcode or 1538?(ushort)17:(ushort)19;
            ValueTask Send(byte @class,ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,@class,op,packet.Sequence,body),token);
        }
        private LocalEquipmentCraftCommand Parse(WirePacket packet)
        {
            if(opcode==LocalEquipmentSeparationPackets.Opcode)
            {
                var request=LocalEquipmentSeparationPackets.Read(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.AmalgamationSeparate,0,request.Slot,request.TemplateId);
            }
            if(opcode==1847)
            {
                var r=LocalSirocoConverterPackets.Read(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.RaidItemConvert,0,r.DeviceSlot,490021300,Selection:r.Set){ConverterSlots=r.MaterialSlots};
            }
            if(opcode==1902)
            {
                var r=LocalOzmaPatternConverterPackets.Read(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.RaidItemConvert,0,r.DeviceSlot,490021213,Selection:3){ConverterSlots=r.MaterialSlots};
            }
            if(opcode==LocalEpicExchangePackets.Opcode)
            {
                var r=LocalEpicExchangePackets.Read(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.EpicExchange,0,r.Slot,r.SourceTemplateId,Mode:checked((byte)r.Mode))
                    {MaterialTemplateId=r.TargetTemplateId};
            }
            if(opcode==LocalEquipmentAttributeChangePackets.Opcode)
            {
                var request=LocalEquipmentAttributeChangePackets.Read(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.AmalgamationReroll,0,request.TargetSlot,0,
                    MaterialSlot:checked((short)request.MaterialSlot),Mode:request.MaterialMode);
            }
            if(opcode==LocalEquipmentAmalgamationPackets.Opcode)
            {
                var request=LocalEquipmentAmalgamationPackets.Read(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.Amalgamation,0,request.TargetSlot,request.TargetTemplateId,
                    SourceSlot:request.MaterialSlot){MaterialTemplateId=request.MaterialTemplateId};
            }
            if(opcode==1854)
            {
                var r=LocalEquipmentSelectionPackets.ReadRandom(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.Selection,r.List,r.Slot,r.TemplateId,Mode:checked((byte)r.Mode));
            }
            if(opcode==1855)
            {
                var r=LocalEquipmentSelectionPackets.ReadApply(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.Selection,3,r.Slot,r.TemplateId){SelectionOperation=1};
            }
            if(opcode==1921)
            {
                var r=LocalEquipmentSelectionPackets.ReadSelect(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.Selection,r.List,r.Slot,0,SourceSlot:r.MaterialSlot,Selection:r.AbilityId){SelectionOperation=2};
            }
            if(opcode==1922)
            {
                var r=LocalEquipmentSelectionPackets.ReadTransfer(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.Selection,r.SourceList,r.SourceSlot,0,SourceList:r.TargetList,SourceSlot:r.TargetSlot){SelectionOperation=3};
            }
            if(opcode==1722)
            {
                var r=LocalEquipmentInheritancePackets.Read(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.Inheritance,0,r.TargetSlot,r.TargetTemplateId,SourceSlot:r.SourceSlot)
                    {MaterialTemplateId=r.SourceTemplateId,PortableTemplateId=r.PortableTemplateId};
            }
            if(opcode==1538)
            {
                var r=LocalEquipmentCraftPackets.ReadTexture(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.Texture,0,r.Slot,0,Selection:r.Texture){PortableTemplateId=r.PortableTemplateId};
            }
            if(opcode==LocalMythologyTransformPackets.Opcode)
            {
                var r=LocalMythologyTransformPackets.Read(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.MythologyTransform,r.List,r.Slot,r.TemplateId,SourceSlot:r.SourceSlot);
            }
            if(opcode==80)
            {
                var r=LocalEquipmentCraftPackets.ReadUpgrade(packet.Body);
                var method=r.Method switch{0=>LocalEquipmentCraftMethod.Reinforce,1=>LocalEquipmentCraftMethod.Amplify,
                    _=>LocalEquipmentCraftMethod.Ticket};
                return new(packet.Sequence,method,r.List,r.Slot,r.TemplateId,r.MaterialSlot,r.ProtectionSlot,r.Npc,r.NpcMaterialSlot,
                    DisplayName:r.DisplayName){RawMethod=r.Method};
            }
            if(opcode==205)
            {
                var r=LocalEquipmentCraftPackets.ReadAmplifyBook(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.Ticket,0,checked((ushort)r.TargetSlot),checked((uint)r.TargetItemId),r.BookSlot,
                    Selection:r.SelectedOption,DisplayName:r.DisplayName){RawMethod=r.Action,BookAction=r.Action};
            }
            if(opcode==430)
            {
                var r=LocalEquipmentCraftPackets.ReadForge(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.Forge,r.List,r.Slot,r.TemplateId,r.MaterialSlot,DisplayName:r.DisplayName,Mode:r.Mode);
            }
            if(opcode==1734)
            {
                var r=LocalEquipmentCraftPackets.ReadRemodel(packet.Body);
                return new(packet.Sequence,LocalEquipmentCraftMethod.Remodel,r.Space,r.Slot,r.ItemId,r.MaterialSlot);
            }
            var bead=LocalEquipmentCraftPackets.ReadBead(packet.Body);
            return new(packet.Sequence,LocalEquipmentCraftMethod.Enchant,bead.TargetList,bead.TargetSlot,0,
                SourceList:bead.SourceList,SourceSlot:bead.SourceSlot,Selection:bead.Selection);
        }
    }
}
