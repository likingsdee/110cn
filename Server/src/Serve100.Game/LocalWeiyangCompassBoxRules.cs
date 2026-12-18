using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public static class LocalWeiyangCompassBoxRules
{
    // Matched PVF compass containers, including event gifts and graded/range boxes.
    public static ImmutableArray<uint> TemplateIds {get;}=[490015913,490015917,490015922,490016662,490017308,
        490017338,490017339,490017340,490017341,490017502,490017503,490017504,490017505,490017506,490017507,
        490017703,490017704,490017717,490017795,490019048,490019742,490020349,490020357,490020368,490020564,
        490021218,490021284,490021653,490021662,490022139,490023568,490707519,490707958,490708127,490708567,
        490708842,490709358];
    public static bool Owns(uint template)=>TemplateIds.Contains(template);
    public static LocalWeiyangCompassBoxRecipe Generate(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCashPackageOpenCommand command,ILocalWeiyangCompassBoxCatalog boxes,ILocalWeiyangDungeonCatalog dungeons,
        DateTimeOffset at,Func<int,int> random,LocalChannelTownScene? townScene=null)
    {
        var source=Source(account,before,command,boxes,at,townScene);var box=Definition(boxes,source.Template.TemplateId);
        int totalDraws=checked((int)(box.Gift.RandomPools.Sum(p=>(long)p.DrawCount)*command.OpenCount));
        if(totalDraws is <1 or >LocalWeiyangAssetRules.CompassCapacity)
            throw Bad("Compass box draw count exceeds compass inventory capacity");
        var draws=ImmutableArray.CreateBuilder<LocalWeiyangCompassBoxDraw>(totalDraws);
        for(uint open=0;open<command.OpenCount;open++)
        foreach(var pool in box.Gift.RandomPools)
        for(int i=0;i<pool.DrawCount;i++)
        {
            var draw=new LocalWeiyangSampling.Draw(random);
            int index=LocalWeiyangSampling.Weighted(pool.Entries.Select(e=>e.Weight).ToArray(),draw.Next);
            draws.Add(new(index,draw.Samples,LocalWeiyangCompassPlanner.Generate(dungeons,pool.Entries[index].Reward.TemplateId,random)));
        }
        var first=draws[0];
        return new(LocalWeiyangSampling.Policy,source.Template.TemplateId,box.Path,box.Hash,first.SelectedIndex,first.Samples,first.Compass)
            {AdditionalDraws=draws.Skip(1).ToImmutableArray()};
    }
    public static LocalWeiyangCompassBoxPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCashPackageOpenCommand command,LocalWeiyangCompassBoxRecipe recipe,ILocalWeiyangCompassBoxCatalog boxes,
        ILocalWeiyangDungeonCatalog dungeons,ILocalWeiyangAssetCatalog templates,DateTimeOffset at,LocalChannelTownScene? townScene=null)
    {
        var source=Source(account,before,command,boxes,at,townScene);var box=Definition(boxes,source.Template.TemplateId);
        var singlePools=box.Gift.RandomPools.SelectMany(pool=>Enumerable.Repeat(pool,pool.DrawCount)).ToArray();
        var pools=command.OpenCount==1?singlePools:Enumerable.Repeat(singlePools,checked((int)command.OpenCount)).SelectMany(p=>p).ToArray();
        if(pools.Length is <1 or >LocalWeiyangAssetRules.CompassCapacity)
            throw Bad("Compass box draw count exceeds compass inventory capacity");
        if(recipe.Policy!=LocalWeiyangSampling.Policy||recipe.BoxTemplate!=source.Template.TemplateId||recipe.BoxPath!=box.Path
            ||recipe.BoxHash!=box.Hash||recipe.AdditionalDraws.IsDefault||recipe.AdditionalDraws.Length!=pools.Length-1)
            throw Bad("Compass box recipe differs from its prepared source and draw count");
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>(pools.Length);
        var draws=recipe.Draws();
        for(int drawIndex=0;drawIndex<draws.Length;drawIndex++)
        {
            var draw=draws[drawIndex];var pool=pools[drawIndex];
            var replay=new LocalWeiyangSampling.Replay(draw.Samples);
            int index=LocalWeiyangSampling.Weighted(pool.Entries.Select(e=>e.Weight).ToArray(),replay.Next);replay.Complete();
            if(draw.SelectedIndex!=index)throw Bad("Compass box result differs from its frozen draw");
            var reward=pool.Entries[index].Reward;LocalWeiyangCompassPlanner.Validate(draw.Compass,dungeons);
            var template=templates.Get(reward.TemplateId)??throw Bad("Compass box result has no current asset template");
            if(draw.Compass.TemplateId!=reward.TemplateId||reward.Template is null||template!=reward.Template
                ||template.ResourceHash!=draw.Compass.TemplateSource.Sha256)throw Bad("Compass box result differs from its complete creation metadata");
            grants.Add(new(template,1,new(0,0){WeiyangCompass=draw.Compass.State},ImmutableArray.Create(new byte[119]),[]));
        }
        var debits=ImmutableArray.Create(new LocalAssetDebit(source.InstanceId,command.OpenCount,source));
        var next=LocalAssetMutations.PlanChange(account,before,debits,grants.ToImmutable(),new(),preferQuickSlots:false);
        var slots=next.Items.Where(r=>r.InstanceId==Guid.Empty&&r.Location==LocalWeiyangAssetRules.CompassInventory).Select(r=>r.Slot).Order().ToImmutableArray();
        if(slots.Length!=pools.Length)throw Bad("Compass box planned result count changed");
        ushort slot=slots[0];
        string key=$"weiyang-compass-box:v1:{before.CharacterId}:{checked(before.Revision+1)}";
        string input=JsonSerializer.Serialize(new{Command=command,Source=source,Recipe=recipe,At=at,Debits=debits});
        string result=slots.Length==1?JsonSerializer.Serialize(new{recipe.Compass.TemplateId,recipe.Compass.State,ResultSlot=slot,recipe.Policy})
            :JsonSerializer.Serialize(new{Results=slots.Select(s=>next.Items.Single(r=>r.Location==48&&r.Slot==s)),recipe.Policy});
        if(input.Length>65536||next.Receipts.ContainsKey(key))throw Bad("Compass box receipt exceeds capacity or conflicts");
        var receipt=new LocalRewardReceipt(key,input,result);next=LocalReceiptChanges.Add(next,receipt);
        return new(command,source,recipe,at,debits,account.Selected!,next,receipt,slot){TownScene=townScene,AdditionalResultSlots=slots.Skip(1).ToImmutableArray()};
    }
    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalWeiyangCompassBoxPlan plan,
        ILocalWeiyangCompassBoxCatalog boxes,ILocalWeiyangDungeonCatalog dungeons,ILocalWeiyangAssetCatalog templates)
    {
        var expected=Plan(account,before,plan.Command,plan.Recipe,boxes,dungeons,templates,plan.At,plan.TownScene);
        if(!LocalItemRules.Same(plan.Source,expected.Source)||plan.Debits.IsDefault||plan.Debits.Length!=1
            ||plan.Debits[0].InstanceId!=expected.Debits[0].InstanceId||plan.Debits[0].Count!=plan.Command.OpenCount||plan.Debits[0].Expected is not {} debit
            ||!LocalItemRules.Same(debit,expected.Source)
            ||plan.ResultSlot!=expected.ResultSlot||plan.AdditionalResultSlots.IsDefault||!plan.AdditionalResultSlots.SequenceEqual(expected.AdditionalResultSlots)
            ||!LocalItemRules.SameReceipt(plan.Receipt,expected.Receipt)||plan.Assets.Revision!=expected.Assets.Revision
            ||plan.Assets.Owner!=expected.Assets.Owner||plan.Assets.Epoch!=expected.Assets.Epoch||plan.Assets.CharacterId!=expected.Assets.CharacterId
            ||plan.Assets.LastMove!=expected.Assets.LastMove||!LocalItemRules.SameAssets(plan.Assets,expected.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=plan.Character},account with {Selected=expected.Character}))
            throw Bad("Compass box mutation differs from its complete frozen transaction");
    }
    private static LocalItemAsset Source(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCashPackageOpenCommand command,
        ILocalWeiyangCompassBoxCatalog boxes,DateTimeOffset at,LocalChannelTownScene? townScene)
    {
        LocalAssetsRules.Validate(before,account);townScene?.RequireTown(account);LocalEquipmentCraftRules.RequireTown(account,townScene);
        bool validBody=!command.Body.IsDefault&&(command.Body.Length==6
            ||command.Body.Length==8&&command.Body[6]==0&&command.Body[7]==0);
        if(command.RequestOpcode!=160||!command.RandomRequest||command.OpenCount is 0 or >100||!validBody
            ||BinaryPrimitives.ReadUInt16LittleEndian(command.Body.AsSpan())!=command.Slot
            ||BinaryPrimitives.ReadUInt32LittleEndian(command.Body.AsSpan()[2..])!=command.OpenCount||command.Category!=0||command.Subcategory!=0
            ||command.Selections.IsDefault||!command.Selections.IsEmpty||command.Candidates.IsDefault||!command.Candidates.IsEmpty
            ||at.ToUnixTimeSeconds()<=0)throw Bad("Compass box requires its complete six-byte random-use request");
        var source=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==0&&r.Slot==command.Slot)
            ??throw Bad("Compass box source slot is empty");
        var definition=Definition(boxes,source.Template.TemplateId);var character=account.Selected!;
        if(!boxes.Owns(source.Template.TemplateId)||source.InstanceId==Guid.Empty||source.Count<command.OpenCount||source.Attributes.Locked
            ||LocalFixedExpirationPolicy.EffectiveExpiry(source) is {} expiry&&expiry<=at.ToUnixTimeSeconds()||!LocalItemRules.OrdinaryUsable(source)
            ||!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Gift.Template)||!LocalItemQuickSlots.OpenInventory(source,before)
            ||character.Level<source.Template.MinimumLevel
            ||(source.Template.UsableJobs!=ushort.MaxValue&&(character.Job>=16||(source.Template.UsableJobs&(1<<character.Job))==0)))
            throw Bad("Compass box source identity position qualification or frozen acquisition metadata changed");
        return source;
    }
    private static LocalWeiyangCompassBoxDefinition Definition(ILocalWeiyangCompassBoxCatalog boxes,uint id)
    {
        return ValidateDefinition(id,boxes.GetBox(id)??throw Bad("Compass box prepared resource is unavailable"),allowExtended:boxes.Owns(id));
    }
    public static LocalWeiyangCompassBoxDefinition ValidateDefinition(uint id,LocalWeiyangCompassBoxDefinition box,bool allowExtended=false)
    {
        var gift=box.Gift;
        if((!allowExtended&&!Owns(id))||box.Path.Length==0||!LocalWeiyangSampling.IsHash(box.Hash)||gift.Template.TemplateId!=id
            ||gift.Template.ResourceHash!=box.Hash||!gift.RandomUse||gift.RequestOpcode!=160||gift.RandomPools.IsDefaultOrEmpty||gift.RandomPools.Length>100
            ||gift.RandomPools.Sum(p=>(long)p.DrawCount)>LocalWeiyangAssetRules.CompassCapacity
            ||gift.SelectionCount!=-1||gift.Categories.IsDefault||!gift.Categories.IsEmpty||gift.Materials.IsDefault
            ||!gift.Materials.IsEmpty
            ||gift.Usage is not null||gift.UsableFrom is not null||gift.MaximumLevel!=255||gift.SetBanTransportStone||gift.SetDisjointInstanceType||gift.SetEpicExchangeInstanceType)
            throw Bad("Compass box resource contains an unsupported use policy");
        foreach(var pool in gift.RandomPools)
        if(pool.DrawCount is <1 or >100||pool.UnavailableReason is not null||pool.UsableJobs!=ushort.MaxValue||pool.MinimumLevel!=1
            ||pool.MaximumLevel!=255||pool.GrowType is not null||pool.Entries.IsDefaultOrEmpty||pool.Entries.Length>32768
            ||pool.Entries.Any(e=>e.Weight==0||e.Reward.Template is not {Kind:LocalItemKind.WeiyangCompass,Weiyang:{Floor:>=1 and <=18}} template
                ||template.TemplateId!=e.Reward.TemplateId||e.Reward.Count!=1||e.Reward.AttachType!=RewardAttachType(template)||e.Reward.UnavailableReason is not null
                ||e.Reward.SpecialProduct is not null||e.Reward.Wallet is not null||e.Reward.Broadcast||e.Reward.BroadcastUpgrade is not null
                ||e.Reward.FixedAbility is not null||e.Reward.Upgrades.IsDefault||!e.Reward.Upgrades.IsEmpty))
            throw Bad("Compass box result pool is not a complete registered compass lottery");
        return box;
    }
    public static byte RewardAttachType(LocalItemTemplate template)
    {
        if(template.Kind!=LocalItemKind.WeiyangCompass||!LocalWeiyangAssetRules.ValidTemplate(template))
            throw Bad("Compass box reward lacks its complete creation and trading metadata");
        return template.Weiyang! switch
        {
            {AttachType:"[account]",AccountAfterFirstTrade:false}=>5,
            {AttachType:"",AccountAfterFirstTrade:true}=>8,
            {AttachType:"",AccountAfterFirstTrade:false}=>0,
            _=>throw Bad("Compass box reward trading metadata is inconsistent")
        };
    }
    private static InvalidDataException Bad(string message)=>new(message);
}
