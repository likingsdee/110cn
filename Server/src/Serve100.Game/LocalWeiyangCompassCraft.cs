using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalWeiyangCompassCraftSource(int Slot,uint TemplateId);
public sealed record LocalWeiyangCompassCraftCommand(ushort Sequence,ushort Opcode,ImmutableArray<LocalWeiyangCompassCraftSource> Sources,
    int MaterialSlot,ImmutableArray<byte> Body):SessionCommand;
public sealed record LocalWeiyangCompassCraftPlan(LocalWeiyangCompassCraftCommand Command,LocalWeiyangAssetScene? Scene,
    ImmutableArray<LocalWeiyangRandomSample> Samples,LocalAssetsSnapshot Assets,LocalRewardReceipt Receipt,ushort ResultSlot);

public partial interface ILocalAssetsStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangCompassCraftAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalWeiyangCompassCraftPlan plan,ILocalWeiyangDungeonCatalog dungeons,ILocalWeiyangOddCatalog odd,
        ILocalWeiyangAssetCatalog templates,CancellationToken token)=>throw new NotSupportedException("Compass craft requires atomic storage");
}

public static class LocalWeiyangCompassCraftRules
{
    public static LocalWeiyangCompassCraftPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalWeiyangCompassCraftCommand command,LocalWeiyangAssetScene? scene,ILocalWeiyangDungeonCatalog dungeons,
        ILocalWeiyangOddCatalog odd,ILocalWeiyangAssetCatalog templates,Func<int,int> random)
    {
        if(scene is null)LocalEquipmentCraftRules.RequireTown(account);else scene.Require(account);
        bool compound=command.Opcode==1822;
        int count=compound?4:1;
        bool validBodyLength = compound
            ? command.Body.Length == 45
            : command.Body.Length is 25 or 29;
        int materialInventory=!compound&&command.Body.Length==29?BinaryPrimitives.ReadInt32LittleEndian(command.Body.AsSpan(25,4)):47;
        bool validMaterialSlot=compound
            ?command.MaterialSlot==-1
            :(materialInventory==47?command.MaterialSlot is >=0 and <200:materialInventory==0&&command.MaterialSlot is >=0 and <=ushort.MaxValue)
             &&BinaryPrimitives.ReadInt32LittleEndian(command.Body.AsSpan(21,4))==command.MaterialSlot;
        if(command.Opcode is not (1822 or 1823)||command.Body.IsDefault||!validBodyLength
            ||command.Sources.IsDefault||command.Sources.Length!=count||command.Sources.Select(s=>s.Slot).Distinct().Count()!=count
            ||!validMaterialSlot)
            throw Bad("Invalid compass craft source list or material slot");
        if(!compound&&materialInventory is not (47 or 0))
            throw Bad("Only jade inventory (list 47) or ordinary bag fragment (list 0) fusion materials are supported");
        var sources=ImmutableArray.CreateBuilder<LocalItemAsset>();
        for(int i=0;i<count;i++)
        {
            var reference=command.Sources[i];
            if(BinaryPrimitives.ReadInt32LittleEndian(command.Body.AsSpan(13+8*i,4))!=reference.Slot||
                BinaryPrimitives.ReadUInt32LittleEndian(command.Body.AsSpan(17+8*i,4))!=reference.TemplateId)
                throw Bad("Compass craft source differs from the native request");
            var row=LocalWeiyangEntryRules.Compass(account,before,reference.Slot,templates);
            if(row.InstanceId==Guid.Empty||row.Template.TemplateId!=reference.TemplateId)throw Bad("Compass craft source changed");
            sources.Add(row);
        }
        var source=sources[0];
        var draw=new LocalWeiyangSampling.Draw(random);
        var resources=odd.GetCompoundResources();
        var compass=dungeons.GetCompassTemplate(source.Template.TemplateId)??throw Bad("Missing compass resource");
        var floor=dungeons.GetFloor(compass.Floor)??throw Bad("Missing compass floor");
        LocalAssetsSnapshot next;
        LocalItemAsset result;
        if(compound)
        {
            int party=Party(compass);
            foreach(var row in sources)
            {
                var item=dungeons.GetCompassTemplate(row.Template.TemplateId)??throw Bad("Missing compass source");
                if(item.Floor!=floor.Number||Party(item)!=party||!OrdinaryCompass(item)||row.Template.Weiyang!.AttachType!="[account]")
                    throw Bad("Trade conversion requires four intact non-trial account-bound compasses of equal floor and party size");
            }
            int step=LocalWeiyangSampling.Weighted(resources.CompassTradeFusionWeights.Select(x=>(ulong)x).ToArray(),draw.Next);
            var outputFloor=dungeons.GetFloor((byte)Math.Min(18,floor.Number+step))??throw Bad("Missing result floor");
            var candidates=outputFloor.Compasses.Where(item=>Party(item)==party&&OrdinaryCompass(item))
                .Select(item=>templates.Get(item.ItemId)).OfType<LocalItemTemplate>()
                .Where(item=>item.Weiyang is {AttachType:"",AccountAfterFirstTrade:true}).ToArray();
            if(candidates.Length==0)throw Bad("No tradable compass matches the requested floor and party size");
            var template=candidates[draw.Next(candidates.Length)];
            var generated=LocalWeiyangCompassPlanner.Generate(dungeons,template.TemplateId,draw.Next);
            if(generated.TemplateSource.Sha256!=template.ResourceHash)throw Bad("Compass result template resource changed");
            var grant=new LocalAssetGrant(template,1,new(0,0){WeiyangCompass=generated.State},ImmutableArray.Create(new byte[119]),[]);
            next=LocalAssetMutations.PlanChange(account,before,sources.Select(row=>new LocalAssetDebit(row.InstanceId,1,row)).ToImmutableArray(),
                [grant],new(),preferQuickSlots:false);
            result=next.Items.Single(row=>row.Location==48&&row.InstanceId==Guid.Empty);
        }
        else if(materialInventory==0)
        {
            var fragment=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0&&row.Slot==command.MaterialSlot);
            if(fragment is null||fragment.InstanceId==Guid.Empty||fragment.Template.Kind!=LocalItemKind.Stackable
                ||fragment.Count==0||fragment.Attributes.Locked
                ||LocalFixedExpirationPolicy.EffectiveExpiry(fragment) is not null
                ||fragment.Slot>LocalItemRules.BagLastSlot(fragment,before)||!LocalItemRules.OrdinaryNew(fragment)
                ||!resources.FusionMaterialRarities.TryGetValue(fragment.Template.TemplateId,out string? fragmentRarity))
                throw Bad("Selected fusion fragment is missing, locked or unsupported");
            sources.Add(fragment);
            var state=RealFusionByRarity(fragmentRarity,source.Attributes.WeiyangCompass!,floor,resources,dungeons,compass,draw.Next);
            result=source with {Attributes=source.Attributes with {WeiyangCompass=state}};
            next=LocalAssetMutations.PlanChange(account,before,[new(fragment.InstanceId,1,fragment)],[],new(),preferQuickSlots:false);
            next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==source.InstanceId?result:row));
        }
        else
        {
            var jade=before.Items.SingleOrDefault(row=>row.Location==47&&row.Slot==command.MaterialSlot);
            if(jade is null||jade.InstanceId==Guid.Empty||jade.Template.Kind!=LocalItemKind.WeiyangOdd
                ||templates.Get(jade.Template.TemplateId)!=jade.Template||!LocalWeiyangAssetRules.SupportedNew(jade))
                throw Bad("Selected fusion jade is missing, locked or unsupported");
            sources.Add(jade);
            var state=source.Attributes.WeiyangCompass!;
            state=jade.Template.Weiyang!.NativeSubType==1?VirtualFusion(jade,state,floor,odd,dungeons,compass):
                RealFusion(jade,state,floor,resources,dungeons,compass,draw.Next);
            result=source with {Attributes=source.Attributes with {WeiyangCompass=state}};
            next=LocalAssetMutations.PlanChange(account,before,[new(jade.InstanceId,1,jade)],[],new(),preferQuickSlots:false);
            next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.InstanceId==source.InstanceId?result:row));
        }
        string key=$"weiyang-compass-craft:v1:{before.CharacterId}:{checked(before.Revision+1)}";
        var samples=draw.Samples;
        string input=JsonSerializer.Serialize(new{Command=command,Scene=scene,Sources=sources.ToImmutable(),Samples=samples,Catalog=dungeons.Hash,Compound=resources.Source});
        var receipt=new LocalRewardReceipt(key,input,JsonSerializer.Serialize(new{result.Slot,result.Template.TemplateId,result.Attributes}));
        if(input.Length>65536||next.Receipts.ContainsKey(key))throw Bad("Compass craft receipt conflict");
        return new(command,scene,samples,LocalReceiptChanges.Add(next,receipt),receipt,result.Slot);
    }
    private static bool OrdinaryCompass(LocalWeiyangCompassTemplate compass)=>compass.UpgradeValues[3]==0&&compass.UpgradeValues[5]==0;
    private static int Party(LocalWeiyangCompassTemplate compass)
    {
        if(compass.UpgradeValues.Length!=7||compass.UpgradeValues[2] is <0 or >1)throw Bad("Unsupported compass upgrade row");
        return (int)compass.UpgradeValues[2];
    }
    private static LocalWeiyangCompassState RealFusion(LocalItemAsset jade,LocalWeiyangCompassState state,
        LocalWeiyangFloorResource floor,LocalWeiyangOddCompoundResources resources,ILocalWeiyangDungeonCatalog dungeons,
        LocalWeiyangCompassTemplate compass,Func<int,int> random)
        =>RealFusionByRarity(LocalWeiyangOddPlanner.Rarity(jade.Template.Weiyang!.Rarity),state,floor,resources,dungeons,compass,random);
    private static LocalWeiyangCompassState RealFusionByRarity(string rarity,LocalWeiyangCompassState state,
        LocalWeiyangFloorResource floor,LocalWeiyangOddCompoundResources resources,ILocalWeiyangDungeonCatalog dungeons,
        LocalWeiyangCompassTemplate compass,Func<int,int> random)
    {
        var ids=state.BuffIds().ToArray();
        var rate=resources.RealFusionWeights.SingleOrDefault(x=>x.Rarity==rarity)??throw Bad("Missing fusion probability");
        if(floor.OptionCount is <1 or >8)throw Bad("Unsupported compass option count");
        int slot=random(floor.OptionCount);
        if(random(1_000_000)<rate.Weight)
        {
            var options=Party(compass)==0?resources.SingleFusionOptionIds:resources.PartyFusionOptionIds;
            ids[slot]=checked((byte)options[random(options.Length)]);
        }
        else
        {
            int group=LocalWeiyangSampling.Weighted(floor.CompassOptions.Select(x=>x.Weight).ToArray(),random);
            var entries=floor.CompassOptions[group].Entries;
            ids[slot]=checked((byte)entries[LocalWeiyangSampling.Weighted(entries.Select(x=>x.Weight).ToArray(),random)].BuffId);
        }
        if(dungeons.GetBuff(ids[slot]) is null)throw Bad("Unknown fused compass option");
        return state with {First=ids[0],Second=ids[1],Third=ids[2],Fourth=ids[3],Fifth=ids[4],Sixth=ids[5],Seventh=ids[6],Eighth=ids[7]};
    }
    private static LocalWeiyangCompassState VirtualFusion(LocalItemAsset jade,LocalWeiyangCompassState state,
        LocalWeiyangFloorResource floor,ILocalWeiyangOddCatalog odd,ILocalWeiyangDungeonCatalog dungeons,LocalWeiyangCompassTemplate compass)
    {
        int gain=0;
        foreach(var option in jade.Attributes.WeiyangOdd!.EnumerateOptions())
        {
            if(!LocalWeiyangOddNativeTypes.TryGetKey(option.TypeId,out string key))throw Bad("Unknown virtual jade option");
            string mount=option.MountingId switch{1=>"[virtual_red]",2=>"[virtual_blue]",3=>"[virtual_green]",_=>throw Bad("Unknown jade color")};
            var definition=odd.GetOption(key,mount)??throw Bad("Missing virtual jade power definition");
            gain=checked(gain+LocalWeiyangOddNativeTypes.GetVirtualOddPower(definition,option.Value));
        }
        int limit=PowerLimit(floor,out int perMonster);
        if(state.Native10>=limit||gain<=0)throw Bad("Compass magic is full or jade adds no power");
        int power=Math.Min(limit,state.Native10+gain);
        var dungeon=dungeons.GetDungeonResource(compass.DungeonId)??throw Bad("Missing compass dungeon");
        return state with {Native10=(ushort)power,NormalMonsterCount=checked((byte)(dungeon.MonsterCounts.GetValueOrDefault("common")+power/perMonster))};
    }
    internal static int PowerLimit(LocalWeiyangFloorResource floor,out int perMonster)
    {
        var values=floor.UpgradePrefix;
        if(values.Length!=4||values[0]<1||values[1]<1||values[0]!=decimal.Truncate(values[0])||values[1]!=decimal.Truncate(values[1])
            ||values[0]*values[1]>ushort.MaxValue)throw Bad("Invalid compass magic limit");
        perMonster=(int)values[1];return (int)(values[0]*values[1]);
    }
    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalWeiyangCompassCraftPlan plan,
        ILocalWeiyangDungeonCatalog dungeons,ILocalWeiyangOddCatalog odd,ILocalWeiyangAssetCatalog templates)
    {
        var replay=new LocalWeiyangSampling.Replay(plan.Samples);
        var expected=Plan(account,before,plan.Command,plan.Scene,dungeons,odd,templates,replay.Next);
        replay.Complete();
        if(plan.ResultSlot!=expected.ResultSlot||!LocalItemRules.SameReceipt(plan.Receipt,expected.Receipt)||
            !LocalItemRules.SameAssets(plan.Assets,expected.Assets)||plan.Assets.Revision!=expected.Assets.Revision||
            plan.Assets.AccountRevision!=expected.Assets.AccountRevision||plan.Assets.LastMove!=expected.Assets.LastMove||
            !plan.Assets.Current(account))throw Bad("Frozen compass transaction differs from the current inventory");
    }
    private static InvalidDataException Bad(string message)=>new(message);
}
