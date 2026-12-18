using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalDungeonSpecialRewardCountCommand : SessionCommand
{
    public bool AfterRoomLoad {get;init;}
}
public sealed record LocalDungeonSpecialRewardCountRow(uint Dungeon,byte Used,byte Limit)
{
    public byte Remaining=>checked((byte)Math.Max(0,Limit-Used));
}
public sealed record LocalBlackPurgatoryLobbyCount(uint Dungeon,byte DailyRemaining,byte WeeklyRemaining,byte RewardRemaining);
public sealed record LocalDungeonSpecialRewardCountOutcome(long Day,byte Used,byte Limit) : IModuleOutcome
{
    public ImmutableArray<LocalDungeonSpecialRewardCountRow> Rows {get;init;}=[];
    // A separate view of the permanent weekly Oculus claim ledger. These are
    // display rows, not additions to the ordinary daily entitlement catalog.
    public ImmutableArray<LocalDungeonSpecialRewardCountRow> OculusRows {get;init;}=[];
    public ImmutableArray<LocalBlackPurgatoryLobbyCount> BlackPurgatoryRows {get;init;}=[];
    public ImmutableArray<LocalDungeonSpecialRewardCountRow> UnlimitedRewardRows {get;init;}=[];
    public bool UnlimitedExileEntry {get;init;}
    public LocalOculusEntryCounts? OculusEntryCounts {get;init;}
    [JsonIgnore]
    public LocalAssetsSnapshot? Assets {get;init;}
    public byte Remaining=>checked((byte)Math.Max(0,Limit-Used));
    public string Status=>"Current";
    [JsonIgnore]
    public ImmutableArray<IModuleState> StateChanges=>Assets is null?[]:[Assets];
}

