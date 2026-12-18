using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

// Independent synthetic shop vectors. FullCases alone reads the actual PVF;
// neither resource path grants the runtime rescue qualification owned by Game.
internal static class OculusCommerceResourceTests
{
    private static readonly string Hash=new('A',64);
    private static readonly (uint Dungeon,uint Npc,uint Shop,uint Recovery)[] Bindings=
        [(100000007,100000277,100000075,10312870),(400000389,400001123,400000105,490015880),
         (100002669,100000277,100000075,10312870)];
    private static readonly uint[] NormalProducts=[10312869,10312870,10313330,10313331,10313949,10313638];
    private static readonly uint[] GuideProducts=[490015879,490015880,490015881,490015882,490015883];
    private static uint[] Supported(bool guide)=>guide?[490015880,490015881,490015882,490015883]:[10312870,10313330,10313331,10313949];
    private static LocalCharacter Character=>TownRouteCatalogTests.Character(100) with {Town=38,Area=0};

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Oculus commerce synthetic exact actual dungeon NPC shop edges expose only two recovery and six native stat products",Products);
        yield return("Oculus commerce wrong actual mode NPC shop and undeclared room cannot use static NPC placement",BindingsAndRooms);
        yield return("Oculus commerce exact item role dungeon click flag shop owner type and closed product grammar fail closed",ResourceFields);
        yield return("Oculus commerce PVF gold prices stay authoritative and unsupported prices products and material costs remain closed",Prices);
        yield return("Oculus commerce missing optional resources preserve old synthetic town catalogs and the independent other merchant",MissingResources);
        yield return("Oculus commerce native stat offers require their complete exact resource effect and keep other products available",StatProducts);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Oculus PVF binds both Nayu shops to three actual modes and exactly eight supported potion offers",ActualResources);}

    private static Task Products()
    {
        var catalog=Fixture();int count=catalog.Prepare();Check.Equal(count,catalog.Prepare());
        foreach(var binding in Bindings)
        {
            var dungeon=Dungeon(binding.Dungeon);var room=dungeon.Start;
            Check.True(room.NpcTemplates.IsEmpty);
            uint[] supported=Supported(binding.Npc==400001123);
            foreach(uint id in supported)
            for(byte job=0;job<16;job++)
            {
                var offer=catalog.ResolveDungeonNpc(Character with {Job=job},dungeon,room,binding.Npc,binding.Shop,id);
                Check.Equal(id,offer.TemplateId);Check.Equal(5000U,offer.UnitPrice);
                Check.True(!offer.Equipment&&offer.Materials.IsEmpty);
            }
            foreach(uint id in NormalProducts.Concat(GuideProducts).Except(supported))
                Check.Throws<InvalidDataException>(()=>catalog.ResolveDungeonNpc(Character,dungeon,room,binding.Npc,binding.Shop,id));
            Check.Throws<InvalidDataException>(()=>catalog.RequireNpc(Character,binding.Npc));
            Check.Throws<InvalidDataException>(()=>catalog.RequireSale(Character,binding.Npc,binding.Shop));
        }
        Check.True(Supported(false).Concat(Supported(true)).All(id=>catalog.TemplateIds.Contains(id)));
        Check.True(!NormalProducts.Concat(GuideProducts).Except(Supported(false).Concat(Supported(true))).Any(id=>catalog.TemplateIds.Contains(id)));
        // Existing town commerce still follows its original role and job list.
        Check.Equal(5U,catalog.ResolveNpc(Character,1,2,10).UnitPrice);
        return Task.CompletedTask;
    }

