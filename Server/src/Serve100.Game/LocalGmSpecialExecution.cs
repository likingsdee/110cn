using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalGmSpecialAuditInput(string Source,string Version,string Account,Guid Owner,long Epoch,
    ushort Character,Guid OperationId,string Text,LocalGiftSpecialProduct Product,uint Count,byte Ability);
public sealed record LocalGmSpecialAuditResult(uint Id,uint Count,LocalSpecialItemKind Kind,byte Ability);

// Called only after the existing GM authorization, scene, owner and durable asset checks.
// Complete special products use the same lifetime and detail factory as ordinary rewards.
internal static class LocalGmSpecialExecution
{
    private const string Version="AuthorizedLocalGmSpecial/v1";
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalAssetsStore store,LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalGmCommand intent,Guid operationId,LocalGmRequest request,
        LocalGiftSpecialProduct product,CancellationToken token)
    {
        var character=account.Selected!;var template=product.Template;
        CommandEffect Result(LocalGmStatus status,string? reason=null)=>new("LocalGm",
            new LocalGmOutcome(status,account,before,LocalGmOperation.Item,request.Id,request.Count,reason));
        if(request.Operation!=LocalGmOperation.Item||operationId==Guid.Empty||template.TemplateId!=request.Id
            ||!LocalSpecialAssetsRules.ValidTemplate(template)||product.ResourcePeriod!=0&&template.RelativeLifetimeSeconds==0)
            throw new InvalidDataException("GM special grants require a fully prepared product and lifetime");
        var bag=LocalSpecialAssetsRules.Bag(template.Kind,character.Gameplay.SpecialAssets.AvatarExpansion);
        if(request.Count==0||request.Count>bag.Last-bag.First+1)
            throw new InvalidDataException("GM special count exceeds its complete category capacity");
        byte ability=0;
        if(template.Kind==LocalSpecialItemKind.Avatar)
        {
            // GM has no option-selection UI: choose the first declared legal ability for this template.
            // Players who want a particular attribute use the existing avatar selection box instead.
            var abilities=product.Abilities.Where(row=>row.Key!=255&&(row.Value&template.UsableJobs)!=0).OrderBy(row=>row.Key).ToArray();
            if(abilities.Length==0)throw new InvalidDataException("GM avatar has no legal creation ability");
            ability=abilities[0].Key;
        }
        string key=$"gm:{operationId:N}";
        string input=JsonSerializer.Serialize(new LocalGmSpecialAuditInput(LocalGmExecutor.Source,Version,account.Account,
            account.OwnerGuid,account.Epoch,character.Id,operationId,intent.Text,product,request.Count,ability));
        string result=JsonSerializer.Serialize(new LocalGmSpecialAuditResult(request.Id,request.Count,template.Kind,ability));
        if(before.Receipts.TryGetValue(key,out var prior))
        {
            if(prior.Key!=key||prior.Input!=input||prior.Result!=result||prior.Revision<=0||prior.Revision>before.Revision
                ||prior.Grants.IsDefault||!prior.Grants.IsEmpty)
                throw new InvalidDataException("GM special intent conflicts with its committed complete plan");
            return new("LocalGm",new LocalGmOutcome(LocalGmStatus.Replay,account,before,LocalGmOperation.Item,request.Id,request.Count)
                {RefreshSpecialAssets=true});
        }
        var now=DateTimeOffset.UtcNow;var grants=ImmutableArray.CreateBuilder<LocalSpecialAssetGrant>();
        for(uint n=0;n<request.Count;n++)
        {
            byte[] seed=SHA256.HashData(Encoding.UTF8.GetBytes($"gm-special:{operationId:N}:{template.ResourceHash}:{n}"));
            uint quality=1+BinaryPrimitives.ReadUInt32LittleEndian(seed)%999_999_997;
            grants.Add(LocalGiftSpecialRewards.Create(product,ability,now,quality));
        }
        var nextCharacter=character with {Gameplay=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,grants.ToImmutable())};
        var planned=LocalAssetMutations.PlanChange(account,before,[],[],new(),new(key,input,result),nextCharacter);
        var write=await store.PrepareGameplayChangeAsync(account,before,nextCharacter,planned,token);
        try
        {
            LocalCommerceExecutor.ValidatePrepared(account,before,nextCharacter,planned,write.ProposedAccount,write.ProposedAssets);
            var oldIds=character.Gameplay.SpecialAssets.Items.Select(row=>row.InstanceId).ToHashSet();
            var actual=write.ProposedAccount.Selected!.Gameplay.SpecialAssets.Items.Where(row=>!oldIds.Contains(row.InstanceId)).ToImmutableArray();
            if(actual.Length!=request.Count||actual.Any(row=>row.InstanceId==Guid.Empty||row.Template!=template
                ||LocalSpecialAssetsRules.DetailIdentity(row)==Guid.Empty||row.Pet is {NativeSerial:0}))
                throw new InvalidDataException("GM special transaction omitted materialized identities");
            var success=new CommandEffect("LocalGm",new LocalGmOutcome(LocalGmStatus.Granted,write.ProposedAccount,write.ProposedAssets,
                LocalGmOperation.Item,request.Id,request.Count,Apply:true){SpecialGrants=actual,RefreshSpecialAssets=true});
            return new("LocalGm",Prepared:new LocalDungeonPreparedEffect(write,success,Result(LocalGmStatus.PersistenceFailure,"Commit rolled back")));
        }
        catch{write.Dispose();throw;}
    }
}
