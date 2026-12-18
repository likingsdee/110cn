using System.Collections.Immutable;
using MySqlConnector;
using System.Data;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalRaidSharedAdmissionStore
{
    public ValueTask<IPreparedLocalRaidSharedAdmissionWrite> PrepareSharedRaidAdmissionAsync(LocalRaidSharedAdmissionRequest request,CancellationToken token)
        =>PrepareSharedRaidAdmissionAsync(LocalRaidSharedAdmissionRules.Plan(request,token),token);
    public async ValueTask<IPreparedLocalRaidSharedAdmissionWrite> PrepareSharedRaidAdmissionAsync(LocalRaidSharedAdmissionPlan plan,CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(plan);
        token.ThrowIfCancellationRequested();
        var leaseUse=PinRaidRuntime();
        MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);var db=write.Connection;var transaction=write.Transaction;
            await LockRaidMembersAsync(write,plan.Request.Members.Select(m=>(m.Identity.Account,m.Identity.Uid)),token);
            var current=await ReadSharedAdmissionMembers(db,transaction,plan,token);
            bool replay=CommittedSharedAdmission(plan,current);
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if(!replay&&plan.Receipt.Members.Any(member=>member.TicketBefore.Attributes.ExpiresAt<=now))
                throw new InvalidDataException(LocalRaidSharedAdmissionRules.ExpiredTicket);
            await PrepareRaidAttempts(db,transaction,plan,replay,token);
            if(!replay)
            {
                var proposed=ImmutableArray.CreateBuilder<LocalRaidSharedAdmissionPreparedMember>();
                foreach(var debit in plan.Debits)
                {
                    var input=debit.Member;
                    var joined=await PrepareGameplayChangeCore(input.ExpectedAccount,input.BeforeAssets,input.ExpectedAccount.Selected!,
                        debit.Assets,null,token,sharedWrite:write);
                    proposed.Add(new(input.Identity,joined.ProposedAccount,joined.ProposedAssets));
                }
                current=proposed.ToImmutable();
                // Verify every member's final persisted aggregate in this same transaction before exposing success.
                var saved=await ReadSharedAdmissionMembers(db,transaction,plan,token);
                if(!CommittedSharedAdmission(plan,saved))throw new InvalidDataException("Complete joint admission receipt was not materialized");
                for(int index=0;index<saved.Length;index++)
                    if(!LocalItemRules.SameAssets(saved[index].Assets,current[index].Assets))throw new InvalidDataException("Joint admission persisted member differs from its complete prepared assets");
            }
            token.ThrowIfCancellationRequested();
            var owner=new AssetsWrite(write,current[0].Account,current[0].Assets);
            return new LeasedSharedAdmissionWrite(new SharedAdmissionWrite(owner,plan.Receipt,current,replay),leaseUse);
        }
        catch(Exception error)
        {
            try{DisposeFailedLocalWrite(write,error);}finally{leaseUse.Dispose();}
            if(error is MySqlException)throw new LocalEntryPersistenceException("SharedRaidAdmissionPrepare",error);throw;
        }
    }
    public async Task<LocalRaidSharedAdmissionReceipt?> ReadSharedRaidAdmissionAsync(LocalRaidSharedAdmissionRequest request,CancellationToken token)
    {
        var plan=LocalRaidSharedAdmissionRules.Plan(request,token);
        try
        {
            using var db=await _factory.OpenAsync(token);using var transaction=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            var members=await ReadSharedAdmissionMembers(db,transaction,plan,token);
            bool committed=CommittedSharedAdmission(plan,members);
            await VerifyRaidAttemptReplay(db,transaction,plan,committed,token);
            token.ThrowIfCancellationRequested();transaction.Commit();
            return committed?plan.Receipt:null;
        }
        catch(MySqlException error){throw new LocalEntryPersistenceException("SharedRaidAdmissionRead",error);}
    }
    private async Task<ImmutableArray<LocalRaidSharedAdmissionPreparedMember>> ReadSharedAdmissionMembers(MySqlConnection db,MySqlTransaction transaction,
        LocalRaidSharedAdmissionPlan plan,CancellationToken token)
    {
        var result=ImmutableArray.CreateBuilder<LocalRaidSharedAdmissionPreparedMember>();
        foreach(var member in plan.Request.Members)
        {
            token.ThrowIfCancellationRequested();
            // Admission fences and debits only this selected character. Reuse
            // the normal gameplay batch and its verified receipt memo rather
            // than loading every unrelated character before a second asset read.
            var (current,assets,_)=await ReadGameplaySnapshot(db,transaction,member.ExpectedAccount,false,token,
                selectedCharacterOnly:true,pickupAssets:member.BeforeAssets);
            Fence(current,member.Identity.OwnerGuid,member.Identity.Epoch);
            if(current.Account!=member.Identity.Account||current.Selected?.Id!=member.Identity.Uid||current.Phase!=LocalEntryPhase.TownReady)
                throw new LocalEntryLeaseException();
            LocalAssetsRules.Validate(assets,current);
            result.Add(new(member.Identity,current,assets));
        }
        return result.ToImmutable();
    }
    private static bool CommittedSharedAdmission(LocalRaidSharedAdmissionPlan plan,ImmutableArray<LocalRaidSharedAdmissionPreparedMember> current)
    {
        int found=0;
        for(int index=0;index<current.Length;index++)
            if(LocalRaidSharedAdmissionRules.IsCommitted(plan,index,current[index].Account,current[index].Assets))found++;
        if(found!=0&&found!=current.Length)throw new InvalidDataException("Partial all-member admission receipt set cannot authorize replay");
        return found==current.Length;
    }
    private sealed class SharedAdmissionWrite(IPreparedLocalAssetsWrite owner,LocalRaidSharedAdmissionReceipt receipt,
        ImmutableArray<LocalRaidSharedAdmissionPreparedMember> members,bool replay):IPreparedLocalRaidSharedAdmissionWrite
    {
        public LocalRaidSharedAdmissionReceipt Receipt=>receipt;
        public bool Replay=>replay;
        public ImmutableArray<LocalRaidSharedAdmissionPreparedMember> Members=>members;
        public void Commit()=>owner.Commit();
        public void Dispose()=>owner.Dispose();
    }
}
