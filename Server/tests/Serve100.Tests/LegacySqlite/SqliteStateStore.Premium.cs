using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareSkillMasterExpiryAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalSkillMasterExpiry expiry,ILocalSkillCatalog skills,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,character,before,null,token,skillMasterExpiry:expiry,skillCatalog:skills);
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareAutomaticAwakeningRecoveryAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAutomaticAwakeningRecovery recovery,ILocalSkillCatalog skills,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,character,before,null,token,awakeningRecovery:recovery,skillCatalog:skills);
    public async ValueTask<IPreparedLocalAssetsWrite> PreparePremiumCartAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalPremiumPurchase purchase,ILocalCommerceCatalog catalog,
        ILocalItemTemplates templates,ILocalCashAvatarCatalog? avatars,CancellationToken token)
    {
        LocalCashFreePurchaseProof? free=next.Cera==before.Cera&&!LocalItemRules.SameCashPurchases(before,next)
            ?new(purchase.Lines,purchase.PurchasedAt):null;
        return await PrepareGameplayChangeCore(expected,before,character,next,null,token,premium:purchase,premiumCatalog:catalog,
            premiumAvatars:avatars,freePurchase:free,freeCatalog:catalog,freeTemplates:templates);
    }
    public async ValueTask<IPreparedLocalAssetsWrite> PreparePremiumAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalPremiumPurchase purchase,ILocalCommerceCatalog catalog,CancellationToken token)
        =>await PrepareGameplayChangeCore(expected,before,expected.Selected!,next,null,token,premium:purchase,premiumCatalog:catalog);
    private static async Task<LocalAccountPremium> ReadPremium(SqliteConnection db,SqliteTransaction transaction,CancellationToken token)
    {
        using var query=db.CreateCommand();query.Transaction=transaction;
        query.CommandText="SELECT premium_type,expires_at FROM local_account_premium WHERE account='local'";
        using var rows=await query.ExecuteReaderAsync(token);var state=LocalAccountPremium.Empty;
        while(await rows.ReadAsync(token))state=rows.GetInt32(0) switch
        {
            LocalPremiumRules.Conqueror=>state with {ConquerorExpiresAt=rows.GetInt64(1)},
            LocalPremiumRules.SkillMaster=>state with {SkillMasterExpiresAt=rows.GetInt64(1)},
            LocalPremiumRules.Crystal=>state with {CrystalExpiresAt=rows.GetInt64(1)},
            LocalPremiumRules.Growth=>state with {GrowthExpiresAt=rows.GetInt64(1)},
            _=>throw new InvalidDataException("Unimplemented saved account premium type")
        };
        await rows.DisposeAsync();
        using(var slots=db.CreateCommand())
        {
            slots.Transaction=transaction;slots.CommandText="SELECT character_slot_expansion FROM local_entry_accounts WHERE account='local'";
            state=state with {CharacterSlotExpansion=checked((byte)Convert.ToInt32(await slots.ExecuteScalarAsync(token),System.Globalization.CultureInfo.InvariantCulture))};
        }
        state=state with {Services=await ReadCharacterServices(db,transaction,token)};
        using(var pass=db.CreateCommand())
        {
            pass.Transaction=transaction;pass.CommandText="SELECT state_json FROM local_account_battle_pass WHERE account='local'";
            if(await pass.ExecuteScalarAsync(token) is string json)
                state=state with {BattlePass=System.Text.Json.JsonSerializer.Deserialize<LocalBattlePassState>(json)
                    ??throw new InvalidDataException("Saved Battle Pass state is absent")};
        }
        LocalPremiumRules.Validate(state);return state;
    }
    private static async Task SavePremium(SqliteConnection db,SqliteTransaction transaction,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,CancellationToken token)
    {
        if(before.Premium==next.Premium)return;
        if(before.Premium.CharacterSlotExpansion!=next.Premium.CharacterSlotExpansion)
        {
            _=LocalCharacterSlots.Capacity(next.Premium);
            using var slots=db.CreateCommand();slots.Transaction=transaction;
            slots.CommandText="UPDATE local_entry_accounts SET character_slot_expansion=$next WHERE account='local' AND character_slot_expansion=$before";
            slots.Parameters.AddWithValue("$next",next.Premium.CharacterSlotExpansion);
            slots.Parameters.AddWithValue("$before",before.Premium.CharacterSlotExpansion);
            if(await slots.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
        }
        await SaveCharacterServices(db,transaction,before.Premium.Services,next.Premium.Services,token);
        if(before.Premium.BattlePass!=next.Premium.BattlePass)
        {
            LocalBattlePassRules.Validate(next.Premium.BattlePass);
            using var pass=db.CreateCommand();pass.Transaction=transaction;
            pass.CommandText="INSERT INTO local_account_battle_pass(account,state_json) VALUES('local',$state) ON CONFLICT(account) DO UPDATE SET state_json=excluded.state_json";
            pass.Parameters.AddWithValue("$state",System.Text.Json.JsonSerializer.Serialize(next.Premium.BattlePass));
            if(await pass.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
        }
        // 成长契约(84)必须一起落库：漏掉它会让回读的 premium 与内存快照不一致，
        // 开带成长契约的礼包时整笔被判定为 "Stored gameplay facts differ" 而拒绝（客户端看到物品栏空间不足并断线）。
        foreach(byte type in new[]{LocalPremiumRules.Conqueror,LocalPremiumRules.SkillMaster,LocalPremiumRules.Crystal,LocalPremiumRules.Growth})
        {
            long previous=LocalPremiumRules.Deadline(before.Premium,type),expiry=LocalPremiumRules.Deadline(next.Premium,type);
            if(previous==expiry)continue;
            using var command=db.CreateCommand();command.Transaction=transaction;
            command.CommandText="""
                INSERT INTO local_account_premium(account,premium_type,expires_at) VALUES('local',$type,$expiry)
                ON CONFLICT(account,premium_type) DO UPDATE SET expires_at=excluded.expires_at WHERE expires_at=$before;
                """;
            command.Parameters.AddWithValue("$type",type);command.Parameters.AddWithValue("$expiry",expiry);
            command.Parameters.AddWithValue("$before",previous);
            if(await command.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
        }
    }
}
