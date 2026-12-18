using System.Collections.Immutable;
using System.Data;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : ILocalSocialTransferStore
{
    public async Task<LocalSocialCharacter?> FindSocialCharacterAsync(string name,CancellationToken token)
    {
        if(!LocalPlayerMailRules.TextFits(name,19,19)||string.IsNullOrWhiteSpace(name))return null;
        try
        {
            await using var db=await _factory.OpenAsync(token);
            await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            string? accountName=null;ushort id=0;
            using(var query=db.CreateCommand())
            {
                query.Transaction=tx;query.CommandText="SELECT account,id FROM local_entry_characters WHERE name_key=@key";
                query.Parameters.AddWithValue("@key",StrictUtf8.GetBytes(LocalEntryRules.NameKey(name)));
                await using var reader=await query.ExecuteReaderAsync(token);
                if(await reader.ReadAsync(token)){accountName=ReadLocalUtf8(reader,0);id=checked((ushort)reader.GetInt64(1));}
            }
            if(accountName is null){await tx.CommitAsync(token);return null;}
            var account=await ReadLocalSnapshot(db,tx,token,accountName);
            var character=account.Characters.SingleOrDefault(c=>c.Id==id&&LocalEntryRules.NameKey(c.Name)==LocalEntryRules.NameKey(name))
                ??throw new InvalidDataException("Social recipient identity changed in a read snapshot");
            await tx.CommitAsync(token);return new(account,character);
        }
        catch(MySqlException error){token.ThrowIfCancellationRequested();throw new LocalEntryPersistenceException("SocialQuery",error);}
    }

    public async Task<LocalSocialParticipant> ReadSocialParticipantAsync(LocalAccountSnapshot expected,CancellationToken token)
    {
        try
        {
            await using var db=await _factory.OpenAsync(token);
            await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
            var account=SocialFence(await ReadLocalSnapshot(db,tx,token,expected.Account),expected);
            var assets=account.Selected is null?null:await ReadAssets(db,tx,account,token);
            if(assets is not null)LocalAssetsRules.Validate(assets,account);
            await tx.CommitAsync(token);return new(account,assets);
        }
        catch(MySqlException error){token.ThrowIfCancellationRequested();throw new LocalEntryPersistenceException("SocialQuery",error);}
    }

    public async ValueTask<IPreparedLocalSocialTransferWrite> PrepareSocialTransferAsync(LocalSocialTransferPlan plan,CancellationToken token)
    {
        if(plan.Proof is not (LocalSocialPlayerMailProof or LocalPlayerTradeProof or LocalAuctionPurchaseProof or LocalExpertJobShopProof))
            throw new InvalidDataException("Social transfer proof is not a registered sealed business proof");
        if(plan.Sender.Account.Account==plan.Recipient.Account.Account)
            throw new InvalidDataException("A social pair transaction requires two distinct account owners");
        if(Volatile.Read(ref _assetCarryPolicy) is not ILocalPlayerMailPolicy policy)
            throw new InvalidDataException("Social transfers require the existing authoritative carry and attachment policy");
        bool auction=plan.Proof is LocalAuctionPurchaseProof;
        if(auction)policy=Volatile.Read(ref _auctionPolicy)??throw new InvalidDataException("Auction resource policy is not bound");
        bool playerTrade=plan.Proof is LocalPlayerTradeProof;
        bool playerMail=plan.Proof is LocalSocialPlayerMailProof;
        bool expertShop=plan.Proof is LocalExpertJobShopProof;
        string? keeperTutorialReceipt=(plan.Proof as LocalExpertJobShopProof)?.KeeperTutorialReceipt;
        ValidateSocialChange(plan.Sender,plan.SenderNext,auction,playerTrade||playerMail,expertShopCustomer:expertShop);
        ValidateSocialChange(plan.Recipient,plan.RecipientNext,auction,playerTrade||playerMail,expertShopKeeperReceipt:keeperTutorialReceipt);
        if(plan.Sender.Account.Selected?.Id!=plan.SenderNext.Character.Id)
            throw new InvalidDataException("The social sender must be its selected character");
        plan.Proof.Validate(plan,policy);
        MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);
            // Every cross-account operation acquires all account rows first, then
            // all character rows, in the same total order. No nested writer exists.
            foreach(string name in new[]{plan.Sender.Account.Account,plan.Recipient.Account.Account}.Order(StringComparer.Ordinal))
                await LockLocalAccountAsync(write,name,token);
            await LockAssetCharactersAsync(write,plan.SenderNext.Character.Id,plan.RecipientNext.Character.Id,token);
            var sender=await ReadSocialLocked(write,plan.Sender,token);
            var recipient=await ReadSocialLocked(write,plan.Recipient,token);
            var checkedPlan=plan with {Sender=sender,Recipient=recipient};
            plan.Proof.Validate(checkedPlan,policy);
            Action? checkInputs=null;
            if(plan.Proof is LocalPlayerTradeProof trade)
            {
                checkInputs=()=>LocalPlayerTradeProof.RequireUnexpired(trade.SenderOffers,trade.RecipientOffers,_clock.GetUtcNow().ToUnixTimeSeconds());
                checkInputs();
            }
            if(plan.Proof is LocalExpertJobShopProof shop)
            {
                checkInputs=()=>
                {
                    try {shop.RequireUnexpired(checkedPlan,_clock.GetUtcNow().ToUnixTimeSeconds());}
                    catch(InvalidDataException error){throw new LocalEntryPersistenceException("ExpertShopInputsExpired",error);}
                };
                checkInputs();
            }
            if(plan.Proof is LocalAuctionPurchaseProof purchase&&recipient.Account.Characters.Single(c=>c.Id==purchase.SellerCharacterId)
                .Gameplay.Auction.Listings.Single(l=>l.Id==purchase.ListingId).ExpiresAt<=DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                throw new InvalidDataException("Auction listing expired while waiting for participant locks");
            // Lifetime UID uniqueness is reserved by the registry's transactional
            // INSERT below; allocation needs no full-server read before a trade.
            var identities=new HashSet<Guid>();
            var allocated=new List<Guid>();
            Guid Allocate()
            {
                Guid id;do{id=Guid.NewGuid();}while(!identities.Add(id));
                allocated.Add(id);return id;
            }
            var nextSender=MaterializeSocial(sender,plan.SenderNext,Allocate,expertShopCustomer:expertShop);
            var nextRecipient=MaterializeSocial(recipient,plan.RecipientNext,Allocate,expertShopKeeperReceipt:keeperTutorialReceipt);
            var prepared=new SocialTransferWrite(write,nextSender.Participant,nextRecipient.Participant,nextSender.Character,nextRecipient.Character,checkInputs);
            plan.Proof.ValidateMaterialized(checkedPlan,prepared);
            await RegisterAssetUidsAsync(write,allocated,token);
            var changedIdentities=ChangedAssetIdentities(sender.Assets,nextSender.Participant.Assets,
                sender.Account.Characters.Single(c=>c.Id==nextSender.Character.Id).Gameplay,nextSender.Character.Gameplay);
            changedIdentities.Include(ChangedAssetIdentities(recipient.Assets,nextRecipient.Participant.Assets,
                recipient.Account.Characters.Single(c=>c.Id==nextRecipient.Character.Id).Gameplay,nextRecipient.Character.Gameplay));
            await ValidateRelatedAssetIdentitiesAsync(write.Connection,write.Transaction,sender.Account,
                new(changedIdentities.Identities.Except(allocated).ToHashSet(),changedIdentities.Serials),token);
            if(sender.Assets is {} senderAssets&&nextSender.Participant.Assets is {} senderNext)
                await UpdateAssetPositionsAsync(write,senderAssets,senderNext,token,sender.Account.Account);
            if(recipient.Assets is {} recipientAssets&&nextRecipient.Participant.Assets is {} recipientNext)
                await UpdateAssetPositionsAsync(write,recipientAssets,recipientNext,token,recipient.Account.Account);
            await SaveSocialAssetRows(write,sender,nextSender.Participant,recipient,nextRecipient.Participant,token);
            ReceiptJson? expectedShopReceipts=null;
            if(expertShop)
            {
                var before=sender.Assets!;
                var after=nextSender.Participant.Assets!;
                expectedShopReceipts=await SaveReceiptJsonAsync(write.Connection,write.Transaction,after.CharacterId,after.Receipts,
                    before.ReceiptStoreSnapshot as ReceiptJson,token,validatedAdditions:LocalReceiptChanges.NewReceipts(before,after))
                    ??throw new InvalidDataException("Expert shop must commit its customer receipt");
            }
            ReceiptJson? expectedKeeperReceipts=null;
            if(keeperTutorialReceipt is not null)
            {
                var before=recipient.Assets!;var after=nextRecipient.Participant.Assets!;
                expectedKeeperReceipts=await SaveReceiptJsonAsync(write.Connection,write.Transaction,after.CharacterId,after.Receipts,
                    before.ReceiptStoreSnapshot as ReceiptJson,token,validatedAdditions:LocalReceiptChanges.NewReceipts(before,after))
                    ??throw new InvalidDataException("Expert tutorial must commit its keeper action receipt");
            }
            await SaveSocialCharacter(write,sender.Account,nextSender.Character,nextSender.Participant.Assets,token);
            await SaveSocialCharacter(write,recipient.Account,nextRecipient.Character,nextRecipient.Participant.Assets,token);
            await SaveSocialAccountAssets(write,sender.Account,nextSender.Participant.Account,token);
            await SaveSocialAccountAssets(write,recipient.Account,nextRecipient.Participant.Account,token);
            // Both participants' final rows are now visible in this transaction.
            // Validate each participant's relevant instances against every owner.
            var savedSender=await ReadLocalSnapshot(write.Connection,write.Transaction,token,sender.Account.Account,validateGlobalAssets:false);
            var savedRecipient=await ReadLocalSnapshot(write.Connection,write.Transaction,token,recipient.Account.Account,validateGlobalAssets:false);
            await ValidateRelatedAssetIdentitiesAsync(write.Connection,write.Transaction,savedSender,changedIdentities,token);
            await VerifySocialSaved(write,nextSender.Participant,savedSender,token,expectedShopReceipts);
            await VerifySocialSaved(write,nextRecipient.Participant,savedRecipient,token,expectedKeeperReceipts);
            if (plan.Proof is LocalAuctionPurchaseProof { Subtype: 0 })
                await ObserveClient110ReturnAuctionAsync(write, sender.Account.Account, nextSender.Character, token);
            if(expectedShopReceipts is not null||expectedKeeperReceipts is not null)
            {
                var senderWithReceipts=expectedShopReceipts is null?nextSender.Participant:nextSender.Participant with
                    {Assets=nextSender.Participant.Assets! with {ReceiptStoreSnapshot=expectedShopReceipts}};
                var recipientWithReceipts=expectedKeeperReceipts is null?nextRecipient.Participant:nextRecipient.Participant with
                    {Assets=nextRecipient.Participant.Assets! with {ReceiptStoreSnapshot=expectedKeeperReceipts}};
                prepared=new(write,senderWithReceipts,recipientWithReceipts,nextSender.Character,nextRecipient.Character,checkInputs);
            }
            token.ThrowIfCancellationRequested();return prepared;
        }
        catch(Exception error)
        {
            DisposeFailedLocalWrite(write,error);token.ThrowIfCancellationRequested();
            if(error is MySqlException)throw new LocalEntryPersistenceException("SocialPrepare",error);
            throw;
        }
    }

    private async Task<LocalSocialParticipant> ReadSocialLocked(MySqlWriteTransaction write,LocalSocialParticipant expected,CancellationToken token)
    {
        var current=SocialFence(await ReadLocalSnapshot(write.Connection,write.Transaction,token,expected.Account.Account,validateGlobalAssets:false),expected.Account);
        var assets=current.Selected is null?null:await ReadAssets(write.Connection,write.Transaction,current,token);
        if(!SameSocialAssets(assets,expected.Assets))throw new LocalEntryLeaseException();
        return new(current,assets);
    }
    private static LocalAccountSnapshot SocialFence(LocalAccountSnapshot actual,LocalAccountSnapshot expected)
    {
        var normalized=actual with {EmptyRosterProbe=expected.EmptyRosterProbe,LastSceneTransition=expected.LastSceneTransition};
        if(!LocalAssetsRules.SameAccountFacts(normalized,expected))throw new LocalEntryLeaseException();
        return normalized;
    }
    private static bool SameSocialAssets(LocalAssetsSnapshot? first,LocalAssetsSnapshot? second)
        =>first is null?second is null:second is not null&&LocalItemRules.SameAssets(first,second);

    private static void ValidateSocialChange(LocalSocialParticipant before,LocalSocialCharacterChange change,bool auction=false,bool playerTrade=false,bool expertShopCustomer=false,string? expertShopKeeperReceipt=null)
    {
        if(change.AccountCera is {} cera&&(!auction||cera<0||cera>int.MaxValue))
            throw new InvalidDataException("Shared wallet changes require a registered auction proof");
        if(!LocalAccountIdentity.IsValid(before.Account.Account))throw new InvalidDataException("Invalid social account identity");
        var previous=before.Account.Characters.SingleOrDefault(c=>c.Id==change.Character.Id)
            ??throw new InvalidDataException("Social character is absent from its account");
        if(!auction)LocalAuctionRules.RequireUnchanged(previous.Gameplay,change.Character.Gameplay);
        if(!LocalAssetsRules.SameAccountFacts(
            new("local",Guid.Empty,0,LocalEntryPhase.Exited,[previous],null),
            new("local",Guid.Empty,0,LocalEntryPhase.Exited,[change.Character with {Gameplay=previous.Gameplay}],null)))
            throw new InvalidDataException("Social transfers cannot change unrelated character facts");
        if(before.Account.Selected is null)
        {
            if(before.Assets is not null||change.Assets is not null)throw new InvalidDataException("Unselected social accounts cannot mutate inventory");
            return;
        }
        var source=before.Assets??throw new InvalidDataException("Selected social owner assets are missing");
        var next=change.Assets??throw new InvalidDataException("Selected social owner next assets are missing");
        LocalAssetsRules.Validate(source,before.Account);
        if(before.Account.Selected.Id!=change.Character.Id)
        {
            if(!LocalItemRules.SameAssets(source,auction?next with {Cera=source.Cera}:next))throw new InvalidDataException("Nonselected mail recipients cannot change the selected character inventory");
            return;
        }
        if(expertShopKeeperReceipt is not null)
        {
            // Only one additive keeper receipt, named by the sealed shop proof.
            // Existing receipts and ordinary social transfers remain immutable.
            if(source.Receipts.ContainsKey(expertShopKeeperReceipt)||next.Receipts.Count!=source.Receipts.Count+1
                ||!next.Receipts.TryGetValue(expertShopKeeperReceipt,out var added)||added.Key!=expertShopKeeperReceipt
                ||source.Receipts.Any(pair=>!next.Receipts.TryGetValue(pair.Key,out var retained)||!LocalItemRules.SameReceipt(pair.Value,retained)))
                throw new InvalidDataException("Expert tutorial keeper may add only its exact action receipt");
        }
        if(!LocalItemRules.SameAssets(source,next with {Gold=source.Gold,Items=source.Items,Weapons=source.Weapons,LastMove=source.LastMove,Cera=auction?source.Cera:next.Cera,Receipts=expertShopCustomer||expertShopKeeperReceipt is not null?source.Receipts:next.Receipts}))
            throw new InvalidDataException("Social transfers cannot change shared wallets capacities receipts or account revisions");
        // Only the sealed shop proof may add its receipt and enchant its exact worn target.
        // All other social transfers retain the ordinary bag-only boundary.
        if(expertShopCustomer)return;
        var old=LocalItemRules.All(source);var future=LocalItemRules.All(next);
        bool Protected(LocalItemAsset row)=>row.Location!=0&&!(playerTrade&&row.Location is 47 or 48);
        if(old.Where(Protected).Any(r=>!future.Any(n=>LocalItemRules.Same(r,n)))
            ||future.Where(Protected).Any(r=>!old.Any(n=>LocalItemRules.Same(r,n))))
            throw new InvalidDataException("Social transfers may only change ordinary bag assets");
    }

    private (LocalSocialParticipant Participant,LocalCharacter Character) MaterializeSocial(LocalSocialParticipant before,
        LocalSocialCharacterChange change,Func<Guid> allocate,bool expertShopCustomer=false,string? expertShopKeeperReceipt=null)
    {
        var character=change.Character with {Revision=checked(change.Character.Revision+1),Gameplay=change.Character.Gameplay.MaterializePendingAssets(allocate)};
        var assets=change.Assets;
        if(assets is not null&&assets.CharacterId==character.Id)
        {
            assets=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(r=>r.InstanceId==Guid.Empty?r with {InstanceId=allocate()}:r))
                with {Revision=character.Revision};
            character=LocalPlayerTradeRules.MaterializeReceipts(before.Account.Characters.Single(c=>c.Id==character.Id),character,assets);
            if(expertShopCustomer||expertShopKeeperReceipt is not null)
            {
                assets=LocalExpertJobShopProof.MaterializeAssets(before.Assets!,assets);
                if(expertShopCustomer)character=character with {Weapon=assets.Equipped,Worn=assets.Worn};
            }
        }
        var account=before.Account with
        {
            Cera=change.AccountCera??before.Account.Cera,
            AssetRevision=expertShopCustomer||expertShopKeeperReceipt is not null?assets!.AccountRevision:
                checked(before.Account.AssetRevision+(change.AccountCera is {} cera&&cera!=before.Account.Cera
                    ||before.Assets is {} oldAssets&&assets is not null&&LocalPlayerTradeRules.SharedInventoryChanged(oldAssets,assets)?1:0)),
            Characters=before.Account.Characters.Select(c=>c.Id==character.Id?character:c).ToImmutableArray(),
            Selected=before.Account.Selected?.Id==character.Id?character:before.Account.Selected
        };
        if(assets is not null)
        {
            assets=assets with {Cera=account.Cera,AccountRevision=account.AssetRevision};
            assets=BindCarrySnapshot(account,assets);LocalAssetsRules.Validate(assets,account);
            if(assets.CharacterId==character.Id)LocalAssetCarryingRules.ValidateTransition(before.Account,before.Assets!,assets,character);
        }
        return(new(account,assets),character);
    }

    private static async Task SaveSocialAccountAssets(MySqlWriteTransaction write,LocalAccountSnapshot before,LocalAccountSnapshot next,CancellationToken token)
    {
        if(before.Cera==next.Cera&&before.AssetRevision==next.AssetRevision)return;
        if(next.Cera<0||next.Cera>int.MaxValue||next.AssetRevision!=checked(before.AssetRevision+1))
            throw new InvalidDataException("Social shared wallet or account revision is invalid");
        using var command=LocalCommand(write,"""
            UPDATE local_entry_accounts SET cera=@nextCera,asset_revision=@nextRevision
            WHERE account=@account AND owner<=>@owner AND epoch=@epoch AND phase=@phase
              AND selected_id<=>@selected AND asset_revision=@revision AND cera=@cera
            """);
        command.Parameters.AddWithValue("@nextCera",next.Cera);command.Parameters.AddWithValue("@nextRevision",next.AssetRevision);
        command.Parameters.AddWithValue("@account",before.Account);command.Parameters.AddWithValue("@owner",PersistedOwner(before.OwnerGuid));
        command.Parameters.AddWithValue("@epoch",before.Epoch);command.Parameters.AddWithValue("@phase",(int)before.Phase);
        command.Parameters.AddWithValue("@selected",before.Selected is {} selected?(object)selected.Id:DBNull.Value);
        command.Parameters.AddWithValue("@revision",before.AssetRevision);command.Parameters.AddWithValue("@cera",before.Cera);
        await RequireLocalWriteAsync(command,token);
    }

    private async Task SaveSocialCharacter(MySqlWriteTransaction write,LocalAccountSnapshot expected,
        LocalCharacter character,LocalAssetsSnapshot? assets,CancellationToken token)
    {
        var previous=expected.Characters.Single(c=>c.Id==character.Id);
        var profile=await PrepareProfileDocuments(write.Connection,write.Transaction,character.Id,previous.Gameplay,character.Gameplay,token);
        bool profileChanged=profile is not null;
        bool selected=assets?.CharacterId==character.Id;
        using var command=LocalCommand(write,$"""
            UPDATE local_entry_characters SET revision=@next{(profileChanged?",gameplay_json=@gameplay":"")}{(selected?",gold=@gold":"")}
            WHERE account=@account AND id=@id AND revision=@revision
            AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=@account AND owner<=>@owner AND epoch=@epoch
                AND phase=@phase AND selected_id<=>@selected AND asset_revision=@accountRevision)
            """);
        command.Parameters.AddWithValue("@next",character.Revision);command.Parameters.AddWithValue("@id",character.Id);
        command.Parameters.AddWithValue("@revision",previous.Revision);command.Parameters.AddWithValue("@account",expected.Account);
        command.Parameters.AddWithValue("@owner",PersistedOwner(expected.OwnerGuid));command.Parameters.AddWithValue("@epoch",expected.Epoch);
        command.Parameters.AddWithValue("@phase",(int)expected.Phase);command.Parameters.AddWithValue("@selected",expected.Selected is {} current?(object)current.Id:DBNull.Value);
        command.Parameters.AddWithValue("@accountRevision",expected.AssetRevision);
        if(selected)command.Parameters.AddWithValue("@gold",assets!.Gold);
        if(profile is not null)command.Parameters.AddWithValue("@gameplay",profile);
        await RequireLocalWriteAsync(command,token);
    }

    private async Task VerifySocialSaved(MySqlWriteTransaction write,LocalSocialParticipant expected,LocalAccountSnapshot saved,CancellationToken token,ReceiptJson? expectedReceipts=null)
    {
        _=SocialFence(saved,expected.Account);
        var assets=saved.Selected is null?null:await ReadAssets(write.Connection,write.Transaction,saved,token,expectedReceipts);
        if(!SameSocialAssets(assets,expected.Assets))throw new InvalidDataException("Stored social assets differ from the authorized complete mutation");
    }

    private sealed class SocialTransferWrite(MySqlWriteTransaction write,LocalSocialParticipant sender,LocalSocialParticipant recipient,
        LocalCharacter senderCharacter,LocalCharacter recipientCharacter,Action? checkInputs) : IPreparedLocalSocialTransferWrite
    {
        public LocalSocialParticipant ProposedSender=>sender;
        public LocalSocialParticipant ProposedRecipient=>recipient;
        public LocalCharacter ProposedSenderCharacter=>senderCharacter;
        public LocalCharacter ProposedRecipientCharacter=>recipientCharacter;
        public void Commit()=>write.Commit(checkInputs);
        public void Dispose()=>write.Dispose();
    }
}
