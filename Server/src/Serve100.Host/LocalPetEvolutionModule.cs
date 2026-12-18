using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalPetEvolutionModule
{
    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> inner,
        LocalPetEvolutionCatalog catalog,ILocalAssetsStore? store=null)
    {
        foreach (var route in inner.Where(route=>route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:874}))
            yield return route.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1, Opcode: 507 }
                ? new(route.Key, new Handler(route.Value, catalog)) : route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,874),new LocalItemTransformationModule.Handler(catalog,store));
    }

    private static string FailureMessage(string? reason) => reason switch
    {
        "Pet evolution target is not listed by this item" => "所选宠物无法使用该进化石进化，请核对进化石说明与目标宠物。",
        "Pet evolution requires a ready town" or "Pet evolution requires a living town character and ordinary source list" => "请在城镇中使用宠物进化石。",
        "Pet evolution source identity or qualification changed" => "进化石状态或使用条件已变化，请重新确认道具。",
        _ => "宠物无法进化，请选择该进化石支持的未锁定宠物。"
    };

    private sealed class Handler(IFrameHandler inner, LocalPetEvolutionCatalog catalog) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var dto = LocalQuestTicketPackets.Read(packet.Body);
            if (dto.List != 0) return await inner.HandleAsync(packet, context, token);
            var snapshot = context.Session.Snapshot;
            var replay = snapshot.Get<LocalPetEvolutionReplay>();
            bool isReplay = replay is not null && replay.Request.Sequence == packet.Sequence
                && replay.Request.SourceSlot == dto.Slot && replay.Request.List == dto.List
                && replay.Request.Reserved == dto.Reserved && replay.Request.Action == dto.Action
                && replay.Request.Argument0 == dto.Argument0 && replay.Request.Argument1 == dto.Argument1;

            if (!isReplay)
            {
                var account = snapshot.Get<LocalAccountSnapshot>();
                var assets = snapshot.Get<LocalAssetsSnapshot>();
                var source = assets is null ? null : LocalItemRules.All(assets).SingleOrDefault(x => x.Location == 0 && x.Slot == dto.Slot);
                if (source is null || !catalog.IsCandidate(source.Template.TemplateId))
                    return await inner.HandleAsync(packet, context, token);

                try
                {
                    var definition = catalog.GetEvolution(source.Template.TemplateId)
                        ?? throw new InvalidDataException("Pet evolution source is unavailable");
                    var cmd = new LocalPetEvolutionCommand(packet.Sequence, dto.Slot, dto.List, dto.Reserved, dto.Action, dto.Argument0, dto.Argument1);
                    if (!definition.IsEquipmentConverter)
                    {
                        var state = account?.Selected?.Gameplay.SpecialAssets
                            ?? throw new InvalidDataException("Pet evolution has no special assets");
                        var target = LocalPetEvolutionRules.FindTarget(state, definition, cmd)
                            ?? throw new InvalidDataException("Pet evolution target slot is empty");
                        await Task.Run(() => catalog.Prepare(source.Template.TemplateId, target.Template.TemplateId), token);
                    }
                    else
                    {
                        _ = LocalPetEvolutionRules.FindEquipmentTarget(assets!, definition, cmd)
                            ?? throw new InvalidDataException("Equipment converter target is absent or ineligible");
                    }
                }
                catch (InvalidDataException ex)
                {
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, 507, packet.Sequence, LocalQuestTicketPackets.Rejected(dto)), token);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalServerNoticePackets.Opcode, packet.Sequence,
                        LocalServerNoticePackets.Announcement(FailureMessage(ex.Message))), token);
                    await context.RecordResultAsync("LocalPetEvolutionRejected", ex.Message);
                    return new("LocalPetEvolutionRejected", ex.Message);
                }
            }

            var result = await context.Session.SubmitAsync(
                new LocalPetEvolutionCommand(packet.Sequence, dto.Slot, dto.List, dto.Reserved, dto.Action, dto.Argument0, dto.Argument1), token);
            var outcome = result.Outcome as LocalPetEvolutionOutcome ?? throw new ProtocolException("Pet evolution owner omitted its result");
            if (outcome.Result == LocalPetEvolutionStatus.LeaseLost) throw new ProtocolException("Pet evolution account owner is retired");

            // ACK507 success consumes the old source in the client callback. A
            // replay clears pending with the neutral ACK and restores absolute state.
            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, 507, outcome.Result == LocalPetEvolutionStatus.Used ? LocalQuestTicketPackets.Accepted(dto) : LocalQuestTicketPackets.Rejected(dto))
            };
            if (outcome.Result is LocalPetEvolutionStatus.Rejected or LocalPetEvolutionStatus.PersistenceFailure)
            {
                bodies.Add((0, LocalServerNoticePackets.Opcode, LocalServerNoticePackets.Announcement(
                    outcome.Result == LocalPetEvolutionStatus.PersistenceFailure ? "宠物进化保存失败，请稍后重试。" : FailureMessage(outcome.Reason))));
            }
            if (outcome.Result is LocalPetEvolutionStatus.Used or LocalPetEvolutionStatus.Replay)
            {
                var character = outcome.Account.Selected ?? throw new ProtocolException("Pet evolution omitted its character");
                var assets = outcome.Assets ?? throw new ProtocolException("Pet evolution omitted its inventory");
                LocalAssetsRules.Validate(assets, outcome.Account);
                var wornView = outcome.TargetLocation == 3 && outcome.TargetSlot == 26 ? LocalEntryModule.View(character) : null;
                bodies.Add((0, 13, LocalAssetsModule.BagPacket(assets)));
                if (wornView is not null)
                {
                    // Create the changed worn object before the slot and creature notices use it.
                    bodies.Add((0, 2, LocalActorProjection.Mode1(context, wornView, true, assets)));
                    foreach (var rune in LocalSpecialAssetsModule.RuneRefresh(character))
                        bodies.Add((0, rune.Opcode, rune.Body));
                }
                bodies.Add((0, 13, LocalSpecialAssetsModule.PetBagPacket(character, assets)));
                if (wornView is not null)
                    bodies.Add((0, 14, LocalSpecialAssetsModule.PetWornPacket(character)));
                bodies.Add((0, 105, LocalSpecialAssetsPackets.Creatures(
                    character.Gameplay.SpecialAssets.Items.Where(x => x.Pet is not null)
                        .Select(x => LocalSpecialAssetsModule.CreatureView(x, names: context.PetNames)).ToArray())));
                if (wornView is not null)
                    bodies.Add((0, 2, LocalActorProjection.Mode0(context, wornView)));
            }

            var frames = bodies.Select(p => PacketCodec.EncodeGame(PacketDirection.ServerToClient, p.Class, p.Opcode, packet.Sequence, p.Body)).ToArray();
            foreach (var frame in frames) await context.SendAsync(frame, token);
            await context.RecordResultAsync("LocalPetEvolution" + outcome.Result, System.Text.Json.JsonSerializer.Serialize(new
            {
                dto.Slot,
                dto.Action,
                dto.Argument0,
                dto.Argument1,
                outcome.Reason,
                Revision = outcome.Assets?.Revision,
                ClientUI = "NOT_OBSERVED"
            }));
            return new("LocalPetEvolution" + outcome.Result, outcome.Reason);
        }
    }
}
