using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class WeaponQualificationTests
{
    private const uint Id=900001,Other=900002;
    private static readonly string Hash=new('D',64);
    private const string Body="`[swordman]` 33 `[demonic swordman]` 33 `[at swordman]` 95";
    private const string Base="[equipment type]\n`[weapon]` 21\n[minimum level]\n1\n[durability]\n48\n[usable job]\n`[swordman]` `[demonic swordman]` `[at swordman]`\n[/usable job]\n";
    private static string Definition(string body=Body)=>Base+"[required job skill]\n"+body+"\n[/required job skill]\n";
    private static LocalItemRequirementToken[] Tokens()=>[new(3,0,"[required job skill]"),new(6,0,"[swordman]"),new(0,33),
        new(6,0,"[demonic swordman]"),new(0,33),new(6,0,"[at swordman]"),new(0,95),new(3,0,"[/required job skill]")];
    private static LocalItemTemplate Template()=>LocalPvfItemTemplates.Parse(Id,true,Definition(),Hash,Tokens());
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Weapon qualification native literal I32 closed mapping rejects malformed and unrelated permissions",Resource);
        yield return("Weapon qualification structural value and both wear swap directions use current positive skill without blocking unequip",Rules);
        yield return("Weapon qualification SQLite frozen reload rollback committed recovery and legacy hash invalidation",Storage);
        yield return("Weapon qualification legacy reserved JSON same complete template recovers before real SQLite claim and reload",LegacyReserved);
        yield return("Weapon qualification legacy frozen gift metadata requires complete catalog match for bag and worn cold reload",FrozenGift);
    }
    private static Task Resource()
    {
        var template=Template();Check.True(template.WeaponQualification.Verified);
        Check.Equal(template,LocalPvfGiftItemTemplates.Parse(Id,true,Definition(),Hash,Tokens()));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(Id,true,Definition(),Hash));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(Id,true,Definition(),Hash,
            Tokens().Select(token=>token with {Value=token.Value==33?95:token.Value}).ToArray()));
        string invalidGift="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stackable type]\n`[waste]` 0\n"+Definition()[Base.Length..];
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(Id,false,invalidGift,Hash));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(Id,false,invalidGift,Hash,Tokens()));
        var timed=LocalPvfGiftItemTemplates.Parse(Id,true,Definition()+"[usable period]\n1\n",Hash,Tokens());
        Check.Equal(86400U,timed.RelativeLifetimeSeconds);Check.True(timed.WeaponQualification.Equals(template.WeaponQualification));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(Id,true,Definition()+"[usable period]\n1\n",Hash));
        Check.True(!template.WornSlotIsNative);
        Check.Equal(template,template with {WornSlotIsNative=true});
        var armor=LocalPvfItemTemplates.Parse(Other,true,Base.Replace("[weapon]","[coat]"),Hash);
        Check.True(armor.WornSlotIsNative);
        Check.True(!LocalItemRules.WearSlot(new(Guid.NewGuid(),armor with {WornSlotIsNative=false},1,3,14,new(1234567,48),ImmutableArray.CreateRange(new byte[119]),[])));
        Check.True(template.WeaponQualification.Jobs.SequenceEqual(new LocalWeaponJobSkill[]{new(0,33),new(9,33),new(11,95)}));
        Check.Equal(Id,template.TemplateId);Check.Equal((ushort)48,template.MaximumDurability);
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(Id,true,Definition(),Hash));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(Id,true,Definition(),Hash,
            Tokens().Select(token=>token with {Value=token.Value==33?95:token.Value}).ToArray()));
        Check.True(LocalPvfItemTemplates.Parse(Id,true,Base,Hash).WeaponQualification.Equals(LocalWeaponQualification.None));
        void Reject(string text,LocalItemRequirementToken[]? tokens)=>Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(Id,true,text,Hash,tokens));
        Reject(Definition(),null);Reject(Definition()+Definition()[Base.Length..],Tokens());Reject(Definition(""),[new(3,0,"[required job skill]"),new(3,0,"[/required job skill]")]);
        Reject(Definition().Replace("[/required job skill]",""),Tokens());
        var duplicate=Tokens();duplicate[3]=new(6,0,"[swordman]");Reject(Definition(Body.Replace("[demonic swordman]","[swordman]")),duplicate);
        var unknown=Tokens();unknown[1]=new(6,0,"[all]");Reject(Definition(Body.Replace("[swordman]","[all]")),unknown);
        var localized=Tokens();localized[1]=localized[1] with {Type=8};Reject(Definition(),localized);
        foreach(int skill in new[]{0,-1,512}){var bad=Tokens();bad[2]=new(0,skill);Reject(Definition(),bad);}
        var mismatch=Tokens();mismatch[2]=new(0,95);Reject(Definition(),mismatch);
        Reject(Base,Tokens());Reject(Definition()+"[required skill]\n33\n",Tokens());Reject(Definition()+"[usable period]\n10\n",Tokens());
        Reject(Definition()+"[/required job skill]\n",Tokens());Reject(Definition().Replace("[required job skill]\n","[required job skill] junk\n"),Tokens());
        byte[] raw=new byte[15];raw[0]=3;raw[5]=8;raw[10]=0;BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(11),33);
        var decoded=PvfResourceProvider.DecodeWeaponRequirementTokens(raw,_=>"[swordman]");Check.Equal((byte)8,decoded[1].Type);Check.True(decoded[1].Text is null);
        Check.Throws<InvalidDataException>(()=>PvfResourceProvider.DecodeWeaponRequirementTokens(raw[..14],_=>""));
        return Task.CompletedTask;
    }
    private static LocalAccountSnapshot Account(LocalEquippedWeapon? worn,ImmutableArray<LocalLearnedSkill> skills,byte job=0)
    {
        var c=new LocalCharacter(1,0,"QUAL",job,100,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,450,234,5,0,Hash,Weapon:worn)
            {Gameplay=LocalGameplayProfile.Empty with {Skills=skills}};
        return new("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c);
    }
    private static LocalWeaponAsset Weapon(LocalWeaponQualification qualification,uint id,byte list,ushort slot)
        =>new(new(Guid.NewGuid(),id,1234567,48,48,1,qualification.Jobs.IsEmpty?ushort.MaxValue:Template().UsableJobs,Hash){Qualification=qualification},list,slot,ImmutableArray.CreateRange(new byte[119]));
    private static LocalAssetMove Move(LocalWeaponAsset bag,LocalWeaponAsset worn,bool reverse=false)=>reverse
        ?new(1,3,12,worn.Weapon.TemplateId,0,0,9,bag.Weapon.TemplateId,0,uint.MaxValue,0,0)
        :new(1,0,9,bag.Weapon.TemplateId,0,3,12,worn.Weapon.TemplateId,0,uint.MaxValue,0,0);
    private static Task Rules()
    {
        var qualification=Template().WeaponQualification;
        var copy=JsonSerializer.Deserialize<LocalWeaponQualification>(JsonSerializer.Serialize(qualification))!;
        Check.True(qualification.Equals(copy));Check.Equal(qualification.GetHashCode(),copy.GetHashCode());
        var bag=Weapon(qualification,Id,0,9);var worn=Weapon(LocalWeaponQualification.Unknown,Other,3,12);
        Check.True(LocalItemRules.Same(LocalItemRules.FromWeapon(bag),LocalItemRules.FromWeapon(LocalItemRules.ToWeapon(LocalItemRules.FromWeapon(bag)))));
        Check.True(bag.Weapon.Qualification.Equals(LocalItemRules.ToWeapon(LocalItemRules.FromWeapon(bag)).Weapon.Qualification));
        var account=Account(worn.Weapon,[new(33,1,102)]);var assets=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[bag,worn]);
        Check.Equal(bag.Weapon.InstanceId,LocalAssetsRules.Plan(account,assets,Move(bag,worn)).Next.Equipped!.InstanceId);
        foreach(var skills in new ImmutableArray<LocalLearnedSkill>[] {[],[new(33,0,102)],[new(95,1,102)]})
        {
            var wrong=account with {Selected=account.Selected! with {Gameplay=account.Selected.Gameplay with {Skills=skills}}};
            Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(wrong,assets,Move(bag,worn)));
            Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(wrong,assets,Move(bag,worn,true)));
        }
        var foreign=Account(worn.Weapon,[new(95,1,102)],11);var foreignAssets=assets with {Owner=foreign.OwnerGuid};
        Check.Equal(bag.Weapon.InstanceId,LocalAssetsRules.Plan(foreign,foreignAssets,Move(bag,worn)).Next.Equipped!.InstanceId);
        var unknown=bag with {Weapon=bag.Weapon with {Qualification=LocalWeaponQualification.Unknown}};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,assets with {Weapons=[unknown,worn]},Move(unknown,worn)));
        var unequip=new LocalAssetMove(2,0,10,0,1,3,12,Other,0,uint.MaxValue,0,0);
        Check.True(LocalAssetsRules.Plan(account,assets,unequip).Next.Equipped is null);
        var forged=assets with {Weapons=[bag with {Location=3,Slot=12},worn with {Location=0,Slot=9}]};
        var missing=account with {Selected=account.Selected! with {Gameplay=LocalGameplayProfile.Empty}};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(missing,assets,missing.Selected!,forged));
        return Task.CompletedTask;
    }
    private static SqliteConnection Open(string path)
    {if(OperatingSystem.IsWindows())path=@"\\?\"+Path.GetFullPath(path);var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString());db.Open();return db;}
    private static async Task<LocalAccountSnapshot> Select(SqliteStateStore store)
    {
        LocalAccountSnapshot state;using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();state=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(state,state with {Selected=state.Characters.Single(),Phase=LocalEntryPhase.Selected},false,default))
        {select.Commit();state=select.Proposed;}
        using(var town=await store.PrepareSaveAsync(state,state with {Phase=LocalEntryPhase.TownReady},false,default))
        {town.Commit();return town.Proposed;}
    }
    private sealed class Catalog(LocalItemTemplate template) : ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==template.TemplateId?template:null;}
    private static async Task FrozenGift()
    {
        string path=Path.Combine(Program.Work,"frozen-gift-qualification.sqlite");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot state;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();state=login.Proposed;}
        using(var list=await store.PrepareSaveAsync(state,state with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();state=list.Proposed;}
        using(var create=await store.PrepareCreateAsync(state,"FROZEN",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default)){create.Commit();state=create.Proposed;}
        await store.ReleaseOwnerAsync(state.OwnerGuid,default);
        var template=LocalPvfGiftItemTemplates.Parse(Id,true,Definition()+"[usable period]\n1\n",Hash,Tokens());
        var legacy=System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(template))!.AsObject();legacy.Remove("WeaponQualification");
        var attributes=JsonSerializer.SerializeToNode(new LocalItemAttributes(1234567,48,ExpiresAt:1900000000))!.AsObject();
        attributes["FrozenWeaponTemplate"]=legacy;
        using(var db=Open(path))foreach(byte location in new byte[]{0,3})
        {
            using var insert=db.CreateCommand();insert.CommandText="""
                INSERT INTO local_weapon_assets(character_id,instance_id,template_id,quality_seed,durability,maximum_durability,
                    minimum_level,usable_jobs,resource_hash,location,slot,raw119,attributes_json)
                VALUES(1,$uid,900001,1234567,48,48,1,$jobs,$hash,$location,$slot,zeroblob(119),$attributes);
                """;
            insert.Parameters.AddWithValue("$uid",Guid.NewGuid().ToString("N"));insert.Parameters.AddWithValue("$jobs",template.UsableJobs);
            insert.Parameters.AddWithValue("$hash",Hash);insert.Parameters.AddWithValue("$location",location);
            insert.Parameters.AddWithValue("$slot",location==0?9:12);insert.Parameters.AddWithValue("$attributes",attributes.ToJsonString());insert.ExecuteNonQuery();
        }
        var mismatched=new SqliteStateStore(path);mismatched.BindWeaponTemplates(new Catalog(template with {RelativeLifetimeSeconds=172800}));
        var unknown=await Select(mismatched);var old=await mismatched.ReadAssetsAsync(unknown,default);
        Check.True(old.Weapons.All(row=>!row.Weapon.Qualification.Verified));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(unknown,old,Move(old.Weapons.Single(r=>r.Location==0),old.Weapons.Single(r=>r.Location==3))));
        var restored=new SqliteStateStore(path);restored.BindWeaponTemplates(new Catalog(template));
        var current=await Select(restored);var assets=await restored.ReadAssetsAsync(current,default);
        Check.Equal(template,current.Selected!.Worn.Single().Template);
        foreach(var row in assets.Weapons)
        {
            var item=LocalItemRules.FromWeapon(row);Check.Equal(template,item.Template);
            Check.Equal(1900000000L,item.Attributes.ExpiresAt!.Value);
            Check.True(row.Weapon.Qualification.Equals(template.WeaponQualification));
        }
    }
    private static async Task LegacyReserved()
    {
        string path=Path.Combine(Program.Work,"qualification-old-mail-"+Guid.NewGuid().ToString("N")+".sqlite");
        try
        {
            var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot state;
            using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();state=login.Proposed;}
            using(var list=await store.PrepareSaveAsync(state,state with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();state=list.Proposed;}
            using(var create=await store.PrepareCreateAsync(state,"OLDMAIL",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default)){create.Commit();state=create.Proposed;}
            using(var exit=await store.PrepareSaveAsync(state,state with {OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
            var template=Template();var asset=new LocalItemAsset(Guid.NewGuid(),template,1,0,9,new(1234567,48),ImmutableArray.CreateRange(new byte[119]),[]);
            var wrongHash=asset with {InstanceId=Guid.NewGuid(),Template=template with {ResourceHash=new string('E',64)}};
            var wrongMetadata=asset with {InstanceId=Guid.NewGuid(),Template=template with {MinimumLevel=2}};
            var mail=new LocalMail(1,"old",new string('A',64),"system","old","body",0,1,
                [new(11,asset),new(12,wrongHash),new(13,wrongMetadata)]);
            var profile=LocalGameplayProfile.Empty with {Mailbox=new([mail],ImmutableDictionary<string,LocalMailDeliveryReceipt>.Empty)};
            var json=System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(profile))!;
            foreach(var attachment in json["Mailbox"]!["Mails"]![0]!["Attachments"]!.AsArray())
            {
                var oldTemplate=attachment!["Asset"]!["Template"]!.AsObject();
                Check.True(oldTemplate.Remove("WeaponQualification"));oldTemplate["WornSlotIsNative"]=true;
            }
            string legacy=json.ToJsonString();Check.True(!legacy.Contains("WeaponQualification",StringComparison.Ordinal));
            using(var db=Open(path))using(var cmd=db.CreateCommand())
            {cmd.CommandText="UPDATE local_entry_characters SET gameplay_json=$profile";cmd.Parameters.AddWithValue("$profile",legacy);cmd.ExecuteNonQuery();}
            store.BindWeaponTemplates(new Catalog(template));var account=await Select(store);var attachments=account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments;
            Check.True(attachments[0].Asset.Template.WeaponQualification.Equals(template.WeaponQualification));
            Check.True(!attachments[1].Asset.Template.WeaponQualification.Verified && !attachments[2].Asset.Template.WeaponQualification.Verified);
            var before=await store.ReadAssetsAsync(account,default);var claim=LocalMailboxRules.Claim(account.Selected.Gameplay.Mailbox,[11]);
            var next=LocalAssetsRules.PlanGrant(account,before,claim.Grants.ToArray());
            var character=account.Selected with {Gameplay=account.Selected.Gameplay with {Mailbox=claim.Mailbox}};
            using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,character,next,default)){ }
            Check.Equal(0,(await store.ReadAssetsAsync(account,default)).Weapons.Length);
            using(var prepared=await store.PrepareGameplayChangeAsync(account,before,character,next,default))prepared.Commit();
            var replacement=new SqliteStateStore(path);var recovered=await Select(replacement);var actual=await replacement.ReadAssetsAsync(recovered,default);
            Check.Equal(asset.InstanceId,actual.Weapons.Single().Weapon.InstanceId);
            Check.True(actual.Weapons.Single().Weapon.Qualification.Equals(template.WeaponQualification));
            Check.True(recovered.Selected!.Gameplay.Mailbox.Mails.Single().Attachments[0].Claimed);
            Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Claim(recovered.Selected.Gameplay.Mailbox,[11]));
        }
        finally {if(File.Exists(path))File.Delete(path);}
    }
    private static async Task Storage()
    {
        string path=Path.Combine(Program.Work,"weapon-qualification-"+Guid.NewGuid().ToString("N")+".sqlite");
        try
        {
            var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot state;
            using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();state=login.Proposed;}
            using(var list=await store.PrepareSaveAsync(state,state with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();state=list.Proposed;}
            using(var create=await store.PrepareCreateAsync(state,"QUAL",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default)){create.Commit();state=create.Proposed;}
            using(var exit=await store.PrepareSaveAsync(state,state with {OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
            var bag=Weapon(Template().WeaponQualification,Id,0,9);var worn=Weapon(LocalWeaponQualification.Unknown,Other,3,12);
            using(var db=Open(path))
            {
                using var cmd=db.CreateCommand();cmd.CommandText="UPDATE local_entry_characters SET level=100,gameplay_json=$profile";
                cmd.Parameters.AddWithValue("$profile",JsonSerializer.Serialize(LocalGameplayProfile.Empty with {Skills=[new(33,1,102)]}));cmd.ExecuteNonQuery();
                foreach(var row in new[]{bag,worn})
                {
                    using var insert=db.CreateCommand();insert.CommandText="""
                        INSERT INTO local_weapon_assets(character_id,instance_id,template_id,quality_seed,durability,maximum_durability,minimum_level,usable_jobs,resource_hash,location,slot,raw119)
                        VALUES(1,$uid,$id,1234567,48,48,1,$jobs,$hash,$list,$slot,zeroblob(119));
                        """;insert.Parameters.AddWithValue("$uid",row.Weapon.InstanceId.ToString("N"));insert.Parameters.AddWithValue("$id",(long)row.Weapon.TemplateId);
                    insert.Parameters.AddWithValue("$jobs",row.Weapon.UsableJobs);insert.Parameters.AddWithValue("$hash",Hash);insert.Parameters.AddWithValue("$list",row.Location);insert.Parameters.AddWithValue("$slot",row.Slot);insert.ExecuteNonQuery();
                }
            }
            var unverified=await Select(store);var old=await store.ReadAssetsAsync(unverified,default);
            Check.True(!old.Weapons.Single(x=>x.Location==0).Weapon.Qualification.Verified);
            Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(unverified,old,Move(bag,worn)));
            store.BindWeaponTemplates(new Catalog(Template()));
            var account=await store.ReadLocalEntryAsync(unverified.OwnerGuid,unverified.Epoch,default);var before=await store.ReadAssetsAsync(account,default);
            Check.True(before.Weapons.Single(x=>x.Location==0).Weapon.Qualification.Equals(bag.Weapon.Qualification));
            var next=LocalAssetsRules.Plan(account,before,Move(bag,worn)).Next;
            using(var abandoned=await store.PrepareAssetsAsync(account,before,next,default)){ }
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
            using(var db=Open(path))using(var cmd=db.CreateCommand()){cmd.CommandText="CREATE TRIGGER qualification_fault BEFORE UPDATE ON local_weapon_assets BEGIN SELECT RAISE(ABORT,'fixture failure'); END";cmd.ExecuteNonQuery();}
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await store.PrepareAssetsAsync(account,before,next,default);});
            using(var db=Open(path))using(var cmd=db.CreateCommand()){cmd.CommandText="DROP TRIGGER qualification_fault";cmd.ExecuteNonQuery();}
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
            using(var db=Open(path))using(var cmd=db.CreateCommand())
            {cmd.CommandText="UPDATE local_entry_characters SET gameplay_json=$profile";cmd.Parameters.AddWithValue("$profile",JsonSerializer.Serialize(LocalGameplayProfile.Empty with {Skills=[new(33,0,102)]}));cmd.ExecuteNonQuery();}
            await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var staleSkills=await store.PrepareAssetsAsync(account,before,next,default);});
            using(var db=Open(path))using(var cmd=db.CreateCommand())
            {cmd.CommandText="UPDATE local_entry_characters SET gameplay_json=$profile";cmd.Parameters.AddWithValue("$profile",JsonSerializer.Serialize(account.Selected!.Gameplay));cmd.ExecuteNonQuery();}
            using(var db=Open(path))using(var cmd=db.CreateCommand())
            {cmd.CommandText="CREATE TRIGGER qualification_mutation AFTER UPDATE ON local_weapon_assets WHEN NEW.template_id=900001 BEGIN UPDATE local_weapon_assets SET weapon_qualification_json='{"+"\"Verified\":true,\"Jobs\":[{\"Job\":0,\"Skill\":95}]}"+"' WHERE instance_id=NEW.instance_id; END";cmd.ExecuteNonQuery();}
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var changedQualification=await store.PrepareAssetsAsync(account,before,next,default);});
            using(var db=Open(path))using(var cmd=db.CreateCommand()){cmd.CommandText="DROP TRIGGER qualification_mutation";cmd.ExecuteNonQuery();}
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
            using(var committed=await store.PrepareAssetsAsync(account,before,next,default))committed.Commit(); // Reply deliberately absent.
            var replacement=new SqliteStateStore(path);var recovered=await Select(replacement);var actual=await replacement.ReadAssetsAsync(recovered,default);
            Check.Equal(bag.Weapon.InstanceId,actual.Equipped!.InstanceId);Check.True(actual.Equipped.Qualification.Equals(bag.Weapon.Qualification));
            await Check.ThrowsAsync<LocalEntryLeaseException>(()=>store.ReadAssetsAsync(account,default));
            using(var db=Open(path))using(var cmd=db.CreateCommand())
            {cmd.CommandText="UPDATE local_equipped_weapons SET durability=47";cmd.ExecuteNonQuery();}
            var preserved=await replacement.ReadLocalEntryAsync(recovered.OwnerGuid,recovered.Epoch,default);Check.True(preserved.Selected!.Weapon!.Qualification.Equals(bag.Weapon.Qualification));
            using(var db=Open(path))using(var cmd=db.CreateCommand())
            {cmd.CommandText="UPDATE local_equipped_weapons SET resource_hash=$hash";cmd.Parameters.AddWithValue("$hash",new string('E',64));cmd.ExecuteNonQuery();}
            replacement.BindWeaponTemplates(new Catalog(Template()));
            var changed=await replacement.ReadLocalEntryAsync(recovered.OwnerGuid,recovered.Epoch,default);Check.True(!changed.Selected!.Weapon!.Qualification.Verified);
            var changedAssets=await replacement.ReadAssetsAsync(changed,default);
            var unwear=new LocalAssetMove(3,0,10,0,1,3,12,Id,0,uint.MaxValue,0,0);
            Check.True(LocalAssetsRules.Plan(changed,changedAssets,unwear).Next.Equipped is null);
        }
        finally {if(File.Exists(path))File.Delete(path);}
    }
}
