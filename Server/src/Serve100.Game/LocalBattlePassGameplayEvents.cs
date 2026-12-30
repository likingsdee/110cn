using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

/// <summary>
/// Derives mission facts from an already validated gameplay plan. This does not
/// validate or authorize the underlying operation and must run in its transaction.
/// </summary>
public static class LocalBattlePassGameplayEvents
{
    public static ImmutableArray<LocalBattlePassMissionEvent> Events(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot nextAssets)
    {
        if(account.Selected is not {} previous||previous.Id!=nextCharacter.Id||before.CharacterId!=previous.Id
            ||nextAssets.CharacterId!=previous.Id||before.Owner!=account.OwnerGuid||nextAssets.Owner!=before.Owner
            ||before.Epoch!=account.Epoch||nextAssets.Epoch!=before.Epoch)
            throw new InvalidDataException("Battle Pass gameplay facts require the same selected character and owner");
        var events=ImmutableArray.CreateBuilder<LocalBattlePassMissionEvent>();
        var oldProgress=previous.Gameplay.Progression;var newProgress=nextCharacter.Gameplay.Progression;
        if(previous.Gameplay.Initialized&&nextCharacter.Gameplay.Initialized
            &&newProgress.FatigueDay>=oldProgress.FatigueDay&&oldProgress.FatigueLimit==newProgress.FatigueLimit)
        {
            // Match RefreshFatigue's saved day transition, without consulting a
            // second wall clock during commit verification.
            int refreshed=oldProgress.FatigueDay!=0&&newProgress.FatigueDay>oldProgress.FatigueDay
                ?oldProgress.FatigueLimit:oldProgress.Fatigue;
            if(newProgress.Fatigue<refreshed)events.Add(new(3,refreshed-newProgress.Fatigue));
        }
        foreach(var receipt in LocalReceiptChanges.NewReceipts(before,nextAssets))
        {
            var pair=new KeyValuePair<string,LocalRewardReceipt>(receipt.Key,receipt);
            if(pair.Key!=receipt.Key||receipt.Revision!=0)continue;
            string suffix=$"{before.CharacterId}:{checked(before.Revision+1)}";
            if(pair.Key=="equipment-repair:"+suffix)
            {
                var input=Read<LocalEquipmentRepairInput>(receipt.Input);
                var result=Read<LocalEquipmentRepairResult>(receipt.Result);
                if(input is not null&&!input.Items.IsDefaultOrEmpty&&result is not null)
                    events.Add(new(18)); // Repair-all is one operation, not one event per item.
            }
            else if(pair.Key=="equipment-craft:"+suffix)
            {
                var input=Read<LocalEquipmentCraftInput>(receipt.Input);
                var result=Read<LocalEquipmentCraftResult>(receipt.Result);
                if(input?.Command is null||result is null||input.Command.Mode!=0
                    ||input.Command.ProtectionSlot!=-1||input.Command.NpcMaterialSlot!=-1)continue;
                // Only the validated NPC material/gold craft path emits this
                // receipt. Ticket-use paths do not; failures still are attempts.
                if(input.Command.Method==LocalEquipmentCraftMethod.Reinforce)events.Add(new(16));
                else if(input.Command.Method==LocalEquipmentCraftMethod.Amplify)events.Add(new(38));
                // PVF type27 is an actual enchant, not an attempt. The bead
                // transaction validates and consumes its source even when the
                // same enchantment is applied again to the target equipment.
                else if(input.Command.Method==LocalEquipmentCraftMethod.Enchant&&result.Succeeded)events.Add(new(27));
            }
            else if(pair.Key.StartsWith("quest:",StringComparison.Ordinal)||pair.Key.StartsWith("quest-daily:",StringComparison.Ordinal))
            {
                var result=Read<LocalQuestCompletionReceipt>(receipt.Result);
                if(result is not null&&(result.DailyDay==0?pair.Key==LocalDailyQuestRules.StandardCompletionKey(nextCharacter.Gameplay.Quests,result.QuestId)
                    :result.DailyDay==nextCharacter.Gameplay.Quests.DailyDay
                        &&pair.Key==LocalDailyQuestRules.DatedCompletionKey(result.QuestId,result.DailyDay))
                    &&previous.Gameplay.Quests.Cleared.GetValueOrDefault(result.QuestId)==0
                    &&nextCharacter.Gameplay.Quests.Cleared.GetValueOrDefault(result.QuestId)!=0)
                    events.Add(new(13));
            }
        }
        return events.ToImmutable();
    }

    private static T? Read<T>(string value) where T:class
    {
        try{return JsonSerializer.Deserialize<T>(value);}
        catch(JsonException){return null;}
    }
}
