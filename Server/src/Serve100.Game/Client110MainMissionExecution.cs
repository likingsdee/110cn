using System.Collections.Immutable;

namespace Serve100.Game;

public enum Client110MainMissionOperation
{
    Project = 0, DailyClaim = 1, WeeklyClaim = 2, DailyPoints = 3, WeeklyPoints = 4, Reroll = 5, AcceptedNormalChat = 6, AcceptedGuildChat = 7
}

public readonly record struct Client110MainMissionActor(Guid Owner, long Epoch, ushort Character, long Selection)
{
    public bool MatchesOwner(LocalAccountSnapshot account)
        => Owner == account.OwnerGuid && Epoch == account.Epoch && Character == account.Selected?.Id;
    public bool Matches(LocalAccountSnapshot account, long selection) => MatchesOwner(account) && Selection == selection;
}

public sealed record Client110MainMissionCommand(ushort Sequence, Client110MainMissionOperation Operation,
    int Target) : SessionCommand
{
    // Supplied only by the successful chat route. C1981 never reads this from wire data.
    public Client110MainMissionActor? ChatActor { get; init; }
}

public sealed record Client110MainMissionPlan(Client110MainMissionState? Previous,
    Client110MainMissionState Next, LocalAssetsSnapshot Assets, Client110MainMissionCommand Request,
    long At, uint Seed, uint Fame, uint AccountFame)
{
    public LocalChannelState? Channel { get; init; }
    public LocalCharacter? Character { get; init; }
    public bool MailDelivered { get; init; }
}

