using System.Collections.Immutable;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed record LocalRaidCrashRecoveryResult(string Policy,Guid LeaseId,int Raids,int Members,ImmutableArray<string> Manifests);

internal sealed partial class MySqlStateStore
{
    public const string CrashFailedWithSourceRetryV1="CrashFailedWithSourceRetryV1";
    private sealed record FrozenRaidRetryPolicy(string Policy,string RuleEntrySha256,LocalRaidRewardRetrySource? Retry);
    private sealed record RecoveryAttempt(ushort Uid,string Account,byte RaidType,string SourceIdentity,string AdmissionManifest,
        string AdmissionReceipt,string RuntimeLease,string RetryPolicy,string? RetryGrant,string PolicyJson,int State,int Credited,string? CloseManifest);
    public async Task<LocalRaidCrashRecoveryResult> RecoverSharedRaidAttemptsAsync(CancellationToken token=default)
    {
        await _lease.RaidRuntime.Recovery.WaitAsync(token);
        using var use=PinRaidRuntime(requireRecovered:false);
        MySqlWriteTransaction? write=null;
        var manifests=ImmutableArray.CreateBuilder<string>();int memberCount=0;
        try
        {
            await _lease.RequireOwnershipAsync(token);
            write=await _lease.BeginWriteAsync(token);var db=write.Connection;var tx=write.Transaction;
            var raids=new List<Guid>();
            using(var read=db.CreateCommand())
            {
                read.Transaction=tx;read.CommandText="SELECT DISTINCT raid_id FROM local_raid_attempts WHERE state=0 AND runtime_lease<>@lease ORDER BY raid_id";
                read.Parameters.AddWithValue("@lease",_raidRuntimeId.ToString("N"));
                using var rows=await read.ExecuteReaderAsync(token);while(await rows.ReadAsync(token))raids.Add(Guid.ParseExact(rows.GetString(0),"N"));
            }
            var identities=new List<(string Account,ushort Uid)>();
            foreach(Guid raid in raids)identities.AddRange((await ReadRecoveryAttempts(db,tx,raid,token)).Select(a=>(a.Account,a.Uid)));
            await LockRaidMembersAsync(write,identities,token);
            foreach(Guid raidId in raids)
            {
                var attempts=await ReadRecoveryAttempts(db,tx,raidId,token);
                if(attempts.Count==0||attempts.Any(a=>a.State!=0||a.Credited!=0||a.CloseManifest is not null||a.RuntimeLease==_raidRuntimeId.ToString("N"))
                    ||attempts.Select(a=>a.RuntimeLease).Distinct(StringComparer.Ordinal).Count()!=1
                    ||attempts.Select(a=>a.AdmissionReceipt).Distinct(StringComparer.Ordinal).Count()!=1
                    ||attempts.Select(a=>a.SourceIdentity).Distinct(StringComparer.Ordinal).Count()!=1
                    ||attempts.Select(a=>ParseRaidResetPolicy(a.PolicyJson) with {EntryOnly=false}).Distinct().Count()!=1)
                    throw new InvalidDataException("Crash recovery found partial/mixed active challenge attempts; it cannot infer rollback");
                string input=attempts[0].AdmissionReceipt;var decoded=LocalRaidSharedAdmissionRules.DecodeDurableReceipt(input);var admitted=decoded.Receipt;
                if(admitted.Scope.RaidId!=raidId||admitted.Members.Length!=attempts.Count||attempts.Select(a=>a.Uid).Distinct().Count()!=attempts.Count)
                    throw new InvalidDataException("Crash recovery roster is not the complete original permanently admitted raid");
                var refunds=new Dictionary<ushort,LocalRaidFrozenReward?>();
                for(int index=0;index<admitted.Members.Length;index++)
                {
                    var member=admitted.Members[index];var row=attempts.SingleOrDefault(a=>a.Uid==member.Identity.Uid)
                        ??throw new InvalidDataException("An original admitted UID has no durable attempt");
                    if(row.Account!=member.Identity.Account||row.RaidType!=admitted.Scope.RaidType||row.AdmissionManifest!=admitted.ManifestSha256)
                        throw new InvalidDataException("Crash attempt identity/source differs from its exact admission receipt");
                    var revision=await ReadRaidReceiptRevision(db,tx,row.Account,row.Uid,token);
                    var receipts=(await ReadReceiptJsonAsync(db,tx,row.Uid,token)).Values;
                    if(!receipts.TryGetValue(LocalRaidSharedAdmissionRules.Key(admitted.Scope),out var permanent))
                        throw new InvalidDataException("Missing original permanent admission receipt is not rollback evidence");
                    LocalRaidSharedAdmissionRules.ValidateStoredReceipt(admitted,input,index,permanent,revision.Character,revision.Account);
                    refunds.Add(row.Uid,ValidateRecoveryRefund(row,decoded,member));
                }
                string manifest=LocalRaidRewardRules.Freeze(new {Policy=CrashFailedWithSourceRetryV1,RaidId=raidId,
                    OldRuntimeLease=attempts[0].RuntimeLease,RecoveryLease=_raidRuntimeId,AcquiredAtUtc=_lease.RaidRuntime.StartedAtUtc,
                    admitted.ManifestSha256,admitted.Scope,Source=decoded.Source,
                    Members=admitted.Members.Select(member=>new {member.Identity,Retry=refunds[member.Identity.Uid]})});
                foreach(var member in admitted.Members)
                {
                    var id=member.Identity;var entitlement=await ReadEntitlement(db,tx,raidId,id.Uid,token)
                        ??new(raidId,id.Account,id.Uid,[],[]);
                    if(entitlement.Account!=id.Account||entitlement.Retry is not null)
                        throw new InvalidDataException("Active crash attempt conflicts with an existing terminal retry entitlement");
                    if(refunds[id.Uid] is {} refund)
                    {
                        entitlement=entitlement with {Retry=refund,RetryManifest=manifest};
                        using var save=db.CreateCommand();save.Transaction=tx;
                        save.CommandText="""
                            INSERT INTO local_raid_reward_entitlements(raid_id,character_id,account,pending,entitlement_json)
                            VALUES(@raid,@uid,@account,@pending,@json)
                            ON DUPLICATE KEY UPDATE pending=VALUES(pending),entitlement_json=VALUES(entitlement_json);
                            """;
                        RaidKey(save,raidId,id.Uid);save.Parameters.AddWithValue("@account",id.Account);
                        save.Parameters.AddWithValue("@pending",LocalRaidRewardRules.HasPending(entitlement)?1:0);
                        save.Parameters.AddWithValue("@json",LocalRaidRewardRules.Freeze(entitlement));await save.ExecuteNonQueryAsync(token);
                    }
                    using var close=db.CreateCommand();close.Transaction=tx;
                    close.CommandText="UPDATE local_raid_attempts SET state=1,close_manifest=@manifest WHERE raid_id=@raid AND character_id=@uid AND state=0 AND runtime_lease=@old";
                    RaidKey(close,raidId,id.Uid);close.Parameters.AddWithValue("@manifest",manifest);close.Parameters.AddWithValue("@old",attempts[0].RuntimeLease);
                    if(await close.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Crash challenge changed during its single outer recovery transaction");
                }
                manifests.Add(manifest);memberCount+=admitted.Members.Length;
            }
            token.ThrowIfCancellationRequested();
            write.Commit(); // An uncertain result never opens admission or changes the exception.
            _lease.RaidRuntime.MarkRecovered();
            return new(CrashFailedWithSourceRetryV1,_raidRuntimeId,manifests.Count,memberCount,manifests.ToImmutable());
        }
        catch(Exception error){DisposeFailedLocalWrite(write,error);throw;}
        finally{try{write?.Dispose();}finally{_lease.RaidRuntime.Recovery.Release();}}
    }
    private static async Task<List<RecoveryAttempt>> ReadRecoveryAttempts(MySqlConnection db,MySqlTransaction tx,Guid raidId,CancellationToken token)
    {
        using var read=db.CreateCommand();read.Transaction=tx;
        read.CommandText="SELECT character_id,account,raid_type,source_identity,admission_manifest,admission_receipt,runtime_lease,retry_policy_json,retry_grant_json,policy_json,state,credited,close_manifest FROM local_raid_attempts WHERE raid_id=@raid ORDER BY character_id";
        read.Parameters.AddWithValue("@raid",raidId.ToString("N"));var result=new List<RecoveryAttempt>();
        using var rows=await read.ExecuteReaderAsync(token);while(await rows.ReadAsync(token))
            result.Add(new(checked((ushort)rows.GetInt32(0)),StrictUtf8.GetString(rows.GetFieldValue<byte[]>(1)),checked((byte)rows.GetInt32(2)),rows.GetString(3),rows.GetString(4),
                rows.GetString(5),rows.GetString(6),rows.GetString(7),rows.IsDBNull(8)?null:rows.GetString(8),rows.GetString(9),rows.GetInt32(10),rows.GetInt32(11),rows.IsDBNull(12)?null:rows.GetString(12)));
        return result;
    }
    private static LocalRaidFrozenReward? ValidateRecoveryRefund(RecoveryAttempt row,LocalRaidDurableAdmission decoded,LocalRaidSharedAdmissionMemberReceipt member)
    {
        var policy=JsonSerializer.Deserialize<FrozenRaidRetryPolicy>(row.RetryPolicy)??throw new InvalidDataException("Missing frozen source retry policy");
        if(policy.Policy!="SourceRewardV1"||policy.RuleEntrySha256!=decoded.Source.RuleEntrySha256)
            throw new InvalidDataException("Frozen retry policy does not bind the original admitted source");
        if(policy.Retry is null)
        {if(row.RetryGrant is not null)throw new InvalidDataException("Unexpected refund without source retry permission");return null;}
        var refund=row.RetryGrant is null?null:JsonSerializer.Deserialize<LocalRaidFrozenReward>(row.RetryGrant);
        if(refund is null||policy.Retry.Item!=member.TicketBefore.Template.TemplateId||policy.Retry.Count==0||refund.Grants.Length!=1
            ||refund.Grants[0].Count!=policy.Retry.Count||refund.Grants[0].PreserveIdentity!=Guid.Empty
            ||LocalRaidRewardRules.Freeze(refund.Grants[0].Template)!=LocalRaidRewardRules.Freeze(member.TicketBefore.Template)
            ||refund.Grants[0].Raw119.IsDefault||refund.Grants[0].Raw119.Length!=119||refund.Grants[0].Attributes.Locked
            ||refund.Wallet!=new LocalWalletChange()||!refund.SourceBoosters.IsEmpty)
            throw new InvalidDataException("Frozen crash retry grant is not the exact actual source ticket");
        if(decoded.Receipt.TicketCheckedAtUnixSeconds is {} checkedAt)
        {
            var grant=LocalGiftBoxRules.Grant(member.TicketBefore.Template,policy.Retry.Count,DateTimeOffset.FromUnixTimeSeconds(checkedAt));
            var expected=new LocalRaidFrozenReward([grant],new(),[]);
            if(LocalRaidRewardRules.Freeze(expected)!=LocalRaidRewardRules.Freeze(refund))
                throw new InvalidDataException("Frozen crash retry ticket differs from its admission-time grant");
        }
        else if(refund.Grants[0].Attributes.ExpiresAt.HasValue)
            throw new InvalidDataException("Unexpected expiry on a permanent crash retry ticket");
        return refund;
    }
}
