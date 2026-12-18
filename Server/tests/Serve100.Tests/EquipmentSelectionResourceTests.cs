using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class EquipmentSelectionResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Equipment selection resource keeps native ability identities grades weights and complete cost recipes",()=>Run(DefinitionsAndCosts));
        yield return("Equipment selection resource preserves remodel lanes and the zero-weight eternal maximum identity",()=>Run(RemodelAndEternal));
        yield return("Equipment selection resource rejects malformed tables ambiguous lanes and stale quote definitions",()=>Run(Rejections));
        yield return("Equipment selection blessing validates registered source action hash and permits stacked vouchers",()=>Run(Blessings));
        yield return("Equipment selection startup prepares directional texture outputs before their first saved instance",()=>Run(TextureTargets));
        yield return("Equipment selection imports only ability lanes while preserving the target metadata and resource identity",()=>Run(ImportedAbilities));
        yield return("Equipment selection imports reject ambiguous references cycles depth overflow and missing source IO",()=>Run(ImportRejections));
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Equipment selection actual100 reads four epic slots remodel lanes eternal maximum and three source blessings",()=>Run(ActualResources));}
    private static Task Run(Action action){action();return Task.CompletedTask;}

    private static void ActualResources()
    {
        // A worktree may borrow the explicitly supplied read-only base PVF; never copy it into the checkout.
        string pvf=Environment.GetEnvironmentVariable("SERVE100_SELECTION_PVF_PATH")??Path.Combine(Program.Root,"Data","Pvf","Script.pvf");
        string profile=Environment.GetEnvironmentVariable("SERVE100_SELECTION_PROFILE_PATH")
            ??Path.Combine(Path.GetDirectoryName(Path.GetFullPath(pvf))!,"Client100Profile.json");
        using var provider=new PvfResourceProvider(pvf,profile);var catalog=new LocalEquipmentCraftCatalog(provider);
        uint[] ids=[101000860,100100783,100322713,100345240,100345592,100120860,100100908];catalog.Prepare(ids);
        foreach(uint id in ids)
        {
            var definition=catalog.FindSelection(id)??throw new InvalidDataException("Actual selection definition missing: "+id);
            Check.Equal(100,definition.MinimumLevel);Check.Equal(4,definition.Rarity);
            Check.True(definition.Lanes.All(lane=>lane.Options.Sum(option=>option.Weight)==1000000));
            Check.True(definition.Lanes.All(lane=>lane.Options.Any(option=>option.AbilityId==lane.DefaultAbilityId&&option.Weight==0)));
        }
        var weapon=catalog.FindSelection(101000860)!;Check.Equal((ushort)1,weapon.Lanes[0].ListId);
        Check.Equal((byte)105,weapon.Lanes[0].DefaultAbilityId);Check.Equal(49,weapon.Lanes[0].Options.Length);
        var gradeWeights=weapon.Lanes[0].Options.GroupBy(option=>option.Grade).ToDictionary(group=>group.Key,group=>group.Sum(option=>option.Weight));
        Check.Equal(646000,gradeWeights[1]);Check.Equal(300000,gradeWeights[2]);Check.Equal(30000,gradeWeights[3]);Check.Equal(24000,gradeWeights[4]);
        Check.True(weapon.Lanes[0].Options.Single(option=>option.AbilityId==4).BasicExplain.Contains("30%%",StringComparison.Ordinal));
        foreach(uint id in ids.Take(4))
        {
            var definition=catalog.FindSelection(id)!;var ordinary=catalog.QuoteSelection(definition,0,0);
            Check.Equal(20000L,ordinary.Gold);Check.Equal(165u,ordinary.Materials[10319615]);
            Check.Equal(300000L,catalog.QuoteSelection(definition,0,1).Gold);
            Check.Equal(13u,catalog.QuoteSelection(definition,0,1).Materials[10319635]);
            Check.Equal(2u,catalog.QuoteSelection(definition,2,0).Materials[10319635]);
            Check.Equal(100000L,catalog.QuoteSelection(definition,3,0).Gold);
        }
        var remodel=catalog.FindSelection(100345592)!;Check.Equal("remodel",remodel.Type);Check.Equal(3,remodel.Lanes.Length);
        Check.Equal((ushort)566,remodel.Lanes[0].ListId);Check.Equal(6,remodel.Lanes[1].RequiredRemodelLevel);Check.Equal(7,remodel.Lanes[2].RequiredRemodelLevel);
        Check.Equal(480000,remodel.Lanes[0].Options.Single(option=>option.AbilityId==1).Weight);
        Check.Equal(400000,remodel.Lanes[0].Options.Single(option=>option.AbilityId==2).Weight);
        Check.Equal(120000,remodel.Lanes[0].Options.Single(option=>option.AbilityId==3).Weight);
        var eternal=catalog.FindSelection(100100908)!;Check.Equal("spring festival",eternal.Type);Check.Equal((ushort)1000,eternal.Lanes[0].ListId);
        Check.Equal((byte)5,eternal.Lanes[0].Options.Single(option=>option.AbilityId==25).Grade);
        Check.Equal(0,eternal.Lanes[0].Options.Single(option=>option.AbilityId==25).Weight);
        var texture=catalog.FindTexture(100100783)??throw new InvalidDataException("Actual selection pants texture group is absent");
        Console.WriteLine("Selection texture 100100783 actual outputs: "+string.Join(',',texture.Outputs));
        Check.Equal(5,texture.Outputs.Length);Check.True(texture.Outputs.Contains(100100783));
        var originalPants=catalog.FindSelection(100100783)!;
        var equipmentIndex=provider.ReadCommerceIndex("equipment").Entries;
        string evidence=Path.Combine(Program.Work,"selection-pvf-texture");Directory.CreateDirectory(evidence);
        var outputScripts=new Dictionary<uint,string>();
        foreach(uint output in texture.Outputs)
        {
            Check.True(equipmentIndex.TryGetValue(output,out string? outputPath),"Actual texture output is absent from equipment index: "+output);
            string script=provider.ReadText(outputPath!,1024*1024);
            outputScripts.Add(output,script);File.WriteAllText(Path.Combine(evidence,output+".equ.txt"),script);
        }
        foreach(uint output in texture.Outputs)
        {
            string script=outputScripts[output];
            var definition=catalog.FindSelection(output);
            Check.True(definition is not null,"Actual texture output has no selection definition: "+output
                +"; change type tag="+script.Contains("[change ability type]",StringComparison.Ordinal)
                +"; change info tag="+script.Contains("[change ability info]",StringComparison.Ordinal));
            Check.Equal(originalPants.Type,definition!.Type);Check.Equal(originalPants.EquipmentType,definition.EquipmentType);
            Check.Equal(originalPants.Lanes.Length,definition.Lanes.Length);
            foreach(var lane in originalPants.Lanes)
            {
                var target=definition.Lanes.Single(candidate=>candidate.Ordinal==lane.Ordinal);
                foreach(var option in lane.Options.Where(option=>option.AbilityId!=lane.DefaultAbilityId))
                    Check.True(target.Options.Any(candidate=>candidate.AbilityId!=target.DefaultAbilityId
                        &&candidate.Group==option.Group&&candidate.Grade==option.Grade),
                        $"Texture selection mapping missing {output} lane{lane.Ordinal} group{option.Group} grade{option.Grade}");
            }
        }
        var paymentTemplates=new LocalPvfItemTemplates(provider);
        paymentTemplates.Prepare([490709590u,490709415u,490023505u]);
        foreach(uint id in new[]{490709590u,490709415u,490023505u})
        {
            var blessing=catalog.FindSelectionBlessing(id)??throw new InvalidDataException("Actual selection blessing missing: "+id);
            var quote=catalog.QuoteSelection(weapon,0,2,id);Check.Equal(0L,quote.Gold);Check.Equal(1u,quote.Materials[id]);
            Check.True(!blessing.RequireSingleInInventory);
            Check.True(catalog.TemplateIds.Contains(id));
            var template=paymentTemplates.Get(id)??throw new InvalidDataException("Actual selection payment template missing: "+id);
            Check.True(template.PvfGiftItem&&template.ResourceExpiration>DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            ActualVoucherPayment(template,legacy:false);
            if(id==490023505)ActualVoucherPayment(template,legacy:true);
        }
    }
    private sealed class VoucherTemplates(LocalItemTemplate voucher):ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==voucher.TemplateId?voucher:EquipmentSelectionTests.Items.Get(id);}
    private static void ActualVoucherPayment(LocalItemTemplate prepared,bool legacy)
    {
        var state=EquipmentSelectionTests.Active(EquipmentSelectionTests.Fixture(),EquipmentSelectionTests.Pants,11);
        state=EquipmentSelectionTests.Change(state,EquipmentSelectionTests.Coupon,row=>
        {
            var template=legacy?prepared with {PvfGiftItem=false,ResourceExpiration=null}:prepared;
            var raw=new byte[119];System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)(template.ResourceExpiration??0)));
            return row with {Template=template,Count=2,Attributes=row.Attributes with {ExpiresAt=template.ResourceExpiration},Raw119=raw.ToImmutableArray()};
        });
        var templates=new VoucherTemplates(prepared);
        var catalog=new EquipmentSelectionTests.Catalog(prepared.TemplateId,false,prepared.ResourceHash);
        var command=EquipmentSelectionTests.Command(state.Assets,mode:2);
        var result=LocalEquipmentCraftRules.Plan(state.Account,state.Assets,command,catalog,templates,0);
        Check.Equal(1u,EquipmentSelectionTests.Item(result.Assets,prepared.TemplateId).Count);
        Check.Equal((byte)97,EquipmentSelectionTests.Item(result.Assets,EquipmentSelectionTests.Pants).Attributes.Selection!.First);
        LocalEquipmentCraftRules.ValidateTransition(state.Account,state.Assets,state.Account.Selected!,result.Assets,catalog,templates);
    }

    private static void DefinitionsAndCosts()
    {
        var (texts,indices)=Fixture();var catalog=LocalEquipmentCraftCatalog.Parse(texts,indices);catalog.Prepare([100]);
        var definition=catalog.FindSelection(100)??throw new InvalidDataException("Selection definition was not prepared");
        Check.Equal("change epic",definition.Type);Check.Equal("[weapon]",definition.EquipmentType);
        Check.Equal("ssword",definition.WeaponType);Check.Equal(100,definition.MinimumLevel);Check.Equal(4,definition.Rarity);
        Check.Equal("[trade]",definition.AttachType);Check.Equal(1,definition.Lanes.Length);
        var lane=definition.Lanes[0];Check.Equal((byte)0,lane.Ordinal);Check.Equal((ushort)1,lane.ListId);
        Check.Equal((byte)100,lane.DefaultAbilityId);Check.True(lane.ConditionKind is null);
        Check.Equal(1000000,lane.Options.Sum(row=>row.Weight));
        Check.Equal((byte)9,lane.Options.Single(row=>row.Grade==4).AbilityId);
        Check.Equal((byte)1,lane.Options.Single(row=>row.Grade==4).Group);
        Check.Equal("maximum",lane.Options.Single(row=>row.AbilityId==9).BasicExplain);
        Check.True(lane.Options.All(row=>row.ResourceHash.Length==64));

        var normal=catalog.QuoteSelection(definition,0,0);Check.Equal(20000L,normal.Gold);
        Check.Equal(165u,normal.Materials[10319615]);Check.True(!normal.Materials.ContainsKey(0));
        var maximum=catalog.QuoteSelection(definition,0,1);Check.Equal(300000L,maximum.Gold);Check.Equal(13u,maximum.Materials[10319635]);
        var select=catalog.QuoteSelection(definition,2,0);Check.Equal(100000L,select.Gold);Check.Equal(2u,select.Materials[10319635]);
        var transfer=catalog.QuoteSelection(definition,3,0);Check.Equal(100000L,transfer.Gold);Check.Equal(0,transfer.Materials.Count);
        foreach(uint coupon in new[]{490709590u,490709415u})
        {var quote=catalog.QuoteSelection(definition,0,2,coupon);Check.Equal(0L,quote.Gold);Check.Equal(1u,quote.Materials[coupon]);Check.Equal(1,quote.Materials.Count);}
        var apply=catalog.QuoteSelection(definition,1,0);Check.Equal(0L,apply.Gold);Check.Equal(0,apply.Materials.Count);
        Check.Throws<InvalidDataException>(()=>catalog.QuoteSelection(definition,0,2,123));
        Check.Throws<InvalidDataException>(()=>catalog.QuoteSelection(definition,2,1));
        Check.Throws<InvalidDataException>(()=>catalog.QuoteSelection(definition with {ResourceHash=new('F',64)},0,0));
    }

    private static void RemodelAndEternal()
    {
        var(texts,indices)=Fixture();
        texts["equipment/100.equ"]=Equipment("remodel","[support]","support",
            Lane(1,100)+Lane(2,100,"remodel",6)+Lane(3,100,"remodel",7));
        texts["etc/changeability/changeability.etc"]=Info("remodel",Pool("armor","1 4 100 0 1 1 1 480000 1 3 2 400000 1 4 3 120000")
            +Pool("armor","1 4 100 0 1 1 1 480000 1 3 2 400000 1 4 3 120000","option_2")
            +Pool("armor","1 4 100 0 1 1 1 480000 1 3 2 400000 1 4 3 120000","option_3")
            +"[material item]\n`[support]` 2 10319636 10 0 20000\n[/material item]\n");
        texts["etc/changeability/changeability.lst"]="1 `ChangeAbility/one.lst` 2 `ChangeAbility/two.lst` 3 `ChangeAbility/three.lst`\n";
        foreach(string list in new[]{"one","two","three"})
            texts[$"etc/changeability/changeability/{list}.lst"]="100 `default.etc` 1 `low.etc` 2 `middle.etc` 3 `high.etc`\n";
        texts["etc/changeability/changeability/middle.etc"]=Leaf("middle");
        var catalog=LocalEquipmentCraftCatalog.Parse(texts,indices);catalog.Prepare([100]);
        var remodel=catalog.FindSelection(100)??throw new InvalidDataException("Remodel selection definition missing");
        Check.Equal(3,remodel.Lanes.Length);Check.Equal("remodel",remodel.Lanes[1].ConditionKind);
        Check.Equal(6,remodel.Lanes[1].RequiredRemodelLevel);Check.Equal(7,remodel.Lanes[2].RequiredRemodelLevel);
        Check.True(remodel.Lanes.Select(row=>row.Ordinal).SequenceEqual(new byte[]{0,1,2}));
        Check.Equal(120000,remodel.Lanes[2].Options.Single(row=>row.AbilityId==3).Weight);
        Check.Equal(10u,catalog.QuoteSelection(remodel,0,0).Materials[10319636]);
        Check.Throws<InvalidDataException>(()=>catalog.QuoteSelection(remodel,0,1));

        texts["equipment/100.equ"]=Equipment("spring festival","[pants]","pants",Lane(1000,100));
        texts["etc/changeability/changeability.etc"]=Info("spring festival",Pool("armor","1 0 100 0 1 1 1 976000 1 4 24 24000 1 5 25 0")
            +"[material item]\n`[pants]` 2 10319615 165 0 20000\n[/material item]\n"
            +"[master material item]\n`[pants]` 2 10319635 13 0 300000\n[/master material item]\n");
        texts["etc/changeability/changeability.lst"]="1000 `ChangeAbility/eternal.lst`\n";
        texts["etc/changeability/changeability/eternal.lst"]="100 `default.etc` 1 `low.etc` 24 `high.etc` 25 `maximum.etc`\n";
        catalog=LocalEquipmentCraftCatalog.Parse(texts,indices);catalog.Prepare([100]);
        var eternal=catalog.FindSelection(100)??throw new InvalidDataException("Eternal selection definition missing");
        var maximum=eternal.Lanes[0].Options.Single(row=>row.AbilityId==25);
        Check.Equal((byte)5,maximum.Grade);Check.Equal(0,maximum.Weight);
        Check.Equal(1000000,eternal.Lanes[0].Options.Sum(row=>row.Weight));
        Check.Throws<InvalidDataException>(()=>catalog.QuoteSelection(eternal,2,0));
    }

    private static void Rejections()
    {
        foreach(string lane in new[]{Lane(1,100,"unknown",6),Lane(1,100)+Lane(1,100),
            "[change ability info]\n[key]\n1 100\n[key]\n1 100\n[/change ability info]\n"})
        {
            var(texts,indices)=Fixture();texts["equipment/100.equ"]=Equipment("change epic","[weapon]","ssword",lane);
            var catalog=LocalEquipmentCraftCatalog.Parse(texts,indices);catalog.Prepare([100]);Check.True(catalog.FindSelection(100) is null);
        }
        foreach(Func<string,string> mutation in new Func<string,string>[]
        {
            value=>value.Replace("600000","599999",StringComparison.Ordinal),
            value=>value.Replace("1 4 9 600000","1 4 9 600000 1 4 9 0",StringComparison.Ordinal),
            value=>value.Replace("10319615 165 0 20000","10319615 165 10319615 1",StringComparison.Ordinal),
            value=>value.Replace("1 4 9 600000","1 4 9",StringComparison.Ordinal),
        })
        {
            var(texts,indices)=Fixture();texts["etc/changeability/changeability.etc"]=mutation(texts["etc/changeability/changeability.etc"]);
            var catalog=LocalEquipmentCraftCatalog.Parse(texts,indices);Check.Throws<InvalidDataException>(()=>catalog.Prepare([100]));
        }
        {
            var(texts,indices)=Fixture();texts["etc/changeability/changeability/one.lst"]="100 `default.etc` 1 `low.etc`\n";
            var catalog=LocalEquipmentCraftCatalog.Parse(texts,indices);catalog.Prepare([100]);Check.True(catalog.FindSelection(100) is null);
        }
    }

    private static void Blessings()
    {
        var(texts,indices)=Fixture();var catalog=LocalEquipmentCraftCatalog.Parse(texts,indices);catalog.Prepare([100]);
        foreach(uint id in new[]{490709590u,490709415u,490023505u})
        {
            var blessing=catalog.FindSelectionBlessing(id)??throw new InvalidDataException("Registered selection blessing is unavailable");
            Check.Equal(id,blessing.TemplateId);Check.Equal(64,blessing.ResourceHash.Length);
            Check.True(!blessing.RequireSingleInInventory);
        }
        Check.True(catalog.FindSelectionBlessing(123) is null);
        string valid=texts["stackable/490709590.stk"];
        foreach(string invalid in new[]{valid.Replace("[change to max ability]","[unrelated]",StringComparison.Ordinal),
            valid.Replace("[/action type]\n","",StringComparison.Ordinal),valid.Replace("`[etc]` 0","`[material]` 1",StringComparison.Ordinal)})
        {
            texts["stackable/490709590.stk"]=invalid;catalog=LocalEquipmentCraftCatalog.Parse(texts,indices);catalog.Prepare([100]);
            Check.True(catalog.FindSelectionBlessing(490709590) is null);
            Check.Throws<InvalidDataException>(()=>catalog.QuoteSelection(catalog.FindSelection(100)!,0,2,490709590));
        }
    }

    private static void TextureTargets()
    {
        var(texts,indices)=Fixture();var equipment=new Dictionary<long,string>();
        for(uint id=100;id<=104;id++)
        {
            string path=$"equipment/{id}.equ";equipment.Add(id,path);
            texts[path]=(id==100?Equipment("change epic","[pants]","pants",Lane(1,100))
                :EquipmentMetadata("[pants]","pants")+Import(100,"100.equ"))+$"[flavor text]\n`texture {id-100}`\n";
        }
        indices["equipment"]=equipment;
        texts["etc/changeability/changeability.etc"]=texts["etc/changeability/changeability.etc"]
            .Replace("`weapon`","`armor`",StringComparison.Ordinal).Replace("`[weapon]`","`[pants]`",StringComparison.Ordinal);
        texts["etc/equipmenttexturechange.etc"]="[group]\n[input]\n100\n[output]\n100 101 102 103 104\n[/output]\n[/group]\n"
            +string.Concat(Enumerable.Range(0,5).Select(texture=>$"[cost]\n[texture]\n{texture}\n[material]\n0 1 123 1\n[/material]\n[/cost]\n"));
        var catalog=LocalEquipmentCraftCatalog.Parse(texts,indices);catalog.Prepare([100]);
        var source=catalog.FindSelection(100)??throw new InvalidDataException("Texture source selection definition missing");
        foreach(uint output in catalog.FindTexture(100)!.Outputs)
        {
            var target=catalog.FindSelection(output)??throw new InvalidDataException("Texture output selection was not prepared: "+output);
            Check.Equal(source.Type,target.Type);Check.Equal(source.EquipmentType,target.EquipmentType);
            Check.True(target.Lanes[0].Options.Select(row=>(row.Group,row.Grade,row.AbilityId)).SequenceEqual(
                source.Lanes[0].Options.Select(row=>(row.Group,row.Grade,row.AbilityId))));
            if(output!=100)Check.True(source.ResourceHash!=target.ResourceHash);
        }
    }

    private static void ImportedAbilities()
    {
        var(texts,indices)=Fixture();var equipment=new Dictionary<long,string>(indices["equipment"])
            {{101,"equipment/101.equ"},{102,"equipment/102.equ"}};indices["equipment"]=equipment;
        texts["equipment/101.equ"]=EquipmentMetadata("[weapon]","katana")+Import(100,"100.equ");
        texts["equipment/102.equ"]=EquipmentMetadata("[weapon]","own group")+Import(101,"101.equ");
        var catalog=LocalEquipmentCraftCatalog.Parse(texts,indices);catalog.Prepare([102]);
        var inherited=catalog.FindSelection(102)??throw new InvalidDataException("Explicit imported selection was not prepared");
        Check.Equal(102u,inherited.TemplateId);Check.Equal("own group",inherited.WeaponType);
        Check.Equal("[weapon]",inherited.EquipmentType);Check.Equal(100,inherited.MinimumLevel);Check.Equal(4,inherited.Rarity);
        Check.Equal("change epic",inherited.Type);Check.Equal((ushort)1,inherited.Lanes.Single().ListId);
        Check.Equal((byte)100,inherited.Lanes.Single().DefaultAbilityId);
        Check.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(texts["equipment/102.equ"]))),inherited.ResourceHash);
        Check.True(inherited.ResourceHash!=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(texts["equipment/100.equ"]))));
    }

    private static void ImportRejections()
    {
        foreach(string body in new[]{Import(100,"101.equ"),Import(999,"999.equ"),Import(100,"../100.equ"),
            Import(101,"101.equ"),Import(100,"100.equ")+Import(100,"100.equ")})
        {
            var(texts,indices)=Fixture();indices["equipment"]=new Dictionary<long,string>(indices["equipment"]){{101,"equipment/101.equ"}};
            texts["equipment/101.equ"]=EquipmentMetadata("[weapon]","ssword")+body;
            var catalog=LocalEquipmentCraftCatalog.Parse(texts,indices);catalog.Prepare([101]);Check.True(catalog.FindSelection(101) is null);
        }
        {
            var(texts,indices)=Fixture();indices["equipment"]=new Dictionary<long,string>(indices["equipment"]){{101,"equipment/101.equ"}};
            texts["equipment/101.equ"]=Equipment("change epic","[weapon]","ssword",Lane(1,100))+Import(100,"100.equ");
            var catalog=LocalEquipmentCraftCatalog.Parse(texts,indices);catalog.Prepare([101]);Check.True(catalog.FindSelection(101) is null);
        }
        {
            var(texts,indices)=Fixture();var equipment=new Dictionary<long,string>(indices["equipment"]);indices["equipment"]=equipment;
            for(uint id=101;id<=110;id++)
            {
                equipment.Add(id,$"equipment/{id}.equ");uint next=id==110?100:id+1;
                texts[$"equipment/{id}.equ"]=EquipmentMetadata("[weapon]","ssword")+Import(next,$"{next}.equ");
            }
            var catalog=LocalEquipmentCraftCatalog.Parse(texts,indices);catalog.Prepare([101]);Check.True(catalog.FindSelection(101) is null);
            // A two-node cycle is refused independently of the depth ceiling.
            texts["equipment/102.equ"]=EquipmentMetadata("[weapon]","ssword")+Import(101,"101.equ");
            catalog=LocalEquipmentCraftCatalog.Parse(texts,indices);catalog.Prepare([101]);Check.True(catalog.FindSelection(101) is null);
        }
        {
            var(texts,indices)=Fixture();texts.Remove("equipment/100.equ");
            texts["equipment/101.equ"]=EquipmentMetadata("[weapon]","ssword")+Import(100,"100.equ");
            texts["list/equipment.lst"]="100 `equipment/100.equ` 101 `equipment/101.equ`\n";
            texts["list/stackable.lst"]="490709590 `stackable/490709590.stk` 490709415 `stackable/490709415.stk` 490023505 `stackable/490023505.stk`\n";
            var entries=texts.Select(row=>(row.Key,System.Text.Encoding.UTF8.GetBytes(row.Value),0)).ToArray();
            string source=ResourceCacheTests.Write("selection-import-missing-source",entries);
            using var provider=new PvfResourceProvider(source);var catalog=new LocalEquipmentCraftCatalog(provider);
            Check.Throws<FileNotFoundException>(()=>catalog.Prepare([101]));Check.True(catalog.FindSelection(101) is null);
        }
    }

    private static string Lane(int list,int ability,string? condition=null,int level=0)=>
        $"[change ability info]\n[key]\n{list} {ability}\n"+(condition is null?"":$"[condition]\n`{condition}` {level}\n")+"[/change ability info]\n";
    private static string EquipmentMetadata(string slot,string weapon)=>
        $"[equipment type]\n`{slot}` 1\n[sub type]\n0\n[item group name]\n`{weapon}`\n[minimum level]\n100\n[grade]\n106\n[rarity]\n4\n[attach type]\n`[trade]`\n[value]\n1000\n";
    private static string Equipment(string type,string slot,string weapon,string lanes)=>
        EquipmentMetadata(slot,weapon)+$"[change ability type]\n`{type}`\n"+lanes;
    private static string Import(uint id,string path)=>$"[import ability script]\n{id} `{path}`\n";
    private static string Leaf(string text)=>$"[parameter]\n[parameter basic explain]\n`{text}`\n[parameter detail explain]\n`{text} detail`\n[/parameter]\n";
    private static string Info(string type,string body)=>$"[info]\n[change ability type]\n`{type}`\n{body}[/info]\n";
    private static string Pool(string family,string body,string tag="option")=>$"[{tag}]\n`{family}` {body}\n[/{tag}]\n";
    private static (Dictionary<string,string>,Dictionary<string,IReadOnlyDictionary<long,string>>) Fixture()
    {
        var texts=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)
        {
            ["etc/upgrade.etc"]=EquipmentCraftResourceTests.UpgradeText(),
            ["etc/amplifyupgrade.etc"]=EquipmentCraftResourceTests.UpgradeText().Replace("`normal`","`amplify`",StringComparison.Ordinal)
                +"[amplification const]\n"+string.Join(' ',Enumerable.Repeat("0",128))+"\n",
            ["etc/upgrade_separate.etc"]=EquipmentCraftResourceTests.ForgeText(),
            ["etc/upgrade_remodel.etc"]="[table for remodel]\n1 35000 3037 5 0\n[/table for remodel]\n[notice]\n5\n[type]\n1 1 1 1 1 1 1 1 1 1 1 1 1\n"
                +"[cost weights by rarity]\n1 1 1 1 1 1 1 1\n[cost weights by rarity 100lv]\n1 1 1 1 1 1 1 1\n[cost]\n0 1 1\n[cost 100lv]\n1 1 1 1 1\n[cost weight by upgrade level]\n0 1 1\n",
            ["etc/disjoint.etc"]="[cube index]\n`[no element]` 3037 3037 3037 3037 3037 3037 3037 3037 3037 3037\n[cube creation const]\n100 1 1 1 1 1 1 1 1\n"
                +"[additional result]\n0 0 0 0 0 0 0 0\n[additional result const]\n0 0 0 0 0 0 0 0\n[additional result expand]\n0 0 0 0 0 0 0 0\n[additional result expand const]\n0 0 0 0 0 0 0 0\n[exclude additional result expand]\n[event result]\n",
            ["equipment/pricetable.tbl"]="[rate]\n500 300 200\n",
            ["etc/epicpieceinfo.etc"]="[equipment piece drop info]\n[piece list]\n999 900\n[/piece list]\n[/equipment piece drop info]\n",
            ["equipment/100.equ"]=Equipment("change epic","[weapon]","ssword",Lane(1,100)),
            ["etc/changeability/changeability.etc"]=Info("change epic",Pool("weapon","1 0 100 0 1 1 1 400000 1 4 9 600000")
                +"[material item]\n`[weapon]` 2 10319615 165 0 20000\n[/material item]\n[master material item]\n`[weapon]` 2 10319635 13 0 300000\n[/master material item]\n"
                +"[max ability material item]\n`[weapon]` 1 490709590 1 `[weapon]` 1 490709415 1 `[weapon]` 1 490023505 1\n[/max ability material item]\n"
                +"[select material item]\n`[weapon]` 2 10319635 2 0 100000\n[/select material item]\n[transfer material item]\n`[weapon]` 1 0 100000\n[/transfer material item]\n"),
            ["etc/changeability/changeability.lst"]="1 `ChangeAbility/one.lst`\n",
            ["etc/changeability/changeability/one.lst"]="100 `default.etc` 1 `low.etc` 9 `maximum.etc`\n",
            ["etc/changeability/changeability/default.etc"]=Leaf("default"),
            ["etc/changeability/changeability/low.etc"]=Leaf("low"),
            ["etc/changeability/changeability/high.etc"]=Leaf("high"),
            ["etc/changeability/changeability/maximum.etc"]=Leaf("maximum"),
        };
        foreach(uint id in new[]{490709590u,490709415u,490023505u})
            texts[$"stackable/{id}.stk"]="[stackable type]\n`[etc]` 0\n[action type]\n`[change to max ability]`\n[/action type]\n";
        return(texts,new(StringComparer.OrdinalIgnoreCase)
        {["equipment"]=new Dictionary<long,string>{{100,"equipment/100.equ"}},["stackable"]=new Dictionary<long,string>
            {{490709590,"stackable/490709590.stk"},{490709415,"stackable/490709415.stk"},{490023505,"stackable/490023505.stk"}}});
    }
}
