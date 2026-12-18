using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    public async Task InitializeLocalEntryAsync(CancellationToken token)
    {
        using var db=await OpenLocal(token);
        await SqliteSchemaMigrations.InitializeAsync(db, NextSchemaModule.LocalEntry, token);
        // Select WAL only after recognizing/upgrading the database. Keep FULL
        // synchronous commits; separate receipt pages then avoid rewriting and
        // syncing the whole history for each small character/receipt mutation.
        using var journal=db.CreateCommand();journal.CommandText="PRAGMA journal_mode=WAL";
        if(!string.Equals(await journal.ExecuteScalarAsync(token) as string,"wal",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Local gameplay storage requires WAL journal mode");
    }
    public async Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);using var transaction=db.BeginTransaction(deferred:true);
            var snapshot=await ReadLocalSnapshot(db,transaction,token);Fence(snapshot,owner,epoch);
            token.ThrowIfCancellationRequested();transaction.Commit();return snapshot;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("Query",ex);}
    }
    public async ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)
    {
        if(owner==Guid.Empty)throw new ArgumentException("Local account ownership requires an actual session identity",nameof(owner));
        SqliteConnection? db=null;SqliteTransaction? transaction=null;
        try
        {
            db=await OpenLocal(token);transaction=db.BeginTransaction();
            var before=await ReadLocalSnapshot(db,transaction,token);long epoch=checked(before.Epoch+1);
            using var command=db.CreateCommand();command.Transaction=transaction;
            command.CommandText="""
                UPDATE local_entry_accounts SET owner=$owner,epoch=$epoch,phase=$phase,selected_id=NULL
                WHERE account='local' AND epoch=$oldEpoch AND (owner=$oldOwner OR (owner IS NULL AND $oldOwner IS NULL));
                """;
            command.Parameters.AddWithValue("$owner",owner.ToString("N"));command.Parameters.AddWithValue("$epoch",epoch);
            command.Parameters.AddWithValue("$phase",(int)LocalEntryPhase.Authenticated);command.Parameters.AddWithValue("$oldEpoch",before.Epoch);
            command.Parameters.AddWithValue("$oldOwner",before.OwnerGuid==Guid.Empty?DBNull.Value:before.OwnerGuid.ToString("N"));
            if(await command.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
            var proposed=await ReadLocalSnapshot(db,transaction,token);
            if(!SameSharedAccount(before,proposed))throw new InvalidDataException("Login cannot change shared account facts");
            token.ThrowIfCancellationRequested();
            return new LocalWrite(db,transaction,proposed);
        }
        catch(Exception ex)
        {
            try{transaction?.Dispose();}finally{db?.Dispose();}
            if(ex is SqliteException)throw new LocalEntryPersistenceException("Prepare",ex);
            throw;
        }
    }
    public async ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,
        LocalCharacterTemplate template,uint created,CancellationToken token)
    {
        if(!LocalEntryRules.ValidName(name) || template.Job>15)throw new ArgumentException("Invalid local character input");
        if(template.Gameplay.CharacterRename is not null)throw new InvalidDataException("Character creation cannot grant rename entitlement");
        SqliteConnection? db=null;SqliteTransaction? transaction=null;
        try
        {
            db=await OpenLocal(token);transaction=db.BeginTransaction();var current=await ReadLocalSnapshot(db,transaction,token);Fence(current,expected);
            if(current.Phase!=LocalEntryPhase.CharacterList)throw new LocalEntryLeaseException();
            if(current.Characters.Length>=LocalCharacterSlots.Capacity(current.Premium))throw new LocalEntryCapacityException();
            string key=LocalEntryRules.NameKey(name);
            if(current.Characters.Any(c=>LocalEntryRules.NameKey(c.Name)==key))throw new LocalEntryNameTakenException();
            if(await NameUnavailable(db,transaction,name,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),token))throw new LocalEntryNameTakenException();
            int slot=Enumerable.Range(0,LocalCharacterSlots.Capacity(current.Premium)).First(index=>current.Characters.All(c=>c.StorageSlot!=index));
            using var command=db.CreateCommand();command.Transaction=transaction;
            // Existing templates keep their direct-town policy. New resource-backed
            // openings retain their outdoor return point until completion.
            command.CommandText="""
                INSERT INTO local_entry_characters(account,storage_slot,name,name_key,job,level,created,revision,
                    stats_json,resource_hash,town,area,x,y,direction,state,wire_tail,gameplay_json,bag_expansion,coin)
                SELECT 'local',$slot,$name,$nameKey,$job,1,$created,0,$stats,$hash,$town,$area,$x,$y,$direction,$state,100,$gameplay,0,$coin
                WHERE EXISTS(SELECT 1 FROM local_entry_accounts WHERE account='local' AND owner=$owner AND epoch=$epoch AND phase=$phase);
                """;
            command.Parameters.AddWithValue("$slot",slot);command.Parameters.AddWithValue("$name",name);command.Parameters.AddWithValue("$nameKey",key);
            command.Parameters.AddWithValue("$job",template.Job);command.Parameters.AddWithValue("$created",(long)created);
            command.Parameters.AddWithValue("$stats",JsonSerializer.Serialize(template.Stats));command.Parameters.AddWithValue("$hash",template.SourceHash);
            var opening=template.Gameplay.Tutorial;
            var point=opening?.ReturnPoint??new LocalTownPoint(38,1,450,234,5);
            command.Parameters.AddWithValue("$town",point.Town);command.Parameters.AddWithValue("$area",point.Area);
            command.Parameters.AddWithValue("$x",point.X);command.Parameters.AddWithValue("$y",point.Y);
            command.Parameters.AddWithValue("$direction",point.Direction);command.Parameters.AddWithValue("$state",opening is null?3:0);
            command.Parameters.AddWithValue("$gameplay",JsonSerializer.Serialize(template.Gameplay));
            command.Parameters.AddWithValue("$coin",LocalEntryRules.InitialRevivalCoins);
            LocalExpected(command,expected);
            if(await command.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
            var proposed=await ReadLocalSnapshot(db,transaction,token);
            if(!SameSharedAccount(expected,proposed))throw new InvalidDataException("Character creation cannot change shared account facts");
            token.ThrowIfCancellationRequested();
            return new LocalWrite(db,transaction,proposed);
        }
        catch(Exception ex)
        {
            try{transaction?.Dispose();}finally{db?.Dispose();}
            if(ex is SqliteException)throw new LocalEntryPersistenceException("Prepare",ex);
            throw;
        }
    }
    public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,
        bool releaseOwner,CancellationToken token)=>PrepareSaveCore(expected,next,releaseOwner,[],token);
    public ValueTask<IPreparedLocalEntryWrite> PrepareTownArrivalAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,
        ImmutableArray<LocalQuestDefinition> definitions,CancellationToken token)
    {
        if(definitions.IsDefaultOrEmpty||definitions.Length>20||definitions.Select(q=>q.Id).Distinct().Count()!=definitions.Length
            ||expected.Selected is not {} previous||next.Selected is not {} selected||selected.Id!=previous.Id
            ||selected.Revision!=checked(previous.Revision+1)
            ||expected.Phase!=LocalEntryPhase.TownReady||next.Phase!=LocalEntryPhase.TownReady)
            throw new ArgumentException("Range arrival requires a bounded owned town motion plan");
        return PrepareSaveCore(expected,next,false,definitions,token);
    }
    private async ValueTask<IPreparedLocalEntryWrite> PrepareSaveCore(LocalAccountSnapshot expected,LocalAccountSnapshot next,
        bool releaseOwner,ImmutableArray<LocalQuestDefinition> arrivalDefinitions,CancellationToken token)
    {
        if(next.Account!=LocalAccountSnapshot.LocalAccount || next.Epoch!=expected.Epoch
            || (!releaseOwner && next.OwnerGuid!=expected.OwnerGuid)
            || (releaseOwner && (next.OwnerGuid!=Guid.Empty || next.Phase!=LocalEntryPhase.Exited || next.Selected!=null)))
            throw new ArgumentException("Invalid local ownership transition");
        if(!SameSharedAccount(expected,next))throw new InvalidDataException("Entry and position saves cannot change shared account facts");
        SqliteConnection? db=null;SqliteTransaction? transaction=null;
        try
        {
            db=await OpenLocal(token);transaction=db.BeginTransaction();var current=await ReadLocalSnapshot(db,transaction,token);Fence(current,expected);
            if(expected.Selected is { } previous)
            {
                var persisted=current.Characters.SingleOrDefault(c=>c.Id==previous.Id);
                if(persisted==null || persisted.Revision!=previous.Revision)throw new LocalEntryLeaseException();
            }
            if(next.Selected is { } selected)
            {
                var persisted=current.Characters.SingleOrDefault(c=>c.Id==selected.Id);
                if(persisted==null)throw new LocalEntryLeaseException();
                LocalCharacterRenameRules.RequireUnchanged(persisted,selected);
                if(selected.Name!=persisted.Name)throw new InvalidDataException("Entry save cannot change a character name");
                if(expected.Selected is null&&LocalCharacterRenameRules.State(persisted).Pending)
                    throw new InvalidDataException("Pending character rename must finish before selection");
                if(expected.Selected!=null && selected.Id!=expected.Selected.Id)throw new ArgumentException("Changing an already selected character requires returning to the roster");
                bool arrival=!arrivalDefinitions.IsDefaultOrEmpty;
                if(arrival)
                {
                    if(!LocalItemRules.SameProfile(persisted.Gameplay,expected.Selected!.Gameplay))throw new LocalEntryLeaseException();
                    var motion=persisted with {Town=selected.Town,Area=selected.Area,X=selected.X,Y=selected.Y,
                        Direction=selected.Direction,State=selected.State,WireTail=selected.WireTail,
                        RoomReturnPoint=selected.RoomReturnPoint,Revision=selected.Revision};
                    var qualified=LocalQuestTownRange.RevalidateSavedDestination(persisted,motion,arrivalDefinitions);
                    if(ReferenceEquals(qualified,motion)||JsonSerializer.Serialize(qualified)!=JsonSerializer.Serialize(selected))
                        throw new ArgumentException("Town motion may only append arrival facts proven by its actual destination");
                }
                if(selected.Revision!=persisted.Revision)
                {
                    bool motion=expected.Selected!=null && expected.Phase==LocalEntryPhase.TownReady && next.Phase==LocalEntryPhase.TownReady;
                    bool roomSelection=expected.Selected is null && expected.Phase is LocalEntryPhase.Authenticated or LocalEntryPhase.CharacterList
                        && next.Phase==LocalEntryPhase.Selected
                        && selected.Town==38 && selected.Area==1
                        && (persisted.Town==38 && persisted.Area==1
                            ? selected.X==persisted.X && selected.Y==persisted.Y && selected.Direction==persisted.Direction && selected.State==persisted.State
                            : selected.State==0)
                        && (selected.RoomReturnPoint==persisted.RoomReturnPoint || selected.RoomReturnPoint is null || selected.RoomReturnPoint is {Town:<=byte.MaxValue,Area:<=byte.MaxValue,X:<=32767,Y:<=32767,Direction:<=7} loginExit
                            && !(loginExit.Town==38 && loginExit.Area==1))
                        && JsonSerializer.Serialize(selected with {Town=persisted.Town,Area=persisted.Area,X=persisted.X,Y=persisted.Y,
                            Direction=persisted.Direction,State=persisted.State,RoomReturnPoint=persisted.RoomReturnPoint,Revision=persisted.Revision})
                            ==JsonSerializer.Serialize(persisted);
                    if(!(motion||roomSelection) || selected.Revision!=checked(persisted.Revision+1) || selected.Direction>7)
                        throw new LocalEntryLeaseException();
                    using var position=db.CreateCommand();position.Transaction=transaction;
                    position.CommandText=$"""
                        UPDATE local_entry_characters SET town=$town,area=$area,x=$x,y=$y,direction=$direction,state=$state,
                            wire_tail=$wireTail,revision=$nextRevision{(arrival?",gameplay_json=$gameplay":"")},
                            return_town=$returnTown,return_area=$returnArea,return_x=$returnX,return_y=$returnY,return_direction=$returnDirection
                        WHERE account='local' AND id=$id AND revision=$revision
                        AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account='local' AND owner=$owner AND epoch=$epoch AND phase=$phase);
                        """;
                    position.Parameters.AddWithValue("$x",selected.X);position.Parameters.AddWithValue("$y",selected.Y);
                    position.Parameters.AddWithValue("$town",selected.Town);position.Parameters.AddWithValue("$area",selected.Area);
                    position.Parameters.AddWithValue("$state",selected.State);
                    position.Parameters.AddWithValue("$direction",selected.Direction);position.Parameters.AddWithValue("$wireTail",selected.WireTail);
                    if(arrival)position.Parameters.AddWithValue("$gameplay",await SerializeGameplayAsync(db,transaction,selected.Id,selected.Gameplay,token));
                    position.Parameters.AddWithValue("$returnTown",selected.RoomReturnPoint is {} r1?(object)r1.Town:DBNull.Value);
                    position.Parameters.AddWithValue("$returnArea",selected.RoomReturnPoint is {} r2?(object)r2.Area:DBNull.Value);
                    position.Parameters.AddWithValue("$returnX",selected.RoomReturnPoint is {} r3?(object)r3.X:DBNull.Value);
                    position.Parameters.AddWithValue("$returnY",selected.RoomReturnPoint is {} r4?(object)r4.Y:DBNull.Value);
                    position.Parameters.AddWithValue("$returnDirection",selected.RoomReturnPoint is {} r5?(object)r5.Direction:DBNull.Value);
                    position.Parameters.AddWithValue("$nextRevision",selected.Revision);position.Parameters.AddWithValue("$id",(long)selected.Id);
                    position.Parameters.AddWithValue("$revision",persisted.Revision);LocalExpected(position,expected);
                    if(await position.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
                }
            }
            using var account=db.CreateCommand();account.Transaction=transaction;
            account.CommandText="""
                UPDATE local_entry_accounts SET phase=$nextPhase,selected_id=$selected,owner=$nextOwner,game_options=$gameOptions,hotkeys=$hotkeys
                WHERE account='local' AND owner=$owner AND epoch=$epoch AND phase=$phase
                AND (selected_id=$beforeSelected OR (selected_id IS NULL AND $beforeSelected IS NULL));
                """;
            account.Parameters.AddWithValue("$nextPhase",(int)next.Phase);account.Parameters.AddWithValue("$selected",next.Selected is { } value?(object)(long)value.Id:DBNull.Value);
            account.Parameters.AddWithValue("$nextOwner",releaseOwner?DBNull.Value:expected.OwnerGuid.ToString("N"));
            account.Parameters.AddWithValue("$gameOptions",next.GameOptions.ToArray());
            account.Parameters.AddWithValue("$hotkeys",next.Hotkeys.ToArray());
            account.Parameters.AddWithValue("$beforeSelected",expected.Selected is { } old?(object)(long)old.Id:DBNull.Value);LocalExpected(account,expected);
            if(await account.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
            var proposed=await ReadLocalSnapshot(db,transaction,token);
            if(!SameSharedAccount(expected,proposed))throw new InvalidDataException("Entry and position saves changed shared account facts");
            token.ThrowIfCancellationRequested();
            return new LocalWrite(db,transaction,proposed);
        }
        catch(Exception ex)
        {
            try{transaction?.Dispose();}finally{db?.Dispose();}
            if(ex is SqliteException)throw new LocalEntryPersistenceException("Prepare",ex);
            throw;
        }
    }
    public async Task ReleaseOwnerAsync(Guid owner,CancellationToken token)
    {
        if(owner==Guid.Empty)return;
        using var db=await OpenLocal(token);using var transaction=db.BeginTransaction();
        var current=await ReadLocalSnapshot(db,transaction,token);
        if(current.OwnerGuid!=owner)return;
        if(current.Selected is {} selected)
        {
            var frozen=LocalPetCareRules.Freeze(selected.Gameplay,owner,current.Epoch,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            if(!LocalSpecialAssetsRules.SameState(frozen.SpecialAssets,selected.Gameplay.SpecialAssets))
            {
                using var pet=db.CreateCommand();pet.Transaction=transaction;
                pet.CommandText="UPDATE local_entry_characters SET gameplay_json=$profile,revision=revision+1 WHERE id=$id AND revision=$revision";
                pet.Parameters.AddWithValue("$profile",await SerializeGameplayAsync(db,transaction,selected.Id,frozen,token));pet.Parameters.AddWithValue("$id",selected.Id);
                pet.Parameters.AddWithValue("$revision",selected.Revision);
                if(await pet.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
            }
        }
        using var command=db.CreateCommand();command.Transaction=transaction;
        command.CommandText="UPDATE local_entry_accounts SET owner=NULL,phase=$phase,selected_id=NULL WHERE account='local' AND owner=$owner";
        command.Parameters.AddWithValue("$phase",(int)LocalEntryPhase.Exited);command.Parameters.AddWithValue("$owner",owner.ToString("N"));
        await command.ExecuteNonQueryAsync(token);token.ThrowIfCancellationRequested();transaction.Commit();
    }
    private async Task<SqliteConnection> OpenLocal(CancellationToken token)
    {
        var db=new SqliteConnection(_connectionString){DefaultTimeout=2};
        try{await db.OpenAsync(token);return db;}catch{db.Dispose();throw;}
    }
    private static void LocalExpected(SqliteCommand command,LocalAccountSnapshot expected)
    {
        command.Parameters.AddWithValue("$owner",expected.OwnerGuid.ToString("N"));command.Parameters.AddWithValue("$epoch",expected.Epoch);
        command.Parameters.AddWithValue("$phase",(int)expected.Phase);
    }
    private static void Fence(LocalAccountSnapshot actual,Guid owner,long epoch)
    {if(!LocalEntryRules.Owns(actual,owner) || actual.Epoch!=epoch)throw new LocalEntryLeaseException();}
    private static void Fence(LocalAccountSnapshot actual,LocalAccountSnapshot expected)
    {
        Fence(actual,expected.OwnerGuid,expected.Epoch);
        if(actual.Phase!=expected.Phase || actual.Selected?.Id!=expected.Selected?.Id || !SameSharedAccount(actual,expected))throw new LocalEntryLeaseException();
    }
    private async Task<LocalAccountSnapshot> ReadLocalSnapshot(SqliteConnection db,SqliteTransaction transaction,CancellationToken token)
    {
        Guid owner;long epoch,cera,assetRevision,cargoGold;LocalEntryPhase phase;ushort? selectedId;ImmutableArray<byte> gameOptions,hotkeys;
        using(var account=db.CreateCommand())
        {
            account.Transaction=transaction;account.CommandText="SELECT owner,epoch,phase,selected_id,cera,asset_revision,game_options,cargo_gold,hotkeys FROM local_entry_accounts WHERE account='local'";
            using var reader=await account.ExecuteReaderAsync(token);if(!await reader.ReadAsync(token))throw new LocalEntryLeaseException();
            owner=reader.IsDBNull(0)?Guid.Empty:Guid.ParseExact(reader.GetString(0),"N");epoch=reader.GetInt64(1);phase=(LocalEntryPhase)reader.GetInt32(2);
            selectedId=reader.IsDBNull(3)?null:checked((ushort)reader.GetInt64(3));cera=reader.GetInt64(4);
            assetRevision=reader.GetInt64(5);
            gameOptions=ImmutableArray.CreateRange((byte[])reader.GetValue(6));cargoGold=reader.GetInt64(7);hotkeys=ImmutableArray.CreateRange((byte[])reader.GetValue(8));
        }
        var characters=ImmutableArray.CreateBuilder<LocalCharacter>();
        using(var command=db.CreateCommand())
        {
            command.Transaction=transaction;command.CommandText="""
                SELECT id,storage_slot,name,job,level,created,revision,stats_json,resource_hash,town,area,x,y,direction,state,wire_tail,
                    return_town,return_area,return_x,return_y,return_direction,gameplay_json
                FROM local_entry_characters WHERE account='local' ORDER BY storage_slot,id;
                """;
            using var reader=await command.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))
            {
                var stats=JsonSerializer.Deserialize<LocalCharacterStats>(reader.GetString(7)) ?? throw new InvalidDataException("Local character stats are absent");
                int absent=Enumerable.Range(16,5).Count(reader.IsDBNull);
                if(absent is not (0 or 5))throw new InvalidDataException("Local room return point is incomplete");
                LocalTownPoint? returnPoint=absent==5?null:new(checked((ushort)reader.GetInt32(16)),checked((ushort)reader.GetInt32(17)),
                    checked((ushort)reader.GetInt32(18)),checked((ushort)reader.GetInt32(19)),checked((byte)reader.GetInt32(20)));
                characters.Add(new(checked((ushort)reader.GetInt64(0)),checked((byte)reader.GetInt32(1)),reader.GetString(2),checked((byte)reader.GetInt32(3)),
                    checked((byte)reader.GetInt32(4)),checked((uint)reader.GetInt64(5)),reader.GetInt64(6),stats,
                    checked((ushort)reader.GetInt32(9)),checked((ushort)reader.GetInt32(10)),checked((ushort)reader.GetInt32(11)),checked((ushort)reader.GetInt32(12)),
                    checked((byte)reader.GetInt32(13)),checked((byte)reader.GetInt32(14)),reader.GetString(8),checked((ushort)reader.GetInt32(15)),returnPoint)
                    {Gameplay=ReadGameplayJson(reader.GetString(21))});
            }
        }
        // The weapon and character are read under the same transaction and become
        // one immutable character snapshot; ordinary position writes never replace it.
        using(var command=db.CreateCommand())
        {
            command.Transaction=transaction;command.CommandText="""
                SELECT w.character_id,w.instance_id,w.template_id,w.quality_seed,w.durability,w.maximum_durability,
                    w.minimum_level,w.usable_jobs,w.resource_hash,w.raw119,w.attributes_json,w.detail,w.weapon_qualification_json,w.slot
                FROM local_weapon_assets w JOIN local_entry_characters c ON c.id=w.character_id
                WHERE c.account='local' AND w.location=3 ORDER BY w.character_id,w.slot;
                """;
            using var reader=await command.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))
            {
                ushort weaponCharacterId=checked((ushort)reader.GetInt64(0));int index=-1;
                for(int i=0;i<characters.Count;i++)if(characters[i].Id==weaponCharacterId){index=i;break;}
                if(index<0)throw new InvalidDataException("Weapon owner is absent");
                var weapon=new LocalEquippedWeapon(Guid.ParseExact(reader.GetString(1),"N"),checked((uint)reader.GetInt64(2)),
                    checked((uint)reader.GetInt64(3)),checked((ushort)reader.GetInt32(4)),checked((ushort)reader.GetInt32(5)),
                    checked((byte)reader.GetInt32(6)),checked((ushort)reader.GetInt32(7)),reader.GetString(8))
                    {Qualification=WeaponQualification(checked((uint)reader.GetInt64(2)),reader.GetString(8),reader.GetString(12),
                        checked((ushort)reader.GetInt32(5)),checked((byte)reader.GetInt32(6)),checked((ushort)reader.GetInt32(7)),reader.GetString(10))};
                var character=characters[index];
                if(!weapon.IsValidFor(character.Job,byte.MaxValue))throw new InvalidDataException("Saved weapon is incompatible with its character");
                string attributesJson=reader.GetString(10);
                var attributes=attributesJson=="null"?null:JsonSerializer.Deserialize<LocalItemAttributes>(attributesJson);
                ushort weaponSlot=checked((ushort)reader.GetInt32(13));
                var worn=LocalItemRules.FromWeapon(new(weapon,3,weaponSlot,ImmutableArray.CreateRange((byte[])reader.GetValue(9)),
                    attributes,ImmutableArray.CreateRange((byte[])reader.GetValue(11))){FrozenTemplate=ReadFrozenWeaponTemplate(attributesJson)});
                if(!LocalItemRules.WearSlot(worn)||weaponSlot==LocalOffhandWeaponRules.Slot&&!LocalOffhandWeaponRules.Allows(character,worn.Template))
                    throw new InvalidDataException("Saved weapon worn slot or wearer is invalid");
                characters[index]=character with {Weapon=weaponSlot==12?weapon:character.Weapon,Worn=character.Worn.Add(worn)};
            }
        }
        using(var command=db.CreateCommand())
        {
            command.Transaction=transaction;command.CommandText="""
                SELECT i.character_id,i.instance_id,i.template_json,i.count,i.slot,i.attributes_json,i.raw119,i.detail
                FROM local_item_assets i JOIN local_entry_characters c ON c.id=i.character_id
                WHERE c.account='local' AND i.location=3 ORDER BY i.character_id,i.slot;
                """;
            using var reader=await command.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))
            {
                ushort wornCharacterId=checked((ushort)reader.GetInt64(0));int index=-1;
                for(int i=0;i<characters.Count;i++)if(characters[i].Id==wornCharacterId){index=i;break;}
                if(index<0)throw new InvalidDataException("Ordinary equipment owner is absent");
                var row=new LocalItemAsset(Guid.ParseExact(reader.GetString(1),"N"),
                    JsonSerializer.Deserialize<LocalItemTemplate>(reader.GetString(2))??throw new InvalidDataException("Saved worn template is absent"),
                    checked((uint)reader.GetInt64(3)),3,checked((ushort)reader.GetInt32(4)),
                    JsonSerializer.Deserialize<LocalItemAttributes>(reader.GetString(5))??throw new InvalidDataException("Saved worn attributes are absent"),
                    ImmutableArray.CreateRange((byte[])reader.GetValue(6)),ImmutableArray.CreateRange((byte[])reader.GetValue(7)));
                var character=characters[index];
                if(!LocalItemRules.ValidTemplate(row.Template) || !LocalItemRules.WearSlot(row) || row.Count!=1
                    || row.Attributes.Durability>row.Template.MaximumDurability || row.Attributes.QualitySeed is 0 or >=999999999
                    || (row.Template.UsableJobs&(1<<character.Job))==0
                    || character.Worn.Any(other=>other.Slot==row.Slot || other.InstanceId==row.InstanceId))
                    throw new InvalidDataException("Saved ordinary equipment does not match its native slot or wearer");
                characters[index]=character with {Worn=character.Worn.Add(row).OrderBy(other=>other.Slot).ToImmutableArray()};
            }
        }
        var entries=characters.ToImmutable();foreach(var character in entries)_=LocalCharacterRenameRules.State(character);
        LocalCharacter? selected=selectedId is { } id?entries.Single(c=>c.Id==id):null;
        var exchange=await ReadFateExchange(db,transaction,assetRevision,token);
        var premium=await ReadPremium(db,transaction,token);
        var snapshot=new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount,owner,epoch,phase,entries,selected,cera,AssetRevision:assetRevision) {Exchange=exchange,GameOptions=gameOptions,Hotkeys=hotkeys,Premium=premium,AccountCargoGold=cargoGold};
        _=await ReadGlobalAssetIdentityIndex(db,transaction,snapshot,token);return snapshot;
    }
    private sealed class LocalWrite(SqliteConnection db,SqliteTransaction transaction,LocalAccountSnapshot proposed) : IPreparedLocalEntryWrite
    {
        private bool _finished;
        private int _disposed;
        public LocalAccountSnapshot Proposed=>proposed;
        public void Commit()
        {
            try{transaction.Commit();_finished=true;}
            catch(SqliteException ex) when(ex.SqliteErrorCode is 5 or 6 or 19)
            {
                // These errors leave COMMIT unapplied. Only claim failure after an
                // actual rollback; otherwise preserve the original commit exception.
                bool rolledBack=false;try{transaction.Rollback();rolledBack=true;}catch(Exception){ }
                if(!rolledBack)throw;
                _finished=true;throw new LocalEntryPersistenceException("Commit",ex);
            }
        }
        public void Dispose()
        {
            if(Interlocked.Exchange(ref _disposed,1)!=0)return;
            try{if(!_finished)transaction.Rollback();}
            finally{try{transaction.Dispose();}finally{db.Dispose();}}
        }
    }
}
