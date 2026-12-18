using System.Collections.Immutable;

namespace Serve100.Game;

// Matched Native100 main-container slots, independent of ordinary account cargo.
public static class LocalSharedMaterialRules
{
    public static readonly ImmutableArray<uint> Templates=[3033,3034,3035,3036,3037,3262,10100115,10100116,10099773,10099774,10099775,10158124];
    public static bool TrySlot(uint template,out ushort slot)
    {
        int index=Templates.IndexOf(template);slot=index<0?(ushort)0:checked((ushort)(363+index));return index>=0;
    }
    public static bool IsShared(LocalItemAsset row)=>row.Location==0&&TrySlot(row.Template.TemplateId,out ushort slot)&&row.Slot==slot;
    // Permanent receipts retain historical ordinary bag destinations after an
    // import; new shared grants use the matched fixed slot. Both are real grants.
    public static bool GrantSlot(LocalItemTemplate template,ushort slot)=>LocalItemQuickSlots.InventorySlot(template,slot)
        ||template.Kind==LocalItemKind.Stackable&&TrySlot(template.TemplateId,out ushort fixedSlot)&&slot==fixedSlot;
    public static bool Plain(LocalItemAsset row)=>row.Template.Kind==LocalItemKind.Stackable&&LocalItemRules.OrdinaryNew(row)
        &&row.Attributes.QualitySeed==0&&row.Attributes.Durability==0;
    public static bool Stack(LocalItemAsset a,LocalItemAsset b)=>SameTemplate(a.Template,b.Template)&&a.Attributes==b.Attributes
        &&a.Raw119.Length==119&&b.Raw119.Length==119&&LocalItemRules.Bytes(a.Detail,b.Detail)
        &&a.Raw119.AsSpan()[10..].SequenceEqual(b.Raw119.AsSpan()[10..]);
    private static bool SameTemplate(LocalItemTemplate a,LocalItemTemplate b)
    {
        if(a==b)return true;
        // Old nonweapon saves predate verified-empty weapon permission metadata.
        // Compare a copy only; preserve the existing target's frozen template.
        if(a.Kind!=LocalItemKind.Stackable||b.Kind!=LocalItemKind.Stackable)return false;
        return a.WeaponQualification.Equals(LocalWeaponQualification.Unknown)&&b.WeaponQualification.Equals(LocalWeaponQualification.None)
                &&(a with {WeaponQualification=b.WeaponQualification})==b
            ||b.WeaponQualification.Equals(LocalWeaponQualification.Unknown)&&a.WeaponQualification.Equals(LocalWeaponQualification.None)
                &&(b with {WeaponQualification=a.WeaponQualification})==a;
    }

