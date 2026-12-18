using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalDamageFontModule
{
    public static IFrameHandler CreateSelectHandler()=>new SelectHandler();
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507}
                ?new(route.Key,LocalItemActionModule.Register(route.Value,LocalItemActionOwner.DamageFont,
                    LocalSessionProjectionGate.Serialize(new UseHandler())))
                :route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143}
                    ?new(route.Key,new Projection(route.Value)):route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalDamageFontPackets.ApplyOpcode),new SelectHandler());
    }
    private sealed class UseHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalItemActionModule.Request(context);
            var effect=await context.Session.SubmitAsync(new LocalDamageFontUseCommand(packet.Sequence,request.Slot,request.List,
                request.Reserved,request.Action,request.Argument0,request.Argument1),token);
            var outcome=Outcome(effect);
            var frames=new List<(byte Class,ushort Opcode,byte[] Body)>();
            if(outcome.Result==LocalDamageFontStatus.Used)
            {
                var state=LocalDamageFontRules.State(outcome.Account.Selected!.Gameplay);
                // ACK203 opens the warehouse and highlights its PVF skin IDs.
                // Publish ownership first so that callback sees the committed list.
                byte type=outcome.GrantedSkin switch {LocalDamageFontRules.SirocoCutIn=>1,LocalDamageFontRules.SirocoPartyFrame or LocalDamageFontRules.OzmaPartyFrame=>0,_=>2};
                frames.Add((0,LocalDamageFontPackets.OwnedOpcode,Owned(type,state)));
            }
            frames.Add((1,507,outcome.Result==LocalDamageFontStatus.Used?LocalQuestTicketPackets.Accepted(request):LocalQuestTicketPackets.Rejected(request)));
            if(outcome.Result==LocalDamageFontStatus.Used)
                frames.Add((0,14,LocalAssetsModule.ConsumableSlotPacket(outcome.Assets??throw new ProtocolException("Damage-font source omitted its committed inventory"),request.Slot)));
            await Send(frames,packet.Sequence,context,token);
            await context.RecordResultAsync("LocalDamageFont"+outcome.Result,outcome.Reason??"Permanent character font; ClientUI NOT_OBSERVED");
            return new("LocalDamageFont"+outcome.Result,outcome.Reason);
        }
    }
    private sealed class SelectHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalSkinApplyRequest request;
            try{request=LocalDamageFontPackets.ReadApply(packet.Body);}
            catch(ProtocolException error)
            {
                await Send([(1,LocalDamageFontPackets.ApplyOpcode,LocalDamageFontPackets.Rejected())],packet.Sequence,context,token);
                return new("LocalDamageFontRejected",error.Message);
            }

            var kind=request.Type switch {0=>LocalSkinSelectionKind.PartyFrame,1=>LocalSkinSelectionKind.SkillCutIn,6=>LocalSkinSelectionKind.BuffDamageFont,_=>LocalSkinSelectionKind.DamageFont};
            var effect=await context.Session.SubmitAsync(new LocalDamageFontSelectCommand(packet.Sequence,request.Skin,kind,request.Additional),token);
            var outcome=Outcome(effect);bool success=outcome.Result is LocalDamageFontStatus.Selected or LocalDamageFontStatus.Unchanged;
            await Send([(1,LocalDamageFontPackets.ApplyOpcode,success?LocalDamageFontPackets.Applied(request):LocalDamageFontPackets.Rejected())],packet.Sequence,context,token);
            string result=(kind switch {LocalSkinSelectionKind.SkillCutIn=>"LocalSkillCutIn",LocalSkinSelectionKind.PartyFrame=>"LocalPartyFrame",LocalSkinSelectionKind.BuffDamageFont=>"LocalBuffDamageFont",_=>"LocalDamageFont"})+outcome.Result;
            await context.RecordResultAsync(result,outcome.Reason??"Saved character skin selection; ClientUI NOT_OBSERVED");
            return new(result,outcome.Reason);
        }
    }
    private sealed class Projection(IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var result=await inner.HandleAsync(packet,context,token);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(before is {Phase:LocalEntryPhase.Selected,Selected:{} prior}
                &&account is {Selected:{} selected}
                &&LocalAssetsModule.IsInitialInventoryProjection(result,account,context.Session.Snapshot.Get<LocalChannelState>())
                &&before.OwnerGuid==account.OwnerGuid
                &&before.Epoch==account.Epoch&&prior.Id==selected.Id&&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets
                &&LocalEntryRules.Owns(account,context.Session.Id)&&assets.Current(account))
            {
                var state=LocalDamageFontRules.State(selected.Gameplay);
                var frames=new List<(byte Class,ushort Opcode,byte[] Body)>
                {
                    (0,LocalDamageFontPackets.OwnedOpcode,Owned(2,state)),
                    (0,LocalDamageFontPackets.SelectedOpcode,LocalDamageFontPackets.Selected(state.Selected))
                };
                if(state.SelectedBuffFont!=0)
                    frames.Add((0,LocalDamageFontPackets.SelectedOpcode,LocalDamageFontPackets.SelectedBuffFont(state.SelectedBuffFont)));
                if(state.OwnsSirocoCutIn)
                {
                    frames.Add((0,LocalDamageFontPackets.OwnedOpcode,Owned(1,state)));
                    frames.Add((0,LocalDamageFontPackets.SelectedOpcode,LocalDamageFontPackets.CutIns(state.SelectedCutIn,state.AdditionalCutIn)));
                }
                if(state.OwnsSirocoPartyFrame||state.OwnsOzmaPartyFrame)
                {
                    frames.Add((0,LocalDamageFontPackets.OwnedOpcode,Owned(0,state)));
                    frames.Add((0,LocalDamageFontPackets.SelectedOpcode,LocalDamageFontPackets.PartyFrames(LocalDamageFontRules.DefaultPartyFrame,state.SelectedRequestFrame)));
                }
                await Send(frames,packet.Sequence,context,token);
            }
            return result;
        }
    }
    private static byte[] Owned(byte type,LocalDamageFontState state)=>type switch
    {
        0=>OwnedPartyFrames(state),
        1=>LocalDamageFontPackets.Owned(1,[LocalDamageFontRules.DefaultSkillCutIn,LocalDamageFontRules.SirocoCutIn]),
        _=>LocalDamageFontPackets.Owned(state.Owned)
    };
    private static byte[] OwnedPartyFrames(LocalDamageFontState state)
    {
        var skins=new List<uint>{LocalDamageFontRules.DefaultPartyFrame,LocalDamageFontRules.DefaultRequestFrame};
        if(state.OwnsSirocoPartyFrame)skins.Add(LocalDamageFontRules.SirocoPartyFrame);
        if(state.OwnsOzmaPartyFrame)skins.Add(LocalDamageFontRules.OzmaPartyFrame);
        return LocalDamageFontPackets.Owned(0,skins.ToArray());
    }
    private static LocalDamageFontOutcome Outcome(SessionResult effect)
    {
        var outcome=effect.Outcome as LocalDamageFontOutcome??throw new ProtocolException("Damage-font owner omitted its outcome");
        if(outcome.Result==LocalDamageFontStatus.LeaseLost)throw new ProtocolException("Damage-font character owner is retired");
        return outcome;
    }
    private static async ValueTask Send(IEnumerable<(byte Class,ushort Opcode,byte[] Body)> bodies,ushort sequence,RouteContext context,CancellationToken token)
    {
        var frames=bodies.Select(body=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,body.Class,body.Opcode,sequence,body.Body)).ToArray();
        foreach(var frame in frames)await context.SendAsync(frame,token);
    }
}
