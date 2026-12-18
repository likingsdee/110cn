using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalSkillMasterTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("SkillMaster27 native +5 rank gate guild exclusion and two-page exact expiration refunds",Rules);
        yield return("SkillMaster27 expiry respects PVF maxima branch awakening and independent page refunds",Caps);
        yield return("PVF preparation cache restores skill definitions and rejections with current character grants",PreparationCache);
    }

    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {yield return("SkillMaster27 MySQL atomic purchase rollback renewal cold restore and expiry proof",Storage);}

    private static Task PreparationCache()
    {
        const string skill="[type]\n`[active]`\n[maximum level]\n5\n[purchase cost]\n3 5\n";
        const string initialSkill=skill+"[pre required skill]\n30 1\n[sp discount quest]\n200 1 2\n";
        string Create(string label,byte rank,bool advancement)=>ResourceCacheTests.Write(label,
            Entry("skill/skilllist.lst","0 `local.lst`\n"),Entry("skill/local.lst","10 `initial.skl`\n20 `unknown.skl`\n30 `advancement.skl`\n"),
            Entry("skill/initial.skl",initialSkill),Entry("skill/unknown.skl","[type]\n`[unknown]`\n"),Entry("skill/advancement.skl",skill),
            Entry("list/character.lst","0 `character/local.chr`\n"),Entry("character/local.chr",
                $"[initial value]\n[skill]\n10 {rank} 1\n[/skill]\n[growtype 1]\n[growtype 2]\n[skill]\n"
                +(advancement?"30 1 1\n":"")+"[/skill]\n[growtype name]\n`Base` `Branch`\n"));
        string source=Create("skill-preparation",1,true);
        string directory=Path.Combine(Program.Work,"skill-preparation-cache");
        PvfResourceProvider Open(string path)=>new(path,cacheDirectory:directory,sourceSha256:Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
        void CheckCatalog(PvfResourceProvider resources,byte rank,bool advancement)
        {
            var catalog=new LocalSkillCatalog(resources);
            Check.Equal(advancement?2:1,catalog.Prepare([0]));
            var definition=catalog.Get(0,10)!;
            Check.Equal(rank,definition.FreeLevel);Check.Equal(1,definition.RequiredLevel);
            Check.True(definition.Costs.SequenceEqual(new[]{3,5}));
            Check.Equal(new LocalSkillRequirement(30,1),definition.Prerequisites.Single());
            Check.Equal((ushort)200,definition.QuestDiscount!.QuestId);
            Check.True(definition.QuestDiscount.Amounts.SequenceEqual(new[]{1,2}));
            Check.Equal(new LocalLearnedSkill(10,rank,0),catalog.Initial(0).Single());
            Check.True(catalog.Get(0,20) is null);
            Check.Equal("job=0, id=20, path=skill/unknown.skl: Unknown or conflicting native skill type",catalog.Unsupported[(0,20)]);
            if(advancement)
            {
                Check.Equal(1,catalog.Get(0,30)!.RequiredLevel);
                Check.Equal(new LocalSkillRequirement(30,1),catalog.AdvancementGrants(0,1,1).Single());
            }
            else Check.True(catalog.Get(0,30) is null&&catalog.Unsupported.ContainsKey((0,30)));
        }
        using(var cold=Open(source))
        {
            CheckCatalog(cold,1,true);
            cold.FlushPreparationCache();
        }
        using(var warm=Open(source))
        {
            CheckCatalog(warm,1,true);
            Check.True(warm.PreparationCacheInfo is {Hits:3,Misses:0});
        }
        using(var changed=Open(Create("skill-preparation-changed",2,false)))
        {
            CheckCatalog(changed,2,false);
            Check.Equal(0L,changed.PreparationCacheInfo.Hits);
        }
        return Task.CompletedTask;
    }

    private static (string Path,byte[] Body,int Type) Entry(string path,string text)=>(path,Encoding.ASCII.GetBytes(text),0);

    internal static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 SkillMaster105771 source duration effect and refund explanation",Actual);}
    private static readonly DateTimeOffset Now=DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private sealed class Skills:ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>id switch
        {
            10=>new(id,true,20,2,[10],[],[],[],[],[10,20,30,40],[],0,new string('A',64)),
            20=>new(id,true,1,0,[1],[],[],[],[],[9],[new(10,3)],0,new string('B',64)),
            30=>new(id,true,30,0,[1],[],[],[],[],[99],[],1,new string('C',64)),
            40=>new LocalSkillDefinition(id,true,25,0,[1],[],[],[],[],[1],[],0,new string('D',64)){GuildSkill=true},
            50=>new LocalSkillDefinition(id,true,25,0,[1],[],[],[],[],[0],[],0,new string('E',64),false){TpCosts=[3]},
            _=>null
        };
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
    }
    private sealed class Items:ILocalItemTemplates { public LocalItemTemplate? Get(uint id)=>null; }
    private sealed class CappedSkills:ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)
        {
            var definition=new LocalSkillDefinition(id,true,1,0,[10],[],[],[],[],[10,20,30,40],[],0,new string('F',64));
            return id switch
            {
                60=>definition with {Interval=2,Maximum=[2]},
                61=>definition with {Maximum=[2]},
                62=>definition with {GrowMaximum=[0,2,4]},
                63=>definition with {GrowMaximum=[1],SecondMaximum=[0,0,0,3,5,6,0,0,0,0,0,0,0,0,0,0,0,0]},
                64=>definition with {ThirdAwakeningRequirements=ImmutableDictionary<int,bool>.Empty.Add(2,true)},
                65=>definition with {Maximum=[2],OrdinarySp=false,Costs=[0],TpCosts=[1,2,3,4]},
                _=>null
            };
        }
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
    }
    private static Task Caps()
    {
        var skills=new CappedSkills();
        var profile=Profile() with {
            Skills=[new(60,4,0),new(61,3,1),new(62,4,2),new(63,4,3),new(64,2,4),new(65,4,5)],
            Progression=Profile().Progression with {GrowType=0x11},
            SkillStyles=new(1,new([new(60,3,0),new(61,3,1),new(62,3,2),new(63,3,3),new(64,1,4),new(65,3,5)],7,2))};
        var c=new LocalCharacter(1,0,"caps",0,22,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""){Gameplay=profile};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c){Premium=new(0,Now.ToUnixTimeSeconds())};
        var result=LocalSkillMasterRules.Expire(account,profile,skills,Now);
        Check.Equal((ushort)251,result.Progression.Sp);Check.Equal((ushort)12,result.Progression.Tp);
        Check.Equal((ushort)107,result.SkillStyles!.Other.Sp);Check.Equal((ushort)5,result.SkillStyles.Other.Tp);
        foreach(var page in new[]{result.Skills,result.SkillStyles.Other.Skills})
        {
            foreach(ushort id in new ushort[]{60,61,62,65})Check.Equal((byte)2,page.Single(s=>s.Id==id).Level);
            Check.Equal((byte)3,page.Single(s=>s.Id==63).Level);Check.True(page.All(s=>s.Id!=64));
        }
        Check.Equal((byte)1,result.SkillStyles.Active);Check.Equal(profile.DuelSkills,result.DuelSkills);
        Check.True(ReferenceEquals(result,LocalSkillMasterRules.Expire(account,result,skills,Now)));
        // The same saved ranks must follow the actual branch and awakening stage,
        // including a satisfied availability gate, rather than a fixed global cap.
        foreach(var (id,grow,rank,keep,refund) in new (ushort,byte,byte,byte,ushort)[]{
            (62,0x02,4,4,0),(63,0x01,4,1,90),(63,0x21,6,5,40),(64,0x31,2,2,0)})
        {
            var single=profile with {Skills=[new(id,rank,0)],SkillStyles=null,
                Progression=profile.Progression with {GrowType=grow,Sp=0}};
            var capped=LocalSkillMasterRules.Expire(account,single,skills,Now);
            Check.Equal(keep,capped.Skills.Single().Level);Check.Equal(refund,capped.Progression.Sp);
        }
        return Task.CompletedTask;
    }
    private sealed class Shop:ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter c,uint id)=>id==LocalPremiumRules.SkillMasterCommodity
            ?new(id,LocalPremiumRules.SkillMasterTemplateId,1,0){Gold=LocalPremiumRules.SkillMasterGold,
                Premium=new(27,LocalPremiumRules.Duration,LocalPremiumRules.SkillMasterSourceHash)}:throw new InvalidDataException();
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new InvalidDataException();
        public uint SalePrice(uint id)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint id,Random? random=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint n)=>throw new InvalidDataException();
    }
    private static LocalGameplayProfile Profile()=>new([new(10,4,0),new(20,1,1),new(30,1,2),new(50,1,3)],
        new(0,11,5,0,156,156,0,100,80),LocalQuestState.Empty,true)
        {SkillStyles=new(0,new([new(10,3,8)],7,2)),DuelSkills=new([new(10,4,9)],17,4)};
    private static Task Rules()
    {
        var skills=new Skills();var profile=Profile();
        var c=new LocalCharacter(1,0,"master",0,22,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""){Gameplay=profile};
        var a=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c){Premium=new(0,Now.ToUnixTimeSeconds()+1)};
        Check.Equal(4,skills.Get(0,10)!.Cap(22,0,true));Check.Equal(2,skills.Get(0,10)!.Cap(22,0));
        Check.Equal(0,skills.Get(0,40)!.Cap(22,0,true));
        var blank=profile with {Skills=[],SkillStyles=null,Progression=profile.Progression with {Sp=500,Tp=10}};
        Check.Throws<LocalSkillRuleException>(()=>LocalSkillsRules.Train(0,22,blank,new(255,0,[new(10,4,false)]),skills));
        var learned=LocalSkillsRules.Train(0,22,blank,new(255,0,[new(10,4,false)]),skills,true);
        Check.Equal((ushort)400,learned.Sp);Check.Equal((byte)4,learned.Skills.Single().Level);
        Check.Throws<LocalSkillRuleException>(()=>LocalSkillsRules.Train(0,22,blank,new(255,0,[new(40,1,false)]),skills,true));
        Check.True(ReferenceEquals(profile,LocalSkillMasterRules.Expire(a,profile,skills,Now)));
        Check.True(ReferenceEquals(profile,LocalSkillMasterRules.Expire(a with {Premium=LocalAccountPremium.Empty},profile,skills,Now)));
        a=a with {Premium=new(123,Now.ToUnixTimeSeconds())};
        var result=LocalSkillMasterRules.Expire(a,profile,skills,Now);
        Check.Equal((ushort)90,result.Progression.Sp);Check.Equal((ushort)8,result.Progression.Tp);
        Check.Equal((byte)2,result.Skills.Single(s=>s.Id==10).Level);Check.True(result.Skills.All(s=>s.Id!=20&&s.Id!=50));
        Check.Equal((byte)1,result.Skills.Single(s=>s.Id==30).Level);
        Check.Equal((ushort)37,result.SkillStyles!.Other.Sp);Check.Equal((byte)2,result.SkillStyles.Other.Skills.Single().Level);
        Check.Equal(profile.DuelSkills,result.DuelSkills);Check.True(ReferenceEquals(result,LocalSkillMasterRules.Expire(a,result,skills,Now)));
        // Reject malformed persisted page identities and page-local command locks.
        foreach(var invalid in new LocalSkillStyleState[] {
            profile.SkillStyles! with {Active=2},profile.SkillStyles! with {Other=null!},
            profile.SkillStyles! with {Other=profile.SkillStyles!.Other with {CommandLocks=[]}}})
            Check.Throws<InvalidDataException>(()=>LocalSkillMasterRules.Expire(a,profile with {SkillStyles=invalid},skills,Now));
        Check.Equal((byte)0,result.SkillStyles!.Active);
        Check.True(result.SkillStyles.Other.CommandLocks is null);
        LocalSkillMasterRules.ValidatePlan(a,c with {Gameplay=result},new(Now),skills);
        Check.Throws<InvalidDataException>(()=>LocalSkillMasterRules.ValidatePlan(a,c with {Gameplay=result,Level=23},new(Now),skills));
        Check.Bytes(Convert.FromHexString("02001B803A090000000000"),LocalPremiumPackets.Status(27,604800));
        var view=new LocalCharacterView(1,"master",0,22,0,1,new byte[92],true);
        byte[] select=LocalEntryPackets.Select(view,conquerorRemaining:1,skillMasterRemaining:604800);
        Check.Equal((byte)2,select[17]);Check.Bytes(Convert.FromHexString("1601000000000000001B803A090000000000"),select.AsSpan(18,18).ToArray());
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();var shop=new Shop();var skills=new Skills();
        var store=(MySqlStateStore)f.EntryStore;
        using(var fund=await store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:20_000_000-f.Assets.Gold)),default))
        {fund.Commit();f.Account=fund.ProposedAccount;f.Assets=fund.ProposedAssets;}
        var request=new LocalPremiumPurchase([new(LocalPremiumRules.SkillMasterCommodity,0,255,255)],Now);
        var next=LocalPremiumRules.Plan(f.Account,f.Assets,request,shop);string initial=await f.ReadFactsAsync();
        using(var rollback=await store.PreparePremiumAsync(f.Account,f.Assets,next,request,shop,default)){}
        Check.Equal(initial,await f.ReadFactsAsync());
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_skill_master BEFORE INSERT ON local_account_premium FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='skill master rollback'");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
            {using var failed=await store.PreparePremiumAsync(f.Account,f.Assets,next,request,shop,default);});
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_skill_master");}
        Check.Equal(initial,await f.ReadFactsAsync());
        Check.Equal(LocalAccountPremium.Empty,(await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Premium);
        Check.True(LocalItemRules.SameAssets(f.Assets,await store.ReadAssetsAsync(f.Account,default)));
        using(var paid=await store.PreparePremiumAsync(f.Account,f.Assets,next,request,shop,default))
        {paid.Commit();f.Account=paid.ProposedAccount;f.Assets=paid.ProposedAssets;}
        Check.Equal(16_000_000L,f.Assets.Gold);Check.Equal(Now.ToUnixTimeSeconds()+604800,f.Account.Premium.SkillMasterExpiresAt);
        Check.Equal(0L,f.Account.Premium.ConquerorExpiresAt);await f.Reconnect(Guid.NewGuid());
        Check.Equal(Now.ToUnixTimeSeconds()+604800,f.Account.Premium.SkillMasterExpiresAt);
        var renewal=LocalPremiumRules.Plan(f.Account,f.Assets,request,shop);
        Check.Equal(Now.ToUnixTimeSeconds()+1209600,renewal.Premium.SkillMasterExpiresAt);
        // Seed saved over-cap ranks as original UTF-8 bytes in the isolated fixture.
        await f.ExecuteMySqlAsync("UPDATE local_entry_characters SET gameplay_json=0x"+Convert.ToHexString(JsonSerializer.SerializeToUtf8Bytes(Profile())));
        await f.Reconnect(Guid.NewGuid());var expiry=new LocalSkillMasterExpiry(Now.AddSeconds(604800));
        var refunded=f.Account.Selected! with {Gameplay=LocalSkillMasterRules.Expire(f.Account,f.Account.Selected.Gameplay,skills,expiry.CheckedAt)};
        string pending=await f.ReadFactsAsync();
        using(var rollback=await store.PrepareSkillMasterExpiryAsync(f.Account,f.Assets,refunded,expiry,skills,default)){}
        Check.Equal(pending,await f.ReadFactsAsync());
        try{using var bad=await store.PrepareSkillMasterExpiryAsync(f.Account,f.Assets,refunded with {Level=23},expiry,skills,default);throw new Exception("Forged refund accepted");}
        catch(InvalidDataException){}
        using(var write=await store.PrepareSkillMasterExpiryAsync(f.Account,f.Assets,refunded,expiry,skills,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal((ushort)90,f.Account.Selected!.Gameplay.Progression.Sp);
        Check.Equal((ushort)8,f.Account.Selected.Gameplay.Progression.Tp);
        string done=await f.ReadFactsAsync();var revision=f.Account.Selected.Revision;
        using(var replay=await store.PrepareSkillMasterExpiryAsync(f.Account,f.Assets,f.Account.Selected,expiry,skills,default))
        {replay.Commit();Check.Equal(revision,replay.ProposedAccount.Selected!.Revision);}
        Check.Equal(done,await f.ReadFactsAsync());await f.Reconnect(Guid.NewGuid());Check.Equal((ushort)37,f.Account.Selected!.Gameplay.SkillStyles!.Other.Sp);
        Check.Equal((ushort)2,f.Account.Selected.Gameplay.SkillStyles.Other.Tp);
        Check.Equal((ushort)8,f.Account.Selected.Gameplay.Progression.Tp);
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(resources);catalog.Prepare();
        var c=new LocalCharacter(1,0,"master",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        var offer=catalog.ResolveCash(c,105771);LocalPremiumRules.RequireOffer(offer);
        Check.Equal(27,offer.Premium!.Type);Check.Equal(604800u,offer.Premium.Seconds);Check.Equal(4_000_000u,offer.Gold);
        Check.True(!catalog.TemplateIds.Contains(490706834));
        string text=resources.ReadCommerceText("stackable/cash/chn_490706834.stk");
        Check.True(text.Contains("返还成SP",StringComparison.Ordinal)&&text.Contains("重新登录",StringComparison.Ordinal));
        return Task.CompletedTask;
    }
}
