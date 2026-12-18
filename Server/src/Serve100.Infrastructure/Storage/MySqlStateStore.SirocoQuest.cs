using System.Collections.Immutable;
using System.Data;
using System.Globalization;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalSirocoQuestStore
{
    public async ValueTask<ImmutableArray<LocalSirocoQuestPhase>> ReadRecentSirocoPhasesAsync(LocalAccountSnapshot account,CancellationToken token)
    {
        try
        {
            using var db=await _factory.OpenAsync(token);
            using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            FenceAssets(await ReadLocalSnapshot(db,tx,token,account.Account),account);
            using var read=db.CreateCommand();read.Transaction=tx;
            // Both stages require two clears. Only the two most recent eligible
            // completions per stage can affect this acceptance, even after re-login.
            read.CommandText="""
                WITH phases AS (
                    SELECT c.raid_id,c.stage_index,JSON_UNQUOTE(JSON_EXTRACT(c.manifest,'$.CompletedAt')) AS completed_at
                    FROM local_raid_attempts a
                    JOIN local_raid_completions c ON c.raid_id=a.raid_id AND c.stage_index IN (0,1)
                    WHERE a.account=@account AND a.character_id=@uid AND a.raid_type=6
                      AND JSON_CONTAINS(c.manifest,JSON_OBJECT('Eligible',CAST('true' AS JSON),
                          'Member',JSON_OBJECT('Uid',CAST(@uid AS UNSIGNED),'Account',@account)),'$.Members')
                ), ranked AS (
                    SELECT phases.*, ROW_NUMBER() OVER(PARTITION BY stage_index
                        ORDER BY CAST(completed_at AS DATETIME(6)) DESC,completed_at DESC,raid_id) AS ordinal
                    FROM phases
                )
                SELECT raid_id,stage_index,completed_at FROM ranked WHERE ordinal<=2
                """;
            read.Parameters.AddWithValue("@account",account.Account);read.Parameters.AddWithValue("@uid",account.Selected!.Id);
            var facts=ImmutableArray.CreateBuilder<LocalSirocoQuestPhase>(4);
            using(var rows=await read.ExecuteReaderAsync(token))
                while(await rows.ReadAsync(token))
                    facts.Add(new(Guid.ParseExact(rows.GetString(0),"N"),rows.GetByte(1),
                        DateTimeOffset.Parse(rows.GetString(2),CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind)));
            tx.Commit();return facts.ToImmutable();
        }
        catch(MySqlException ex){throw new LocalEntryPersistenceException("SirocoQuestPhaseRead",ex);}
    }
}