public interface IClient110MainMissionStore
{
    Task<Client110MainMissionState?> ReadClient110MainMissionAsync(LocalAccountSnapshot account, CancellationToken token);
    Task<uint> ReadClient110MainMissionFameAsync(LocalAccountSnapshot account, CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareClient110MainMissionAsync(LocalAccountSnapshot account,
        LocalAssetsSnapshot before, Client110MainMissionPlan plan, CancellationToken token);
}

public sealed record Client110MainMissionOutcome(bool Accepted, Client110MainMissionState? State,
    LocalAccountSnapshot Account, LocalAssetsSnapshot? Before = null, LocalAssetsSnapshot? Assets = null,
    string? Reason = null, bool MailDelivered = false) : IModuleOutcome
{
    public Client110MainMissionReplay? Replay { get; init; }
    public string Status => Accepted ? "Accepted" : "Rejected";
    public ImmutableArray<IModuleState> StateChanges => Assets is null ? (Replay is null ? [] : [Replay])
        : (Replay is null ? [Account, Assets] : [Account, Assets, Replay]);
}

public sealed record Client110MainMissionReplay(Guid Owner, long Epoch, ushort Character,
    ImmutableArray<(Client110MainMissionCommand Command, long At)> Commands) : IModuleState
{
    public static Client110MainMissionReplay For(LocalAccountSnapshot account, Client110MainMissionReplay? existing, long now)
    {
        var selected = account.Selected!;
        if (existing is null || existing.Owner != account.OwnerGuid || existing.Epoch != account.Epoch || existing.Character != selected.Id)
            return new(account.OwnerGuid, account.Epoch, selected.Id, []);
        return existing with { Commands = existing.Commands.Where(row => row.At <= now && now - row.At < 3).ToImmutableArray() };
    }

    public bool Contains(Client110MainMissionCommand request) => Commands.Any(row => row.Command == request);
    public Client110MainMissionReplay Remember(Client110MainMissionCommand request, long now)
        => this with { Commands = Commands.TakeLast(15).Append((request, now)).ToImmutableArray() };
}

public static class Client110MainMissionPlans
{
    public static Client110MainMissionPlan Create(LocalAccountSnapshot account, LocalAssetsSnapshot before,
        Client110MainMissionState? previous, Client110MainMissionCommand command, Client110MainMissionCatalog catalog,
        long now, uint seed, uint accountFame = 0, LocalChannelState? channel = null)
    {
        LocalAssetsRules.Validate(before, account);
        var character = account.Selected ?? throw new InvalidDataException("No selected Main Mission character");
        if (!Client110MainMissionRules.CanOperate(account, channel))
            throw new InvalidDataException("Main Mission requires a ready character of level 100");
        if (seed is 0 or >= 999_999_999) throw new InvalidDataException("Invalid Main Mission quality seed");
        int day = Client110MainMissionRules.DayAt(now);
        bool allowFameUpgrade = command.Operation == Client110MainMissionOperation.Project;
        bool firstDailySelection = previous?.Day != day || (allowFameUpgrade && Client110MainMissionRules.CanUpgradeDaily(previous));
        uint fame = catalog.Fame(account, before, firstDailySelection);
        bool guildMember = character.Gameplay.Guild is not null;
        var next = Client110MainMissionRules.Refresh(previous, catalog, character.Level, fame, now, seed, accountFame, guildMember, allowFameUpgrade);
        ImmutableArray<LocalAssetGrant> rewards = [];
        int cost = 0;
        bool weekly = command.Operation is Client110MainMissionOperation.WeeklyClaim or Client110MainMissionOperation.WeeklyPoints;
        if (command.Operation is not (Client110MainMissionOperation.Project or Client110MainMissionOperation.AcceptedNormalChat or Client110MainMissionOperation.AcceptedGuildChat) &&
            (previous is null || (weekly ? previous.Week != next.Week : previous.Day != next.Day)))
            throw new InvalidDataException("The active Main Mission period must be projected before this operation");
        switch (command.Operation)
        {
            case Client110MainMissionOperation.Project:
                break;
            case Client110MainMissionOperation.DailyClaim:
            case Client110MainMissionOperation.WeeklyClaim:
                var row = Client110MainMissionRules.Selected(next, weekly, command.Target);
                var definition = Client110MainMissionRules.Definition(catalog, weekly, row.Id);
                bool bonus = !weekly && Client110MainMissionRules.HasRestBonus(next, catalog, command.Target);
                next = Client110MainMissionRules.Claim(next, catalog, weekly, command.Target);
                rewards = bonus ? definition.Rewards.Select(reward => reward with { Count = checked(reward.Count * 2) }).ToImmutableArray()
                    : definition.Rewards;
                break;
            case Client110MainMissionOperation.DailyPoints:
            case Client110MainMissionOperation.WeeklyPoints:
                var tier = (weekly ? catalog.WeeklyTiers : catalog.DailyTiers).SingleOrDefault(row =>
                    row.Id == (weekly ? next.WeeklyTier : next.DailyTier));
                var claimed = weekly ? next.WeeklyMilestones : next.DailyMilestones;
                int index = weekly ? 0 : command.Target;
                if (tier is null || index < 0 || index >= tier.Rewards.Count)
                    throw new InvalidDataException("Unknown Main Mission reward tier index");
                var milestone = tier.Rewards.ElementAt(index);
                if (milestone.Key > (weekly ? next.WeeklyPoints : next.DailyPoints) || claimed.Contains(milestone.Key))
                    throw new InvalidDataException("Main Mission point reward is incomplete or already claimed");
                next = weekly ? next with { WeeklyMilestones = claimed.Add(milestone.Key) }
                    : next with { DailyMilestones = claimed.Add(milestone.Key) };
                rewards = milestone.Value;
                break;
            case Client110MainMissionOperation.Reroll:
                cost = Client110MainMissionRules.ChangeCost(next, catalog);
                next = Client110MainMissionRules.Reroll(next, catalog, command.Target, character.Level, fame, seed, guildMember);
                break;
            case Client110MainMissionOperation.AcceptedNormalChat:
            case Client110MainMissionOperation.AcceptedGuildChat:
                if (command.ChatActor is not { } actor || !actor.MatchesOwner(account) ||
                    command.Operation == Client110MainMissionOperation.AcceptedGuildChat && !guildMember)
                    throw new InvalidDataException("Guild chat was not qualified for Main Mission");
                var chat = Client110MainMissionRules.Observe(next, catalog, command.Operation == Client110MainMissionOperation.AcceptedGuildChat
                    ? Client110MainMissionGoal.GuildChat : Client110MainMissionGoal.NormalChat);
                next = chat;
                break;
            default:
                throw new InvalidDataException("Unsupported Main Mission operation");
        }
        var mappedGrants = rewards.IsEmpty
            ? ImmutableArray<LocalAssetGrant>.Empty
            : rewards.Select(reward => LocalGiftBoxRules.Grant(reward.Template, reward.Count,
                DateTimeOffset.FromUnixTimeSeconds(now), seed)).ToImmutableArray();
        var nextCharacter = character;
        bool mailDelivered = false;
        LocalAssetsSnapshot after;
        if (mappedGrants.IsEmpty && cost == 0)
        {
            after = before;
        }
        else
        {
            try
            {
                after = LocalAssetMutations.PlanChange(account, before, [], mappedGrants, new(Gold: -cost));
            }
            catch (InvalidDataException ex) when (!mappedGrants.IsEmpty && ex.Message == LocalAssetMutations.DestinationFullReason)
            {
                // 背包对应分页满时自动降级发送系统邮件，避免畅玩探索奖励被卡住。
                string key = $"mm-claim:{command.Operation}:{command.Target}:d{next.Day}:w{next.Week}:r{before.Revision}";
                var draft = new LocalSystemMailDraft("畅玩探索", "畅玩探索奖励", "因背包空间不足，您的畅玩探索任务奖励已发送至邮箱，请及时查收。", 0, mappedGrants);
                var delivery = LocalMailboxRules.Deliver(nextCharacter.Id, nextCharacter.Gameplay.Mailbox, key, draft, checked((uint)Math.Max(1L, now)));
                nextCharacter = nextCharacter with { Gameplay = nextCharacter.Gameplay with { Mailbox = delivery.Next } };
                mailDelivered = delivery.Created;
                after = LocalAssetMutations.PlanChange(account, before, [], [], new(Gold: -cost), nextCharacter: nextCharacter);
            }
        }
        return new(previous, next, after, command, now, seed, fame, accountFame)
        {
            Channel = channel,
            Character = nextCharacter,
            MailDelivered = mailDelivered
        };
    }

