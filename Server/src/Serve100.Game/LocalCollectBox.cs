using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalCollectBoxDefinition(byte Index, ImmutableArray<int> Slots, bool Enabled,
    long? BaseExpiry, long? MaximumExpiry, ImmutableDictionary<uint,uint> Extensions)
{
    public ImmutableArray<int> OptionTags {get;init;}=[];
}
public interface ILocalCollectBoxes
{
    IReadOnlyList<LocalCollectBoxDefinition> Boxes {get;}
}
public sealed record LocalCollectBoxBead(byte Box, byte Position, LocalItemAsset Item);
public sealed record LocalCollectBoxState(byte Selected, ImmutableArray<LocalCollectBoxBead> Beads)
{
    public static LocalCollectBoxState Empty {get;} = new(0,[]);
}
public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalCollectBoxState? CollectBox {get;init;}

    private LocalGameplayProfile MapCollectionItems(Func<LocalItemAsset,LocalItemAsset> map)
    {
        if(CollectBox is not {} state||state.Beads.IsEmpty)return this;
        return this with {CollectBox=state with {Beads=state.Beads.Select(b=>b with {Item=map(b.Item)}).ToImmutableArray()}};
    }
}
public enum LocalCollectBoxAction { Select, Add, Remove, Extend }
public sealed record LocalCollectBoxCommand(LocalCollectBoxAction Action,byte Box,ushort Slot,uint Item):SessionCommand;
public sealed record LocalCollectBoxPlan(LocalCollectBoxCommand Command,LocalCollectBoxDefinition Definition,
    LocalCharacter Character,LocalAssetsSnapshot Assets,DateTimeOffset At,LocalChannelTownScene? Scene);

public static class LocalCollectBoxRules
{
    public static void ValidateState(LocalCollectBoxState? state)
    {
        if(state is null)return;
        if(state.Beads.IsDefault||state.Beads.Length>byte.MaxValue*byte.MaxValue
            ||state.Beads.Any(b=>b.Box==0||b.Item.Count!=1||b.Item.Template.Kind!=LocalItemKind.Stackable||b.Item.Location!=0)
            ||state.Beads.DistinctBy(b=>(b.Box,b.Position)).Count()!=state.Beads.Length
            ||state.Beads.DistinctBy(b=>(b.Box,b.Item.Template.TemplateId)).Count()!=state.Beads.Length)
            throw new InvalidDataException("Invalid saved collection slots");
    }

    public static IReadOnlyList<LocalCollectBoxBead> Visible(LocalAccountSnapshot account,LocalCollectBoxDefinition box,DateTimeOffset now)
    {
        IEnumerable<LocalCharacter> owners=box.Enabled?account.Characters:[account.Selected!];
        return owners.SelectMany(c=>(c.Gameplay.CollectBox??LocalCollectBoxState.Empty).Beads)
            .Where(b=>b.Box==box.Index&&b.Position<box.Slots.Length&&box.Slots[b.Position]==b.Item.Template.TemplateId
                &&(!box.Enabled||Active(b.Item,now))).DistinctBy(b=>b.Position).OrderBy(b=>b.Position).ToArray();
    }

    public static int Fame(LocalAccountSnapshot account,ILocalCollectBoxes? boxes,DateTimeOffset now)
    {
        byte selected=account.Selected?.Gameplay.CollectBox?.Selected??0;
        if(selected==0||boxes?.Boxes.SingleOrDefault(b=>b.Enabled&&b.Index==selected) is not {} box)return 0;
        return Visible(account,box,now).Sum(bead=>box.OptionTags[bead.Position] switch {8=>15,9=>20,10=>8,11=>10,12=>15,13=>20,_=>0});
    }

    internal static bool Active(LocalItemAsset item,DateTimeOffset now)
        =>!LocalFixedExpirationPolicy.IsExpired(item,now.ToUnixTimeSeconds());

