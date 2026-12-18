using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class WeiyangCompassBoxResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Weiyang first compass box parses original booster grammar without ordinary compass admission",Facts);
        yield return ("Weiyang first compass box catalog publishes atomically and rejects unknown child creation facts",Atomic);
        yield return ("Weiyang outer gifts acquire intact range compass boxes without flattening their future contents",Nested);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return ("Actual PVF graded and range compass boxes preserve every registered candidate and draw count",Actual);}
    private const string Source="""
        [name]
        `Synthetic first compass box`
        [grade]
        1
        [rarity]
        3
        [usable job]
        `[all]`
        [/usable job]
        [attach type]
        `[account]`
        [minimum level]
        1
        [price]
        100000
        [stackable type]
        `[booster]` 0
        [booster info]
        [etc]
        1 101 25000 1 102 25000 1 103 25000 1 104 25000 1
        [/etc]
        [/booster info]
        """;
    private sealed class Catalog:ILocalWeiyangAssetCatalog,ILocalWeiyangDungeonCatalog
    {
        public bool Missing;public string Hash=>new('A',64);
        public LocalItemTemplate? Get(uint id)=>id is >=101 and <=104&&(!Missing||id!=104)?new(id,LocalItemKind.WeiyangCompass,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,Hash)
            {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,2,"[account]",1,201)}:null;
        public ImmutableArray<LocalWeiyangCompassTemplate> Compasses=>Enumerable.Range(101,4).Select(id=>new LocalWeiyangCompassTemplate((uint)id,201,1,0,1,[],new("synthetic.stk",Hash))).ToImmutableArray();
        public ImmutableArray<LocalWeiyangFloorResource> Floors=>[];public ImmutableArray<LocalWeiyangDungeonResource> Dungeons=>[];public ImmutableArray<LocalWeiyangBuffResource> Buffs=>[];
        public LocalWeiyangCompassTemplate? GetCompassTemplate(uint id)=>Compasses.FirstOrDefault(c=>c.ItemId==id);
        public LocalWeiyangFloorResource? GetFloor(byte floor)=>null;public LocalWeiyangDungeonResource? GetDungeonResource(uint dungeon)=>null;
        public LocalWeiyangDropResources? GetDropResources(byte floor)=>null;public LocalWeiyangBuffResource? GetBuff(int id)=>null;
    }
    private static LocalWeiyangCompassBoxResourceText Text(string text=Source)=>new("stackable/synthetic.stk",text,new('A',64));
    private static Task Facts()
    {
        var c=new Catalog();var box=LocalWeiyangCompassBoxCatalog.Parse(490015913,Text(),c,c);
        Check.Equal(490015913u,box.Gift.Template.TemplateId);Check.Equal(LocalItemKind.Stackable,box.Gift.Template.Kind);Check.Equal((ushort)65,box.Gift.Template.FirstBagSlot);
        Check.Equal((ushort)160,box.Gift.RequestOpcode);Check.Equal(4,box.Gift.RandomPools.Single().Entries.Length);
        Check.True(box.Gift.RandomPools.Single().Entries.All(e=>e.Weight==25000&&e.Reward.Count==1&&e.Reward.AttachType==5&&e.Reward.Template!.Kind==LocalItemKind.WeiyangCompass));
        var priced=LocalWeiyangCompassBoxCatalog.Parse(490017338,Text(Source+"\n[need material]\n1001 20\n[/need material]\n"),c,c);
        Check.True(priced.Gift.Materials.IsEmpty,"NPC purchase material is not a second charge for opening an owned box");
        Check.Throws<InvalidDataException>(()=>LocalWeiyangCompassBoxCatalog.Parse(490015913,Text(Source.Replace("104 25000 1","104 0 1")),c,c));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangCompassBoxCatalog.Parse(490015913,Text(Source.Replace("104 25000 1","104 25000 2")),c,c));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangCompassBoxCatalog.Parse(490015913,Text(Source.Replace("[/etc]","[/bad]")),c,c));
        return Task.CompletedTask;
    }
    private static Task Atomic()
    {
        var facts=new Catalog();int reads=0;bool broken=true;
        var catalog=new LocalWeiyangCompassBoxCatalog(id=>{reads++;return Text(broken&&id==490016662?Source.Replace("104 25000 1","999 25000 1"):Source);},facts,facts);
        Check.Throws<InvalidDataException>(()=>catalog.Prepare());Check.Throws<InvalidOperationException>(()=>catalog.GetBox(490015913));
        broken=false;Check.Equal(37,catalog.Prepare());int done=reads;for(int i=0;i<10;i++){Check.True(catalog.GetBox(490015913) is not null);Check.True(catalog.GetBox(999) is null);}Check.Equal(done,reads);
        catalog.Prepare();Check.Equal(done,reads);facts.Missing=true;Check.Throws<InvalidDataException>(()=>LocalWeiyangCompassBoxCatalog.Parse(490015913,Text(),facts,facts));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF directory is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var odd=new LocalWeiyangOddCatalog(provider);var dungeons=new LocalWeiyangDungeonCatalog(provider);var templates=new LocalWeiyangAssetCatalog(provider,odd,dungeons);templates.Prepare();
        var catalog=new LocalWeiyangCompassBoxCatalog(provider,templates,dungeons);Check.Equal(37,catalog.Prepare());
        var gifts=new LocalPvfGiftBoxCatalog(provider);gifts.Prepare(LocalWeiyangCompassBoxCatalog.TemplateIds);provider.Dispose();
        foreach(uint id in LocalWeiyangCompassBoxCatalog.TemplateIds)
        {
            var box=catalog.GetBox(id)!;Check.Equal(id,box.Gift.Template.TemplateId);Check.True(box.Gift.Template.PvfGiftItem);
            var pools=box.Gift.RandomPools;var entries=pools.SelectMany(p=>p.Entries).ToArray();
            if(id is 490015913 or 490016662)
                Check.True(entries.Select(e=>e.Reward.TemplateId).SequenceEqual(new uint[]{490015177,490015182,490015187,490015192}));
            byte attach=id is 490708842 or 490709358?(byte)8:(byte)5;
            Check.True(entries.All(e=>e.Weight>0&&e.Reward.AttachType==attach&&e.Reward.Count==1&&e.Reward.Template!.Weiyang!.Floor is >=1 and <=18));
            int count=pools.Sum(p=>p.DrawCount);
            Check.Equal(id switch{490017502 or 490017503 or 490017504 or 490707519 or 490708127=>3,490017703 or 490017717=>5,
                490017505 or 490017506 or 490017507 or 490017704=>10,_=>1},count);
            Check.True(box.Gift.Materials.IsEmpty);
            var sourceTemplate=gifts.Templates[id];
            Check.True(LocalItemRules.SameBoxSourceTemplate(sourceTemplate,box.Gift.Template),"Nested gift acquisition must remain compatible with its dedicated opening owner");
            uint sourceCount=Math.Min(2U,sourceTemplate.StackLimit);
            var at=DateTimeOffset.UtcNow;var grant=LocalGiftBoxRules.Grant(sourceTemplate,sourceCount,at);
            var profile=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=100}};
            var character=new LocalCharacter(1,0,"ACTUAL",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),125,0,100,100,5,0,new('A',64)){Gameplay=profile};
            var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
            var before=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[])
                {Items=[new(Guid.NewGuid(),sourceTemplate,sourceCount,0,65,grant.Attributes,grant.Raw119,[])]};
            var command=new LocalCashPackageOpenCommand(1,65){RequestOpcode=160,RandomRequest=true,Body=ImmutableArray.Create<byte>(65,0,1,0,0,0)};
            var recipe=LocalWeiyangCompassBoxRules.Generate(account,before,command,catalog,dungeons,at,_=>0);
            var plan=LocalWeiyangCompassBoxRules.Plan(account,before,command,recipe,catalog,dungeons,templates,at);
            Check.Equal(count,plan.Assets.Items.Count(r=>r.Location==48));
            Check.True(plan.Assets.Items.Where(r=>r.Location==48).All(r=>r.Template.Weiyang!.AccountAfterFirstTrade==(attach==8)&&r.Attributes.Binding==0));
            Check.Equal(sourceCount-1,plan.Assets.Items.SingleOrDefault(r=>r.Location==0)?.Count??0);
            LocalWeiyangCompassBoxRules.Validate(account,before,plan,catalog,dungeons,templates);
        }
        return Task.CompletedTask;
    }
}