    public static bool Same(Client110MainMissionState? a, Client110MainMissionState? b)
        => ReferenceEquals(a, b) || (a is not null && b is not null && a.Day == b.Day && a.Week == b.Week &&
            a.ResourceHash == b.ResourceHash && a.Rest == b.Rest && a.Changes == b.Changes &&
            a.AccountFame == b.AccountFame &&
            a.DailyPoints == b.DailyPoints && a.WeeklyPoints == b.WeeklyPoints &&
            a.DailyTier == b.DailyTier && a.WeeklyTier == b.WeeklyTier &&
            a.DailyMilestones.SetEquals(b.DailyMilestones) && a.WeeklyMilestones.SetEquals(b.WeeklyMilestones) &&
            a.Daily.SequenceEqual(b.Daily) && a.Weekly.SequenceEqual(b.Weekly));
}

public sealed class Client110MainMissionExecutor(ILocalAssetsStore assets, IClient110MainMissionStore store,
    Client110MainMissionCatalog catalog, ICommandExecutor inner, Func<long>? timestamp = null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not Client110MainMissionCommand request)
            return await inner.ExecuteAsync(command, context, token);
        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        var channel = context.Snapshot.Get<LocalChannelState>();
        CommandEffect Result(bool accepted, Client110MainMissionState? state, string? reason = null)
            => new("Client110MainMission", new Client110MainMissionOutcome(accepted, state, account, Reason: reason));
        if (!LocalEntryRules.Owns(account, context.SessionId) || !Client110MainMissionRules.CanOperate(account, channel))
            return Result(request.Operation == Client110MainMissionOperation.Project, null, "Main Mission character is unavailable");
        if (request.Operation is Client110MainMissionOperation.AcceptedNormalChat or Client110MainMissionOperation.AcceptedGuildChat
            && (request.ChatActor is not { } actor ||
                !actor.Matches(account, channel?.SelectionGeneration ?? 0)))
            return Result(false, null, "Main Mission chat sender selection changed");
        Client110MainMissionState? previous = null;
        try
        {
            long now = (timestamp ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds()))();
            bool recentOnly = request.Operation is Client110MainMissionOperation.Reroll
                or Client110MainMissionOperation.AcceptedNormalChat or Client110MainMissionOperation.AcceptedGuildChat;
            var replay = recentOnly ? Client110MainMissionReplay.For(account, context.Snapshot.Get<Client110MainMissionReplay>(), now) : null;
            if (replay?.Contains(request) == true)
                return Result(false, null, "Repeated Main Mission request");
            replay = replay?.Remember(request, now);
            previous = await store.ReadClient110MainMissionAsync(account, token);
            var before = context.Snapshot.Get<LocalAssetsSnapshot>();
            if (before?.Current(account) != true)
                before = await assets.ReadAssetsAsync(account, token);
            token.ThrowIfCancellationRequested();
            int week = Client110MainMissionRules.WeekAt(now);
            bool needLiveAccountFame = previous?.Week != week
                || (request.Operation == Client110MainMissionOperation.Project && Client110MainMissionRules.CanUpgradeWeekly(previous));
            uint accountFame = needLiveAccountFame
                ? await store.ReadClient110MainMissionFameAsync(account, token)
                : previous!.AccountFame;
            var plan = Client110MainMissionPlans.Create(account, before, previous, request, catalog, now,
                checked((uint)System.Security.Cryptography.RandomNumberGenerator.GetInt32(1, 999_999_999)), accountFame, channel);
            if (Client110MainMissionPlans.Same(previous, plan.Next) && plan.Assets == before)
                return new("Client110MainMission", new Client110MainMissionOutcome(true, previous, account) { Replay = replay });
            var write = await store.PrepareClient110MainMissionAsync(account, before, plan, token);
            try
            {
                LocalPreparedGameplayProof.Validate(write, account, before, plan.Character ?? account.Selected!, plan.Assets);
                var accepted = new CommandEffect("Client110MainMission", new Client110MainMissionOutcome(true, plan.Next,
                    write.ProposedAccount, before, write.ProposedAssets, MailDelivered: plan.MailDelivered) { Replay = replay });
                return new("Client110MainMission", Prepared: new LocalDungeonPreparedEffect(write, accepted,
                    Result(false, previous, "Main Mission persistence rolled back")));
            }
            catch { write.Dispose(); throw; }
        }
        catch (LocalEntryLeaseException) { return Result(false, null, "Main Mission owner changed"); }
        catch (LocalEntryPersistenceException) { return Result(false, previous, "Main Mission persistence failed"); }
        catch (InvalidDataException ex) { return Result(false, previous, ex.Message); }
    }
}