    public static LocalCollectBoxPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalCollectBoxCommand command,LocalCollectBoxDefinition box,DateTimeOffset now,LocalChannelTownScene? scene)
    {
        var character=account.Selected??throw new InvalidDataException("Collection needs a character");
        if(!assets.Current(account)||!character.Gameplay.Initialized||!LocalChannelTownScene.ReadyTown(account,scene)
            ||command.Box!=box.Index)throw new InvalidDataException("Collection needs the current town character and box");
        var original=character.Gameplay.CollectBox??LocalCollectBoxState.Empty;
        var state=original;
        var next=assets;
        if(command.Action==LocalCollectBoxAction.Extend)
            throw new InvalidDataException("This collection cannot be extended");
        if(!box.Enabled&&command.Action!=LocalCollectBoxAction.Remove)
            throw new InvalidDataException("This historical collection is closed");
        if(command.Action==LocalCollectBoxAction.Select)
            state=original with {Selected=box.Index};
        else
        {
            if(box.Enabled&&original.Selected!=box.Index)throw new InvalidDataException("Select this collection box first");
            int position=command.Item<=int.MaxValue?box.Slots.IndexOf((int)command.Item):-1;
            if(command.Item==0||position<0)
                throw new InvalidDataException("Item is not configured for this box");
            var rows=assets.Items.ToList();
            if(command.Action==LocalCollectBoxAction.Remove)
            {
                var bead=original.Beads.SingleOrDefault(b=>b.Box==box.Index&&b.Position==position);
                if(bead is null||bead.Item.Template.TemplateId!=command.Item)
                    throw new InvalidDataException("Character has no available bead in this slot");
                var source=bead.Item;
                var target=rows.Where(r=>LocalItemQuickSlots.OpenInventory(r,assets)&&!r.Attributes.Locked
                    &&LocalItemRules.Stack(r,source)&&r.Count<LocalItemRules.StackCapacity(r.Template)).OrderBy(r=>r.Slot).FirstOrDefault();
                if(target is not null) rows[rows.IndexOf(target)]=target with {Count=checked(target.Count+1)};
                else
                {
                    var occupied=LocalItemRules.All(assets).Where(r=>r.Location==0).Select(r=>(int)r.Slot).ToHashSet();
                    int slot=LocalItemQuickSlots.AcquisitionSlots(source.Template,assets).FirstOrDefault(s=>!occupied.Contains(s),-1);
                    if(slot<0)throw new InvalidDataException("No space for the collected bead");
                    rows.Add(source with {Location=0,Slot=checked((ushort)slot)});
                }
                state=original with {Beads=original.Beads.Remove(bead)};
            }
            else
            {
                var source=rows.SingleOrDefault(r=>r.Location==0&&r.Slot==command.Slot);
                if(source is null||source.Template.TemplateId!=command.Item||source.Template.Kind!=LocalItemKind.Stackable
                    ||!LocalItemQuickSlots.OpenInventory(source,assets)||source.Count==0||source.Attributes.Locked||!Active(source,now))
                    throw new InvalidDataException("Collection source is unavailable");
                if(command.Action!=LocalCollectBoxAction.Add)throw new InvalidDataException("Unknown collection operation");
                if(Visible(account,box,now).Any(b=>b.Position==position))
                    throw new InvalidDataException("Collection slot is occupied");
                var existing=original.Beads.SingleOrDefault(b=>b.Box==box.Index&&b.Position==position);
                if(existing is not null)
                {
                    if(existing.Item.Template.TemplateId!=command.Item||Active(existing.Item,now))
                        throw new InvalidDataException("Collection slot is occupied");
                    state=state with {Beads=state.Beads.Remove(existing)};
                }
                var bead=new LocalCollectBoxBead(box.Index,checked((byte)position),
                    source with {Count=1,InstanceId=source.Count==1?source.InstanceId:Guid.Empty});
                state=state with {Beads=state.Beads.Add(bead)};
                if(source.Count==1)rows.Remove(source);
                else rows[rows.IndexOf(source)]=source with {Count=source.Count-1};
            }
            next=assets with {Items=rows.ToImmutableArray(),LastMove=null};
            LocalAssetCarryingRules.ValidateTransition(account,assets,next);
        }
        return new(command,box,character with {Gameplay=character.Gameplay with {CollectBox=state}},next,now,scene);
    }

    public static bool Same(LocalCollectBoxState? left,LocalCollectBoxState? right)
        =>ReferenceEquals(left,right)||left is not null&&right is not null&&left.Selected==right.Selected
            &&left.Beads.Length==right.Beads.Length&&left.Beads.Zip(right.Beads).All(p=>p.First.Box==p.Second.Box
                &&p.First.Position==p.Second.Position&&LocalItemRules.Same(p.First.Item,p.Second.Item));

    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCollectBoxPlan plan,
        ILocalCollectBoxes catalog,DateTimeOffset? recheckAt=null)
    {
        var box=catalog.Boxes.Single(b=>b.Index==plan.Command.Box);
        var verified=Plan(account,before,plan.Command,box,recheckAt??plan.At,plan.Scene);
        if(plan.Definition!=box||!plan.Assets.Current(account)||!LocalItemRules.SameProfile(verified.Character.Gameplay,plan.Character.Gameplay)
            ||!LocalAssetsRules.SameAccountFacts(account,account with {Selected=plan.Character with {Gameplay=account.Selected!.Gameplay}})
            ||!LocalItemRules.SameAssets(verified.Assets,plan.Assets)||verified.Assets.LastMove!=plan.Assets.LastMove)
            throw new InvalidDataException("Collection plan differs from its source or slot");
    }

    internal static LocalCharacter Materialized(LocalCollectBoxPlan plan,LocalCharacter actual)
    {
        var state=plan.Character.Gameplay.CollectBox!;
        if(!state.Beads.Any(b=>b.Item.InstanceId==Guid.Empty))return plan.Character;
        var saved=actual.Gameplay.CollectBox??throw new InvalidDataException("Prepared collection state is absent");
        var beads=state.Beads.Select(b=>
        {
            if(b.Item.InstanceId!=Guid.Empty)return b;
            var stored=saved.Beads.Single(x=>x.Box==b.Box&&x.Position==b.Position);
            if(stored.Item.InstanceId==Guid.Empty||!LocalItemRules.Same(b.Item with {InstanceId=stored.Item.InstanceId},stored.Item))
                throw new InvalidDataException("Prepared collection changed the split bead");
            return stored;
        }).ToImmutableArray();
        return plan.Character with {Gameplay=plan.Character.Gameplay with {CollectBox=state with {Beads=beads}}};
    }
}
