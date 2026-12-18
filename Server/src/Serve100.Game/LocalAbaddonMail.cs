using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalAbaddonMailReward(byte Floor,string Table,string Sender,string Title,LocalAbaddonFixedReward Reward);
public sealed record LocalAbaddonMail(string DeliveryKey,long MailId,LocalAbaddonMailReward Reward);
public sealed record LocalAbaddonFloorMailClaim(LocalAbaddonEntry Entry,string Death,LocalAbaddonMail Mail);
public sealed record LocalAbaddonClearTimes(uint Dungeon,uint Elapsed,uint Best);

public static class LocalAbaddonMailRules
{
    public static string FloorKey(long day,byte floor)=>$"abaddon-floor-mail:{day}:{floor}";
    public static string FinalKey(long day)=>$"abaddon-final-mail:{day}";
    private static LocalSystemMailDraft Draft(LocalAbaddonMailReward row)
    {
        if(row.Floor>10||string.IsNullOrWhiteSpace(row.Table)||string.IsNullOrWhiteSpace(row.Sender)||string.IsNullOrWhiteSpace(row.Title)
            ||row.Reward.Template.TemplateId!=(row.Floor==0?10313060U:490014289U)||row.Reward.SourceHash is not {Length:64}
            ||!row.Reward.SourceHash.All(Uri.IsHexDigit)||row.Reward.Count==0||row.Reward.Count>row.Reward.Template.StackLimit)
            throw new InvalidDataException("Abaddon mail lacks its complete fixed PVF row");
        return new(row.Sender,row.Title,row.Title,0,[new(row.Reward.Template,row.Reward.Count,new(0,0))]);
    }
    public static (LocalCharacter Character,LocalAbaddonMail Mail) Deliver(LocalCharacter character,LocalAbaddonMailReward row,string key,DateTimeOffset now)
    {
        var delivery=LocalMailboxRules.Deliver(character.Id,character.Gameplay.Mailbox,key,Draft(row),checked((uint)now.ToUnixTimeSeconds()));
        if(!delivery.Created)throw new InvalidDataException("Abaddon mail delivery exists without its matching source claim");
        return(character with {Gameplay=character.Gameplay with {Mailbox=delivery.Next}},new(key,delivery.MailId,row));
    }
    public static void RequireMail(LocalCharacter character,LocalAbaddonMail plan)
    {
        var mailbox=character.Gameplay.Mailbox;var expected=LocalMailboxRules.Deliver(character.Id,mailbox,plan.DeliveryKey,Draft(plan.Reward),0);
        var mail=mailbox.Mails.SingleOrDefault(m=>m.MailId==plan.MailId);
        if(expected.Created||expected.MailId!=plan.MailId||mail is null||mail.DeliveryKey!=plan.DeliveryKey||mail.Sender!=plan.Reward.Sender
            ||mail.Title!=plan.Reward.Title||mail.Body!=plan.Reward.Title||mail.Gold!=0||mail.Attachments.Length!=1
            ||mail.Attachments[0].Asset.InstanceId==Guid.Empty||mail.Attachments[0].Asset.Count!=plan.Reward.Reward.Count
            ||JsonSerializer.Serialize(mail.Attachments[0].Asset.Template)!=JsonSerializer.Serialize(plan.Reward.Reward.Template)
            ||mail.Attachments[0].ClaimId!=LocalMailboxRules.StableId($"mail:{character.Id}:{plan.DeliveryKey}:attachment:0"))
            throw new InvalidDataException("Abaddon fixed reward has no matching actual mailbox attachment");
    }
    public static (LocalCharacter Character,LocalAssetsSnapshot Assets,long MailId) Floor(LocalCharacter character,LocalAssetsSnapshot assets,
        LocalDungeonState run,string death,DateTimeOffset now)
    {
        if(!LocalAbaddonRules.First(run.Definition!.Id)||run.Room is not {Y:0,X:>=1 and <=10} room)return(character,assets,0);
        var row=run.Definition.AbaddonMailRewards.SingleOrDefault(row=>row.Floor==room.X);
        if(row is null)return(character,assets,0); // Native equipment selection remains paused.
        string key=FloorKey(run.AbaddonEntry!.Day,room.X);
        if(assets.Receipts.TryGetValue(key,out var old)){ReadFloor(new(character.Id,character.Name,assets.Receipts),old);return(character,assets,0);}
        var delivery=Deliver(character,row,key,now);var claim=new LocalAbaddonFloorMailClaim(run.AbaddonEntry,death,delivery.Mail);
        return(delivery.Character,LocalReceiptChanges.Add(assets,new(key,JsonSerializer.Serialize(claim),"mailed-fixed-floor")),delivery.Mail.MailId);
    }
    public static LocalAbaddonFloorMailClaim ReadFloor(LocalAbaddonHistory history,LocalRewardReceipt receipt)
    {
        var claim=JsonSerializer.Deserialize<LocalAbaddonFloorMailClaim>(receipt.Input)??throw new InvalidDataException("Abaddon floor mail source is absent");
        var entry=LocalAbaddonRules.ReadEntry(history,claim.Entry.Run);var mail=claim.Mail;
        _=Draft(mail.Reward);
        if(entry!=claim.Entry||!LocalAbaddonRules.First(entry.Dungeon)||mail.Reward.Floor is <5 or >10
            ||receipt.Key!=FloorKey(entry.Day,mail.Reward.Floor)||receipt.Result!="mailed-fixed-floor"||!receipt.Grants.IsEmpty
            ||receipt.Input!=JsonSerializer.Serialize(claim)||mail.DeliveryKey!=receipt.Key
            ||mail.MailId!=LocalMailboxRules.StableId($"mail:{entry.Character}:{mail.DeliveryKey}")
            ||receipt.Revision<=history.Receipts[LocalAbaddonRules.EntryKey(entry.Run)].Revision
            ||!history.Receipts.TryGetValue(claim.Death,out var death)||death.Revision!=receipt.Revision
            ||JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(death.Input) is not {} input
            ||input.Character!=entry.Character||input.RunId!=entry.Run||input.Dungeon!=entry.Dungeon||input.ResourceHash!=entry.Hash
            ||input.RoomY!=0||input.RoomX!=mail.Reward.Floor||!LocalDungeonCombatRules.SupportedDeathSource(input)
            ||JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(death.Result) is not {RoomCleared:true})
            throw new InvalidDataException("Abaddon fixed floor mail differs from its jointly committed room clear");
        return claim;
    }
    public static LocalAbaddonClearTimes Times(ImmutableArray<LocalAbaddonHistory> histories,LocalDungeonState run,uint elapsed)
    {
        if(elapsed>int.MaxValue)throw new InvalidDataException("Abaddon clear time exceeds the native signed display");
        uint best=elapsed;
        foreach(var history in histories)
            foreach(var receipt in history.Receipts.Values.Where(row=>row.Key.StartsWith("dungeon-settlement:",StringComparison.Ordinal)&&row.Key.EndsWith(":result",StringComparison.Ordinal)))
            {
                var result=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(receipt.Result);
                if(result is null)continue;
                var input=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptInput>(receipt.Input)??throw new InvalidDataException("Abaddon best time lacks its result input");
                if(!LocalAbaddonRules.Supported(input.Dungeon)&&result.AbaddonTimes is null)continue;
                var times=result.AbaddonTimes??new(input.Dungeon,result.ElapsedMilliseconds,result.ElapsedMilliseconds);
                var entry=LocalAbaddonRules.ReadEntry(history,input.RunId);
                if(input.CharacterId!=history.Character||input.Dungeon!=entry.Dungeon||input.ResourceHash!=entry.Hash
                    ||times.Dungeon!=entry.Dungeon||times.Elapsed!=input.ElapsedMilliseconds||times.Elapsed!=result.ElapsedMilliseconds
                    ||times.Best>times.Elapsed||receipt.Revision<=history.Receipts[LocalAbaddonRules.EntryKey(entry.Run)].Revision
                    ||receipt.Key!=$"dungeon-settlement:v1:{input.Owner:N}:{input.Epoch}:{input.CharacterId}:{input.RunId:N}:result")
                    throw new InvalidDataException("Abaddon account best time has an inconsistent durable result");
                if(times.Dungeon==run.Definition!.Id)best=Math.Min(best,times.Best);
            }
        return new(run.Definition!.Id,elapsed,best);
    }
}
