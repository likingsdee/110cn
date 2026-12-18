namespace Serve100.LegacySqliteImport;

internal static partial class SnapshotTargetMap
{
    // Supported historical SQLite snapshots have no raid facts. Include each
    // current target ledger explicitly, empty, in the exact map/hash/prefix
    // verification rather than exempting business tables from validation.
    // PublishedSqlitePlan continues to reject SQLite37 and unknown raid tables.
    internal static ImportTable[] EmptyRaidTables()=>
    [
        new("local_raid_attempts",
            [new("raid_id",ImportField.Unicode),new("character_id",ImportField.Integer),new("account",ImportField.Bytes),
             new("raid_type",ImportField.Integer),new("source_identity",ImportField.Unicode),new("admission_manifest",ImportField.Unicode),
             new("admission_receipt",ImportField.Unicode),new("runtime_lease",ImportField.Unicode),new("retry_policy_json",ImportField.Unicode),
             new("retry_grant_json",ImportField.Unicode),new("policy_json",ImportField.Unicode),new("admitted_day_start",ImportField.Integer),
             new("admitted_week_start",ImportField.Integer),new("day_start",ImportField.Integer),new("week_start",ImportField.Integer),
             new("state",ImportField.Integer),new("credited",ImportField.Integer),new("close_manifest",ImportField.Unicode)],
            [0,1],[]),
        new("local_raid_phase_reward_credits",
            [new("character_id",ImportField.Integer),new("raid_type",ImportField.Integer),new("stage_index",ImportField.Integer),
             new("day_start",ImportField.Integer),new("raid_id",ImportField.Unicode)],
            [0,1,2,3],[]),
        new("local_raid_completions",
            [new("raid_id",ImportField.Unicode),new("stage_index",ImportField.Integer),new("manifest",ImportField.Unicode)],
            [0,1],[]),
        new("local_raid_reward_entitlements",
            [new("raid_id",ImportField.Unicode),new("character_id",ImportField.Integer),new("account",ImportField.Bytes),
             new("pending",ImportField.Integer),new("entitlement_json",ImportField.Unicode)],
            [0,1],[]),
        new("local_raid_shared_currency_credits",
            [new("raid_id",ImportField.Unicode),new("stage_index",ImportField.Integer),new("character_id",ImportField.Integer),
             new("account",ImportField.Bytes),new("item_id",ImportField.Integer),new("week_start",ImportField.Integer),
             new("requested",ImportField.Integer),new("granted",ImportField.Integer),new("policy_identity",ImportField.Unicode),
             new("clip_json",ImportField.Unicode)],
            [0,1,2,4],[]),
        new("local_raid_bidding_auctions",
            [new("raid_id",ImportField.Unicode),new("revision",ImportField.Integer),new("phase",ImportField.Integer),
             new("creation_json",ImportField.Unicode),new("auction_json",ImportField.Unicode)],
            [0],[]),
        new("local_raid_bidding_credits",
            [new("credit_key",ImportField.Unicode),new("raid_id",ImportField.Unicode),new("character_id",ImportField.Integer),
             new("account",ImportField.Bytes),new("kind",ImportField.Integer),new("gold",ImportField.Integer),
             new("claimed",ImportField.Integer),new("credit_json",ImportField.Unicode)],
            [0],[])
    ];
}
