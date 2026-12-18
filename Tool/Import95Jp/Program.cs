using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Import95Jp;

internal static partial class Program
{
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    internal static byte[] Bytes(string value) => Encoding.UTF8.GetBytes(value);
    internal static byte[] J(object value) => JsonSerializer.SerializeToUtf8Bytes(value);
    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    internal static string S(JsonElement row, string key) => row.GetProperty(key).GetString() ?? throw new InvalidDataException(key);
    internal static long N(JsonElement row, string key) => long.Parse(S(row,key), CultureInfo.InvariantCulture);
    internal static long C(JsonElement row, string key) => row.TryGetProperty(key,out var value) ? value.GetInt64() : 0;
    internal static Guid Identity(string source, string kind, long id) => new(SHA256.HashData(Bytes($"95jp/{source}/{kind}/{id}")).AsSpan(0,16));
    internal static bool Nonzero(JsonElement e) => e.ValueKind switch {
        JsonValueKind.Null or JsonValueKind.False => false, JsonValueKind.Number => e.GetDecimal()!=0,
        JsonValueKind.Object => e.EnumerateObject().Any(p=>Nonzero(p.Value)),
        JsonValueKind.Array => e.EnumerateArray().Any(Nonzero), JsonValueKind.String => e.GetString()!="", _=>true };
    internal sealed record Cell(string Name,string Kind,string? Value);
    internal sealed record Row(string Table,List<Cell> Cells);
    internal sealed record Hold(long SourceUid,string Reason);
    internal sealed record Plan(string Version,string SourceSha256,string SourceExportSha256,string PvfSha256,Guid Operation,
        List<Row> Rows,List<Hold> HeldItems,string[] Policies,int Accounts,int Characters,int ActiveItems,int SourceItems)
    {
        public string? SourcePvfSha256 { get; init; }
    }
    internal static Row R(string table, params (string Name,object? Value)[] values) => new(table,values.Select(v=>v.Value switch {
        null=>new Cell(v.Name,"null",null), byte[] b=>new Cell(v.Name,"bytes",Convert.ToBase64String(b)),
        string s=>new Cell(v.Name,"text",s), DateTime d=>new Cell(v.Name,"date",d.ToString("O")),
        _=>new Cell(v.Name,"number",Convert.ToString(v.Value,CultureInfo.InvariantCulture)) }).ToList());

    public static async Task<int> Main(string[] args)
    {
        try {
            if(args.Length>0&&args[0].StartsWith("story-",StringComparison.Ordinal))return await StoryProgressCommand(args);
            if(args.Length>0&&args[0].StartsWith("asura-progress-",StringComparison.Ordinal))return await AsuraProgressCommand(args);
            if(args.Length>0&&args[0].StartsWith("account-material-",StringComparison.Ordinal))return await AccountMaterialCommand(args);
            if(args.Length>0&&args[0].StartsWith("asura-",StringComparison.Ordinal))return await AsuraGiftCommand(args);
            if(args.Length>0&&args[0].StartsWith("skill-style-",StringComparison.Ordinal))return await SkillStyleRepairCommand(args);
            if(args.Length>0&&args[0].StartsWith("points-",StringComparison.Ordinal))return await PointRepairCommand(args);
            if(args.Length>0 && args[0].StartsWith("assets-",StringComparison.Ordinal))return await AssetImportCommand(args);
            if(args is ["plan" or "plan-final",var source,var oldPvf,var pvf,var profile,var output]) { BuildPlan(source,oldPvf,pvf,profile,output,args[0]=="plan-final"); return 0; }
            if(args.Length>0 && args[0]=="self-test") { SelfTest(); return 0; }
            if(args.Length>0 && args[0] is "plan-skill-repair" or "apply-skill-repair" or "backup-entry" or "upgrade-entry-schema" or "probe-create")return await EntryRepairCommand(args);
            return await DatabaseCommand(args);
        } catch(Exception e) { Console.Error.WriteLine(e.GetType().Name+": "+e.Message); Console.Error.WriteLine(e.StackTrace); return 1; }
    }

