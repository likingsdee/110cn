using System.Buffers.Binary;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    internal sealed record AssetCandidate(long SourceUid,string Account,ushort CharacterId,int SourceKind,
        byte SourceLocation,ushort SourceSlot,LocalItemAsset? Ordinary,LocalSpecialAsset? Special,string[] Adjustments,bool Mail=false);
    internal sealed record AssetCandidates(string Version,string SourceSha256,string ExportSha256,string OriginalPlanSha256,
        string PvfSha256,long PlannedAt,List<AssetCandidate> Items,List<Hold> Held,Dictionary<ushort,ushort> AvatarExpansions)
    {
        public Guid? FinalImport {get;init;}
    }

    // A supplementary import deliberately uses the original held UID allowlist. Items
    // imported previously may have been consumed or traded; their absence is not a grant.
    private static void ConvertAssets(string directory,string oldPvf,string pvf,string clientProfile,string output)
    {
        if(File.Exists(output))throw new IOException("Candidate output already exists");
        byte[] archive=File.ReadAllBytes(Path.Combine(directory,"source.json.gz"));
        byte[] original=File.ReadAllBytes(Path.Combine(directory,"deployed-plan.json"));
        var trial=JsonSerializer.Deserialize<Plan>(original)!;
        bool final=trial.Version==FinalVersion;
        if(!final&&trial.Version!="95jp-trial/v1")throw new InvalidDataException("Unknown migration rules");
        if(final&&(trial.ActiveItems!=0||trial.SourcePvfSha256!=Hash(File.ReadAllBytes(oldPvf))||trial.PvfSha256!=Hash(File.ReadAllBytes(pvf))))
            throw new InvalidDataException("Final conversion requires its original empty item set and matching PVFs");
        if(Hash(archive)!=trial.SourceExportSha256)throw new InvalidDataException("Sealed source hash differs");
        using var gzip=new GZipStream(new MemoryStream(archive),CompressionMode.Decompress);
        using var source=JsonDocument.Parse(gzip);var tables=source.RootElement.GetProperty("tables");
        if(S(source.RootElement,"sourceSha256")!=trial.SourceSha256)throw new InvalidDataException("Source identity differs");
        JsonElement[] T(string key)=>tables.GetProperty(key).EnumerateArray().ToArray();
        var accounts=T("accounts").OrderBy(r=>S(r,"account_id"),StringComparer.Ordinal).Select((r,i)=>(Name:S(r,"account_id"),Target:"cloud:"+(i+1))).ToDictionary(r=>r.Name,r=>r.Target);
        var characters=T("characters").ToDictionary(r=>checked((ushort)N(r,"id")));
        var slots=T("character_inventory_slots").ToDictionary(r=>N(r,"item_uid"));
        var switched=T("character_skill_switch_inventory_items").ToDictionary(r=>N(r,"item_uid"));
        var mails=T("mailbox_messages").ToDictionary(r=>N(r,"mail_id"));
        var mailed=T("mailbox_attachments").Where(r=>N(r,"claimed")==0&&r.GetProperty("item_uid").ValueKind!=JsonValueKind.Null).ToDictionary(r=>N(r,"item_uid"));
        var avatars=T("inventory_avatar_details").ToDictionary(r=>N(r,"item_uid"),r=>JsonDocument.Parse(S(r,"detail")));
        var pets=T("inventory_creature_details").ToDictionary(r=>N(r,"item_uid"),r=>JsonDocument.Parse(S(r,"detail")));
        var allowed=trial.HeldItems.Select(h=>h.SourceUid).ToHashSet();
        if(final&&(!allowed.SetEquals(T("character_inventory_items").Select(r=>N(r,"item_uid")))||allowed.Count!=trial.SourceItems))
            throw new InvalidDataException("Final conversion requires all original UIDs");
        var oldItems=T("character_inventory_items").Where(r=>allowed.Contains(N(r,"item_uid"))).OrderBy(r=>N(r,"item_uid")).ToArray();
        using var oldResources=new PvfResourceProvider(oldPvf,stableSource:true,budgetPolicy:ResourceBudgetPolicy.Client110);
        using var resources=new PvfResourceProvider(pvf,clientProfile,stableSource:true,budgetPolicy:ResourceBudgetPolicy.Client110);
        var oldEq=oldResources.ReadIndex("equipment",8*1024*1024).Entries;var oldSt=oldResources.ReadIndex("stackable",8*1024*1024).Entries;
        var eq=resources.ReadIndex("equipment",8*1024*1024).Entries;var st=resources.ReadIndex("stackable",8*1024*1024).Entries;
        var byEq=eq.GroupBy(x=>x.Value,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>(uint)g.First().Key,StringComparer.OrdinalIgnoreCase);
        var bySt=st.GroupBy(x=>x.Value,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>(uint)g.First().Key,StringComparer.OrdinalIgnoreCase);
        uint Map(uint id,bool equipment)
        {
            if(id==0)return 0;var before=equipment?oldEq:oldSt;var after=equipment?eq:st;
            if(!before.TryGetValue(id,out var path))return 0;
            if(after.TryGetValue(id,out var same)&&path.Equals(same,StringComparison.OrdinalIgnoreCase))return id;
            // Locally backported 95JP resources may have a different directory. A
            // stable ID alone is insufficient: require filename, name, subtype and job.
            if(same is not null&&Path.GetFileName(path).Equals(Path.GetFileName(same),StringComparison.OrdinalIgnoreCase))
            {
                var a=new GiftResourceScript(oldResources.ReadText(path,8*1024*1024));var b=new GiftResourceScript(resources.ReadText(same,8*1024*1024));
                string type=equipment?"equipment type":"stackable type";
                if(a.Section("name").Length>0&&new[]{"name",type,"usable job","rarity"}.All(k=>a.Section(k)==b.Section(k)))return id;
            }
            uint target=(equipment?byEq:bySt).GetValueOrDefault(path);
            if(!final||!equipment||target!=0||same!=null)return target;
            uint reviewed=ReviewedTemplate(id);
            if(reviewed==0||!eq.TryGetValue(reviewed,out var targetPath))return 0;
            return SameReleaseTemplate(new(oldResources.ReadText(path,8*1024*1024)),
                new(resources.ReadText(targetPath,8*1024*1024)))?reviewed:0;
        }
        var itemTemplates=new LocalPvfItemTemplates(resources);var runeTemplates=new LocalRuneGiftCatalog(resources);
        uint Id(JsonElement r){using var d=JsonDocument.Parse(S(r,"item_core"));return Map((uint)C(d.RootElement,"ItemId"),C(d.RootElement,"Kind") is 1 or 5 or 6 or 8 or 11 or 12);}
        var ids=oldItems.Select(Id).Where(id=>id!=0).Distinct().ToArray();itemTemplates.Prepare(ids);
        runeTemplates.Prepare(oldItems.Where(r=>{using var d=JsonDocument.Parse(S(r,"item_core"));return C(d.RootElement,"Kind") is 11 or 14;}).Select(Id).Where(id=>id!=0));
        var emblems=new LocalEmblemSocketCatalog(resources);
        var result=new List<AssetCandidate>();var held=new List<Hold>();long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var known=new HashSet<string>(["ItemId","Kind","Value","Attr","Durability","SealFlag","EnchantCardId","EnchantUpgrade","AmplifyType","AmplifyValue","ExpireTime","GenuineUpgrade","SortLockFlag","EquipmentLockId","EmblemSocketCount","Emblem1","Emblem2","EpicExchangeOrigin","DisjointForbidden"]);
        foreach(var old in oldItems)
        {
            long uid=N(old,"item_uid");var changes=new List<string>();
            try
            {
                using var coreDocument=JsonDocument.Parse(S(old,"item_core"));var c=coreDocument.RootElement;
                int kind=checked((int)C(c,"Kind"));uint originalId=checked((uint)C(c,"ItemId"));
                if(final&&!FinalKind(kind)){held.Add(new(uid,ExcludedStack));continue;}
                if(final&&kind is 1 or 12&&oldEq.TryGetValue(originalId,out var path95)
                    &&new GiftResourceScript(oldResources.ReadText(path95,8*1024*1024)).Section("equipment type").Contains("[title name]",StringComparison.OrdinalIgnoreCase))
                {held.Add(new(uid,ExcludedTitle));continue;}
                if(!slots.TryGetValue(uid,out var position))
                {
                    ushort reservedOwner;
                    if(switched.TryGetValue(uid,out var swap))
                    {reservedOwner=checked((ushort)N(swap,"character_id"));changes.Add("Source buff-swap reservation returned to inventory; no automatic buff preset activation");}
                    else if(mailed.TryGetValue(uid,out var attachment)&&mails.TryGetValue(N(attachment,"mail_id"),out var mail)
                        &&N(mail,"state")!=0&&(N(mail,"state")==3||mail.GetProperty("expires_at").ValueKind==JsonValueKind.Null||N(mail,"expires_at")>now)
                        &&S(mail,"recipient_account")==S(old,"account"))
                    {reservedOwner=checked((ushort)N(mail,"recipient_id"));changes.Add("Unclaimed source mail attachment delivered to inventory");}
                    else throw new InvalidDataException("No active container, buff-swap reservation or unexpired unclaimed mail owner");
                    if(!characters.TryGetValue(reservedOwner,out var reserved)||S(old,"account")!=S(reserved,"account"))throw new InvalidDataException("Reserved source owner differs");
                    position=JsonSerializer.SerializeToElement(new{character_id=reservedOwner.ToString(),account=S(reserved,"account"),list_type="255",slot_index="0"});
                }
                uint id=Map(originalId,kind is 1 or 5 or 6 or 8 or 11 or 12);
                if(id==0)throw new InvalidDataException("No unique matching resource path in target PVF");
                if(id!=originalId)changes.Add(final&&id==ReviewedTemplate(originalId)
                    ?$"Verified 110 counterpart: {originalId}->{id}":$"Template remapped by exact resource path: {originalId}->{id}");
                string sourceAccount=S(position,"account"),account=accounts[sourceAccount];
                byte location=checked((byte)N(position,"list_type"));ushort slot=checked((ushort)N(position,"slot_index"));
                ushort owner=location==12?characters.Where(r=>S(r.Value,"account")==sourceAccount).Select(r=>r.Key).Min():checked((ushort)N(position,"character_id"));
                if(!characters.TryGetValue(owner,out var character)||S(character,"account")!=sourceAccount)throw new InvalidDataException("Source owner differs");
                var detail=kind==8?avatars[uid].RootElement:kind==5?pets[uid].RootElement:default;
                long expiration=Math.Max(C(c,"ExpireTime"),detail.ValueKind==JsonValueKind.Object?C(detail,"ExpireTime"):0);
                if(expiration>0&&expiration<=now)throw new InvalidDataException("Source instance has expired");
                uint enchant=Map(checked((uint)C(c,"EnchantCardId")),false);
                if(C(c,"EnchantCardId")!=0&&enchant==0)changes.Add("Dropped unsupported EnchantCardId/EnchantUpgrade; base item retained");
                uint seed=checked((uint)C(c,"Value"));
                var a=new LocalItemAttributes(seed,checked((ushort)C(c,"Durability")),checked((byte)(C(c,"Attr")&31)),checked((byte)C(c,"GenuineUpgrade")),
                    checked((byte)C(c,"AmplifyType")),checked((ushort)C(c,"AmplifyValue")),enchant,checked((byte)C(c,"SealFlag")),expiration>0?expiration:null,C(c,"EquipmentLockId")!=0)
                {EnchantUpgradeCount=enchant==0?(byte)0:checked((byte)C(c,"EnchantUpgrade")),InitialAmplification=(C(c,"AmplifyType")&128)!=0,
                    EpicExchangeInstance=c.TryGetProperty("EpicExchangeOrigin",out var origin)&&Nonzero(origin),
                    DisjointRestricted=c.TryGetProperty("DisjointForbidden",out var ban)&&ban.ValueKind==JsonValueKind.True};
                if((C(c,"Attr")&~31)!=0)changes.Add("Dropped unsupported Attr flag bits; reinforcement retained");
                foreach(var field in c.EnumerateObject().Where(p=>!known.Contains(p.Name)&&Nonzero(p.Value)))
                    if(!(kind==11&&field.Name=="Extension114"))changes.Add("Archived unsupported core component: "+field.Name);
                if(final&&FinalLevel(a.Reinforcement,a.AmplificationType)!=a.Reinforcement)
                {
                    changes.Add($"Amplification capped: {a.Reinforcement}->12");
                    a=a with {Reinforcement=12};
                }
                byte[] raw=ConvertedCore(a,checked((byte)C(c,"SortLockFlag")));
                Guid instance=Identity(trial.SourceSha256,"item",uid),detailId=Identity(trial.SourceSha256,"detail",uid);
                if(kind is 5 or 6 or 8 or 11 or 14)
                {
                    LocalSpecialTemplate template;
                    if(kind is 11 or 14)template=runeTemplates.GetProduct(id)?.Template??throw new InvalidDataException("Target rune/talisman template unsupported");
                    else
                    {
                        string path=eq[id],text=resources.ReadText(path,8*1024*1024);
                        template=LocalPvfSpecialTemplates.ParseGift(id,text,resources.ReadRawSha256Cached(path),out _);
                    }
                    var expected=kind switch{5=>LocalSpecialItemKind.Pet,6=>LocalSpecialItemKind.PetArtifact,8=>LocalSpecialItemKind.Avatar,11=>LocalSpecialItemKind.RuneTotem,_=>LocalSpecialItemKind.RuneStone};
                    if(template.Kind!=expected)throw new InvalidDataException("Special template kind changed");
                    LocalAvatarDetail? avatar=null;LocalPetDetail? pet=null;LocalPetArtifactDetail? artifact=null;LocalRuneDetail? rune=null;LocalRuneStoneDetail? stone=null;
                    if(kind==8)
                    {
                        byte[] sockets=new byte[30],colors=new byte[4];
                        for(int n=0;n<5;n++)
                        {
                            var sock=detail.GetProperty("Socket"+n);ushort type=(ushort)C(sock,"Type");if(type==239)type=0xFFEF;
                            if(type is not (0 or 1 or 2 or 4 or 8 or 16 or 0xFFEF)){changes.Add($"Dropped unsupported avatar socket type {n}");type=0;}
                            long oldEmblem=C(sock,"EmblemId");uint emblem=oldEmblem>0?Map((uint)oldEmblem,false):0;
                            if(emblem>0&&(emblems.EmblemColor(emblem)&type)==0)emblem=0;
                            if(oldEmblem>0&&emblem==0)changes.Add($"Dropped unsupported avatar emblem {n}; socket retained");
                            BinaryPrimitives.WriteUInt16LittleEndian(sockets.AsSpan(n*6),type);
                            BinaryPrimitives.WriteInt32LittleEndian(sockets.AsSpan(n*6+2),emblem>0?(int)emblem:type==0?0:-1);
                        }
                        BinaryPrimitives.WriteUInt16LittleEndian(colors,(ushort)C(detail,"Color1"));BinaryPrimitives.WriteUInt16LittleEndian(colors.AsSpan(2),(ushort)C(detail,"Color2"));
                        uint appearance=Map((uint)C(detail,"ClearAvatarId"),true);
                        if(C(detail,"ClearAvatarId")>0&&appearance==0)changes.Add("Dropped unsupported clone appearance; avatar retained");
                        avatar=new(detailId,sockets.ToImmutableArray(),colors.ToImmutableArray(),appearance);
                    }
                    if(kind==5)
                    {
                        pet=new(detailId,checked((uint)uid),S(detail,"Name"),(byte)C(detail,"Level"),(uint)C(detail,"Experience"),(byte)C(detail,"Satiety"),0,
                            (byte)C(detail,"Mode"),(byte)C(detail,"Mode1Field0"),(byte)C(detail,"Mode1Field1"),(byte)C(detail,"TailFlag"));
                        foreach(string f in new[]{"SatietyFraction","FeedEffectExpiresAt","FeedSkillRecoveryRate"})if(C(detail,f)!=0)changes.Add("Archived incompatible pet clock/effect: "+f);
                        a=a with {Durability=0};
                    }
                    if(kind==6)artifact=new(detailId,checked((byte)template.WornSlot));
                    if(kind==11)
                    {
                        uint packed=(uint)C(c.GetProperty("Extension114"),"Value");
                        rune=new(detailId){First=(byte)packed,Second=(byte)(packed>>8),Third=(byte)(packed>>16)};
                        a=a with {Durability=0};raw[114]=rune.First;raw[115]=rune.Second;raw[116]=rune.Third;
                    }
                    if(kind==14){stone=new(detailId);a=a with {QualitySeed=1,Durability=0};}
                    if(kind==6&&a.Durability>template.MaximumDurability){changes.Add("Durability clamped to target maximum");a=a with {Durability=template.MaximumDurability};}
                    BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11),a.Durability);
                    int copies=kind==14?checked((int)seed):1;
                    if(copies is <1 or >240)throw new InvalidDataException("Rune stack outside target capacity");
                    for(int part=0;part<copies;part++)
                    {
                        var special=new LocalSpecialAsset(part==0?instance:Identity(trial.SourceSha256,"rune-part-"+part,uid),template,location,slot,a,raw.ToImmutableArray(),avatar,pet,artifact)
                            {Rune=rune,RuneStone=stone is null?null:stone with {DetailId=part==0?detailId:Identity(trial.SourceSha256,"rune-detail-"+part,uid)}};
                        if(copies>1)changes.Add($"Rune stack split into complete native instances: {part+1}/{copies}");
                        var bag=LocalSpecialAssetsRules.Bag(template.Kind,360);
                        LocalSpecialAssetsRules.Validate(new([special with {Location=bag.List,Slot=bag.First}]){AvatarExpansion=360});
                        result.Add(new(uid,account,owner,kind,location,slot,null,special,changes.ToArray()));
                    }
                }
                else
                {
                    var template=itemTemplates.Get(id)??throw new InvalidDataException("Target ordinary template unsupported");
                    if(final&&template.WornSlot==13){held.Add(new(uid,ExcludedTitle));continue;}
                    if((kind is 1 or 12)!=(template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment))throw new InvalidDataException("Ordinary template kind changed");
                    if(template.Kind==LocalItemKind.Stackable)a=a with {QualitySeed=0};
                    else if(a.QualitySeed is 0 or >=999999999)
                    {changes.Add($"Legacy quality seed {a.QualitySeed} outside target range; normalized deterministically, original retained in sealed source");a=a with {QualitySeed=1+a.QualitySeed%999999893};}
                    if(a.Durability>template.MaximumDurability){changes.Add("Durability clamped to target maximum");a=a with {Durability=template.MaximumDurability};BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11),a.Durability);}
                    var randoms=Enumerable.Range(0,3).Select(n=>c.GetProperty("Random"+n)).Where(r=>C(r,"Type")!=0).ToArray();
                    if(randoms.Length>0&&itemTemplates.GetMagicSeal(id) is {} magic)
                    {
                        var supported=magic.Tiers.SelectMany(t=>t.Groups).SelectMany(g=>g.Options).Select(o=>o.Value).ToHashSet();
                        if(randoms.All(r=>supported.Contains((int)C(r,"Type"))&&C(r,"Value1")<=100&&C(r,"Value2")<=100))
                        {
                            raw[71]=(byte)randoms.Length;
                            for(int n=0;n<randoms.Length;n++){raw[72+n]=(byte)C(randoms[n],"Type");raw[75+n]=(byte)C(randoms[n],"Value1");raw[78+n]=(byte)C(randoms[n],"Value2");}
                            raw[81]=(byte)C(c,"RandomState");raw[82]=(byte)C(c,"RandomChangedIndex");raw[83]=(byte)C(c,"RandomChangeState");
                            var change=c.GetProperty("RandomChange");raw[84]=(byte)C(change,"Type");raw[85]=(byte)C(change,"Value1");raw[86]=(byte)C(change,"Value2");
                            changes.RemoveAll(x=>x.StartsWith("Archived unsupported core component: Random",StringComparison.Ordinal));
                            changes.Add("Preserved magic-seal options supported by target resource option pool");
                        }
                    }
                    int count=(int)C(c,"EmblemSocketCount");
                    if(count>0)
                    {
                        var types=emblems.EquipmentSocketTypes(template.WornSlot);
                        if(template.Kind==LocalItemKind.Equipment&&types.Length==count)
                        {
                            raw[60]=(byte)count;
                            for(int n=0;n<count;n++)
                            {
                                uint oldEmblem=(uint)C(c,"Emblem"+(n+1));uint emblem=Map(oldEmblem,false);
                                if(emblem>0&&(emblems.EmblemColor(emblem)&types[n])==0)emblem=0;
                                if(oldEmblem>0&&emblem==0)changes.Add($"Dropped unsupported equipment emblem {n}; socket retained");
                                BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(61+n*4),emblem==0?-1:(int)emblem);
                            }
                        }else changes.Add("Target does not support source equipment socket layout; base equipment retained");
                    }
                    var item=new LocalItemAsset(instance,template,template.Kind==LocalItemKind.Stackable?seed:1,location,slot,a,raw[..119].ToImmutableArray(),[]);
                    // Placement is resolved against the current destination snapshot, never the old slots alone.
                    var context=new LocalAssetsSnapshot(Guid.Empty,0,owner,0,[]){PersonalCargoCapacity=65535,AccountCargoCapacity=65535};
                    byte list=template.PetConsumable?(byte)7:template.GuardianGem?(byte)38:template.FateCollection?(byte)44:template.AccountCommonInventory?(byte)45:(byte)2;
                    ushort testSlot=template.PetConsumable?template.FirstBagSlot:template.GuardianGem?(ushort)56:(ushort)0;
                    uint remaining=item.Count,limit=LocalItemRules.StackCapacity(template);int part=0;
                    if(limit==0||((ulong)remaining+limit-1)/limit>2000)throw new InvalidDataException("Split stack exceeds bounded target capacity");
                    while(remaining>0)
                    {
                        uint take=Math.Min(remaining,limit);var split=item with {Count=take,InstanceId=part==0?instance:Identity(trial.SourceSha256,"stack-part-"+part,uid)};
                        LocalItemRules.Validate(split with {Location=list,Slot=testSlot},context);
                        result.Add(new(uid,account,owner,kind,location,slot,split,null,template.Kind==LocalItemKind.Stackable&&item.Count>limit?changes.Append($"Stack split preserving total quantity: part {part}, quantity {take}").ToArray():changes.ToArray()));
                        remaining-=take;part++;
                    }
                }
            }
            catch(Exception ex) when(ex is InvalidDataException or OverflowException or KeyNotFoundException)
            {result.RemoveAll(r=>r.SourceUid==uid);held.Add(new(uid,ex.Message));}
        }
        var plan=new AssetCandidates("95jp-assets/v1",trial.SourceSha256,Hash(archive),Hash(original),Hash(File.ReadAllBytes(pvf)),now,result,held,
            characters.ToDictionary(c=>c.Key,c=>checked((ushort)(Math.Max(0,105+N(c.Value,"avatar_expansion")-120+7)/8*8))))
            {FinalImport=final?trial.Operation:null};
        if(result.Select(r=>r.SourceUid).Distinct().Count()+held.Count!=allowed.Count)throw new InvalidDataException("Conversion accounting differs");
        DurableJson(output,plan);
        var unmatched=held.Where(h=>h.Reason=="No unique matching resource path in target PVF").Select(h=>h.SourceUid).ToHashSet();
        DurableJson(output+".unmatched.json",oldItems.Where(r=>unmatched.Contains(N(r,"item_uid")))
            .Select(r=>{using var d=JsonDocument.Parse(S(r,"item_core"));var c=d.RootElement;long id=C(c,"ItemId");bool equipment=C(c,"Kind") is 1 or 5 or 6 or 8 or 11 or 12;return new{Id=id,Kind=C(c,"Kind"),OldPath=(equipment?oldEq:oldSt).GetValueOrDefault(id),TargetSameId=(equipment?eq:st).GetValueOrDefault(id)};}).Distinct().ToArray());
        Console.WriteLine(JsonSerializer.Serialize(new{Candidates=result.Count,SourceItems=result.Select(r=>r.SourceUid).Distinct().Count(),Kinds=result.GroupBy(r=>r.SourceKind).ToDictionary(g=>g.Key,g=>g.Count()),Held=held.Count,Reasons=held.GroupBy(r=>r.Reason).ToDictionary(g=>g.Key,g=>g.Count()),Sha256=Hash(File.ReadAllBytes(output))}));
    }

    private static byte[] ConvertedCore(LocalItemAttributes a,byte sortLock)
    {
        byte[] raw=new byte[153];raw[10]=a.Reinforcement;BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11),a.Durability);raw[13]=a.Binding;
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14),a.Enchantment);raw[18]=a.EnchantUpgradeCount;raw[19]=a.VisibleAmplificationType;
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(20),a.VisibleAmplificationValue);BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)(a.ExpiresAt??0)));
        raw[87]=a.Forge;raw[96]=sortLock;return raw;
    }
}
