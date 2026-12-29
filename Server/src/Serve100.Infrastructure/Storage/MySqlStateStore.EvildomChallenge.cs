using System.Collections.Immutable;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : ILocalEvildomChallengeStore
{
    public async ValueTask<IPreparedLocalPartyDungeonWrite> PrepareLifeAsync(LocalEvildomChallengeLifeMember member,CancellationToken token)
        =>await PrepareChallengeLifeAsync([member],false,token);
    public async ValueTask<IPreparedLocalPartyDungeonWrite> PrepareReturnAsync(ImmutableArray<LocalEvildomChallengeLifeMember> members,CancellationToken token)
        =>await PrepareChallengeLifeAsync(members,true,token);
    private async ValueTask<IPreparedLocalPartyDungeonWrite> PrepareChallengeLifeAsync(ImmutableArray<LocalEvildomChallengeLifeMember> members,bool returning,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(members.IsDefaultOrEmpty||members.Length>4||!returning&&members.Length!=1||members.Select(m=>m.Expected.OwnerGuid).Distinct().Count()!=members.Length
            ||returning&&members.Any(m=>m.Command is not LocalDungeonReturnCommand||m.Context!=members[0].Context))
            throw new InvalidDataException("CN personal and complete return writers require their qualified distinct subjects");
        foreach(var member in members)member.Validate();MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);
            foreach(string account in members.Select(m=>m.Expected.Account).Order(StringComparer.Ordinal))await LockLocalAccountAsync(write,account,token);
            foreach(ushort character in members.Select(m=>m.Expected.Selected!.Id).Order())await LockAssetCharactersAsync(write,character,null,token);
            var results=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberResult>();
            foreach(var member in members)
            {
                member.Validate();var proposed=await PrepareGameplayChangeCore(member.Expected,member.Before,member.Character,member.Assets,null,token,sharedWrite:write);
                results.Add(new(proposed.ProposedAccount,proposed.ProposedAssets){BattlePassProgress=proposed.BattlePassProgress});
            }
            token.ThrowIfCancellationRequested();return new PartyDungeonWrite(this,write,results.ToImmutable());
        }
        catch(Exception error)
        {
            DisposeFailedLocalWrite(write,error);token.ThrowIfCancellationRequested();
            if(error is MySqlException)throw new LocalEntryPersistenceException("CNChallengeLifePrepare",error);throw;
        }
    }
    public async ValueTask<IPreparedLocalPartyDungeonWrite> PrepareEntryAsync(ImmutableArray<LocalEvildomChallengeEntryMember> members,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();LocalEvildomChallengeEntryRules.ValidateMembers(members);
        MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);
            foreach(string account in members.Select(m=>m.Expected.Account).Order(StringComparer.Ordinal))await LockLocalAccountAsync(write,account,token);
            foreach(ushort character in members.Select(m=>m.Expected.Selected!.Id).Order())await LockAssetCharactersAsync(write,character,null,token);
            LocalEvildomChallengeEntryRules.ValidateMembers(members);var proposed=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberResult>();
            foreach(var m in members)
            {
                var prepared=await PrepareGameplayChangeCore(m.Expected,m.Before,m.Expected.Selected!,m.Assets,null,token,sharedWrite:write);
                _=LocalEvildomChallengeEntryRules.Committed(prepared.ProposedAccount,prepared.ProposedAssets,m.Definition,m.Context,m.SelectionGeneration);
                proposed.Add(new(prepared.ProposedAccount,prepared.ProposedAssets){BattlePassProgress=prepared.BattlePassProgress});
            }
            token.ThrowIfCancellationRequested();return new PartyDungeonWrite(this,write,proposed.ToImmutable());
        }
        catch(Exception error)
        {
            DisposeFailedLocalWrite(write,error);token.ThrowIfCancellationRequested();
            if(error is MySqlException)throw new LocalEntryPersistenceException("CNChallengeEntryPrepare",error);throw;
        }
    }
    ValueTask<IPreparedLocalPartyDungeonWrite> ILocalEvildomChallengeStore.PrepareCombatAsync(ImmutableArray<LocalEvildomChallengeCombatMember> members,CancellationToken token)
        =>PrepareChallengeCombatAsync(members,token);
    private async ValueTask<IPreparedLocalPartyDungeonWrite> PrepareChallengeCombatAsync(ImmutableArray<LocalEvildomChallengeCombatMember> members,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();LocalEvildomChallengeCombatMember.ValidateMembers(members);
        MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);
            foreach(string account in members.Select(m=>m.Expected.Account).Order(StringComparer.Ordinal))await LockLocalAccountAsync(write,account,token);
            foreach(ushort character in members.Select(m=>m.Expected.Selected!.Id).Order())await LockAssetCharactersAsync(write,character,null,token);
            LocalEvildomChallengeCombatMember.ValidateMembers(members);var proposed=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberResult>();
            foreach(var m in members)
            {
                var prepared=await PrepareGameplayChangeCore(m.Expected,m.Before,m.Character,m.Assets,null,token,battlePassCombat:m.BattlePass,sharedWrite:write);
                m.Proof.ValidateMaterialized(m.Expected,m.Before,prepared.ProposedAssets);
                proposed.Add(new(prepared.ProposedAccount,prepared.ProposedAssets){BattlePassProgress=prepared.BattlePassProgress});
            }
            token.ThrowIfCancellationRequested();return new PartyDungeonWrite(this,write,proposed.ToImmutable());
        }
        catch(Exception error)
        {
            DisposeFailedLocalWrite(write,error);token.ThrowIfCancellationRequested();
            if(error is MySqlException)throw new LocalEntryPersistenceException("CNChallengeCombatPrepare",error);throw;
        }
    }
}