/// <summary>Read-only projection of the same committed free-card receipts, never another counter owner.</summary>
public sealed class LocalDungeonSpecialRewardCountExecutor(ILocalAssetsStore store,
    ILocalDungeonSpecialRewardCatalog catalog,ICommandExecutor inner,TimeProvider? timeProvider=null,
    ILocalOculusRewardCatalog? oculusRewards=null,bool unlimitedRaidChallenges=false,
    ILocalBlackPurgatoryCatalog? blackPurgatory=null,ILocalBlackExileRewardCatalog? blackRewards=null) : ICommandExecutor
{
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalDungeonSpecialRewardCountCommand count)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account is null||!LocalEntryRules.Owns(account,context.SessionId)
            ||account.Selected is not {Gameplay.Initialized:true})throw new LocalEntryLeaseException();
        var limits=catalog.DailyLimits;
        var channel=context.Snapshot.Get<LocalChannelState>();
        bool oculus=channel?.Kind==LocalChannelKind.Oculus;
        bool unlimitedExile=unlimitedRaidChallenges&&channel is {Kind:LocalChannelKind.SpecialLobby,SpecialChannelId:72};
        bool unlimitedDaily=unlimitedRaidChallenges&&channel?.Kind==LocalChannelKind.Town;
        // These clients display remaining rewards by actual dungeon ID. Only publish prepared rewards for this channel.
        var unlimitedRows=(unlimitedExile||unlimitedDaily)&&blackRewards is not null
            ?blackRewards.Prepared.Where(row=>unlimitedExile
                ?row.CounterDungeonId==100000381:LocalBlackPurgatoryDailyRewardExecutor.Supported(row.DungeonId))
                .Select(row=>new LocalDungeonSpecialRewardCountRow(row.DungeonId,0,1)).ToImmutableArray():[];
        var blackModes=channel is {Kind:LocalChannelKind.SpecialLobby,SpecialChannelId:73}
            ?blackPurgatory?.Modes??[]:[];
        var weekly=oculus?oculusRewards?.Prepared??[]:[];
        if(limits.IsEmpty&&weekly.IsEmpty&&!oculus&&blackModes.IsEmpty&&!unlimitedExile&&unlimitedRows.IsEmpty)return new("LocalDungeonSpecialRewardCount",new LocalDungeonSpecialRewardCountOutcome(0,0,0));
        if(limits.Length>LocalDungeonSpecialRewardRules.MaximumCounterDungeons||limits.Select(row=>row.Dungeon).Distinct().Count()!=limits.Length
            ||limits.Any(row=>!LocalDungeonSpecialRewardRules.Supported(row.Dungeon)
                ||LocalDungeonSpecialRewardRules.CounterDungeon(row.Dungeon)!=row.Dungeon||row.Limit is 0 or >32))
            throw new InvalidDataException("Special count lacks its bounded prepared dungeon limits");
        if(!weekly.IsEmpty&&(weekly.Length!=3||weekly.Select(row=>row.DungeonId).Distinct().Count()!=3
            ||weekly.Any(row=>!LocalOculusRewardRules.Supported(row.DungeonId)
                ||row.CounterDungeonId!=LocalOculusRewardRules.Normal||row.Limit!=1||row.CycleRaw!=1)))
            throw new InvalidDataException("Oculus display count lacks its complete shared weekly resource limits");
        var previous=context.Snapshot.Get<LocalAssetsSnapshot>();
        if(previous?.BelongsTo(account)!=true)previous=null;
        // Ordinary room-load counters depend on the committed receipt history. Check
        // that exact history without turning a count read into a bag refresh.
        bool receiptsOnly=count.AfterRoomLoad&&!oculus&&blackModes.IsEmpty&&previous?.Current(account)==true
            &&previous.AccountRevision==account.AssetRevision&&await store.AreDungeonCountReceiptsCurrentAsync(account,previous,token);
        var assets=receiptsOnly?previous!:await store.ReadAssetsAsync(account,previous,token);
        token.ThrowIfCancellationRequested();
        if(!receiptsOnly)
        {
            LocalAssetsRules.Validate(assets,account);
            if(previous?.Current(account)==true&&previous.LastMove is {} replay&&LocalItemRules.SameAssets(previous,assets))
                assets=assets with {LastMove=replay};
        }
        var now=_time.GetUtcNow();long day=LocalProgressionRules.DayKey(now);
        var rows=limits.OrderBy(row=>row.Dungeon)
            .Select(row=>LocalDungeonSpecialRewardCredits.Count(assets,day,row.Limit,row.Dungeon)).ToImmutableArray();
        byte used=weekly.IsEmpty?(byte)0:LocalOculusRewardEntitlements.Used(assets,now);
        if(unlimitedRaidChallenges)used=0;
        var oculusRows=weekly.OrderBy(row=>row.DungeonId).Select(row=>new LocalDungeonSpecialRewardCountRow(row.DungeonId,used,row.Limit)).ToImmutableArray();
        var blackRows=ImmutableArray.CreateBuilder<LocalBlackPurgatoryLobbyCount>(blackModes.Length);
        if(!blackModes.IsEmpty)
        {
            var entry=LocalBlackPurgatoryEntryRules.Read(assets,now);
            foreach(var mode in blackModes)
            {
                var quota=mode.Rules.EntryQuota??throw new InvalidDataException("Missing Black Purgatory entry quota");
                var reward=blackRewards?.Get(mode.DungeonId)??throw new InvalidDataException("Missing Black Purgatory reward quota");
                bool unlimited=mode.Rules.UnlimitedChallenges;
                blackRows.Add(new(mode.DungeonId,unlimited?(byte)1:checked((byte)(quota.DailyLimit-entry.DailyUsed)),
                    unlimited?(byte)1:checked((byte)(quota.WeeklyLimit-entry.WeeklyUsed)),
                    unlimited?(byte)1:LocalBlackExileRewardRules.WeeklyRemaining(assets,reward,now)));
            }
        }
        var first=rows.IsEmpty?new LocalDungeonSpecialRewardCountRow(0,0,0):rows[0];
        return new("LocalDungeonSpecialRewardCount",new LocalDungeonSpecialRewardCountOutcome(day,first.Used,first.Limit)
            {Rows=rows,UnlimitedRewardRows=unlimitedRows,UnlimitedExileEntry=unlimitedExile,BlackPurgatoryRows=blackRows.MoveToImmutable(),OculusRows=oculusRows,OculusEntryCounts=oculus?LocalOculusEntryRules.Read(assets,now) with {UnlimitedChallenges=unlimitedRaidChallenges}:null,Assets=receiptsOnly?null:assets});
    }
}
