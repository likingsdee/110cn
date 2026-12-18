using System.Buffers.Binary;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalWeiyangDisjointPlan(LocalDisassembleCommand Command,ImmutableArray<LocalItemAsset> Sources,
    ImmutableArray<LocalWeiyangOddDisjointPlan> Recipes,ImmutableArray<LocalAssetDebit> Debits,LocalWalletChange Wallet,
    LocalCharacter Character,LocalAssetsSnapshot Assets,LocalRewardReceipt Receipt)
{
    public LocalChannelTownScene? Scene {get;init;}
}

public static class LocalWeiyangDisjointRules
{
    public static LocalWeiyangDisjointPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalDisassembleCommand command,
        LocalWeiyangOddPlanner planner,ILocalWeiyangAssetCatalog assets,ILocalItemTemplates materials,ILocalCommerceCatalog commerce,
        LocalChannelTownScene? scene=null)
    {
        LocalAssetsRules.Validate(before,account);RequireRequest(command);
        RequireNpc(account,command.Npc,commerce,scene);
        var character=account.Selected!;
        var sources=ImmutableArray.CreateBuilder<LocalItemAsset>();var recipes=ImmutableArray.CreateBuilder<LocalWeiyangOddDisjointPlan>();
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();var rewards=new SortedDictionary<uint,uint>();
        foreach(ushort slot in command.Slots)
        {
            var row=before.Items.SingleOrDefault(r=>r.Location==LocalWeiyangAssetRules.OddInventory&&r.Slot==slot)
                ??throw Bad("Jade disjoint source slot is empty");
            if(row.Template.Kind!=LocalItemKind.WeiyangOdd||row.InstanceId==Guid.Empty||row.Count!=1||row.Attributes.Locked
                ||LocalFixedExpirationPolicy.EffectiveExpiry(row) is not null||row.Attributes.DisjointRestricted
                ||row.Slot<LocalWeiyangAssetRules.FirstBagSlot(row.Template)||row.Slot>LocalWeiyangAssetRules.LastBagSlot(row.Template)
                ||!LocalWeiyangAssetRules.SupportedNew(row)||assets.Get(row.Template.TemplateId)!=row.Template)
                throw Bad("Jade disjoint source is worn locked expired restricted or differs from complete creation facts");
            var input=new LocalWeiyangOddInput(row.Template.TemplateId,row.Attributes.WeiyangOdd!,
                row.Template.Weiyang!.AttachType=="[trade]"?"trade":row.Attributes.Binding==1?"seal":"unseal");
            var recipe=planner.Disjoint(input);planner.RevalidateDisjoint(recipe);
            foreach(var reward in recipe.Rewards)
            {
                if(reward.TemplateId is 0 or uint.MaxValue||reward.Count==0)throw Bad("Jade disjoint material reward is incomplete");
                rewards[reward.TemplateId]=checked(rewards.GetValueOrDefault(reward.TemplateId)+reward.Count);
            }
            sources.Add(row);recipes.Add(recipe);debits.Add(new(row.InstanceId,1,row));
        }
        if(sources.Select(r=>r.InstanceId).Distinct().Count()!=sources.Count||rewards.Count is <1 or >255)
            throw Bad("Jade disjoint sources or complete rewards are invalid");
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        foreach(var reward in rewards)
        {
            var template=materials.Get(reward.Key)??throw Bad("Jade disjoint material template is not prepared");
            if(template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(template)||template.AccountCommonInventory
                ||template.ResourceExpiration is not null||template.RelativeLifetimeSeconds!=0||template.DailyDeletion
                ||template.WeeklyDeletionDay is not null||template.FatigueTimeMonthlyDeletion)
                throw Bad("Jade disjoint reward requires its ordinary permanent material owner");
            grants.Add(new(template,reward.Value,new(0,0),ImmutableArray.Create(new byte[119]),[]));
        }
        var wallet=new LocalWalletChange();var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),grants.ToImmutable(),wallet,preferQuickSlots:false);
        string key=$"weiyang-disjoint:v1:{before.CharacterId}:{checked(before.Revision+1)}";
        byte[] frozen=Frozen(sources.ToImmutable(),recipes.ToImmutable(),debits.ToImmutable(),wallet);
        if(frozen.Length>1024*1024)throw Bad("Jade disjoint complete source proof exceeds its bounded capacity");
        using var compressed=new MemoryStream();
        using(var encoder=new BrotliStream(compressed,CompressionLevel.Fastest,leaveOpen:true))encoder.Write(frozen);
        // A native batch may contain56 complete instances. Preserve every frozen byte
        // without increasing the shared receipt bound or repeating large templates twice in plain JSON.
        string inputText=JsonSerializer.Serialize(new{Command=command,ProofEncoding="BrotliJson/v1",DecodedLength=frozen.Length,FrozenProof=Convert.ToBase64String(compressed.ToArray())});
        string resultText=JsonSerializer.Serialize(new{Policy=LocalWeiyangSampling.Policy,Rewards=rewards});
        if(inputText.Length>65536||resultText.Length>65536||next.Receipts.ContainsKey(key))throw Bad("Jade disjoint frozen receipt exceeds its bounded capacity or conflicts");
        var receipt=new LocalRewardReceipt(key,inputText,resultText);next=LocalReceiptChanges.Add(next,receipt);
        return new(command,sources.ToImmutable(),recipes.ToImmutable(),debits.ToImmutable(),wallet,character,next,receipt){Scene=scene};
    }
    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalWeiyangDisjointPlan plan,
        LocalWeiyangOddPlanner planner,ILocalWeiyangAssetCatalog assets,ILocalItemTemplates materials,ILocalCommerceCatalog commerce)
    {
        var expected=Plan(account,before,plan.Command,planner,assets,materials,commerce,plan.Scene);
        RequireFrozenReceipt(plan,expected);
        if(plan.Sources.IsDefault||plan.Debits.IsDefault||plan.Recipes.IsDefault||plan.Sources.Length!=expected.Sources.Length
            ||plan.Debits.Length!=expected.Debits.Length||plan.Recipes.Length!=expected.Recipes.Length||plan.Wallet!=expected.Wallet
            ||plan.Assets.Owner!=expected.Assets.Owner||plan.Assets.Epoch!=expected.Assets.Epoch||plan.Assets.CharacterId!=expected.Assets.CharacterId
            ||plan.Assets.Revision!=expected.Assets.Revision||plan.Assets.LastMove!=expected.Assets.LastMove
            ||!LocalItemRules.SameAssets(plan.Assets,expected.Assets)||!LocalItemRules.SameReceipt(plan.Receipt,expected.Receipt)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=plan.Character},account with {Selected=expected.Character}))
            throw Bad("Jade disjoint differs from its complete frozen transaction");
        for(int i=0;i<expected.Sources.Length;i++)
        {
            if(!LocalItemRules.Same(plan.Sources[i],expected.Sources[i])||plan.Debits[i].InstanceId!=expected.Debits[i].InstanceId
                ||plan.Debits[i].Count!=1||plan.Debits[i].Expected is not {} debit||!LocalItemRules.Same(debit,expected.Sources[i]))
                throw Bad("Jade disjoint complete source proof changed");
            var recipe=plan.Recipes[i];var other=expected.Recipes[i];planner.RevalidateDisjoint(recipe);
            if(recipe.Input!=other.Input||recipe.Policy!=other.Policy||!recipe.Rewards.SequenceEqual(other.Rewards)||!recipe.Sources.SequenceEqual(other.Sources))
                throw Bad("Jade disjoint frozen recipe changed");
        }
    }
    internal static void RequireNpc(LocalAccountSnapshot account,uint npc,ILocalCommerceCatalog commerce,LocalChannelTownScene? scene)
    {
        if(scene is not null && !scene.IsClient110Scene && scene is not {Kind:LocalChannelKind.SpecialLobby,ChannelId:69,Position:{Town:126,Area:1 or 2}})
            throw Bad("Jade disjoint requires the Weiyang lobby");
        LocalEquipmentCraftRules.RequireTown(account,scene);
        // 110CN 未央栏快捷分解（DNF.exe 0x1433dd754）固定携带魔数 npc=30（0x1e），非传统城镇分解机 NPC。
        if(scene is {IsClient110Scene:true} && npc==30)return;
        commerce.RequireDisassembly(scene?.TownCharacter(account)??account.Selected!,npc);
    }
    internal static void RequireRequest(LocalDisassembleCommand command)
    {
        if(command.List!=LocalWeiyangAssetRules.OddInventory||command.Tool!=ushort.MaxValue||command.Npc==0
            ||command.Slots.IsDefault||command.Slots.Length is <1 or >56||command.Slots.Any(slot=>slot>LocalWeiyangAssetRules.VirtualBagLast)
            ||command.Slots.Distinct().Count()!=command.Slots.Length||command.Body.IsDefault||command.Body.Length!=8+2*command.Slots.Length
            ||command.Body[0]!=command.List||BinaryPrimitives.ReadUInt16LittleEndian(command.Body.AsSpan()[1..])!=command.Tool
            ||BinaryPrimitives.ReadUInt32LittleEndian(command.Body.AsSpan()[3..])!=command.Npc||command.Body[7]!=command.Slots.Length)
            throw Bad("Jade disjoint requires its complete native NPC inventory47 vector");
        for(int i=0;i<command.Slots.Length;i++)
            if(BinaryPrimitives.ReadUInt16LittleEndian(command.Body.AsSpan()[(8+2*i)..])!=command.Slots[i])throw Bad("Jade disjoint wire source order changed");
    }
    private static byte[] Frozen(ImmutableArray<LocalItemAsset> sources,ImmutableArray<LocalWeiyangOddDisjointPlan> recipes,
        ImmutableArray<LocalAssetDebit> debits,LocalWalletChange wallet)
        =>JsonSerializer.SerializeToUtf8Bytes(new{Sources=sources,Recipes=recipes,Debits=debits,Wallet=wallet});
    private static void RequireFrozenReceipt(LocalWeiyangDisjointPlan plan,LocalWeiyangDisjointPlan expected)
    {
        if(plan.Sources.IsDefault||plan.Recipes.IsDefault||plan.Debits.IsDefault||plan.Receipt.Input.Length>65536)
            throw Bad("Jade disjoint receipt proof is incomplete or oversized");
        try
        {
            using var document=JsonDocument.Parse(plan.Receipt.Input);var input=document.RootElement;
            string[] fields=["Command","ProofEncoding","DecodedLength","FrozenProof"];
            if(input.ValueKind!=JsonValueKind.Object||input.EnumerateObject().Count()!=fields.Length
                ||fields.Any(name=>!input.TryGetProperty(name,out _))||input.GetProperty("ProofEncoding").GetString()!="BrotliJson/v1"
                ||!input.GetProperty("DecodedLength").TryGetInt32(out int length)||length is <1 or >1024*1024)
                throw Bad("Jade disjoint receipt encoding length or required fields are invalid");
            using var command=JsonSerializer.SerializeToDocument(plan.Command);
            if(!JsonElement.DeepEquals(command.RootElement,input.GetProperty("Command")))throw Bad("Jade disjoint receipt command changed");
            byte[] bytes=Convert.FromBase64String(input.GetProperty("FrozenProof").GetString()??"");
            using var compressed=new MemoryStream(bytes);using var decoder=new BrotliStream(compressed,CompressionMode.Decompress);
            using var output=new MemoryStream(length);byte[] buffer=new byte[8192];int read;
            while((read=decoder.Read(buffer))!=0)
            {
                if(output.Length+read>length)throw Bad("Jade disjoint receipt exceeds its declared decoded bound");
                output.Write(buffer,0,read);
            }
            if(output.Length!=length||!output.ToArray().AsSpan().SequenceEqual(Frozen(expected.Sources,expected.Recipes,expected.Debits,expected.Wallet)))
                throw Bad("Jade disjoint receipt does not preserve every complete frozen source recipe debit and wallet fact");
        }
        catch(Exception error) when(error is JsonException or FormatException or InvalidOperationException)
        {throw new InvalidDataException("Jade disjoint receipt proof is malformed",error);}
    }
    private static InvalidDataException Bad(string message)=>new(message);
}
