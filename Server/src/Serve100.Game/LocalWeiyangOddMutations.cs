using System.Collections.Immutable;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalWeiyangOddCraftCommand(ushort Sequence,LocalWeiyangOddOperation Operation,byte Mode,
    int FirstSlot,uint FirstTemplate,int SecondSlot,uint SecondTemplate,int MaterialSlot,ImmutableArray<byte> Body):SessionCommand;
public sealed record LocalWeiyangOddMutationPlan(LocalWeiyangOddCraftCommand Command,LocalWeiyangOddPlan Recipe,
    ImmutableArray<LocalItemAsset> Sources,ImmutableArray<LocalAssetDebit> Debits,LocalWalletChange Wallet,
    LocalCharacter Character,LocalAssetsSnapshot Assets,LocalRewardReceipt Receipt,ushort ResultSlot)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalWeiyangAssetScene? Scene {get;init;}
}
public partial interface ILocalAssetsStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangOddAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalWeiyangOddMutationPlan plan,LocalWeiyangOddPlanner planner,ILocalWeiyangAssetCatalog assetCatalog,
        ILocalItemTemplates materialTemplates,CancellationToken token)
        =>throw new NotSupportedException("Odd crafting requires its dedicated complete durable proof");
}
public static class LocalWeiyangOddMutationRules
{
    // Explicit local town policy: the request does not supply an originating floor.
    public const int CompoundFloor=18;
    public static LocalWeiyangOddPlan CreateRecipe(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalWeiyangOddCraftCommand command,LocalWeiyangOddPlanner planner,Func<int,int> random,LocalWeiyangAssetScene? scene=null)
    {
        Require(account,before,command,scene);var sources=Sources(before,command);
        return command.Operation==LocalWeiyangOddOperation.Compound
            ?planner.Compound(Input(sources[0]),Input(sources[1]),CompoundFloor,command.Mode==0,random):planner.Seal(Input(sources[0]));
    }
    public static LocalWeiyangOddMutationPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalWeiyangOddCraftCommand command,LocalWeiyangOddPlan recipe,LocalWeiyangOddPlanner planner,
        ILocalWeiyangAssetCatalog assets,ILocalItemTemplates materials,LocalWeiyangAssetScene? scene=null)
    {
        Require(account,before,command,scene);var sources=Sources(before,command);planner.Revalidate(recipe);
        if(recipe.Operation!=command.Operation||recipe.Operation==LocalWeiyangOddOperation.Compound
            &&(recipe.Floor!=CompoundFloor||recipe.OnlyMaterial!=(command.Mode==0))
            ||!recipe.Inputs.SequenceEqual(sources.Select(Input)))throw Bad("Odd recipe differs from the complete requested inputs");
        foreach(var row in sources)
            if(assets.Get(row.Template.TemplateId) is not {} current||current!=row.Template)throw Bad("Saved odd creation metadata differs from the prepared catalog");
        var nonGold=recipe.Costs.Where(c=>c.TemplateId!=0).ToArray();
        if(nonGold.Length!=1)throw Bad("Odd recipe requires one explicit material family");
        // The native window sends the first bag slot matching the material ID, even when that stack is locked.
        var anchor=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==0&&r.Slot==command.MaterialSlot);
        if(anchor is null||anchor.Template.TemplateId!=nonGold[0].TemplateId)throw Bad("Odd material slot differs from the recipe");
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();long gold=0;
        foreach(var cost in recipe.Costs)
        {
            if(cost.Count==0)throw Bad("Odd recipe cost is invalid");
            if(cost.TemplateId==0){gold=checked(gold+cost.Count);continue;}
            var template=materials.Get(cost.TemplateId)??throw Bad("Odd material template is unavailable");
            if(template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(template))throw Bad("Odd material is not an ordinary prepared stackable");
            var candidates=LocalItemRules.All(before).Where(r=>r.Location==0&&r.Template.TemplateId==cost.TemplateId
                &&r.Template==template&&!r.Attributes.Locked&&LocalFixedExpirationPolicy.EffectiveExpiry(r) is null
                &&r.Slot<=LocalItemRules.BagLastSlot(r,before)&&LocalItemRules.OrdinaryNew(r))
                .OrderBy(r=>r.Slot==command.MaterialSlot?0:1).ThenBy(r=>r.Slot).ToArray();
            uint left=cost.Count;
            foreach(var row in candidates){uint take=Math.Min(left,row.Count);if(take>0)debits.Add(new(row.InstanceId,take,row));left-=take;if(left==0)break;}
            if(left!=0)throw Bad("Insufficient eligible odd materials");
        }
        var wallet=new LocalWalletChange(Gold:checked(-gold));LocalAssetGrant[] grants=[];
        if(command.Operation==LocalWeiyangOddOperation.Compound)
        {
            foreach(var source in sources)debits.Add(new(source.InstanceId,1,source));
            var template=assets.Get(recipe.TemplateId)??throw Bad("Odd result template is not registered");
            if(template.Kind!=LocalItemKind.WeiyangOdd||!LocalWeiyangAssetRules.ValidTemplate(template)
                ||!recipe.Sources.Any(s=>s.Hash==template.ResourceHash))throw Bad("Odd result creation facts are not covered by its recipe");
            grants=[LocalWeiyangAssetRules.OddGrant(template,recipe.State,recipe.TradeState)];
        }
        var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),grants.ToImmutableArray(),wallet,preferQuickSlots:false);
        ushort resultSlot;
        if(command.Operation==LocalWeiyangOddOperation.Seal)
        {
            var source=sources.Single();if(recipe.TemplateId!=source.Template.TemplateId||recipe.State!=source.Attributes.WeiyangOdd||recipe.TradeState!="seal")throw Bad("Odd seal recipe changed its instance");
            var result=source with {Attributes=source.Attributes with {Binding=1,WeiyangOdd=recipe.State},Raw119=source.Raw119.SetItem(13,1)};
            next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(r=>r.InstanceId==source.InstanceId?result:r));resultSlot=source.Slot;
        }
        else resultSlot=LocalItemRules.All(next).Single(r=>r.InstanceId==Guid.Empty&&r.Template.Kind==LocalItemKind.WeiyangOdd).Slot;
        string key=$"weiyang-odd:v1:{before.CharacterId}:{checked(before.Revision+1)}";
        string input=scene is null
            ?JsonSerializer.Serialize(new {Command=command,Recipe=recipe,Sources=sources,Debits=debits.ToImmutable(),Wallet=wallet})
            :JsonSerializer.Serialize(new {Command=command,Recipe=recipe,Sources=sources,Debits=debits.ToImmutable(),Wallet=wallet,Scene=scene});
        if(input.Length>65536)
        {
            // A high sealing cost can span the full material tab. Keep every source and debit in the receipt.
            var frozen=Encoding.UTF8.GetBytes(input);
            if(frozen.Length>1024*1024)throw Bad("Odd craft complete receipt exceeds its decoded capacity");
            using var compressed=new MemoryStream();
            using(var encoder=new BrotliStream(compressed,CompressionLevel.Fastest,leaveOpen:true))encoder.Write(frozen);
            input=JsonSerializer.Serialize(new {ProofEncoding="BrotliJson/v1",DecodedLength=frozen.Length,FrozenProof=Convert.ToBase64String(compressed.ToArray())});
        }
        string resultText=JsonSerializer.Serialize(new {recipe.TemplateId,recipe.State,recipe.TradeState,ResultSlot=resultSlot,recipe.Policy});
        if(input.Length>65536||resultText.Length>65536||next.Receipts.ContainsKey(key))throw Bad("Odd receipt exceeds capacity or conflicts with the current revision");
        var receipt=new LocalRewardReceipt(key,input,resultText);
        next=LocalReceiptChanges.Add(next,receipt);
        return new(command,recipe,sources,debits.ToImmutable(),wallet,account.Selected!,next,receipt,resultSlot){Scene=scene};
    }
    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalWeiyangOddMutationPlan plan,
        LocalWeiyangOddPlanner planner,ILocalWeiyangAssetCatalog assets,ILocalItemTemplates materials)
    {
        var expected=Plan(account,before,plan.Command,plan.Recipe,planner,assets,materials,plan.Scene);
        if(plan.Sources.IsDefault||plan.Debits.IsDefault||plan.Sources.Length!=expected.Sources.Length||plan.Debits.Length!=expected.Debits.Length
            ||plan.Wallet!=expected.Wallet||plan.ResultSlot!=expected.ResultSlot||!LocalItemRules.SameReceipt(plan.Receipt,expected.Receipt)
            ||plan.Assets.Owner!=expected.Assets.Owner||plan.Assets.Epoch!=expected.Assets.Epoch||plan.Assets.CharacterId!=expected.Assets.CharacterId
            ||plan.Assets.Revision!=expected.Assets.Revision||plan.Assets.LastMove!=expected.Assets.LastMove||!LocalItemRules.SameAssets(plan.Assets,expected.Assets))
            throw Bad("Odd mutation differs from its complete frozen transaction");
        for(int i=0;i<plan.Sources.Length;i++)if(!LocalItemRules.Same(plan.Sources[i],expected.Sources[i]))throw Bad("Odd source core detail identity or position changed");
        for(int i=0;i<plan.Debits.Length;i++)
        {
            var a=plan.Debits[i];var b=expected.Debits[i];
            if(a.InstanceId!=b.InstanceId||a.Count!=b.Count||a.Expected is null||b.Expected is null||!LocalItemRules.Same(a.Expected,b.Expected))throw Bad("Odd material debit differs from its exact stack proof");
        }
        using var actual=JsonSerializer.SerializeToDocument(plan.Character);using var character=JsonSerializer.SerializeToDocument(expected.Character);
        if(!JsonElement.DeepEquals(actual.RootElement,character.RootElement))throw Bad("Odd mutation changed unrelated character facts");
    }
    private static void Require(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalWeiyangOddCraftCommand command,
        LocalWeiyangAssetScene? scene)
    {
        LocalAssetsRules.Validate(before,account);
        if(scene is null)LocalEquipmentCraftRules.RequireTown(account);else scene.Require(account);
        if(command.MaterialSlot<0||command.MaterialSlot>ushort.MaxValue||command.Body.IsDefault
            ||(command.Operation==LocalWeiyangOddOperation.Compound
                ?command.Mode>1||command.Body.Length!=34||command.FirstSlot==command.SecondSlot||command.SecondTemplate==0
                :command.Operation!=LocalWeiyangOddOperation.Seal||command.Mode!=0||command.SecondSlot!=-1||command.SecondTemplate!=0||command.Body.Length!=25))
            throw Bad("Odd crafting request shape or material selection is unsupported");
        var body=command.Body.AsSpan();bool compound=command.Operation==LocalWeiyangOddOperation.Compound;int offset=compound?14:13;
        if(compound&&body[13]!=command.Mode||BinaryPrimitives.ReadInt32LittleEndian(body[offset..])!=command.FirstSlot
            ||BinaryPrimitives.ReadUInt32LittleEndian(body[(offset+4)..])!=command.FirstTemplate)
            throw Bad("Odd native body differs from its typed source or mode fields");
        offset+=8;
        if(compound)
        {
            if(BinaryPrimitives.ReadInt32LittleEndian(body[offset..])!=command.SecondSlot
                ||BinaryPrimitives.ReadUInt32LittleEndian(body[(offset+4)..])!=command.SecondTemplate)
                throw Bad("Odd native body differs from its typed second source fields");
            offset+=8;
        }
        if(BinaryPrimitives.ReadInt32LittleEndian(body[offset..])!=command.MaterialSlot)
            throw Bad("Odd native body differs from its typed material slot");
    }
    private static ImmutableArray<LocalItemAsset> Sources(LocalAssetsSnapshot before,LocalWeiyangOddCraftCommand command)
    {
        LocalItemAsset Read(int slot,uint template)
        {
            var row=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==47&&r.Slot==slot);
            if(row is null||row.InstanceId==Guid.Empty||row.Template.Kind!=LocalItemKind.WeiyangOdd||row.Template.TemplateId!=template||row.Count!=1
                ||row.Slot<LocalWeiyangAssetRules.FirstBagSlot(row.Template)||row.Slot>LocalWeiyangAssetRules.LastBagSlot(row.Template)
                ||row.Attributes.Locked||row.Attributes.ExpiresAt is not null||!LocalWeiyangAssetRules.SupportedNew(row))
                throw Bad("Odd source is absent locked equipped opaque or differs from its template");
            return row;
        }
        var first=Read(command.FirstSlot,command.FirstTemplate);
        if(command.Operation==LocalWeiyangOddOperation.Seal)return [first];
        var second=Read(command.SecondSlot,command.SecondTemplate);if(first.InstanceId==second.InstanceId)throw Bad("Odd compound requires two distinct instances");return [first,second];
    }
    private static LocalWeiyangOddInput Input(LocalItemAsset row)=>new(row.Template.TemplateId,row.Attributes.WeiyangOdd!,
        row.Template.Weiyang!.AttachType=="[trade]"?"trade":row.Attributes.Binding==1?"seal":"unseal");
    private static InvalidDataException Bad(string message)=>new(message);
}
