using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;

public static class LocalAuraSkinModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(Action prepare,Action<uint>? preparePet=null)
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,857),new Handler(prepare,preparePet));}
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> PetUseRoutes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,Action<uint> prepare)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507}
                ?new(route.Key,LocalItemActionModule.Register(route.Value,LocalItemActionOwner.PetSkin,new PetUseHandler(prepare))):route;
    }
    private static void PreparePetSource(RouteContext context,ushort slot,Action<uint> prepare)
    {
        var assets=context.Session.Snapshot.Get<LocalAssetsSnapshot>()??throw new InvalidDataException("Pet skin owner has no inventory");
        var source=LocalItemRules.All(assets).SingleOrDefault(row=>row.Location==0&&row.Slot==slot)
            ??throw new InvalidDataException("Pet skin unlock ticket is absent");
        prepare(source.Template.TemplateId);
    }
    private sealed class PetUseHandler(Action<uint> prepare):IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>UsePetTicketAsync(packet,context,token,LocalItemActionModule.Request(context),prepare);
    }

    internal static async ValueTask<RouteResult> UsePetTicketAsync(
        WirePacket packet,RouteContext context,CancellationToken token,LocalQuestTicketDto dto,Action<uint> prepare)
    {
        if(dto.List!=0||dto.Reserved!=0||dto.Argument0!=0||dto.Argument1!=0)
        {
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,507,packet.Sequence,LocalQuestTicketPackets.Rejected(dto)),token);
            return new("LocalPetSkinRejected","Pet skin use requires its native zero arguments and ordinary source list");
        }
        var gate=LocalSessionProjectionGate.For(context.Session);
        await gate.WaitAsync(token);
        try{return await UseAsync(packet,context,token,()=>PreparePetSource(context,dto.Slot,prepare),(dto.Slot,33),dto);}
        finally{gate.Release();}
    }
    private sealed class Handler(Action prepare,Action<uint>? preparePet):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalAuraSkinPackets.Read(packet.Body);
            Action preparation=request.Target==33&&preparePet is not null?()=>PreparePetSource(context,request.Source,preparePet):prepare;
            return await UseAsync(packet,context,token,preparation,request,null);
        }
    }
    private static async ValueTask<RouteResult> UseAsync(WirePacket packet,RouteContext context,CancellationToken token,
        Action prepare,(ushort Source,ushort Target) request,LocalQuestTicketDto? dto)
    {
            byte[] Rejected(bool missingTicket=false)=>dto is null?LocalAuraSkinPackets.Rejected(request.Target,missingTicket):LocalQuestTicketPackets.Rejected(dto);
            byte[] Accepted()=>dto is null?LocalAuraSkinPackets.Accepted(request.Target):LocalQuestTicketPackets.Accepted(dto);
            // 110CN ACK consumer 0x143F8DD60 recognizes error 1 for either missing-ticket target.
            if(context.Client110Bridge&&dto is null&&request.Source==ushort.MaxValue)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,Rejected(true)),token);
                await context.RecordResultAsync("LocalAuraSkinRejected",LocalAuraSkinRules.MissingTicketReason);
                return new("LocalAuraSkinRejected",LocalAuraSkinRules.MissingTicketReason);
            }
            try{await Task.Run(prepare,token);}
            catch(InvalidDataException ex)
            {
                await context.RecordResultAsync("LocalAuraSkinRejected",ex.Message);
                // PreparePetSource rejects the native no-ticket sentinel before reading resources.
                bool missingTicket=dto is null&&request.Target==33&&request.Source==ushort.MaxValue;
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,Rejected(missingTicket)),token);
                return new("LocalAuraSkinRejected",ex.Message);
            }
            var result=await context.Session.SubmitAsync(new LocalAuraSkinCommand(packet.Sequence,request.Source,request.Target),token);
            var outcome=result.Outcome as LocalAuraSkinOutcome??throw new ProtocolException("Aura skin owner omitted its result");
            if(outcome.Result==LocalAuraSkinStatus.LeaseLost)throw new ProtocolException("Aura skin account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>();
            if(outcome.Result==LocalAuraSkinStatus.Used)
            {
                var character=outcome.Account.Selected??throw new ProtocolException("Aura skin committed character is absent");
                var assets=outcome.Assets??throw new ProtocolException("Aura skin committed inventory is absent");
                LocalAssetsRules.Validate(assets,outcome.Account);
                // ACK507 debits its old local source; send it before replacing the authoritative bag.
                if(dto is not null)bodies.Add((1,507,Accepted()));
                // Native03F85FF0/03F85FC0 check bit3/bit5 of the same actor equipment mask.
                // The native equipment reader clears slots omitted from the actor list.
                // Unlocking a slot must retain the complete saved outfit and both pets.
                var view=LocalEntryModule.View(character);
                bodies.Add((0,2,LocalActorProjection.Mode1(context,view,true,assets)));
                if(dto is null)bodies.Add((1,LocalAuraSkinPackets.Opcode,Accepted()));
                bodies.Add((0,13,context.Client110Bridge
                    ?Client110AssetsSkillsModule.OrdinaryBagPacket110(assets)
                    :LocalAssetsModule.BagPacket(assets)));
                var worn=context.Client110Bridge
                    ?Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(character,assets,includeAvatars:true,includePet:true,petNames:context.PetNames)
                    :LocalSpecialAssetsModule.BuildProjection(character,assets,context.PetNames);
                foreach(var projection in worn)
                    bodies.Add((0,projection.Opcode,projection.Body));
                bodies.Add((0,2,LocalActorProjection.Mode0(context,view)));
            }
            else bodies.Add((1,packet.Opcode,Rejected(outcome.Result==LocalAuraSkinStatus.Rejected&&request.Source==ushort.MaxValue
                &&outcome.Reason==LocalAuraSkinRules.MissingTicketReason)));
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalAuraSkin"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.Source,request.Target,outcome.Reason,Unlocked=request.Target==33?outcome.Account.Selected?.Gameplay.PetSkinUnlocked:outcome.Account.Selected?.Gameplay.AuraSkinUnlocked,Revision=outcome.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalAuraSkin"+outcome.Result,outcome.Reason);
    }
}