    private static Task BindingsAndRooms()
    {
        var catalog=Fixture();
        foreach(var binding in Bindings)
        {
            var dungeon=Dungeon(binding.Dungeon);var room=dungeon.Start;
            catalog.RequireDungeonShop(Character,dungeon,room,binding.Npc,binding.Shop);
            foreach(uint id in new uint[]{6,100000179,100000007,400000389,100002669}.Where(id=>id!=binding.Dungeon))
            {
                bool sharedNormal=binding.Npc==100000277&&(id is 100000007 or 100002669);
                var changed=Dungeon(id,staticNpc:binding.Npc);
                if(sharedNormal)catalog.RequireDungeonShop(Character,changed,changed.Start,binding.Npc,binding.Shop);
                else Check.Throws<InvalidDataException>(()=>catalog.RequireDungeonShop(Character,changed,changed.Start,binding.Npc,binding.Shop));
            }
            foreach(var (npc,shop) in new (uint,uint)[]{(binding.Npc+1,binding.Shop),(binding.Npc,binding.Shop+1),
                (100000277,400000105),(400001123,100000075)})
            {
                var declared=Dungeon(binding.Dungeon,staticNpc:npc);
                Check.Throws<InvalidDataException>(()=>catalog.RequireDungeonShop(Character,declared,declared.Start,npc,shop));
            }
            foreach(var absent in new[]{room with {MapId=room.MapId+1},room with {X=1},room with {Y=1}})
                Check.Throws<InvalidDataException>(()=>catalog.RequireDungeonShop(Character,dungeon,absent,binding.Npc,binding.Shop));
            foreach(string hash in new[]{""," "})
                Check.Throws<InvalidDataException>(()=>catalog.RequireDungeonShop(Character,dungeon with {ResourceHash=hash},room,binding.Npc,binding.Shop));
        }
        return Task.CompletedTask;
    }

    private static Task ResourceFields()
    {
        foreach(bool guide in new[]{false,true})
        {
            var binding=Bindings[guide?1:0];string npc=NpcPath(guide),shop=ShopPath(guide);
            var changes=new Action<Dictionary<string,string>>[]
            {
                t=>t[npc]=t[npc].Replace("[item shop]","[simple shop]"),
                t=>t[npc]=t[npc].Replace(binding.Shop.ToString(),(binding.Shop+1).ToString()),
                t=>t[npc]=t[npc].Replace("[/role]","`[disjoint item]` 0\n[/role]"),
                t=>t[npc]=t[npc].Replace("[/role]\n",""),
                t=>t[npc]+="[role]\n`[item shop]` "+binding.Shop+"\n[/role]\n",
                t=>t[npc]=t[npc].Replace("[enable click in dungeon]\n1","[enable click in dungeon]\n0"),
                t=>t[npc]=t[npc].Replace("[enable click in dungeon]\n1","[enable click in dungeon]\n1 0"),
                t=>t[npc]=t[npc].Replace("[enable click in dungeon]\n1\n",""),
                t=>t[npc]+="[enable click in dungeon]\n1\n",
                t=>t[shop]=t[shop].Replace(binding.Npc.ToString(),(binding.Npc+1).ToString()),
                t=>t[shop]+="[NPC]\n"+binding.Npc+"\n",
                t=>t[shop]=t[shop].Replace("[weapon shop]","[etc shop]"),
                t=>t[shop]+="[purchase limit]\n1\n",
                t=>t[shop]+="[phase]\n1\n",
                t=>t[shop]=t[shop].Replace("[/item list]","`material` 1\n[/item list]"),
                t=>t[shop]=t[shop].Replace("[/item list]\n",""),
                t=>t[shop]=t[shop].Replace("[/sell info]\n",""),
                t=>t[shop]+="[/item list]\n",
                t=>t[shop]+="[message]\n`unterminated\n"
            };
            foreach(var change in changes)
            {
                var catalog=Fixture((texts,_)=>change(texts));var dungeon=Dungeon(binding.Dungeon,staticNpc:binding.Npc);
                Check.Throws<InvalidDataException>(()=>catalog.RequireDungeonShop(Character,dungeon,dungeon.Start,binding.Npc,binding.Shop));
                // A malformed resource cannot disable the independent merchant.
                var other=Bindings[guide?0:1];var valid=Dungeon(other.Dungeon);
                Check.Equal(5000U,catalog.ResolveDungeonNpc(Character,valid,valid.Start,other.Npc,other.Shop,other.Recovery).UnitPrice);
            }
        }
        return Task.CompletedTask;
    }

