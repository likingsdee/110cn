using System.Buffers;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalWeiyangGroundDomain(Guid RunId,uint Dungeon,byte Maze,byte Floor,string RunPlanHash,
    byte RoomX,byte RoomY,uint MapId,ushort Actor,string Role)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ushort Recipient {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalWeiyangDropBonus? DropBonus {get;init;}
}
// Canonical recipes retain complete source facts and samples while preserving
// record value equality after durable JSON round trips (ImmutableArray does not).
public sealed record LocalWeiyangGroundReward(LocalWeiyangGroundDomain Domain,string Selection,int RollIndex,string Generation);
public sealed record LocalWeiyangPickupProof(LocalDungeonState Run,LocalDungeonPickupCommand Command);

public partial interface ILocalAssetsStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangPickupAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalWeiyangPickupProof proof,LocalWeiyangGroundRules rules,CancellationToken token)
        =>throw new NotSupportedException("Weiyang pickup requires its complete committed entry death and generation proof");
}

public static class LocalWeiyangGroundRewards
{
    internal static bool SameJson<T>(T first,T second)
    {
        if(ReferenceEquals(first,second))return true;
        using var left=JsonSerializer.SerializeToDocument(first);using var right=JsonSerializer.SerializeToDocument(second);
        return JsonElement.DeepEquals(left.RootElement,right.RootElement);
    }
    // Each ground object must carry its complete recipe. Large bonus rolls can
    // otherwise repeat enough escaped JSON to exceed the death or pickup receipt limit.
    private const string PackedRecipe="br1:";
    internal static string PackRecipe(string json)
    {
        byte[] bytes=Encoding.UTF8.GetBytes(json);
        if(bytes.Length is 0 or >32768)throw new InvalidDataException("Weiyang ground recipe size is invalid");
        var packed=new byte[BrotliEncoder.GetMaxCompressedLength(bytes.Length)];
        if(!BrotliEncoder.TryCompress(bytes,packed,out int written,quality:4,window:16))
            throw new InvalidDataException("Unable to encode Weiyang ground recipe");
        return PackedRecipe+bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)+":"+Convert.ToBase64String(packed,0,written);
    }
    private static string UnpackRecipe(string text)
    {
        int split=text.IndexOf(':',PackedRecipe.Length);
        if(split<0||!int.TryParse(text.AsSpan(PackedRecipe.Length,split-PackedRecipe.Length),
            System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out int size)||size is <1 or >32768)
            throw new InvalidDataException("Invalid Weiyang ground recipe length");
        var compressed=new byte[text.Length-split-1];
        if(!Convert.TryFromBase64Chars(text.AsSpan(split+1),compressed,out int length))
            throw new InvalidDataException("Invalid Weiyang ground recipe encoding");
        var bytes=new byte[size];
        using var decoder=new BrotliDecoder();
        if(decoder.Decompress(compressed.AsSpan(0,length),bytes,out int consumed,out int written)!=OperationStatus.Done
            ||consumed!=length||written!=size)throw new InvalidDataException("Invalid compressed Weiyang ground recipe");
        return Encoding.UTF8.GetString(bytes);
    }
    // A receipt string is immutable. Each type's decoded form lives at most as
    // long as that exact string; catalog/owner checks remain at their callers.
    private static class RecipeCache<T> where T:class
    {
        internal static readonly ConditionalWeakTable<string,T> Parsed=new();
    }
    internal static string Write<T>(T value,bool pack) where T:class
    {
        string text=JsonSerializer.Serialize(value);
        if(pack)text=PackRecipe(text);
        if(text.Length>32768)throw new InvalidDataException("Weiyang ground recipe is oversized");
        RecipeCache<T>.Parsed.Add(text,value);
        return text;
    }
    internal static T Read<T>(string text) where T:class
    {
        if(string.IsNullOrEmpty(text)||text.Length>32768)throw new InvalidDataException("Weiyang ground recipe is absent or oversized");
        return RecipeCache<T>.Parsed.GetValue(text,static encoded=>Parse<T>(encoded));
    }
    // Read through the durable representation, bypassing the in-memory recipe cache.
    internal static T PrepareRecipe<T>(T value) where T:class=>Parse<T>(Write(value,true));
    private static T Parse<T>(string text) where T:class
    {
        if(text.StartsWith(PackedRecipe,StringComparison.Ordinal))text=UnpackRecipe(text);
        try
        {
            var value=JsonSerializer.Deserialize<T>(text)??throw new InvalidDataException("Weiyang ground recipe is absent");
            if(JsonSerializer.Serialize(value)!=text)throw new InvalidDataException("Weiyang ground recipe is not its complete canonical representation");
            return value;
        }
        catch(JsonException error){throw new InvalidDataException("Weiyang ground recipe is malformed",error);}
    }
    public static LocalWeiyangGroundDomain GetDomain(LocalDungeonState run,LocalDungeonRoom room,ushort actor,LocalDungeonMonster monster)
    {
        var entry=run.WeiyangEntry??throw new InvalidDataException("Weiyang ground source lacks its frozen admission");
        var plan=entry.RunPlan;
        LocalWeiyangRunPlanner.RequireFrozenSignature(plan);
        if(run.RunId!=plan.RunId||run.Seed!=plan.Seed||run.Definition is null||!SameJson(run.Definition,plan.Definition)
            ||entry.Compass.Template.TemplateId!=plan.Compass.ItemId||entry.ReceiptKey!=LocalWeiyangEntryRules.Key(run.RunId))
            throw new InvalidDataException("Weiyang ground source differs from its frozen run plan");
        var original=plan.Definition.Rooms.SingleOrDefault(r=>r.X==room.X&&r.Y==room.Y);
        int index=actor-LocalDungeonNavigation.ActorBase(run with {Room=room});
        if(original is null||!SameJson(room,original)||index<0||index>=room.Monsters.Length
            ||room.Monsters[index]!=monster)
            throw new InvalidDataException("Weiyang ground actor is outside its frozen room allocation");
        var dynamic=plan.DynamicSpawns.SingleOrDefault(s=>s.Room.X==room.X&&s.Room.Y==room.Y&&s.RoomIndex==index);
        string role;
        if(dynamic is not null)
        {
            if(dynamic.Monster!=monster)throw new InvalidDataException("Weiyang dynamic actor differs from its role allocation");
            if(dynamic.DeferredByAltar)
            {
                if(!run.WeiyangAltarObservations.TryGetValue(actor,out var observation))
                    throw new InvalidDataException("Weiyang altar actor lacks its complete trusted-client combat observation");
                LocalWeiyangAltarRules.ValidateRecorded(run,room,actor,monster,observation);
            }
            role=dynamic.Role;
        }
        else if(monster is {Type:3,BlocksRoom:true,Dummy:false,NativeSpawnIndex:null,AiScriptIndex:null})role="boss";
        else if(monster is {Type:<=2,NativeSpawnIndex:null,AiScriptIndex:null,HellPhase:0})role="static";
        else throw new InvalidDataException("Weiyang static actor has no qualified drop role");
        return new(run.RunId,plan.Definition.Id,plan.Definition.MazeIndex,plan.Compass.Floor,plan.Hash,room.X,room.Y,room.MapId,actor,role)
            {Recipient=LocalOperationHopeAdmission.IsWeiyangPartyRun(run)?run.CharacterId:(ushort)0,DropBonus=plan.Resources.DropBonus};
    }
    internal static void DomainShape(LocalWeiyangGroundDomain domain)
    {
        if(domain.RunId==Guid.Empty||domain.Dungeon is 0 or uint.MaxValue||domain.Floor is <1 or >18||!LocalWeiyangSampling.IsHash(domain.RunPlanHash)
            ||domain.MapId==0||domain.Actor is <402 or ushort.MaxValue||domain.Role is not ("common" or "follower" or "villain" or "boss"))
            throw new InvalidDataException("Weiyang ground domain is incomplete");
    }
    public static bool IsFragmentId(uint id)=>id is >=490017334 and <=490017337;
    public static bool IsFragment(LocalItemTemplate template)=>IsFragmentId(template.TemplateId)
        &&template is {Kind:LocalItemKind.Stackable,AccountCommonInventory:true}&&LocalItemRules.ValidTemplate(template);
    internal static LocalWeiyangDropPlan Selection(LocalDungeonDropReward reward)
    {
        var source=reward.Weiyang??throw new InvalidDataException("Weiyang ground reward has no recipe");
        var selection=Read<LocalWeiyangDropPlan>(source.Selection);
        if(LocalWeiyangSampling.Hash(JsonSerializer.Serialize(selection with {Hash=""}))!=selection.Hash)
            throw new InvalidDataException("Weiyang ground selection signature differs");
        return selection;
    }
    public static LocalAssetGrant ToGrant(LocalDungeonDropReward reward)=>ToGrant(reward,Selection(reward));
    internal static LocalAssetGrant ToGrant(LocalDungeonDropReward reward,LocalWeiyangDropPlan selection)
    {
        if(reward.Weiyang is not {} source||reward.Template is not {} template
            ||!(LocalWeiyangAssetRules.ValidTemplate(template)||IsFragment(template))
            ||reward.Gold!=0||reward.QualitySeed!=(template.Kind==LocalItemKind.WeiyangOdd?1U:0U)||reward.Durability!=0||reward.Artifact is not null||reward.Mythology is not null
            ||reward.StackCount!=0||reward.PvfDungeonReward||reward.ExpiresAt is not null||reward.Reinforcement!=0
            ||reward.AmplificationType!=0||reward.AmplificationValue!=0)
            throw new InvalidDataException("Weiyang ground reward mixes an incomplete or ordinary acquisition shape");
        DomainShape(source.Domain);
        if(selection.Bonus!=source.Domain.DropBonus||!LocalWeiyangDropPlanner.SupportsPolicy(selection)||selection.Floor!=source.Domain.Floor||selection.Role!=source.Domain.Role
            ||selection.PartyMemberCount is <1 or >4||!LocalWeiyangSampling.IsHash(selection.CatalogHash)||!LocalWeiyangSampling.IsHash(selection.Source.Sha256)
            ||selection.Rolls.IsDefault||source.RollIndex<0||source.RollIndex>=selection.Rolls.Length
            ||selection.Rolls[source.RollIndex].TemplateId!=template.TemplateId)
            throw new InvalidDataException("Weiyang ground reward differs from its frozen selection");
        if(IsFragment(template))
        {
            if(selection.Bonus is not {FragmentPercent:>0}||selection.PartyMemberCount<2||source.Generation!=""
                ||template.TemplateId!=LocalWeiyangDropBonus.FragmentForFloor(source.Domain.Floor))
                throw new InvalidDataException("Compass fragment differs from its party bonus or floor");
            return new(template,1,new(0,0),ImmutableArray.Create(new byte[119]),[]);
        }
        LocalItemAttributes attributes;
        if(template.Kind==LocalItemKind.WeiyangOdd)
        {
            var plan=Read<LocalWeiyangOddPlan>(source.Generation);
            if(plan.TemplateId!=template.TemplateId||plan.Floor!=source.Domain.Floor||!LocalWeiyangOddPlanner.SupportsGenerationPolicy(plan.Policy)
                ||plan.Operation!=LocalWeiyangOddOperation.Generate||plan.Inputs.IsDefault||!plan.Inputs.IsEmpty
                ||plan.Costs.IsDefault||!plan.Costs.IsEmpty||plan.OnlyMaterial||plan.TradeState is not ("seal" or "trade")
                ||(template.Weiyang!.AttachType=="[trade]")!=(plan.TradeState=="trade"))
                throw new InvalidDataException("Weiyang odd ground recipe is not a complete generation");
            return LocalWeiyangAssetRules.OddGrant(template,plan.State,plan.TradeState);
        }
        else if(template.Kind==LocalItemKind.WeiyangCompass)
        {
            var plan=Read<LocalWeiyangCompassPlan>(source.Generation);
            if(plan.TemplateId!=template.TemplateId||plan.Policy!=LocalWeiyangSampling.Policy||plan.TemplateSource.Sha256!=template.ResourceHash)
                throw new InvalidDataException("Weiyang compass ground recipe differs from its template source");
            attributes=new(0,0){WeiyangCompass=plan.State};
        }
        else throw new InvalidDataException("Weiyang recipe has no dedicated item kind");
        var raw=ImmutableArray.Create(new byte[119]).SetItem(13,attributes.Binding);
        var row=new LocalItemAsset(Guid.Empty,template,1,LocalWeiyangAssetRules.Inventory(template),LocalWeiyangAssetRules.FirstBagSlot(template),attributes,raw,[]);
        if(!LocalWeiyangAssetRules.SupportedNew(row))throw new InvalidDataException("Weiyang ground recipe produces unsupported native state");
        return new(template,1,attributes,raw,[]);
    }
    public static bool GrantDestination(LocalItemTemplate template,byte location,ushort slot)
        =>IsFragment(template)?location==LocalItemRules.CommonInventoryLocation&&slot<LocalItemRules.CommonInventorySlotCount
            :LocalWeiyangAssetRules.IsWeiyang(template)&&LocalWeiyangAssetRules.ValidTemplate(template)
            &&location==LocalWeiyangAssetRules.Inventory(template)
            &&(template.Kind==LocalItemKind.WeiyangCompass?slot<LocalWeiyangAssetRules.CompassCapacity
                :slot>=LocalWeiyangAssetRules.FirstBagSlot(template)&&slot<=LocalWeiyangAssetRules.LastBagSlot(template));
    internal static LocalAccountSnapshot DeathReadbackAccount(LocalAccountSnapshot account,LocalAssetsSnapshot assets)
    {
        if(assets.Current(account))return account;
        // The shared prepared writer validates the just-materialized death
        // receipt against the old account before publishing ProposedAccount.
        // Align only that one prospective revision locally; never publish this
        // validation view or infer any wallet/profile changes from the assets.
        if(account.Selected is not {} selected||assets.Owner!=account.OwnerGuid||assets.Epoch!=account.Epoch
            ||assets.CharacterId!=selected.Id||assets.Revision!=checked(selected.Revision+1)
            ||assets.AccountRevision!=account.AssetRevision&&assets.AccountRevision!=checked(account.AssetRevision+1))
            throw new InvalidDataException("Weiyang death readback is outside the exact current or prepared-next owner revision");
        return account with {Selected=selected with {Revision=assets.Revision},AssetRevision=assets.AccountRevision};
    }
    public static void RequireDeathRewards(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonRoom room,ushort actor,ImmutableArray<LocalDungeonGroundDrop> drops,LocalWeiyangStaticChestProof? staticChest=null)
    {
        if(run.WeiyangEntry is null)
        {
            if(staticChest is not null||drops.Any(d=>d.Reward.Weiyang is not null))throw new InvalidDataException("Ordinary dungeon death carries Weiyang recipes");
            return;
        }
        LocalWeiyangEntryRules.RequireCommitted(DeathReadbackAccount(account,assets),assets,run);
        int index=actor-LocalDungeonNavigation.ActorBase(run with {Room=room});
        if(index<0||index>=room.Monsters.Length)throw new InvalidDataException("Weiyang death actor is absent");
        var domain=GetDomain(run,room,actor,room.Monsters[index]);
        if(domain.Role=="static")
        {
            if(drops.Any(d=>d.Reward.Weiyang is not null))throw new InvalidDataException("Frozen static scenery cannot claim a dynamic Weiyang drop role");
            LocalWeiyangStaticChestRules.ValidateCommitted(run,room,actor,room.Monsters[index],staticChest,drops);
            return;
        }
        if(staticChest is not null)throw new InvalidDataException("Weiyang dynamic or Boss source cannot inherit static fixture rewards");
        if(drops.IsEmpty)return;
        var selection=Selection(drops[0].Reward);
        string selected=drops[0].Reward.Weiyang!.Selection;
        if(selection.PartyMemberCount!=run.PartyMemberCount||selection.Rolls.Length!=drops.Length)
            throw new InvalidDataException("Weiyang death differs from its frozen recipients or complete selection");
        for(int i=0;i<drops.Length;i++)
        {
            var reward=drops[i].Reward;
            if(reward.Weiyang is not {} source||source.Domain!=domain||source.RollIndex!=i||source.Selection!=selected)
                throw new InvalidDataException("Weiyang death recipe differs from its actor role or complete ordered selection");
            ToGrant(reward,selection);
        }
    }
}

