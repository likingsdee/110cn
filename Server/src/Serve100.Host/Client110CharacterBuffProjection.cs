using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class Client110CharacterBuffProjection
{
    // Cache just the recipient's last hall projection. Party entry must not read
    // guild storage while holding other participants' session reservations.
    private sealed record Hall(long Epoch, long Selection, Client110GuildBenefits Benefits);
    private static readonly ConditionalWeakTable<GameSession, Hall> Halls = new();

    internal static ValueTask PcRoomAsync(RouteContext context, ushort sequence, LocalAccountPremium premium, CancellationToken token)
    {
        if (!context.Client110Bridge || !premium.Complimentary110Benefits) return ValueTask.CompletedTask;
        var enabled = Client110CharacterBenefits.PcRoomApplies(premium, context.Session.Snapshot.Get<LocalChannelState>());
        return SendAsync(context, sequence, enabled, [Client110CharacterBenefits.PcRoomS], token);
    }

    internal static async ValueTask ReconcileLobbyAsync(RouteContext context, ushort sequence, string outcome,
        Client110GuildStateStore store, CancellationToken token)
    {
        var snapshot = context.Session.Snapshot;
        if (!context.Client110Bridge || snapshot.Get<LocalAccountSnapshot>() is not { Selected: { } actor } account
            || !LocalEntryRules.Owns(account, context.Session.Id)) return;
        var channel = snapshot.Get<LocalChannelState>();
        if (outcome == "LocalEntryDuelLoading" && LocalSkillBuilds.IsDuel(channel))
        {
            // Duel entry bypasses both the mall and town guild projectors.
            if (Halls.Remove(context.Session) || actor.Gameplay.Guild is not null || account.Premium.Complimentary110Benefits)
                await SendAsync(context, sequence, false, [Client110CharacterBenefits.PcRoomS, .. Client110CharacterBenefits.GuildIds], token);
            return;
        }
        if (actor.Gameplay.Guild is not { } guild)
        {
            if (Halls.Remove(context.Session))
                await SendAsync(context, sequence, false, Client110CharacterBenefits.GuildIds.ToArray(), token);
            return;
        }
        // Special lobbies remain Selected. Only restore personal combat effects,
        // without a second attendance, guild-wide broadcast or town write.
        if (outcome != "LocalEntrySpecialLobbyLoading" || !LocalSpecialChannelRules.CanProjectAssets(account, channel)) return;
        var now = DateTimeOffset.UtcNow;
        var personal = store.Read(guild.Id, now, rec =>
        {
            var member = Client110GuildStateStore.EnsureMember(rec, actor.Id, actor.Name, now);
            return (Slots: Client110GuildHallPackets.TrainerBuffInfo(member.TrainerBuffStates),
                Benefits: Client110GuildBenefits.From(rec, member));
        });
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
            Client110GuildHallPackets.TrainerBuffNoticeOpcode, sequence, personal.Slots), token);
        await GuildAsync(context, sequence, personal.Benefits, token);
    }

    internal static async ValueTask GuildAsync(RouteContext context, ushort sequence, Client110GuildBenefits benefits, CancellationToken token)
    {
        var snapshot = context.Session.Snapshot;
        if (!context.Client110Bridge || snapshot.Get<LocalAccountSnapshot>() is not { Selected: { } actor } account
            || !LocalEntryRules.Owns(account, context.Session.Id) || actor.Id != benefits.Character
            || actor.Gameplay.Guild?.Id != benefits.Guild) return;
        var channel = snapshot.Get<LocalChannelState>();
        if (LocalSkillBuilds.IsDuel(channel))
        {
            Halls.Remove(context.Session);
            await SendAsync(context, sequence, false, Client110CharacterBenefits.GuildIds.ToArray(), token);
            return;
        }
        var active = GuildRows(benefits);
        // The five stone levels share an icon but are distinct buff ids.
        // Retire stale levels and inactive trainer effects before refreshing.
        uint[] removed = Client110CharacterBenefits.GuildIds.ToArray().Except(active).ToArray();
        await SendAsync(context, sequence, false, removed, token);
        await SendAsync(context, sequence, true, active, token);
        Halls.AddOrUpdate(context.Session, new(account.Epoch, channel?.SelectionGeneration ?? 0, benefits));
    }

    internal static ValueTask RestoreDungeonAsync(RouteContext context, ushort sequence, LocalAccountSnapshot account, CancellationToken token)
    {
        if (!context.Client110Bridge || account.Selected is not { } actor || !LocalEntryRules.Owns(account, context.Session.Id))
            return ValueTask.CompletedTask;
        var channel = context.Session.Snapshot.Get<LocalChannelState>();
        if (LocalSkillBuilds.IsDuel(channel)) return ValueTask.CompletedTask;
        var rows = new List<uint>(3);
        if (Client110CharacterBenefits.PcRoomApplies(account.Premium, channel))
            rows.Add(Client110CharacterBenefits.PcRoomS);
        if (actor.Gameplay.Guild is { } guild && Halls.TryGetValue(context.Session, out var hall)
            && hall.Epoch == account.Epoch && hall.Selection == (channel?.SelectionGeneration ?? 0)
            && hall.Benefits.Character == actor.Id && hall.Benefits.Guild == guild.Id)
            rows.AddRange(GuildRows(hall.Benefits));
        // N475 first deactivates other dungeon buffs. N473 already inserts the
        // row as active, so a partial N475 would disturb e.g. tracking potions.
        return rows.Count == 0 ? ValueTask.CompletedTask : SendAsync(context, sequence, true, rows.ToArray(), token);
    }

    private static uint[] GuildRows(Client110GuildBenefits benefits)
        => benefits.TrainerActive ? [benefits.Guardian, Client110CharacterBenefits.Trainer] : [benefits.Guardian];

    private static ValueTask SendAsync(RouteContext context, ushort sequence, bool add, uint[] rows, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
            add ? Client110CharacterBuffPackets.AddOpcode : Client110CharacterBuffPackets.RemoveOpcode, sequence,
            add ? Client110CharacterBuffPackets.AddUntimed(rows) : Client110CharacterBuffPackets.Remove(rows)), token);
}