    public static void ValidateImports(LocalCharacter beforeCharacter,LocalCharacter afterCharacter,LocalAssetsSnapshot before,LocalAssetsSnapshot after)
    {
        var previous=beforeCharacter.Gameplay.SharedMaterialImports;var next=afterCharacter.Gameplay.SharedMaterialImports;
        if(previous is null||next is null)throw new InvalidDataException("Shared material import history is missing");
        foreach(var pair in previous)
            if(!next.TryGetValue(pair.Key,out var saved)||saved.Target!=pair.Value.Target||!LocalItemRules.Same(saved.Source,pair.Value.Source))
                throw new InvalidDataException("Shared material import history cannot be overwritten");
        var changes=next.Where(pair=>!previous.ContainsKey(pair.Key)).ToArray();
        if(changes.Length==0)return;
        var old=LocalItemRules.All(before);var rows=LocalItemRules.All(after);var added=new Dictionary<Guid,ulong>();
        foreach(var pair in changes)
        {
            var fact=pair.Value;var source=old.SingleOrDefault(r=>r.InstanceId==pair.Key);var target=rows.SingleOrDefault(r=>r.InstanceId==fact.Target);
            if(source is null||source.InstanceId!=fact.Source.InstanceId||!LocalItemRules.Same(source,fact.Source)
                ||IsShared(source)||source.Location is not (0 or 2 or 12)||!Plain(source)||target is null||!IsShared(target)||!Stack(target,source))
                throw new InvalidDataException("Shared material import has no exact eligible source and fixed-slot target");
            added[fact.Target]=checked(added.GetValueOrDefault(fact.Target)+source.Count);
        }
        foreach(var pair in added)
        {
            var target=rows.Single(r=>r.InstanceId==pair.Key);var original=old.SingleOrDefault(r=>r.InstanceId==pair.Key&&IsShared(r));
            if((ulong)target.Count!=(original?.Count??0)+pair.Value)throw new InvalidDataException("Shared material import quantities differ from complete source history");
            var retained=old.SingleOrDefault(r=>r.InstanceId==pair.Key);
            if(retained is null||!LocalItemRules.Same(target with {Location=retained.Location,Slot=retained.Slot,Count=retained.Count},retained))
                throw new InvalidDataException("Shared material import must retain the target identity and complete core");
        }
        var sources=changes.Select(pair=>pair.Key).ToHashSet();var targets=added.Keys.ToHashSet();
        var untouched=old.Where(row=>!sources.Contains(row.InstanceId)&&!targets.Contains(row.InstanceId)).ToArray();
        var remaining=rows.Where(row=>!targets.Contains(row.InstanceId)).ToArray();
        if(before.Gold!=after.Gold||before.Coin!=after.Coin||before.Cera!=after.Cera||untouched.Length!=remaining.Length
            ||untouched.Any(row=>!remaining.Any(other=>LocalItemRules.Same(row,other))))
            throw new InvalidDataException("Shared material import must conserve complete assets and wallets");
    }

    // Explicit import during selection, never an implicit write from ReadAssets.
    // Preserve a source UID when the fixed slot is empty; record a full retired
    // source when merging into an existing UID, just as mailbox transfers do.
    public static (LocalCharacter Character,LocalAssetsSnapshot Assets) Import(LocalAccountSnapshot account,LocalAssetsSnapshot before)
    {
        LocalAssetsRules.Validate(before,account);
        var rows=LocalItemRules.All(before).ToList();var history=account.Selected!.Gameplay.SharedMaterialImports;
        foreach(var source in rows.Where(r=>!IsShared(r)&&r.Location is 0 or 2 or 12
            &&TrySlot(r.Template.TemplateId,out _)&&Plain(r)).ToArray())
        {
            if(history.ContainsKey(source.InstanceId))throw new InvalidDataException("Imported shared material source is still owned by a character");
            TrySlot(source.Template.TemplateId,out ushort slot);
            var target=rows.SingleOrDefault(r=>r.Location==0&&r.Slot==slot);
            if(target is not null&&(!Stack(target,source)||(ulong)target.Count+source.Count>target.Template.StackLimit))continue;
            rows.Remove(source);
            if(target is null){target=source with {Location=0,Slot=slot};rows.Add(target);}
            else{rows[rows.IndexOf(target)]=target with {Count=checked(target.Count+source.Count)};}
            history=history.Add(source.InstanceId,new(source,target.InstanceId));
        }
        if(ReferenceEquals(history,account.Selected.Gameplay.SharedMaterialImports))return(account.Selected,before);
        return(account.Selected with {Gameplay=account.Selected.Gameplay with {SharedMaterialImports=history}},LocalItemRules.WithItems(before,rows));
    }
}
public sealed record LocalSharedMaterialImport(LocalItemAsset Source,Guid Target);
public sealed partial record LocalGameplayProfile
{
    public ImmutableDictionary<Guid,LocalSharedMaterialImport> SharedMaterialImports {get;init;}=ImmutableDictionary<Guid,LocalSharedMaterialImport>.Empty;
}
public sealed record LocalSharedMaterialImportCommand : SessionCommand;