    private static void BuildPlan(string source,string oldPvf,string pvf,string profile,string output,bool final)
    {
        if(Directory.Exists(output))throw new IOException("Use a new private plan directory; existing plans are immutable.");
        byte[] archive=File.ReadAllBytes(source);
        using var gzip=new GZipStream(new MemoryStream(archive),CompressionMode.Decompress);
        using var document=JsonDocument.Parse(gzip);
        if(S(document.RootElement,"format")!="95jp-sealed-save/v1")throw new InvalidDataException("Unknown source format");
        string sourceHash=S(document.RootElement,"sourceSha256");
        var tables=document.RootElement.GetProperty("tables");
        JsonElement[] T(string name)=>tables.GetProperty(name).EnumerateArray().ToArray();
        using var resources=new PvfResourceProvider(pvf,profile,stableSource:true,budgetPolicy:ResourceBudgetPolicy.Client110);
        using var oldResources=new PvfResourceProvider(oldPvf,stableSource:true,budgetPolicy:ResourceBudgetPolicy.Client110);
        var oldEquipment=oldResources.ReadIndex("equipment",oldResources.BudgetPolicy.MaxListBytes).Entries;
        var oldStackable=oldResources.ReadIndex("stackable",oldResources.BudgetPolicy.MaxListBytes).Entries;
        var equipment=resources.ReadIndex("equipment",8*1024*1024).Entries;
        var stackable=resources.ReadIndex("stackable",8*1024*1024).Entries;
        var oldCharacters=oldResources.ReadIndex("character",8*1024*1024).Entries;
        var newCharacters=resources.ReadIndex("character",8*1024*1024).Entries;
        var oldQuests=LocalGameplayResourceText.List(oldResources.ReadText("n_quest/quest.lst",8*1024*1024),"n_quest").ToDictionary(p=>(long)p.Key,p=>p.Value);
        var newQuests=resources.ReadIndex("quest",8*1024*1024).Entries;
        var oldSkillJobs=LocalGameplayResourceText.List(oldResources.ReadText("skill/skilllist.lst",8*1024*1024),"skill");
        var newSkillJobs=LocalGameplayResourceText.List(resources.ReadText("skill/skilllist.lst",8*1024*1024),"skill");
        bool SamePath(uint id,bool equip) {
            var old=equip?oldEquipment:oldStackable;var current=equip?equipment:stackable;
            return old.TryGetValue(id,out var a)&&current.TryGetValue(id,out var b)&&a.Equals(b,StringComparison.OrdinalIgnoreCase);
        }
        var characters=T("characters");var accounts=T("accounts");var sourceItems=T("character_inventory_items");
        var jobs=characters.Select(c=>checked((byte)N(c,"job"))).Distinct().ToArray();
        var templates=new LocalCharacterTemplates(resources);templates.Prepare();
        var progression=new LocalProgressionCatalog(resources);progression.Prepare(jobs);
        var skills=new LocalSkillCatalog(resources);skills.Prepare(jobs);
        var pointQuests=new LocalQuestCatalog(resources);pointQuests.Prepare();
        var storyCatalog=new StoryCatalog(oldResources,resources,pointQuests);
        var itemTemplates=new LocalPvfItemTemplates(resources);
        if(!final)itemTemplates.Prepare(sourceItems.Select(x=>checked((uint)C(JsonDocument.Parse(S(x,"item_core")).RootElement,"ItemId"))));
        var rows=new List<Row>();var held=new List<Hold>();var credentials=new List<object>();
        var heldSkills=new List<object>();var heldQuests=new List<object>();int carriedQuestCount=0,carriedSkillCount=0;
        var skillPaths=jobs.ToDictionary(job=>job,job=>(
            Old:LocalGameplayResourceText.List(oldResources.ReadText(oldSkillJobs[job],8*1024*1024),"skill"),
            New:LocalGameplayResourceText.List(resources.ReadText(newSkillJobs[job],8*1024*1024),"skill")));
        var accountMap=new Dictionary<string,string>(StringComparer.Ordinal);
        var cargo=T("account_cargo").ToDictionary(r=>S(r,"account"));
        var wallets=T("account_wallets").ToDictionary(r=>S(r,"account"));
        var cera=T("account_currency_balances").Where(r=>N(r,"currency_kind")==15).ToDictionary(r=>S(r,"account"),r=>N(r,"balance"));
        uint mid=0;
        foreach(var account in accounts.OrderBy(r=>S(r,"account_id"),StringComparer.Ordinal)) {
            string name=S(account,"account_id");
            if(N(account,"disabled")!=0||!System.Text.RegularExpressions.Regex.IsMatch(name,"^[a-z0-9_]{3,32}$"))throw new InvalidDataException("Account requires explicit handling");
            string target="cloud:"+(++mid).ToString(CultureInfo.InvariantCulture);accountMap.Add(name,target);
            string password=Convert.ToHexString(RandomNumberGenerator.GetBytes(12));byte[] salt=RandomNumberGenerator.GetBytes(32);
            byte[] hash=Rfc2898DeriveBytes.Pbkdf2(password,salt,600000,HashAlgorithmName.SHA256,32);
            rows.Add(R("accounts",("account_mid",mid),("account",Bytes(name)),("password_salt",salt),("password_hash",hash),("iterations",600000),("created_utc",DateTime.UtcNow)));
            credentials.Add(new {account=name,password,mid});
            long capacity=cargo.TryGetValue(name,out var ca)?N(ca,"capacity"):0;
            long gold=ca.ValueKind==JsonValueKind.Object?N(ca,"gold"):0;
            long characterSlots=wallets.TryGetValue(name,out var wa)?N(wa,"character_slots"):32;
            rows.Add(R("local_entry_accounts",("account",Bytes(target)),("phase",(int)LocalEntryPhase.Exited),("cera",final?MySqlReleaseInitialization.InitialAccountCera:cera.GetValueOrDefault(name)),("cargo_capacity",capacity),("cargo_gold",final?0:gold),("character_slot_expansion",Math.Max(0,characterSlots-32))));
        }
        var characterMap=new Dictionary<ushort,LocalCharacter>();var snapshots=new Dictionary<ushort,LocalAssetsSnapshot>();
        var pointConversions=new List<object>();
        var learned=T("character_skills").GroupBy(r=>N(r,"character_id")).ToDictionary(g=>g.Key,g=>g.ToArray());
        var clearedQuests=T("character_completed_quests").GroupBy(r=>N(r,"character_id")).ToDictionary(g=>g.Key,g=>g.ToArray());
        foreach(var old in characters.OrderBy(r=>N(r,"id"))) {
            ushort id=checked((ushort)N(old,"id"));byte job=checked((byte)N(old,"job")),level=checked((byte)N(old,"level")),grow=checked((byte)N(old,"grow_type"));
            string name=S(old,"name"),account=accountMap[S(old,"account")];
            if(!oldCharacters.TryGetValue(job,out var oldJob)||!newCharacters.TryGetValue(job,out var newJob)||!oldJob.Equals(newJob,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Job resource identity changed");
            if(!LocalEntryRules.ValidName(name))throw new InvalidDataException($"Unsupported character name for source id {id}");
            var template=templates.Get(job)??throw new InvalidDataException($"Missing job {job}");
            var stats=progression.Growth(job,level,grow,template.Stats);
            var gameplay=LocalGameplayInitialization.Initialize(job,stats,LocalGameplayProfile.Empty,skills,progression,DateTimeOffset.UtcNow);
            // Preserve learned IDs only where the target job still defines that skill at the saved level.
            var sourceSkills=learned.GetValueOrDefault(id)??[];
            var carried=new List<LocalLearnedSkill>();
            foreach(var sk in sourceSkills) {
                ushort skillId=checked((ushort)N(sk,"skill_id"));byte lv=checked((byte)N(sk,"level"));
                var paths=skillPaths[job];
                if(paths.Old.TryGetValue(skillId,out var oldPath)&&paths.New.TryGetValue(skillId,out var newPath)&&oldPath.Equals(newPath,StringComparison.OrdinalIgnoreCase)
                    &&skills.Get(job,skillId) is {} definition && lv<=definition.Cap(level,grow)) {carried.Add(new(skillId,lv,ushort.MaxValue));carriedSkillCount++;}
                else heldSkills.Add(new {CharacterId=id,SkillId=skillId,Level=lv,Reason="target path/definition/cap differs"});
            }
            foreach(var initial in gameplay.Skills)if(carried.All(s=>s.Id!=initial.Id))carried.Add(initial);
            var migratedSkills=AssignImportedSkillSlots(job,carried.ToImmutableArray(),skills);
            var cleared=ImmutableDictionary.CreateBuilder<ushort,byte>();
            var storyCharacter=new LocalCharacter(id,checked((byte)N(old,"slot")),name,job,level,0,0,stats,38,1,450,234,5,3,template.SourceHash)
                {Gameplay=gameplay with {Progression=gameplay.Progression with {GrowType=grow}}};
            var storyFacts=storyCatalog.Recover(clearedQuests.GetValueOrDefault(id)??[],storyCharacter);
            foreach(var q in clearedQuests.GetValueOrDefault(id)??[]) {
                long questId=N(q,"quest_id");
                if(questId>0&&questId<=ushort.MaxValue&&N(q,"daily_period")==0&&oldQuests.TryGetValue(questId,out var oldPath)&&newQuests.TryGetValue(questId,out var newPath)&&oldPath.Equals(newPath,StringComparison.OrdinalIgnoreCase)) {
                    string? answer=q.GetProperty("answer").GetString();
                    cleared.Add((ushort)questId,answer is null?(byte)1:checked((byte)(int.Parse(answer,CultureInfo.InvariantCulture)+1)));carriedQuestCount++;
                } else if(questId is <=0 or >ushort.MaxValue||!storyFacts.ContainsKey((ushort)questId))heldQuests.Add(new {CharacterId=id,QuestId=questId,Reason="nonpermanent quest or unproven target identity"});
            }
            foreach(var fact in storyFacts)if(cleared.TryAdd(fact.Key,fact.Value))carriedQuestCount++;
            gameplay=gameplay with {Skills=migratedSkills,Quests=LocalQuestState.Empty with {Cleared=cleared.ToImmutable()},Progression=gameplay.Progression with {
                GrowType=grow,Experience=checked((ulong)N(old,"experience")),Sp=0,Tp=0,
                Hp=checked((uint)stats.Get("hp_max")),Mp=checked((uint)stats.Get("mp_max"))}};
            // Imported balances belong to the old version. Rebase on target-earned
            // points and target paid ranks; legacy bonus sources are not carried.
            var beforePoints=gameplay;
            gameplay=RebaseImportedPoints(job,level,gameplay,skills,progression,pointQuests);
            // Recover target-version free awakening ranks after restoring the
            // original advancement facts; never carry old-version bonus points.
            gameplay=LocalAutomaticAwakeningRules.RestorePage(job,level,gameplay,skills);
            pointConversions.Add(new {CharacterId=id,Policy=PointPolicy,gameplay.Progression.Sp,gameplay.Progression.Tp,
                ResetTpSkills=beforePoints.Skills.Where(s=>!gameplay.Skills.Any(a=>a.Id==s.Id&&a.Level==s.Level)).ToArray()});
            var character=new LocalCharacter(id,checked((byte)N(old,"slot")),name,job,level,checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds()),0,stats,38,1,450,234,5,3,template.SourceHash){Gameplay=gameplay};
            ValidateSkillProjection(gameplay);
            characterMap.Add(id,character);
            var assets=new LocalAssetsSnapshot(Guid.Empty,0,id,0,[]){Gold=final?10_000_000:N(old,"gold"),Coin=N(old,"revive_coins"),BagExpansion=checked((byte)N(old,"inventory_expansion")),PersonalCargoCapacity=checked((ushort)N(old,"cargo_capacity"))};
            snapshots.Add(id,assets);
            rows.Add(R("local_entry_characters",("id",id),("account",Bytes(account)),("storage_slot",character.StorageSlot),("name",name),("name_key",Bytes(LocalEntryRules.NameKey(name))),
                ("job",job),("level",level),("created",character.Created),("revision",0),("stats_json",J(stats)),("resource_hash",Bytes(template.SourceHash)),
                ("town",38),("area",1),("x",450),("y",234),("direction",5),("state",3),("wire_tail",100),("gameplay_json",J(gameplay)),
                ("gold",assets.Gold),("coin",assets.Coin),("bag_expansion",assets.BagExpansion),("personal_capacity",Math.Min(152,(int)assets.PersonalCargoCapacity)),("personal_capacity_100",assets.PersonalCargoCapacity)));
            rows.Add(R("local_character_receipts",("character_id",id),("receipts_json",Bytes("{}"))));
        }
        var slots=T("character_inventory_slots").ToDictionary(r=>N(r,"item_uid"));
        int active=0;
        foreach(var old in sourceItems) {
            long uid=N(old,"item_uid");
            // 正式转换只走一次完整资产转换，避免首次直入的普通装备绕开称号、增幅与容器规则。
            if(final){held.Add(new(uid,"Pending final asset conversion"));continue;}
            try {
                if(!slots.TryGetValue(uid,out var position))throw new InvalidDataException("mail/reserved item: separate owner mapping pending");
                using var coreDocument=JsonDocument.Parse(S(old,"item_core"));var core=coreDocument.RootElement;
                uint itemId=checked((uint)C(core,"ItemId"));int kind=checked((int)C(core,"Kind"));
                if(kind is not (1 or 2 or 3 or 4 or 7 or 9 or 10))throw new InvalidDataException("special kind/detail mapping pending");
                if(!SamePath(itemId,kind==1))throw new InvalidDataException("template ID/path does not match source and target PVFs");
                var template=itemTemplates.Get(itemId)??throw new InvalidDataException("target runtime does not support ordinary template");
                if((kind==1)!=(template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment))throw new InvalidDataException("template kind changed");
                var mapped=new HashSet<string>(StringComparer.Ordinal){"ItemId","Kind","Value","Attr","Durability","SealFlag","EnchantCardId","EnchantUpgrade","AmplifyType","AmplifyValue","ExpireTime","GenuineUpgrade","SortLockFlag","EquipmentLockId"};
                var unknown=core.EnumerateObject().Where(p=>!mapped.Contains(p.Name)&&Nonzero(p.Value)).Select(p=>p.Name).ToArray();
                if(unknown.Length>0)throw new InvalidDataException("nonzero unmapped fields: "+string.Join(',',unknown));
                uint enchant=checked((uint)C(core,"EnchantCardId"));if(enchant>0&&!SamePath(enchant,false))throw new InvalidDataException("enchantment template changed");
                long expiration=C(core,"ExpireTime");if(expiration>0&&expiration<=DateTimeOffset.UtcNow.ToUnixTimeSeconds())throw new InvalidDataException("expired in sealed source");
                byte location=checked((byte)N(position,"list_type"));ushort slot=checked((ushort)N(position,"slot_index"));
                if(location is not (0 or 2 or 3 or 12))throw new InvalidDataException("container mapping pending");
                string sourceAccount=S(position,"account"),account=accountMap[sourceAccount];
                ushort characterId=location==12?(ushort)0:checked((ushort)N(position,"character_id"));
                if(location==12)characterId=characters.Where(c=>S(c,"account")==sourceAccount).Select(c=>checked((ushort)N(c,"id"))).First();
                var character=characterMap[characterId];
                bool ordinaryEquipment=template.Kind!=LocalItemKind.Stackable;
                uint value=checked((uint)C(core,"Value"));
                var attributes=new LocalItemAttributes(ordinaryEquipment?value:0,checked((ushort)C(core,"Durability")),checked((byte)C(core,"Attr")),checked((byte)C(core,"GenuineUpgrade")),
                    checked((byte)C(core,"AmplifyType")),checked((ushort)C(core,"AmplifyValue")),enchant,checked((byte)C(core,"SealFlag")),expiration>0?expiration:null,C(core,"EquipmentLockId")!=0)
                    {EnchantUpgradeCount=checked((byte)C(core,"EnchantUpgrade")),InitialAmplification=(C(core,"AmplifyType")&0x80)!=0};
                byte[] raw=new byte[119];raw[10]=attributes.Reinforcement;BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11),attributes.Durability);raw[13]=attributes.Binding;
                BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14),enchant);raw[18]=attributes.EnchantUpgradeCount;raw[19]=attributes.VisibleAmplificationType;
                BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(20),attributes.VisibleAmplificationValue);BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)expiration));
                raw[87]=attributes.Forge;raw[96]=checked((byte)C(core,"SortLockFlag"));
                var asset=new LocalItemAsset(Identity(sourceHash,"item",uid),template,ordinaryEquipment?1:value,location,slot,attributes,raw.ToImmutableArray(),[]);
                var context=snapshots[characterId] with {AccountCargoCapacity=checked((ushort)(cargo.TryGetValue(sourceAccount,out var ownerCargo)?N(ownerCargo,"capacity"):0))};
                LocalItemRules.Validate(asset,context);
                if(location==3 && (!LocalItemRules.WearSlot(asset)||character.Level<template.MinimumLevel||((template.UsableJobs&(1<<character.Job))==0)))throw new InvalidDataException("worn item no longer qualifies");
                AddAsset(rows,asset,account,location==12?null:characterId);
                active++;
            } catch(Exception ex) when(ex is InvalidDataException or OverflowException or KeyNotFoundException) { held.Add(new(uid,ex.Message)); }
        }
        var policies=new[]{"Trial import from sealed 95JP snapshot; source server untouched.","Each account receives a unique temporary password.","Names, IDs, slots, levels, grow types, gold, revive coins, cera and cargo gold retained; base stats calculated from target PVF.","Characters placed in the target default town. Learned skills require same resource path and valid target cap; shortcuts are not imported. Target free awakening ranks are restored from saved advancement facts without carrying legacy bonus SP/TP.","Permanent completed quests retain matching paths and verified same-ID/same-name legacy story anchors with branch-compatible target prerequisites under 95jp-target110-story-progress/v1. Unproven active/daily quests, guilds, mail and other unmapped gameplay/currencies remain sealed.","Ordinary items require same source/target PVF path, known complete core fields and valid target container. Rejected items are individually listed and preserved in the embedded source archive.",$"Carried skills={carriedSkillCount}, held skills={heldSkills.Count}, carried quest clears={carriedQuestCount}, held quest clears={heldQuests.Count}"};
        if(final)
        {
            policies[0]="Fresh release candidate from sealed 95JP snapshot. Complete assets-convert and assets-apply before use.";
            policies[2]="Per character 10,000,000 gold. Both vault balances zero. Per account 1,000,000 Cera. Revive coins retained.";
            policies[5]="Only compatible non-title equipment, avatars, pets, pet equipment, talismans and runes. Amplification capped at +12. No ordinary stacks.";
        }
        var plan=new Plan(final?FinalVersion:"95jp-trial/v1",sourceHash,Hash(archive),Hash(File.ReadAllBytes(pvf)),Guid.NewGuid(),rows,held,policies,accounts.Length,characters.Length,active,sourceItems.Length)
            {SourcePvfSha256=final?Hash(File.ReadAllBytes(oldPvf)):null};
        Directory.CreateDirectory(output);
        File.WriteAllBytes(Path.Combine(output,"source.json.gz"),archive);
        File.WriteAllText(Path.Combine(output,"plan.json"),JsonSerializer.Serialize(plan,Json));
        File.WriteAllText(Path.Combine(output,"temporary-passwords.json"),JsonSerializer.Serialize(credentials,Json));
        File.WriteAllText(Path.Combine(output,"held-skills-and-quests.json"),JsonSerializer.Serialize(new {heldSkills,heldQuests},Json));
        File.WriteAllBytes(Path.Combine(output,"skill-point-conversion.json"),J(new{Policy=PointPolicy,LegacyBonusesCarried=false,Characters=pointConversions}));
        File.WriteAllText(Path.Combine(output,"summary.json"),JsonSerializer.Serialize(new {plan.Operation,plan.Accounts,plan.Characters,plan.ActiveItems,heldItems=held.Count,heldReasons=held.GroupBy(h=>h.Reason).ToDictionary(g=>g.Key,g=>g.Count()),policies},Json));
        Console.WriteLine(JsonSerializer.Serialize(new {plan.Accounts,plan.Characters,plan.ActiveItems,Held=held.Count}));
    }

    private static void AddAsset(List<Row> rows,LocalItemAsset item,string account,ushort? character)
    {
        rows.Add(R("local_asset_uid_registry",("uid",item.InstanceId.ToByteArray(bigEndian:true))));
        if(LocalItemRules.SharedLocation(item.Location))rows.Add(R("local_asset_position_registry",("account",Bytes(account)),("location",item.Location),("slot",item.Slot)));
        if(item.Template.Kind==LocalItemKind.Weapon) {
            var t=item.Template;var a=item.Attributes;
            var attributes=JsonSerializer.SerializeToNode(a)!.AsObject();
            if(LocalItemRules.ToWeapon(item).FrozenTemplate is {} frozen)attributes["FrozenWeaponTemplate"]=JsonSerializer.SerializeToNode(frozen);
            rows.Add(R("local_weapon_assets",("account",Bytes(account)),("character_id",character),("instance_id",Bytes(item.InstanceId.ToString("N"))),
                ("template_id",t.TemplateId),("quality_seed",a.QualitySeed),("durability",a.Durability),("maximum_durability",t.MaximumDurability),("minimum_level",t.MinimumLevel),("usable_jobs",t.UsableJobs),
                ("resource_hash",Bytes(t.ResourceHash)),("location",item.Location),("slot",item.Slot),("raw119",item.Raw119.ToArray()),("attributes_json",J(attributes)),("detail",Array.Empty<byte>()),("weapon_qualification_json",J(t.WeaponQualification))));
        } else rows.Add(R("local_item_assets",("account",Bytes(account)),("character_id",character),("instance_id",Bytes(item.InstanceId.ToString("N"))),
            ("template_json",J(item.Template)),("count",item.Count),("location",item.Location),("slot",item.Slot),("attributes_json",J(item.Attributes)),("raw119",item.Raw119.ToArray()),("detail",Array.Empty<byte>())));
    }

    private static void SelfTest()
    {
        SkillSlotSelfTest();
        FinalPolicySelfTest();
        if(Identity("a","item",1)!=Identity("a","item",1)||Identity("a","item",1)==Identity("a","item",2)||Identity("a","item",1)==Identity("b","item",1))throw new Exception("UID mapping failed");
        using var d=JsonDocument.Parse("{\"a\":0,\"b\":{\"Value\":0},\"c\":{\"Value\":1}}");
        if(Nonzero(d.RootElement.GetProperty("a"))||Nonzero(d.RootElement.GetProperty("b"))||!Nonzero(d.RootElement.GetProperty("c")))throw new Exception("Unknown-field preservation failed");
        Console.WriteLine("PASS deterministic UID separation and nonzero unknown-field guard");
    }
}