    private static Task Prices()
    {
        foreach(bool guide in new[]{false,true})
        {
            var binding=Bindings[guide?1:0];var dungeon=Dungeon(binding.Dungeon);string item=ItemPath(binding.Recovery);
            var priced=Fixture((texts,_)=>texts[item]=texts[item].Replace("[price]\n5000","[price]\n6200"));
            Check.Equal(6200U,priced.ResolveDungeonNpc(Character,dungeon,dungeon.Start,binding.Npc,binding.Shop,binding.Recovery).UnitPrice);
            foreach(string price in new[]{"0","-1","1.5","4294967296","5000 1",""})
                Unavailable(Fixture((texts,_)=>texts[item]=texts[item].Replace("[price]\n5000","[price]\n"+price)));
            foreach(string suffix in new[]{"[price]\n5000\n","[purchase limit]\n1\n","[one a day]\n1\n",
                "[need material]\n3037 20\n","[currency]\n1\n"})
                Unavailable(Fixture((texts,_)=>texts[item]+=suffix));
            Unavailable(Fixture((_,indices)=>((Dictionary<long,string>)indices["equipment"])[binding.Recovery]=item));
            var noProduct=Fixture((texts,_)=>texts[ShopPath(guide)]=texts[ShopPath(guide)].Replace(binding.Recovery.ToString(),"10"));
            Unavailable(noProduct);

            void Unavailable(LocalCommerceCatalog catalog)
            {
                catalog.RequireDungeonShop(Character,dungeon,dungeon.Start,binding.Npc,binding.Shop);
                Check.Throws<InvalidDataException>(()=>catalog.ResolveDungeonNpc(Character,dungeon,dungeon.Start,binding.Npc,binding.Shop,binding.Recovery));
                Check.True(!catalog.TemplateIds.Contains(binding.Recovery));
            }
        }
        return Task.CompletedTask;
    }