public sealed class LocalWeiyangGroundRules(ILocalWeiyangDungeonCatalog dungeons,ILocalWeiyangRuntimeCatalog runtime,
    ILocalWeiyangOddCatalog odd,ILocalWeiyangAssetCatalog templates)
{
    private readonly LocalWeiyangOddPlanner _odd=new(odd);
    // Entries and prepared catalogs are immutable. A cold load or a changed ticket/plan
    // has a new entry identity; this table retains nothing once the run is released.
    private readonly ConditionalWeakTable<LocalWeiyangRunEntry,LocalWeiyangRunPlan> _validatedEntries=new();
    private readonly ImmutableHashSet<(byte Floor,uint Item)> _qualified=PrepareCandidates(dungeons,odd,templates);
    private static ImmutableHashSet<(byte,uint)> PrepareCandidates(ILocalWeiyangDungeonCatalog dungeons,
        ILocalWeiyangOddCatalog odd,ILocalWeiyangAssetCatalog templates)
    {
        var result=ImmutableHashSet.CreateBuilder<(byte,uint)>();
        foreach(var floor in dungeons.Floors)
        {
            var source=dungeons.GetDropResources(floor.Number)??throw new InvalidDataException("Weiyang startup floor drop source is absent");
            // 启动时复核补票池与实际模板，避免结算时才发现缺票或把可交易票作为保底。
            if(dungeons.IsClient110&&floor.Number is >=12 and <=16)
            {
                var choices=LocalWeiyangDropPlanner.ClimbChoices(dungeons,floor.Number,source.Roles.Single(r=>r.Tag=="boss"));
                if(choices.Any(e=>templates.Get(e.ItemId)?.Weiyang?.AttachType!="[account]"))
                    throw new InvalidDataException("Weiyang guaranteed compass must be account-bound");
            }
            foreach(var entry in source.Roles.SelectMany(role=>role.Groups).SelectMany(group=>group.Entries).Where(e=>e.Weight>0))
            {
                if(!result.Add((floor.Number,entry.ItemId)))continue;
                var template=templates.Get(entry.ItemId);
                if(template is null||!LocalWeiyangAssetRules.ValidTemplate(template))
                    throw new InvalidDataException("Positive Weiyang drop candidate lacks a prepared typed acquisition owner");
                if(template.Kind==LocalItemKind.WeiyangOdd)
                {
                    var fact=odd.GetTemplate(entry.ItemId);
                    if(fact is null||fact.Source.Hash!=template.ResourceHash||fact.SubType!=template.Weiyang!.NativeSubType)
                        throw new InvalidDataException("Positive Weiyang odd candidate lacks its complete generation source");
                }
                else if(template.Kind==LocalItemKind.WeiyangCompass)
                {
                    var fact=dungeons.GetCompassTemplate(entry.ItemId);
                    if(fact is null||fact.Source.Sha256!=template.ResourceHash||fact.DungeonId!=template.Weiyang!.DungeonId||fact.Floor!=template.Weiyang.Floor)
                        throw new InvalidDataException("Positive Weiyang compass candidate lacks its complete generation source");
                }
                else throw new InvalidDataException("Positive Weiyang drop candidate has no supported typed acquisition owner");
            }
        }
        return result.ToImmutable();
    }
    // Startup exercises the same codecs and deterministic planners used by a first
    // party kill. Samples and recipes stay local; live rolls use their own draw.
    public void PreparePartyCombat()
    {
        var json=JsonSerializerOptions.Default;
        json.GetTypeInfo(typeof(LocalDungeonDeathReceiptInput));
        json.GetTypeInfo(typeof(LocalDungeonDeathReceiptResult));
        json.GetTypeInfo(typeof(LocalDungeonPickupReceiptResult));

        var floor=dungeons.Floors.Min(f=>f.Number);
        static int First(int bound)=>0;
        var selection=LocalWeiyangDropPlanner.Plan(dungeons,floor,"common",2,First,new(25,0,0));
        LocalWeiyangDropPlanner.Validate(LocalWeiyangGroundRewards.PrepareRecipe(selection),dungeons);

        // A common roll can miss. Prepare both typed codecs directly from positive
        // catalog rows so startup never depends on a lucky draw or a player's ticket.
        var examples=_qualified.OrderBy(p=>p.Floor).ThenBy(p=>p.Item)
            .Select(p=>(p.Floor,Template:templates.Get(p.Item)!)).DistinctBy(p=>p.Template.Kind);
        foreach(var example in examples)
        {
            uint item=example.Template.TemplateId;
            if(example.Template.Kind==LocalItemKind.WeiyangOdd)
                _odd.Revalidate(LocalWeiyangGroundRewards.PrepareRecipe(_odd.Generate(item,example.Floor,First)));
            else if(example.Template.Kind==LocalItemKind.WeiyangCompass)
                LocalWeiyangCompassPlanner.Validate(LocalWeiyangGroundRewards.PrepareRecipe(LocalWeiyangCompassPlanner.Generate(dungeons,item,First)),dungeons);
        }
    }
    public string Hash=>LocalWeiyangSampling.Hash("weiyang-ground/v1\n"+dungeons.Hash+"\n"+odd.GetOptionResources().Source.Hash);
    public ImmutableArray<LocalDungeonDropReward> Generate(LocalWeiyangGroundDomain domain,byte party,Func<int,int> random)
    {
        LocalWeiyangGroundRewards.DomainShape(domain);
        var selection=LocalWeiyangDropPlanner.Plan(dungeons,domain.Floor,domain.Role,party,random,domain.DropBonus);
        if(selection.Rolls.IsEmpty)return [];
        LocalWeiyangDropPlanner.Validate(selection,dungeons);
        bool pack=domain.DropBonus is not null;
        string input=LocalWeiyangGroundRewards.Write(selection,pack);
        var rewards=ImmutableArray.CreateBuilder<LocalDungeonDropReward>();
        for(int i=0;i<selection.Rolls.Length;i++)
        {
            var template=templates.Get(selection.Rolls[i].TemplateId)??throw new InvalidDataException("Weiyang selected ground template is unavailable");
            if(!_qualified.Contains((domain.Floor,template.TemplateId))&&!LocalWeiyangGroundRewards.IsFragment(template))
                throw new InvalidDataException("Weiyang selected ground template was not qualified at startup");
            string generated=template.Kind switch
            {
                LocalItemKind.Stackable when LocalWeiyangGroundRewards.IsFragment(template)=>"",
                LocalItemKind.WeiyangOdd=>LocalWeiyangGroundRewards.Write(_odd.Generate(template.TemplateId,domain.Floor,random),pack),
                LocalItemKind.WeiyangCompass=>LocalWeiyangGroundRewards.Write(LocalWeiyangCompassPlanner.Generate(dungeons,template.TemplateId,random),pack),
                _=>throw new InvalidDataException("Weiyang ground selection has no typed creation permission")
            };
            var reward=new LocalDungeonDropReward(0,template,template.Kind==LocalItemKind.WeiyangOdd?1U:0U){Weiyang=new(domain,input,i,generated)};
            ValidateItem(reward,selection);rewards.Add(reward);
        }
        return rewards.ToImmutable();
    }
    public void ValidateRecipe(LocalDungeonDropReward reward)
    {
        var selection=LocalWeiyangGroundRewards.Selection(reward);
        LocalWeiyangDropPlanner.Validate(selection,dungeons);
        ValidateItem(reward,selection);
    }
    private void ValidateItem(LocalDungeonDropReward reward,LocalWeiyangDropPlan selection)
    {
        LocalWeiyangGroundRewards.ToGrant(reward,selection);var source=reward.Weiyang!;
        if(templates.Get(reward.Template!.TemplateId)!=reward.Template)throw new InvalidDataException("Weiyang ground template changed");
        if(reward.Template.Kind==LocalItemKind.WeiyangOdd)_odd.Revalidate(LocalWeiyangGroundRewards.Read<LocalWeiyangOddPlan>(source.Generation));
        else if(reward.Template.Kind==LocalItemKind.WeiyangCompass)
            LocalWeiyangCompassPlanner.Validate(LocalWeiyangGroundRewards.Read<LocalWeiyangCompassPlan>(source.Generation),dungeons);
    }
    public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,Func<int,int> random)
    {
        ValidateRun(run);
        var domain=LocalWeiyangGroundRewards.GetDomain(run,run.Room??run.Definition!.Start,actor,monster);
        return domain.Role=="static"?[]:Generate(domain,run.PartyMemberCount,random);
    }
    public void ValidateRun(LocalDungeonState run)
    {
        var entry=run.WeiyangEntry??throw new InvalidDataException("Weiyang source requires frozen admission");
        _validatedEntries.GetValue(entry,ValidateEntry);
    }
    private LocalWeiyangRunPlan ValidateEntry(LocalWeiyangRunEntry entry)
    {
        LocalWeiyangRunPlanner.Validate(entry.RunPlan,dungeons,runtime.GetStaticProjection,runtime.IsKnownMonster,entry.Compass.Attributes.WeiyangCompass);
        return entry.RunPlan;
    }
    public void ValidatePickup(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,
        LocalAssetsSnapshot next,LocalWeiyangPickupProof proof)
    {
        var run=proof.Run;var command=proof.Command;
        if(!run.Current(account)||run.Phase!=LocalDungeonPhase.Ready||run.Death is not null||!LocalDungeonDropRules.BodyMatches(command)
            ||account.Selected is null||!LocalWeiyangGroundRewards.SameJson(account.Selected,character))
            throw new InvalidDataException("Weiyang pickup owner character or native command differs");
        LocalWeiyangEntryRules.RequireCommitted(account,before,run);
        ValidateRun(run);
        var room=run.Room??run.Definition!.Start;
        if(!run.InitializedRooms.Contains((room.X,room.Y)))throw new InvalidDataException("Weiyang pickup room is not loaded");
        ushort actor=checked((ushort)(command.ObjectKey>>16));
        var source=LocalDungeonDropRules.ReadCommittedGroundOrigin(account,before,run,room,actor);
        var drop=source.Drops.SingleOrDefault(d=>d.ObjectKey==command.ObjectKey)??throw new InvalidDataException("Weiyang pickup has no committed ground reward");
        if(drop.Reward.Weiyang is null||!run.GroundDrops.TryGetValue(command.ObjectKey,out var published)||published!=drop
            ||LocalDungeonDropRules.DeathQualificationInvalid(run,room,drop,source.Receipt,before.Revision))
            throw new InvalidDataException("Weiyang pickup source differs from its committed qualification");
        var selection=LocalWeiyangGroundRewards.Selection(drop.Reward);
        LocalWeiyangDropPlanner.Validate(selection,dungeons);
        foreach(var item in source.Drops)
        {
            if(item.Reward.Weiyang?.Selection!=drop.Reward.Weiyang.Selection)
                throw new InvalidDataException("Weiyang pickup ground objects belong to different selections");
            ValidateItem(item.Reward,selection);
        }
        string key=LocalDungeonDropRules.PickupKey(run,room,command.ObjectKey);
        if(before.Receipts.ContainsKey(key))throw new InvalidDataException("Weiyang pickup was already committed");
        var pending=LocalAssetMutations.PlanChange(account,before,[],[LocalWeiyangGroundRewards.ToGrant(drop.Reward)],new(),preferQuickSlots:false);
        ushort slot=LocalAssetMutations.Granted(before,pending).Single().Slot;
        string input=LocalDungeonDropRules.PickupInput(account,run,room,drop,source.DropRuleHash,source.Receipt,command);
        string result=JsonSerializer.Serialize(new LocalDungeonPickupReceiptResult(drop,slot));
        var expected=LocalAssetMutations.PlanChange(account,pending,[],[],new(),new(key,input,result));
        if(!LocalItemRules.SameAssets(expected,next))throw new InvalidDataException("Weiyang pickup differs from its exact generated asset and receipt plan");
    }
}
