using System.Collections.Immutable;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : ILocalEvildomWarStore
{
    public async ValueTask<IPreparedLocalPartyDungeonWrite> PrepareLifecycleAsync(ImmutableArray<LocalEvildomWarLifeMember> members,CancellationToken token)
    {
        if(members.IsDefaultOrEmpty||members.Length>4||members.Select(m=>m.Expected.OwnerGuid).Distinct().Count()!=members.Length)
            throw new InvalidDataException("Evildom player lifecycle cohort is incomplete or duplicated");
        foreach(var member in members)member.Validate();
        MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);
            foreach(string account in members.Select(m=>m.Expected.Account).Order(StringComparer.Ordinal))await LockLocalAccountAsync(write,account,token);
            foreach(ushort character in members.Select(m=>m.Expected.Selected!.Id).Order())await LockAssetCharactersAsync(write,character,null,token);
            var proposed=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberResult>(members.Length);
            foreach(var member in members)
            {
                member.Validate();var prepared=await PrepareGameplayChangeCore(member.Expected,member.Before,member.Character,member.Assets,null,token,sharedWrite:write);
                proposed.Add(new(prepared.ProposedAccount,prepared.ProposedAssets){BattlePassProgress=prepared.BattlePassProgress});
            }
            token.ThrowIfCancellationRequested();return new PartyDungeonWrite(this,write,proposed.MoveToImmutable());
        }
        catch(Exception error)
        {
            DisposeFailedLocalWrite(write,error);token.ThrowIfCancellationRequested();
            if(error is MySqlException)throw new LocalEntryPersistenceException("EvildomLifecyclePrepare",error);
            throw;
        }
    }
    public async ValueTask<IPreparedLocalPartyDungeonWrite> PrepareRewardClaimsAsync(
        ImmutableArray<LocalEvildomWarRewardClaimMember> members,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();LocalEvildomWarRewardClaimRules.ValidateMembers(members);
        MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);
            foreach(string account in members.Select(m=>m.Expected.Account).Order(StringComparer.Ordinal))
                await LockLocalAccountAsync(write,account,token);
            foreach(ushort character in members.Select(m=>m.Expected.Selected!.Id).Order())
                await LockAssetCharactersAsync(write,character,null,token);
            LocalEvildomWarRewardClaimRules.ValidateMembers(members);
            var proposed=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberResult>(members.Length);
            foreach(var member in members)
            {
                var prepared=await PrepareGameplayChangeCore(member.Expected,member.Before,member.Character,member.Assets,null,token,sharedWrite:write);
                _=LocalEvildomWarRewardClaimRules.ReadCommitted(prepared.ProposedAccount,prepared.ProposedAssets,member.Mode,member.Progress,
                    member.Run,member.Slot,member.SelectionGeneration);
                proposed.Add(new(prepared.ProposedAccount,prepared.ProposedAssets){BattlePassProgress=prepared.BattlePassProgress});
            }
            token.ThrowIfCancellationRequested();return new PartyDungeonWrite(this,write,proposed.MoveToImmutable());
        }
        catch(Exception error)
        {
            DisposeFailedLocalWrite(write,error);token.ThrowIfCancellationRequested();
            if(error is MySqlException)throw new LocalEntryPersistenceException("EvildomRewardPrepare",error);
            throw;
        }
    }
    public async ValueTask<IPreparedLocalPartyDungeonWrite> PrepareCombatAsync(
        ImmutableArray<LocalEvildomWarCombatMember> members,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();LocalEvildomWarCombatRules.ValidateMembers(members);
        MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);
            foreach(string account in members.Select(m=>m.Expected.Account).Order(StringComparer.Ordinal))
                await LockLocalAccountAsync(write,account,token);
            foreach(ushort character in members.Select(m=>m.Expected.Selected!.Id).Order())
                await LockAssetCharactersAsync(write,character,null,token);
            LocalEvildomWarCombatRules.ValidateMembers(members);
            var proposed=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberResult>(members.Length);
            foreach(var member in members)
            {
                var prepared=await PrepareGameplayChangeCore(member.Expected,member.Before,member.Character,member.Assets,null,token,
                    battlePassCombat:member.BattlePass,petGrowth:member.PetGrowth,sharedWrite:write);
                member.BattlePass!.ValidateMaterialized(member.Expected,member.Before,prepared.ProposedAssets);
                member.FinalRewards?.ValidateMaterialized(prepared.ProposedAccount,prepared.ProposedAssets);
                proposed.Add(new(prepared.ProposedAccount,prepared.ProposedAssets){BattlePassProgress=prepared.BattlePassProgress});
            }
            token.ThrowIfCancellationRequested();return new PartyDungeonWrite(this,write,proposed.MoveToImmutable());
        }
        catch(Exception error)
        {
            DisposeFailedLocalWrite(write,error);token.ThrowIfCancellationRequested();
            if(error is MySqlException)throw new LocalEntryPersistenceException("EvildomCombatPrepare",error);
            throw;
        }
    }
    public async ValueTask<IPreparedLocalPartyDungeonWrite> PrepareAdmissionAsync(
        ImmutableArray<LocalEvildomWarAdmissionMember> members,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        LocalEvildomWarAdmissionRules.ValidateMembers(members);
        MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);
            // Shared account order matches social transfers and ordinary party costs.
            // Every account precedes every character; no inner writer owns a transaction.
            foreach(string account in members.Select(m=>m.Expected.Account).Order(StringComparer.Ordinal))
                await LockLocalAccountAsync(write,account,token);
            foreach(ushort character in members.Select(m=>m.Expected.Selected!.Id).Order())
                await LockAssetCharactersAsync(write,character,null,token);
            LocalEvildomWarAdmissionRules.ValidateMembers(members);
            var proposed=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberResult>(members.Length);
            foreach(var member in members)
            {
                // The existing full writer fences the transaction's actual owner, epoch,
                // selected character, phase, revisions, profile and complete asset facts.
                // The exact plan above allows only this entry's fatigue and receipt triplet.
                var prepared=await PrepareGameplayChangeCore(member.Expected,member.Before,member.Plan.Character,
                    member.Plan.Assets,null,token,sharedWrite:write);
                LocalEvildomWarAdmissionRules.ValidateCommitted(prepared.ProposedAccount,prepared.ProposedAssets,member.Context,member.Mode);
                proposed.Add(new(prepared.ProposedAccount,prepared.ProposedAssets){BattlePassProgress=prepared.BattlePassProgress});
            }
            token.ThrowIfCancellationRequested();
            return new PartyDungeonWrite(this,write,proposed.MoveToImmutable());
        }
        catch(Exception error)
        {
            DisposeFailedLocalWrite(write,error);token.ThrowIfCancellationRequested();
            if(error is MySqlException)throw new LocalEntryPersistenceException("EvildomAdmissionPrepare",error);
            throw;
        }
    }
}