    private static Task MissingResources()
    {
        var old=CommerceTests.FixtureCatalog();Check.Equal(5U,old.ResolveNpc(Character,1,2,10).UnitPrice);
        foreach(bool guide in new[]{false,true})
        {
            var binding=Bindings[guide?1:0];var dungeon=Dungeon(binding.Dungeon,staticNpc:binding.Npc);
            foreach(var change in new Action<Dictionary<string,string>,Dictionary<string,IReadOnlyDictionary<long,string>>>[]
            {
                (_,i)=>((Dictionary<long,string>)i["npc"]).Remove(binding.Npc),
                (_,i)=>((Dictionary<long,string>)i["itemshop"]).Remove(binding.Shop),
                (t,_)=>t.Remove(NpcPath(guide)),(t,_)=>t.Remove(ShopPath(guide))
            })
            {
                var catalog=Fixture(change);
                Check.Throws<InvalidDataException>(()=>catalog.RequireDungeonShop(Character,dungeon,dungeon.Start,binding.Npc,binding.Shop));
                Check.Equal(5U,catalog.ResolveNpc(Character,1,2,10).UnitPrice);
                var other=Bindings[guide?0:1];var otherDungeon=Dungeon(other.Dungeon);
                Check.Equal(5000U,catalog.ResolveDungeonNpc(Character,otherDungeon,otherDungeon.Start,other.Npc,other.Shop,other.Recovery).UnitPrice);
            }
            foreach(var change in new Action<Dictionary<string,string>,Dictionary<string,IReadOnlyDictionary<long,string>>>[]
            {(_,i)=>((Dictionary<long,string>)i["stackable"]).Remove(binding.Recovery),(t,_)=>t.Remove(ItemPath(binding.Recovery))})
            {
                var catalog=Fixture(change);catalog.RequireDungeonShop(Character,dungeon,dungeon.Start,binding.Npc,binding.Shop);
                Check.Throws<InvalidDataException>(()=>catalog.ResolveDungeonNpc(Character,dungeon,dungeon.Start,binding.Npc,binding.Shop,binding.Recovery));
            }
        }
        return Task.CompletedTask;
    }

    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var modes=new LocalOculusCatalog(resources);Check.Equal(3,modes.Prepare());
        var catalog=new LocalCommerceCatalog(resources);catalog.Prepare();
        var items=new LocalPvfItemTemplates(resources);items.Prepare(Supported(false).Concat(Supported(true)));
        foreach(var (mode,binding) in new[]{((ushort)0,Bindings[0]),((ushort)2,Bindings[1]),((ushort)6,Bindings[2])})
        {
            var definition=modes.Get(mode)!;Check.Equal(binding.Dungeon,definition.Dungeon.Id);Check.Equal(binding.Npc,definition.Rules.ShopNpcId);
            var room=definition.Dungeon.Start;
            foreach(uint id in Supported(mode==2))
            {
                var offer=catalog.ResolveDungeonNpc(Character,definition.Dungeon,room,binding.Npc,binding.Shop,id);
                Check.Equal(5000U,offer.UnitPrice);Check.True(!offer.Equipment&&offer.Materials.IsEmpty);
                var template=items.Get(id)!;Check.True(template.PvfGiftItem);Check.Equal(5U,template.StackLimit);
                Check.Equal((byte)4,template.WeeklyDeletionDay!.Value);
                Check.True(items.GetPotion(id)!.Dungeons.Contains(binding.Dungeon));
            }
            foreach(uint id in NormalProducts.Concat(GuideProducts).Except(Supported(mode==2)))
                Check.Throws<InvalidDataException>(()=>catalog.ResolveDungeonNpc(Character,definition.Dungeon,room,binding.Npc,binding.Shop,id));
            Check.Throws<InvalidDataException>(()=>catalog.RequireDungeonShop(Character,definition.Dungeon,room,
                mode==2?100000277U:400001123U,mode==2?100000075U:400000105U));
        }
        return Task.CompletedTask;
    }

    private static Task StatProducts()
    {
        foreach(var row in PotionTests.OculusStatCases)
        {
            bool guide=row.Id>=400000000;var binding=Bindings[guide?1:0];var dungeon=Dungeon(binding.Dungeon);string item=ItemPath(row.Id);
            var priced=Fixture((texts,_)=>texts[item]=texts[item].Replace("[price]\n5000","[price]\n6200",StringComparison.Ordinal));
            Check.Equal(6200U,priced.ResolveDungeonNpc(Character,dungeon,dungeon.Start,binding.Npc,binding.Shop,row.Id).UnitPrice);
            foreach(var change in new Action<Dictionary<string,string>,Dictionary<string,IReadOnlyDictionary<long,string>>>[]
            {
                (texts,_)=>texts[item]=texts[item].Replace("`+`","`%`",StringComparison.Ordinal),
                (texts,_)=>texts[item]=texts[item].Replace("[/stat change]\n","",StringComparison.Ordinal),
                (texts,_)=>texts[item]=texts[item].Replace(" `myself`"," `party`",StringComparison.Ordinal),
                (texts,_)=>texts[item]=texts[item].Replace("[weekly delete item]\n4","[weekly delete item]\n6",StringComparison.Ordinal),
                (texts,_)=>texts[item]=row.Id==490015883?texts[item]+"[impossible contents]\n`ban redeemitem`\n[/impossible contents]\n"
                    :texts[item].Replace("[impossible contents]\n`ban redeemitem`\n[/impossible contents]\n","",StringComparison.Ordinal),
                (texts,_)=>texts[item]+="[purchase limit]\n1\n",(texts,_)=>texts[item]+="[price]\n5000\n",
                (texts,_)=>texts[item]=texts[item].Replace("[price]\n5000","[price]\n0",StringComparison.Ordinal),
                (_,indices)=>((Dictionary<long,string>)indices["equipment"])[row.Id]=item,
                (texts,_)=>texts.Remove(item),(_,indices)=>((Dictionary<long,string>)indices["stackable"]).Remove(row.Id)
            })
            {
                var catalog=Fixture(change);catalog.RequireDungeonShop(Character,dungeon,dungeon.Start,binding.Npc,binding.Shop);
                Check.Throws<InvalidDataException>(()=>catalog.ResolveDungeonNpc(Character,dungeon,dungeon.Start,binding.Npc,binding.Shop,row.Id));
                Check.True(!catalog.TemplateIds.Contains(row.Id));
                foreach(uint other in Supported(guide).Where(id=>id!=row.Id))
                    Check.Equal(5000U,catalog.ResolveDungeonNpc(Character,dungeon,dungeon.Start,binding.Npc,binding.Shop,other).UnitPrice);
            }
        }
        return Task.CompletedTask;
    }

    private static LocalDungeonDefinition Dungeon(uint id,uint staticNpc=0)
    {
        var room=new LocalDungeonRoom(0,0,700,[])
            {NpcTemplates=staticNpc==0?ImmutableHashSet<uint>.Empty:ImmutableHashSet.Create(staticNpc)};
        return new(id,100,0,0,0,room){Rooms=[room],ResourceHash=Hash,Difficulty=4,UsesOrdinaryRewards=false};
    }
    private static string NpcPath(bool guide)=>guide?"npc/guide-nayu.npc":"npc/normal-nayu.npc";
    private static string ShopPath(bool guide)=>guide?"itemshop/guide-nayu.shp":"itemshop/normal-nayu.shp";
    private static string ItemPath(uint item)=>"stackable/nayu-"+item+".stk";
    internal static LocalCommerceCatalog Fixture(Action<Dictionary<string,string>,Dictionary<string,IReadOnlyDictionary<long,string>>>? change=null)
        =>CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            foreach(bool guide in new[]{false,true})
            {
                var binding=Bindings[guide?1:0];
                ((Dictionary<long,string>)indices["npc"])[binding.Npc]=NpcPath(guide);
                ((Dictionary<long,string>)indices["itemshop"])[binding.Shop]=ShopPath(guide);
                texts[NpcPath(guide)]="[role]\n`[item shop]` "+binding.Shop+"\n[/role]\n[enable click in dungeon]\n1\n";
                texts[ShopPath(guide)]="[NPC]\n"+binding.Npc+"\n[type]\n`[weapon shop]`\n[sell info]\n[item list]\n"
                    +string.Join(" ",guide?GuideProducts:NormalProducts)+"\n[/item list]\n[/sell info]\n[message]\n`synthetic shop`\n";
                foreach(uint item in guide?GuideProducts:NormalProducts)
                {
                    ((Dictionary<long,string>)indices["stackable"])[item]=ItemPath(item);
                    texts[ItemPath(item)]="[price]\n5000\n[value]\n0\n[stackable type]\n`[waste]` 0\n";
                }
                texts[ItemPath(binding.Recovery)]+="[attach type]\n`[account]`\n[stack limit]\n5\n[weekly delete item]\n4\n"
                    +"[hp recovery]\n`%` 30 500 `myself`\n[mp recovery]\n`%` 30 500 `myself`\n";
                foreach(var row in PotionTests.OculusStatCases.Where(row=>(row.Id>=400000000)==guide))
                    texts[ItemPath(row.Id)]=PotionTests.OculusStatText(row.Id);
            }
            change?.Invoke(texts,indices);
        });
}
