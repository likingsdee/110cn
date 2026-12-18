using System.Collections.Immutable;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalRosterLayoutStore
{
    public ValueTask<IPreparedLocalEntryWrite> PrepareRosterLayoutAsync(LocalAccountSnapshot expected,LocalRosterLayoutCommand request,CancellationToken token)
    {
        var planned=expected with {Characters=LocalRosterLayoutRules.Apply(expected,request)};
        if(planned.Characters.Zip(expected.Characters).All(pair=>pair.First.Revision==pair.Second.Revision))
            return ReadUnchangedRosterLayoutAsync(expected,token);
        return PrepareLocalWriteAsync(async write=>
        {
            var current=LocalRosterLayoutRules.Align(await ReadLocalSnapshot(write.Connection,write.Transaction,token,expected.Account),expected.Characters);
            Fence(current,expected);
            if(!LocalAssetsRules.SameAccountFacts(current with {EmptyRosterProbe=expected.EmptyRosterProbe,LastSceneTransition=expected.LastSceneTransition},expected))
                throw new LocalEntryLeaseException();
            var originals=new Dictionary<ushort,byte[]>();
            using(var read=LocalCommand(write,"SELECT id,gameplay_json FROM local_entry_characters WHERE account=@account ORDER BY id"))
            {
                read.Parameters.AddWithValue("@account",expected.Account);
                await using var rows=await read.ExecuteReaderAsync(token);
                while(await rows.ReadAsync(token))originals.Add(rows.GetUInt16(0),rows.GetFieldValue<byte[]>(1));
            }
            using var batch=new LocalWriteBatch(write.Connection,write.Transaction);
            foreach(var character in planned.Characters.OrderBy(c=>c.Id))
            {
                var previous=current.Characters.Single(c=>c.Id==character.Id);
                if(character.Revision==previous.Revision)continue;
                using var update=LocalCommand(write,"""
                    UPDATE local_entry_characters SET gameplay_json=@gameplay,revision=@next
                    WHERE account=@account AND id=@id AND revision=@revision
                        AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=@account AND owner=@owner
                            AND epoch=@epoch AND phase=@phase AND selected_id IS NULL)
                    """);
                update.Parameters.AddWithValue("@gameplay",SerializeGameplay(originals[character.Id],character.Gameplay,token));
                update.Parameters.AddWithValue("@next",character.Revision);update.Parameters.AddWithValue("@id",character.Id);
                update.Parameters.AddWithValue("@revision",previous.Revision);AddLocalExpected(update,expected);
                await batch.AddAsync(update,token);
            }
            await batch.FlushAsync(token);
            var saved=LocalRosterLayoutRules.Align(await ReadLocalSnapshot(write.Connection,write.Transaction,token,expected.Account),expected.Characters);
            if(!LocalAssetsRules.SameAccountFacts(saved with {EmptyRosterProbe=planned.EmptyRosterProbe,LastSceneTransition=planned.LastSceneTransition},planned))
                throw new InvalidDataException("Roster layout readback differs from its complete plan");
            return planned;
        },token,expected.Account);
    }
    private async ValueTask<IPreparedLocalEntryWrite> ReadUnchangedRosterLayoutAsync(LocalAccountSnapshot expected,CancellationToken token)
    {
        var current=LocalRosterLayoutRules.Align(await ReadLocalEntryAsync(expected.OwnerGuid,expected.Epoch,token),expected.Characters);
        Fence(current,expected);
        if(!LocalAssetsRules.SameAccountFacts(current with {EmptyRosterProbe=expected.EmptyRosterProbe,LastSceneTransition=expected.LastSceneTransition},expected))
            throw new LocalEntryLeaseException();
        return new UnchangedRosterLayout(expected);
    }
    private sealed class UnchangedRosterLayout(LocalAccountSnapshot snapshot):IPreparedLocalEntryWrite
    {
        public LocalAccountSnapshot Proposed=>snapshot;
        public void Commit(){}
        public void Dispose(){}
    }
}
