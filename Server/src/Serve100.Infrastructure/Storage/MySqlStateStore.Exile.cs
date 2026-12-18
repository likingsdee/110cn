using System.Collections.Immutable;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : ILocalExileStore
{
    public async ValueTask<IPreparedLocalPartyDungeonWrite> PrepareExileAsync(LocalExileWritePlan plan,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();LocalExileWriteRules.Validate(plan);MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);
            foreach(string name in plan.Members.Select(m=>m.Expected.Account).Order(StringComparer.Ordinal))await LockLocalAccountAsync(write,name,token);
            foreach(ushort character in plan.Members.Select(m=>m.Character.Id).Order())await LockAssetCharactersAsync(write,character,null,token);
            LocalExileWriteRules.Validate(plan);
            var proposed=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberResult>(plan.Members.Length);
            foreach(var member in plan.Members)
            {
                var prepared=await PrepareGameplayChangeCore(member.Expected,member.Before,member.Character,member.Assets,null,token,
                    sharedWrite:write,battlePassCombat:member.BattlePassCombat,petGrowth:member.PetGrowth);
                proposed.Add(new(prepared.ProposedAccount,prepared.ProposedAssets){BattlePassProgress=prepared.BattlePassProgress});
            }
            token.ThrowIfCancellationRequested();return new ExileWrite(write,proposed.MoveToImmutable());
        }
        catch(Exception error)
        {
            DisposeFailedLocalWrite(write,error);token.ThrowIfCancellationRequested();
            if(error is MySqlException)throw new LocalEntryPersistenceException("ExilePrepare",error);throw;
        }
    }
    private sealed class ExileWrite(MySqlWriteTransaction write,ImmutableArray<LocalPartyDungeonMemberResult> proposed) : IPreparedLocalPartyDungeonWrite
    {
        public ImmutableArray<LocalPartyDungeonMemberResult> ProposedMembers=>proposed;
        public void Commit()=>write.Commit();public void Dispose()=>write.Dispose();
    }
}
