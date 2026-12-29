using System.Collections.Immutable;
using MySqlConnector;
using Serve100.Game;
using System.Text.Json;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : ILocalBlackPurgatoryStore
{
    public async ValueTask<IPreparedLocalPartyDungeonWrite> PrepareBlackPurgatoryAsync(ImmutableArray<LocalBlackPurgatoryMemberCommit> members,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(members.IsDefault||members.Length is <1 or >4||members.Any(member=>member is null)
            ||members.Select(member=>member.Expected.Account).Distinct(StringComparer.Ordinal).Count()!=members.Length
            ||members.Select(member=>member.Expected.OwnerGuid).Distinct().Count()!=members.Length
            ||members.Select(member=>member.Character.Id).Distinct().Count()!=members.Length)
            throw new InvalidDataException("Black Purgatory transaction requires one to four distinct original player owners");
        foreach(var member in members)LocalBlackPurgatoryStorageRules.Validate(member);
        var marker=members[0].Run.BlackPurgatoryEntry!;
        if(members.Any(member=>JsonSerializer.Serialize(member.Run.BlackPurgatoryEntry)!=JsonSerializer.Serialize(marker)
            ||(member.Admission is not null)!=(members[0].Admission is not null))
            ||members[0].Admission is not null&&!members.Select(member=>member.Character.Id).Order().SequenceEqual(marker.MemberCharacters.Order()))
            throw new InvalidDataException("Black Purgatory members do not share one frozen admission or event");
        MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);
            foreach(string name in members.Select(member=>member.Expected.Account).Order(StringComparer.Ordinal))await LockLocalAccountAsync(write,name,token);
            foreach(ushort id in members.Select(member=>member.Character.Id).Order())await LockAssetCharactersAsync(write,id,null,token);
            var proposed=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberResult>(members.Length);
            foreach(var member in members)
            {
                LocalBlackPurgatoryStorageRules.Validate(member);
                var scope=member.Admission is null&&!member.ReturnToLobby&&member.PetGrowth is null
                    &&member.BattlePassCombat is {NextRun.DungeonCleared:false}
                    ?DeathScope(member.Expected,member.Before,member.Character,member.Assets)
                    :DeathReadScope.Full;
                var prepared=await PrepareGameplayChangeCore(member.Expected,member.Before,member.Character,member.Assets,null,token,sharedWrite:write,
                    battlePassCombat:member.BattlePassCombat,petGrowth:member.PetGrowth,deathScope:scope);
                proposed.Add(new(prepared.ProposedAccount,prepared.ProposedAssets){BattlePassProgress=prepared.BattlePassProgress});
            }
            token.ThrowIfCancellationRequested();return new PartyDungeonWrite(this,write,proposed.MoveToImmutable());
        }
        catch(Exception error)
        {
            DisposeFailedLocalWrite(write,error);token.ThrowIfCancellationRequested();
            if(error is MySqlException)throw new LocalEntryPersistenceException("BlackPurgatoryPrepare",error);throw;
        }
    }
}
