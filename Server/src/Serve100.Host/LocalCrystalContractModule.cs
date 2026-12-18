using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalCrystalContractModule
{
    // Place this outside LocalPremiumModule and the complete inventory entry
    // projection: native N889 needs the actor, materials and N66 premium97 first.
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,Func<DateTimeOffset>? clock=null)
    {
        var sent=new ConditionalWeakTable<GameSession,Projection>();
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}
                ?new(route.Key,LocalItemActionModule.Wrap(route.Value,handler=>new ProjectionHandler(handler,sent,clock??(()=>DateTimeOffset.UtcNow)))):route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,527),new SelectionHandler());
    }

    private sealed class SelectionHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalCrystalContractPackets.ReadSelection(packet.Body);
            var effect=await context.Session.SubmitAsync(new LocalCrystalSelectionCommand(dto.Origin,dto.Selection),token);
            var outcome=effect.Outcome as LocalCrystalSelectionOutcome
                ??throw new ProtocolException("Crystal selection owner omitted its outcome");
            if(outcome.Result==LocalCrystalSelectionStatus.LeaseLost)
                throw new ProtocolException("Crystal selection account owner is retired");
            bool accepted=outcome.Result is LocalCrystalSelectionStatus.Selected or LocalCrystalSelectionStatus.Replay;
            var reply=PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,527,packet.Sequence,accepted
                ?LocalCrystalContractPackets.Accepted(dto.Origin,outcome.Account.Selected!.Gameplay.CrystalContractSelection)
                :LocalCrystalContractPackets.Rejected(0));
            byte[]? notice=accepted?null:PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                packet.Sequence,LocalServerNoticePackets.Announcement(Failure(outcome)));
            // Error0 is a neutral shared failure envelope, not a guessed code for
            // missing entitlement/materials. RVA035488F7 releases native lock0B;
            // shared04D6C980 has no message for0. Detailed reasons use existing N488.
            await context.RecordResultAsync("LocalCrystalSelection"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
            {dto.Origin,dto.Selection,Stored=outcome.Account.Selected?.Gameplay.CrystalContractSelection,outcome.Reason,
                Revision=outcome.Account.Selected?.Revision,NativeError=accepted?(ushort?)null:(ushort)0,ClientUI="NOT_OBSERVED"}));
            await context.SendAsync(reply,token);
            if(notice is not null)await context.SendAsync(notice,token);
            // Do not send N889 here: native selection ACK updates its cache, and
            // an extra restore can generate origin1 echoes or undo a later choice.
            return new("LocalCrystalSelection"+outcome.Result,outcome.Reason);
        }
    }

    private sealed record Stamp(Guid Owner,long Epoch,ushort Character,bool Active,bool InTown);
    // Sent-projection metadata only, bounded to one stamp per live session.
    // It never owns the preference; disconnect drops the weak session key.
    private sealed class Projection {public Stamp? Last {get;set;}}
    private sealed class ProjectionHandler(IFrameHandler inner,ConditionalWeakTable<GameSession,Projection> sent,
        Func<DateTimeOffset> clock):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(account?.Selected is not {} character||!LocalEntryRules.Owns(account,context.Session.Id))
            {sent.Remove(context.Session);return result;}
            var projection=sent.GetOrCreateValue(context.Session);
            bool active=LocalPremiumRules.Remaining(account.Premium,LocalPremiumRules.Crystal,clock())!=0;
            var stamp=new Stamp(account.OwnerGuid,account.Epoch,character.Id,active,false);
            var run=context.Session.Snapshot.Get<LocalDungeonState>();
            bool dungeon=run is not null&&run.Owner==account.OwnerGuid&&run.Epoch==account.Epoch
                &&run.CharacterId==character.Id&&run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready;
            var channel=context.Session.Snapshot.Get<LocalChannelState>();
            bool inventoryReady=account.Phase is LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady
                ||LocalSpecialChannelRules.CanProjectAssets(account,channel);
            if(!inventoryReady||dungeon)
            {projection.Last=stamp;return result;}
            var assets=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            if(!character.Gameplay.Initialized||assets?.Current(account)!=true)
            {
                // A position revision may temporarily leave the asset projection
                // behind. Remember an observed inactive deadline, but do not mark
                // a restore/activation sent before its inventory dependency is ready.
                if(!active&&projection.Last is {} previous&&previous.Owner==stamp.Owner
                    &&previous.Epoch==stamp.Epoch&&previous.Character==stamp.Character)
                    projection.Last=previous with {Active=false};
                return result;
            }
            var last=projection.Last;
            bool restore=last is null||last.Owner!=stamp.Owner||last.Epoch!=stamp.Epoch||last.Character!=stamp.Character
                ||!last.InTown||!last.Active&&active;
            if(restore)
            {
                LocalCrystalContractRules.Validate(character.Gameplay);
                // Duel entry has actor projection but no ordinary entry bag.
                // Its current list0 also carries the fixed shared-crystal slots.
                // Restore that exact inventory before N889 can query materials;
                // this changes packet ordering, not unverified PvP effect rules.
                if(LocalSkillBuilds.IsDuel(channel))
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,
                        LocalAssetsModule.BagPacket(assets!)),token);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,889,packet.Sequence,
                    LocalCrystalContractPackets.Selection(character.Gameplay.CrystalContractSelection)),token);
            }
            // Exclude selection and deadline from the stamp: ordinary choices and
            // active renewals do not cause another native restore notification.
            // Advance a restore stamp only after its complete send succeeds.
            projection.Last=stamp with {InTown=true};
            return result;
        }
    }

    private static string Failure(LocalCrystalSelectionOutcome outcome)=>outcome.Result==LocalCrystalSelectionStatus.PersistenceFailure
        ?"晶之契约选择保存失败，请稍后重试。":outcome.Reason switch
        {
            "Crystal contract is inactive"=>"晶之契约未生效，无法更改晶块选择。",
            "The selected crystal is unavailable"=>"所选晶块数量不足，无法更改选择。",
            "Crystal selection needs a selected character" or "Crystal selection needs the current initialized character"
                =>"角色尚未就绪，请稍后重试晶之契约选择。",
            _=>"晶之契约选择失败，请确认角色状态后重试。"
        };
}
