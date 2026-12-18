using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalPetGrowthDefinition(LocalPetCareDefinition Pet,ImmutableArray<uint> Thresholds,string TableHash);
public interface ILocalPetGrowthCatalog
{
    bool IsClient110 => false;
    LocalPetGrowthDefinition? Get(uint template);
}
public sealed record LocalPetGrowthNotification(byte Level,byte Mode,uint Experience);
public sealed record LocalPetGrowthPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,LocalDungeonState Run,
    ushort Actor,long Now,ILocalPetGrowthCatalog Catalog,LocalPetGrowthNotification Notification,
    ImmutableDictionary<Guid,LocalPetSatietyClock>? RuntimeClocks=null);

public static class LocalPetGrowthRules
{
    // Explicit 90CN reference policy; this is NOT an observed 100-server fatigue formula.
    public const string Policy="90CN-room-clear-1-v1";
    public static string Key(LocalDungeonState run,LocalDungeonRoom room)=>$"pet-room-growth:{run.RunId:N}:{run.Definition!.MazeIndex}:{room.X}:{room.Y}";
    public static void ValidateDefinition(LocalPetGrowthDefinition definition,bool isClient110=false)
    {
        var p=definition.Pet;var t=definition.Thresholds;
        bool commonValid=!t.IsDefault&&t.Length==55&&t[0]!=0&&!t.Any(x=>x>int.MaxValue)&&t.Zip(t.Skip(1)).All(x=>x.First<x.Second)
            &&new[]{p.EquipmentHash,p.SpeciesHash,p.CommonHash,definition.TableHash}.All(h=>h.Length==64&&h.All(Uri.IsHexDigit));
        if(isClient110)
        {
            if(p.TemplateId==0||p.SpeciesId==0||p.StartLevel<1||p.MaximumLevel<p.StartLevel||p.MaximumLevel>t.Length||!commonValid)
                throw new InvalidDataException("110CN pet growth resource is invalid");
            return;
        }
        if(p.TemplateId!=100330838||p.SpeciesId!=258||p.StartLevel!=1||p.MaximumLevel!=20||p.PermissionLevel!=1||p.OverskillLevel!=20
            ||!commonValid)
            throw new InvalidDataException("Pet growth resource is outside the verified golden Bobi contract");
    }
    public static byte Level(LocalPetGrowthDefinition definition,uint experience,bool isClient110=false)
    {
        ValidateDefinition(definition,isClient110);byte level=1;
        while(level<definition.Pet.MaximumLevel&&experience>=definition.Thresholds[level-1])level++;
        return level;
    }
    private static LocalSpecialAsset? Target(LocalAccountSnapshot account,ILocalPetGrowthCatalog catalog,long now,
        ImmutableDictionary<Guid,LocalPetSatietyClock>? runtimeClocks=null)
    {
        if(now<=0||account.Selected is not {} character)return null;
        if(runtimeClocks is not null&&!catalog.IsClient110)throw new InvalidDataException("Runtime pet clocks are only supported on 110CN bridge");
        var target=character.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==3&&x.Slot==26);
        if(target?.Pet is not {} pet||catalog.Get(target.Template.TemplateId) is not {} definition)return null;
        bool isClient110=catalog.IsClient110;
        ValidateDefinition(definition,isClient110);
        if(target.Template.ResourceHash!=definition.Pet.EquipmentHash||target.Template.Kind!=LocalSpecialItemKind.Pet
            ||pet.NativeSerial==0||pet.ModeFlag!=0||pet.Evolution!=0||pet.EvolutionProgress!=0||pet.Level<1
            ||pet.Level>=definition.Pet.MaximumLevel||(!isClient110&&pet.Level!=Level(definition,pet.Exp,false))
            ||LocalFixedExpirationPolicy.IsExpired(target,now/1000))return null;
        // A live, resource-matched clock is required; a paused or stale clock
        // must not turn an obsolete integer satiety value into growth eligibility.
        var activeClock=pet.SatietyClock;
        if(isClient110&&runtimeClocks is not null&&runtimeClocks.TryGetValue(target.InstanceId,out var runtimeClock))
        {
            LocalPetCareRules.ValidateClock(runtimeClock);
            activeClock=runtimeClock;
        }
        if(activeClock is not {} clock||clock.Owner!=account.OwnerGuid||clock.Epoch!=account.Epoch
            ||clock.Mode!=LocalPetClockMode.Spending||clock.ResourceHash!=definition.Pet.CommonHash
            ||clock.SpendSeconds!=definition.Pet.SpendSeconds||clock.RecoverSeconds!=definition.Pet.RecoverSeconds
            ||clock.Maximum!=definition.Pet.MaximumSatiety||LocalPetCareRules.Value(clock,now)<=0)return null;
        return target;
    }
    private static bool Scene(LocalAccountSnapshot account,LocalDungeonState run,bool isClient110=false)=>
        (account.Phase==LocalEntryPhase.TownReady||(isClient110&&(run.Client110SpecialLobbyEntry||run.CurrentSharedRoom(account))))
        &&account.Selected is {Gameplay.Initialized:true,Gameplay.Progression.Hp:>0}
        &&run.Current(account)&&run.RunId!=Guid.Empty&&run.Phase==LocalDungeonPhase.Ready&&run.Death is null&&!run.InCinematicLayer
        &&run.Definition is {Tournament:null}&& (isClient110||run.Definition.UsesOrdinaryRewards)&&run.Room is {} room
        &&run.InitializedRooms.Contains((room.X,room.Y))&&!run.ClearedRooms.Contains((room.X,room.Y));
    public static LocalPetGrowthPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter changed,
        LocalAssetsSnapshot next,LocalDungeonState run,ushort actor,long now,ILocalPetGrowthCatalog catalog,
        ImmutableDictionary<Guid,LocalPetSatietyClock>? runtimeClocks=null)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        bool isClient110=catalog.IsClient110;
        if(!Scene(account,run,isClient110)||run.Room is not {} room||before.Receipts.ContainsKey(Key(run,room))
            ||run.DeadActors.Contains(actor)||!LocalDungeonCombatRules.RoomCleared(run with {DeadActors=run.DeadActors.Add(actor)},room)
            ||Target(account,catalog,now,runtimeClocks) is not {} target)return null;
        if(isClient110&&run.Client110SpecialLobbyEntry)
        {
            try{RequireDeath(account,before,next,run,room,actor);}
            catch(InvalidDataException){return null;}
        }
        else
        {
            RequireDeath(account,before,next,run,room,actor);
        }
        var definition=catalog.Get(target.Template.TemplateId)!;var pet=target.Pet!;
        uint exp=checked(pet.Exp+1);byte level=Level(definition,exp,isClient110);
        var notification=new LocalPetGrowthNotification(level,0,exp);
        var item=target with {Pet=pet with {Level=level,Exp=exp}};
        changed=changed with {Gameplay=changed.Gameplay with {SpecialAssets=changed.Gameplay.SpecialAssets with
            {Items=changed.Gameplay.SpecialAssets.Items.Select(x=>x.InstanceId==target.InstanceId?item:x).ToImmutableArray()}}};
        var receipt=new LocalRewardReceipt(Key(run,room),JsonSerializer.Serialize(new {Policy,run.RunId,Actor=actor,
            account.OwnerGuid,account.Epoch,Character=account.Selected!.Id,Pet=target.InstanceId,pet.NativeSerial,
            definition.Pet.EquipmentHash,definition.Pet.SpeciesHash,definition.Pet.CommonHash,definition.TableHash,Now=now}),
            JsonSerializer.Serialize(notification));
        next=LocalReceiptChanges.Add(next,receipt);
        return new(changed,next,run,actor,now,catalog,notification,runtimeClocks);
    }
    private static void RequireDeath(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next,
        LocalDungeonState run,LocalDungeonRoom room,ushort actor)
    {
        string key=LocalDungeonCombatRules.DeathKey(run,room,actor);
        if(before.Receipts.ContainsKey(key)||!next.Receipts.TryGetValue(key,out var receipt)||receipt.Revision!=0)
            throw new InvalidDataException("Pet growth requires a new death in the same transaction");
        // Reuse the full native-body/spawn/provenance reader using the candidate
        // revision. Materialize every new Revision==0 receipt created in this
        // same transaction (such as the death receipt and its first-hunt index)
        // to match the exact committed view; no persisted row or owner state changes.
        long revision=checked(before.Revision+1);
        var newReceipts=LocalReceiptChanges.NewReceipts(before,next);
        var materializedReceipts=next.Receipts.ToBuilder();
        foreach(var entry in newReceipts)
            if(entry.Revision==0)
                materializedReceipts[entry.Key]=entry with {Revision=revision};
        var view=next with {Revision=revision,Receipts=materializedReceipts.ToImmutable()};
        var completed=run with {DeadActors=run.DeadActors.Add(actor)};
        var result=LocalDungeonCombatRules.ReadCommittedDeath(account,view,completed,room,actor);
        if(!result.RoomCleared)throw new InvalidDataException("Pet growth death did not clear the room");
        // Every other blocking death must already have a durable receipt in solo runs.
        // In multiplayer runs, teammates may own the death receipts of other blocking monsters.
        if(run.PartyMemberCount<=1)
        {
            ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
            for(int i=0;i<room.Monsters.Length;i++)
                if(room.Monsters[i].BlocksRoom&&first+i!=actor)
                    LocalDungeonCombatRules.ReadCommittedDeath(account,before,run,room,checked((ushort)(first+i)));
        }
    }
    public static LocalCharacter RestoreDetails(LocalCharacter changed,LocalCharacter original)=>changed with
        {Gameplay=changed.Gameplay with {SpecialAssets=original.Gameplay.SpecialAssets}};
    public static LocalCharacter ValidateAndRestore(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalPetGrowthPlan? petGrowth)
    {
        if(petGrowth is null)return character;
        ValidatePlan(account,before,petGrowth);
        var original=account.Selected!.Gameplay.SpecialAssets.Items;
        var planned=petGrowth.Character.Gameplay.SpecialAssets.Items;
        var restored=character.Gameplay.SpecialAssets.Items.Select(row=>
            row.InstanceId!=Guid.Empty
            &&planned.FirstOrDefault(p=>p.InstanceId==row.InstanceId) is {} grown
            &&LocalSpecialAssetsRules.Same(grown,row)
            &&original.FirstOrDefault(o=>o.InstanceId==row.InstanceId) is {} prior
            &&!LocalSpecialAssetsRules.Same(prior,row)?prior:row).ToImmutableArray();
        return character with {Gameplay=character.Gameplay with
            {SpecialAssets=character.Gameplay.SpecialAssets with {Items=restored}}};
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPetGrowthPlan plan)
    {
        if(plan.Run.Room is not {} room)throw new InvalidDataException("Pet growth room is missing");
        string petKey=Key(plan.Run,room);
        if(!plan.Assets.Receipts.TryGetValue(petKey,out var actualPetReceipt))
            throw new InvalidDataException("Pet growth plan changes unrelated pet fields or receipt facts");
        var baseCharacter=RestoreDetails(plan.Character,account.Selected!);
        var baseAssets=plan.Assets with {Receipts=plan.Assets.Receipts.Remove(petKey)};
        // Preserve the O(1) delta chain when plan.Assets was constructed via LocalReceiptChanges.Add.
        if(LocalReceiptChanges.TryGet(before,plan.Assets,out var deltaAdditions))
        {
            var withoutPet=deltaAdditions.Where(r=>r.Key!=petKey).ToImmutableArray();
            if(withoutPet.Length==deltaAdditions.Length-1)
                baseAssets=baseAssets with {ReceiptDelta=new(before.Receipts,baseAssets.Receipts,before.Revision,withoutPet,true)};
        }
        var expected=Plan(account,before,baseCharacter,baseAssets,plan.Run,plan.Actor,plan.Now,plan.Catalog,plan.RuntimeClocks)
            ??throw new InvalidDataException("Pet growth qualification changed");
        // expected.Assets.Receipts equals baseAssets.Receipts + petKey; checking petKey equality +
        // ReferenceEquals-sharing the remaining unchanged receipts avoids O(N) scan of all history receipts.
        bool sameReceipts=expected.Assets.Receipts.TryGetValue(petKey,out var expectedPetReceipt)
            &&LocalItemRules.SameReceipt(expectedPetReceipt,actualPetReceipt);
        if(expected.Notification!=plan.Notification||!sameReceipts
            ||!LocalItemRules.SameAssets(expected.Assets with {Receipts=plan.Assets.Receipts},plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Pet growth plan changes unrelated pet fields or receipt facts");
    }
}
