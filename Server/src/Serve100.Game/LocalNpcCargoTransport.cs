using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public static class LocalNpcCargoTransportRules
{
    public static LocalCargoTransportPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCargoTransportCommand request,ILocalCargoTransportCatalog catalog,DateTimeOffset at,Guid operation,ILocalTownRoutes? towns)
    {
        LocalAssetsRules.Validate(before,account);
        if(account.Phase!=LocalEntryPhase.TownReady||request.NativeMode!=2||request.Creature||request.StoneSlot!=0
            ||operation==Guid.Empty||at.ToUnixTimeSeconds() is <=0 or >uint.MaxValue
            ||request.TargetCharacterSlot>=account.Characters.Length)
            throw Reject("NPC cargo transport request or target roster index is invalid");
        var sender=account.Selected!;catalog.RequireNpc(sender);
        var recipient=account.Characters[checked((int)request.TargetCharacterSlot)];
        if(recipient.Id==sender.Id)throw Reject("NPC cargo transport requires another character on this account");
        var rows=LocalItemRules.All(before);
        var target=rows.SingleOrDefault(row=>row.Location==0&&row.Slot==request.EquipmentSlot)
            ??throw new LocalCargoTransportException(17,"NPC cargo transport equipment is absent");
        if(target.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)||target.Count!=1
            ||!LocalItemQuickSlots.OpenInventory(target,before)||target.Attributes.BanTransportStone||target.Attributes.Amalgamation is not null
            ||target.Attributes.ExpiresAt is {} expiry&&expiry<=at.ToUnixTimeSeconds())
            throw Reject("NPC cargo transport equipment is forbidden, expired or outside the ordinary bag");
        if(target.Attributes.Locked)throw new LocalCargoTransportException(214,"NPC cargo transport equipment is locked");
        var equipment=catalog.Equipment(target.Template.TemplateId)??throw Reject("NPC cargo transport equipment metadata is unavailable");
        var definition=catalog.Definition(7)??throw Reject("NPC cargo transport grade7 is unavailable");
        if(equipment.ResourceHash!=target.Template.ResourceHash||equipment.MinimumLevel!=target.Template.MinimumLevel||equipment.Disabled
            ||!definition.EquipmentTypes.Contains(equipment.EquipmentType)
            ||definition.Included.Count!=0&&!definition.Included.Contains(target.Template.TemplateId)
            ||definition.Excluded.Contains(target.Template.TemplateId)||definition.ExcludeGrowth&&equipment.Growth
            ||definition.ExcludePeriod&&(equipment.Period||target.Attributes.ExpiresAt is not null))
            throw Reject("NPC cargo transport resource does not allow this equipment");
        var quote=catalog.QuoteNpc(target.Template.TemplateId,unchecked((sbyte)target.Raw119[88]))??throw Reject("NPC cargo transport price is unavailable");
        if(quote.TemplateId!=target.Template.TemplateId||quote.EquipmentHash!=target.Template.ResourceHash
            ||quote.ResourceHash is not {Length:64}||quote.Costs.IsDefaultOrEmpty||quote.Costs.Length>6
            ||quote.Costs.Any(cost=>cost.Template==0||cost.Count==0))
            throw Reject("NPC cargo transport price lacks its complete frozen material proof");
        if(quote.Costs.Any(cost=>cost.EpicPiece))
            throw Reject("This equipment requires its epic-piece wallet, which is not available in the current server");
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        foreach(var cost in quote.Costs.GroupBy(cost=>cost.Template).Select(group=>new
            {Template=group.Key,Count=group.Aggregate(0u,(sum,cost)=>checked(sum+cost.Count))}))
        {
            uint left=cost.Count;
            foreach(var row in rows.Where(row=>row.Template.TemplateId==cost.Template&&row.Template.Kind==LocalItemKind.Stackable
                &&row.Location is 0 or 2 or 12 or LocalItemRules.CommonInventoryLocation
                &&!row.Attributes.Locked&&LocalItemRules.OrdinaryNew(row)
                &&(row.Attributes.ExpiresAt is null||row.Attributes.ExpiresAt>at.ToUnixTimeSeconds()))
                .OrderBy(row=>row.Location switch {0=>0,LocalItemRules.CommonInventoryLocation=>1,2=>2,_=>3}).ThenBy(row=>row.Slot))
            {
                uint taken=Math.Min(left,row.Count);if(taken!=0)debits.Add(new(row.InstanceId,taken,row));left-=taken;if(left==0)break;
            }
            if(left!=0)throw Reject("NPC cargo transport materials are insufficient");
        }
        string key="cargo-transport:"+operation.ToString("N");
        string input=JsonSerializer.Serialize(new{request,Recipient=recipient.Id,Equipment=LocalCargoTransportRules.Stamp(target),quote.ResourceHash,quote.Costs});
        string fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
        long mailId=LocalMailboxRules.StableId(key+":mail");long claim=LocalMailboxRules.StableId(key+":attachment");
        var mailbox=recipient.Gameplay.Mailbox;LocalMailboxRules.Validate(mailbox);
        if(mailbox.DeliveryReceipts.ContainsKey(key)||mailbox.Mails.Any(mail=>mail.MailId==mailId||mail.Attachments.Any(a=>a.ClaimId==claim)))
            throw Reject("NPC cargo transport mail identity already exists");
        var mail=new LocalMail(mailId,key,fingerprint,"马杰洛·罗什巴赫","装备跨界","已跨界的装备，请查收。",0,
            checked((uint)at.ToUnixTimeSeconds()),[new(claim,target)]);
        mailbox=mailbox with {Mails=mailbox.Mails.Add(mail),DeliveryReceipts=mailbox.DeliveryReceipts.Add(key,new(fingerprint,mailId))};
        LocalMailboxRules.Validate(mailbox);
        recipient=recipient with {Gameplay=recipient.Gameplay with {Mailbox=mailbox}};
        debits.Add(new(target.InstanceId,1,target));
        var assets=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new(),
            new(key,input,JsonSerializer.Serialize(new{Recipient=recipient.Id,MailId=mailId,Equipment=target.InstanceId})),sender);
        LocalAssetsRules.Validate(assets,account);
        return new(request,at,operation,catalog,sender,assets,0,0,0){Towns=towns,Recipient=recipient,MailId=mailId};
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCargoTransportPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.At,plan.Operation,plan.Towns);
        if(plan.Recipient is null||plan.MailId!=expected.MailId||plan.DestinationSlot!=0||plan.Consumed!=0||plan.Remaining!=0
            ||!LocalItemRules.SameAssets(plan.Assets,expected.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=plan.Character},account with {Selected=expected.Character})
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=null,Characters=[plan.Recipient]},
                account with {Selected=null,Characters=[expected.Recipient!]}))
            throw new InvalidDataException("NPC cargo transport differs from its complete material and recipient escrow proof");
        LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets);
    }
    public static void ValidatePrepared(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCargoTransportPlan plan,
        LocalAccountSnapshot proposed,LocalAssetsSnapshot materialized)
    {
        ValidatePlan(account,before,plan);
        if(!LocalAssetsRules.MatchesMaterialization(before,plan.Assets,materialized))
            throw new InvalidDataException("NPC cargo transport materialization changed its assets or receipt");
        var recipient=plan.Recipient! with {Revision=checked(plan.Recipient!.Revision+1)};
        var expected=LocalAssetsRules.ProposedGameplayAccount(account,before,plan.Character,materialized);
        expected=expected with {Characters=expected.Characters.Select(character=>character.Id==recipient.Id?recipient:character).ToImmutableArray()};
        if(!LocalAssetsRules.SameAccountFacts(expected,proposed))
            throw new InvalidDataException("NPC cargo transport prepared write changed its recipient or unrelated account facts");
        LocalAssetsRules.Validate(materialized,proposed);
    }
    private static LocalCargoTransportException Reject(string reason)=>new(7,reason);
}
