using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalPetCareModule
{
    // Checkpoint on the existing owner's incoming frames (including heartbeat),
    // without adding a writer thread, timer or a second pet-state owner.
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,ILocalPetCareCatalog catalog)
    {
        foreach(var route in routes)yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}
            ?new(route.Key,LocalItemActionModule.Wrap(route.Value,handler=>new Handler(handler,catalog))):route;
    }
    private sealed class Handler(IFrameHandler inner,ILocalPetCareCatalog catalog):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool Applicable()=>context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.SpecialAssets.Items
                .Any(x=>x.Pet is not null&&catalog.GetPet(x.Template.TemplateId) is not null)==true;
            async Task Synchronize(bool pause)
            {
                var old=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.SpecialAssets;
                var result=await context.Session.SubmitAsync(new LocalPetClockCommand(pause),token);
                if(result.Outcome is not LocalPetCareOutcome {Failed:false} outcome)
                {
                    if(context.Client110Bridge)return;
                    throw new ProtocolException("Pet clock was not durably synchronized");
                }
                // The client also advances locally. Publish authoritative changes
                // on ordinary frames; C44 publishes its final value after ACK.
                if(packet.Opcode!=44&&outcome.Apply&&old is not null)
                    foreach(var row in outcome.Account.Selected!.Gameplay.SpecialAssets.Items.Where(x=>x.Pet is not null))
                        if(old.Items.SingleOrDefault(x=>x.InstanceId==row.InstanceId)?.Pet?.Satiety is {} previous&&previous!=row.Pet!.Satiety)
                        {
                            byte[] satietyBody=context.Client110Bridge
                                ?Client110SocialPackets.PetSatiety(row.Pet.NativeSerial,row.Pet.Satiety,outcome.Account.Selected!.Id)
                                :LocalSpecialAssetsPackets.Satiety(row.Pet.NativeSerial,row.Pet.Satiety);
                            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,103,packet.Sequence,satietyBody),token);
                        }
            }
            if(Applicable())await Synchronize(packet.Opcode is 3 or 7 or 8);
            var before=context.Session.Snapshot;
            var result=await inner.HandleAsync(packet,context,token);
            var after=context.Session.Snapshot;
            // The packet's existing native scene/equip notifications already
            // switch the client clock. Bind the server baseline after success.
            if(Applicable()&&(before.Get<LocalDungeonState>()!=after.Get<LocalDungeonState>()
                ||before.Get<LocalAccountSnapshot>()?.Selected!=after.Get<LocalAccountSnapshot>()?.Selected))
                await Synchronize(false);
            return result;
        }
    }
}
