using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class LocalItemTransformationModule
{
    internal sealed class Handler(LocalPetEvolutionCatalog catalog,ILocalAssetsStore? store=null):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalItemTransformationDto dto;
            try{dto=LocalItemTransformationPackets.Read(packet.Body);}
            catch(ProtocolException ex){return await Reject(ex.Message);}
            if(dto.TemplateId is 0 or >int.MaxValue || dto.List is not (0 or 7))return await Reject("Unsupported transformation target container or identity");
            var command=new LocalPetEvolutionCommand(packet.Sequence,dto.SourceSlot,0,0,0,dto.List,dto.Slot)
                {ExpectedTargetTemplate=dto.TemplateId};
            var snapshot=context.Session.Snapshot;
            if(snapshot.Get<LocalPetEvolutionReplay>()?.Request!=command)
            {
                var account=snapshot.Get<LocalAccountSnapshot>();
                var assets=snapshot.Get<LocalAssetsSnapshot>();
                var source=assets is null?null:LocalItemRules.All(assets).SingleOrDefault(row=>row.Location==0&&row.Slot==dto.SourceSlot);
                if((assets is null || account is not null && !assets.Current(account) || source is null || !catalog.IsCandidate(source.Template.TemplateId))
                    && store is not null && account is not null && LocalEntryRules.Owns(account,context.Session.Id))
                {
                    assets=await store.ReadAssetsAsync(account,token);
                    source=LocalItemRules.All(assets).SingleOrDefault(row=>row.Location==0&&row.Slot==dto.SourceSlot);
                }
                if(source is null)return await Reject("Transformation source slot is empty");
                try
                {
                    // Resource preparation stays outside the session's mutation owner.
                    await Task.Run(()=>
                    {
                        if(!catalog.IsCandidate(source.Template.TemplateId))throw new InvalidDataException("Transformation source resource is unavailable");
                        var definition=catalog.GetEvolution(source.Template.TemplateId)!;
                        if(definition.IsEquipmentConverter)
                        {
                            if(dto.List!=0)throw new InvalidDataException("Equipment converter requires an ordinary bag target");
                            foreach(var output in definition.EquipmentOutputs)
                                _=catalog.GetEquipmentTemplate(output.TemplateId)??throw new InvalidDataException("Transformation output resource is unavailable");
                        }
                        else
                        {
                            if(dto.List!=7)throw new InvalidDataException("Pet transformation requires its pet target container");
                            catalog.Prepare(source.Template.TemplateId,dto.TemplateId);
                        }
                    },token);
                }
                catch(InvalidDataException ex){return await Reject(ex.Message);}
            }
            var effect=await context.Session.SubmitAsync(command,token);
            var outcome=effect.Outcome as LocalPetEvolutionOutcome??throw new ProtocolException("Item transformation owner omitted its result");
            if(outcome.Result==LocalPetEvolutionStatus.LeaseLost)throw new ProtocolException("Item transformation owner is retired");
            if(outcome.Result is not (LocalPetEvolutionStatus.Used or LocalPetEvolutionStatus.Replay)
                ||outcome.Assets is not {} saved||outcome.Account.Selected is not {} character)
                return await Reject(outcome.Reason??outcome.Result.ToString());
            LocalAssetsRules.Validate(saved,outcome.Account);
            await Send(0,13,LocalAssetsModule.BagPacket(saved));
            if(outcome.TargetLocation==7)
            {
                await Send(0,13,LocalSpecialAssetsModule.PetBagPacket(character,saved));
                await Send(0,105,LocalSpecialAssetsPackets.Creatures(character.Gameplay.SpecialAssets.Items.Where(row=>row.Pet is not null)
                    .Select(row=>LocalSpecialAssetsModule.CreatureView(row,names:context.PetNames)).ToArray()));
            }
            await Send(1,874,LocalItemTransformationPackets.Succeeded(outcome.TargetLocation,outcome.TargetSlot));
            string status="LocalItemTransformation"+outcome.Result;
            await context.RecordResultAsync(status,System.Text.Json.JsonSerializer.Serialize(new
                {dto.List,dto.Slot,dto.TemplateId,dto.SourceSlot,Character=character.Id,Revision=saved.Revision,ClientUI="NOT_OBSERVED"}));
            return new(status);

            ValueTask Send(byte cls,ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
            async ValueTask<RouteResult> Reject(string reason)
            {
                await Send(1,874,LocalItemTransformationPackets.Rejected());
                await context.RecordResultAsync("LocalItemTransformationRejected",reason);
                return new("LocalItemTransformationRejected",reason);
            }
        }
    }
}
