using System.Collections.Immutable;
using Serve100.Game;
namespace Serve100.Tests;

// Pure synthetic typed/layout inputs with frozen actual Hard component metadata.
// This fixture is not a provider read or an export of full executable source.
internal static class SirocoHardGateResourceFixture
{
    internal const string RulePath="Etc/Raid/Siroco/Siroco.etc";
    internal static readonly StageArchiveIdentity Archive=new("5480B0C2985738A3923169B24B946D98F738D881C62F254B9D9124068A209542",302359282);
    internal sealed record Spec(uint Dungeon,uint Map,uint Code,string DgnPath,string DgnHash,string SourceHash,string LayoutHash,string MapPath,string MapHash,string MobPath,string MobHash);
    internal static readonly Spec[] Specs=[
        new(100000343U,100001341U,109011816U,"Dungeon/KContents2/Siroco_raid_hard_CHN/Phase1/100000231_Broken_Door_1.dgn","2EB49D5A534123F5B1A404D8024C9FC4D6E8D9DE178B4CA4315BAFE98784926B","E67C4D1A4C8FA96E44C97A4A16FBEF1A7958C1881AEEF737632E882CFA23BE44","D7826CAD0897C45D4121D45ABA46F82E4F2AD50F9B2FAB167CB3EC4D368620DE","Map/KContents2/Siroco_raid_hard_CHN/Phase1/BrokenDoor/100000231_100000713_(3,0).map","4CCDF74EAD6CA04656773EDD4103214E74954E7A1A8D9B245EA68D7F01E2275B","Monster/KContents2/Siroco_raid_hard_CHN/Phase1/Boss/Nameless_Gate_Keeper_MK2/Nameless_Gate_Keeper_0.mob","0ED855DA87D565D3F540E405B579EE19A288AE29AA4556A04CE4B0AE8A624E8E"),
        new(100000344U,100001345U,109011817U,"Dungeon/KContents2/Siroco_raid_hard_CHN/Phase1/100000232_Broken_Door_2.dgn","F5E680E065BA759A9148A751A21F7296CA356AA085BC6E3A17A72DBC11D32008","101AFA7E7FAE0FFD4B2304857A19458970A46FFA812EFDD4BCE9CAF5A93D1CB6","6D592EFAC17971C433570611C1851F59C4D2B3C9C4B9AED189B9E73C278D012F","Map/KContents2/Siroco_raid_hard_CHN/Phase1/BrokenDoor/100000231_100000713_(3,0)_2.map","5DBC1A5330B129DADDDB0D9CED802EDB2B51412D779800462EEABFD6B34E5D9B","Monster/KContents2/Siroco_raid_hard_CHN/Phase1/Boss/Nameless_Gate_Keeper_MK2/Nameless_Gate_Keeper_1.mob","C843C33B1F489A403ED87FA6E7FAF6E7C2585F5D080C3DFCE05B9F727131D027"),
        new(100000345U,100001346U,109011818U,"Dungeon/KContents2/Siroco_raid_hard_CHN/Phase1/100000233_Broken_Door_3.dgn","FBE202979B406F69FF0BDA3F768BA78B6DD7D338E4F6CEBCB52018C9B8E58F5D","D8074332DF37914455CFEB80B3B7149450BE0FC73925F08A483C68F03A10E1BC","4FA5EE5B9E08BDF30C29EE0532249FE6FA5D5266E4EA3344AE008A74B628F0C7","Map/KContents2/Siroco_raid_hard_CHN/Phase1/BrokenDoor/100000231_100000713_(3,0)_3.map","68EEA03F9EEC76257302ED0CF19C3BE531B06AF52B6B31352413722B88D139E2","Monster/KContents2/Siroco_raid_hard_CHN/Phase1/Boss/Nameless_Gate_Keeper_MK2/Nameless_Gate_Keeper_2.mob","CFC6CFF6EC597E0237FF9E8AB20CC48820E09D1916F99A899F81AD20D26A5833"),
        new(100000346U,100001347U,109011819U,"Dungeon/KContents2/Siroco_raid_hard_CHN/Phase1/100000234_Broken_Door_4.dgn","FD0E0B233301D09B1E5CE2B62BBD6FB1314F8B2E1E6F36CA05E4401A0BCB946B","04E24CD57B2771EAE004937B5D437CA78ED718C632AD53D43C13672385CB8D72","EFB448952857361E35FF8DF421AF191D9D19C93E758100CDC6723D76FF065BD7","Map/KContents2/Siroco_raid_hard_CHN/Phase1/BrokenDoor/100000231_100000713_(3,0)_4.map","FD097564A38C46711422F502851FB7B2836AE9A46C905B4A9DF776C6471385C3","Monster/KContents2/Siroco_raid_hard_CHN/Phase1/Boss/Nameless_Gate_Keeper_MK2/Nameless_Gate_Keeper_3.mob","DA1E5016DB9C0EE5EE293FB404AF8B27A55C527CC43080C6B7537098A46D13B0")];
    internal static readonly Dictionary<string,string> Acts=new(StringComparer.Ordinal)
    {
        ["Proc.act"]="69BD156C38CB0E886567794E87D47E616C91843F8B06C499DEE7AA06AD601463",
        ["Last.act"]="BDCFC5DBFECF8B29F0143C31C001D197F0E3817E922370DE0F86F6431BAE24C5",
        ["Etc_0_0.act"]="7D26CC3DF094D78E3746D547179848A49F0F3C0F788E7C7C80E6936637E60F95",
        ["Etc_1.act"]="1F1D25D132D7A7A7C0A986FCB440B4B9D71892F706FCF1AEF27307D1E6D50656",
        ["Etc_2.act"]="6233AF0EE4662DF8370F4D628977031D79EF4DEDF3CF76FCA68FB4EF0FD64855",
        ["Etc_3.act"]="5BE385E18F45AE71EB4C20CAB480B2D870E4CDD20B69CB150AE885E00E65C02A",
        ["Etc_0_1.act"]="54690542EAF273688F4A66D5914E18F3B7BF579137AFE96CACE3A048930C90C8",
        ["Etc_0_2.act"]="5C93E2781B4FCE6D75A8E0B91F0AEE6E54FE0C563959EAD33F15BB4B7378CA5A",
        ["Etc_0_3.act"]="D2838F8315435154C33BB499B8A90F59559D873E77B4A80C19C5C24E684EC839"
    };
    internal static (StageProgram Program,ImmutableArray<SirocoGateResourceInput> Inputs) Make()
    {
        var sy=ImmutableDictionary.CreateBuilder<string,StageSymbol>();
        void Symbol(int k,string n)=>sy.Add(n,new(k,n));
        Symbol(202,"REVIVAL BOSS MONSTER");
        for(int i=0;i<4;i++)
        {
            Symbol(203+i,$"GATE{i+1} KILL BOSS MONSTER");Symbol(232+i,$"GATE{i+1} OBJECT");
            Symbol(50+i,$"{100000231+i} DGN HP"); // actual Hard source reuses these names
        }
        StageSourceSpan[] declarations=[
            new(RulePath,3408,3424,"B4ACD374312791D38CEE65E535076E519243EAF54E8810485060B180D4C14496"),
            new(RulePath,3426,3442,"7CC7357BA5A05CFAB681D6DBAC193A2BD892A42DE5D184879ED4349AB6AA467B"),
            new(RulePath,3444,3460,"4198DC57D9C8E8BC63167B3D1613F15392C8D7CBB134087F472320C9643E420A"),
            new(RulePath,3462,3478,"4479458420A5C5AB6B91CBBA2230864BAAFCC3CAEE4D21B0B83469A96237DCF1")];
        var ds=Specs.Select((r,i)=>new StageDungeonDefinition(new((int)r.Dungeon),"gate of rule",
            new(sy[$"{100000231+i} DGN HP"],1),StageDungeonState.Open,1,null,null,6,null,declarations[i])).ToImmutableArray();
        var source=new StageResourceIdentity(RulePath,"B9F441E9441679F2729F46AA75A278BC0FA904E618301929480FC3AD9FD64A8A","699B36351A099E76876E1AC2FC56AACCCBD038BA16ED0CA33145682B6AAC3D1E",RulePath+".symbol","C95681C2566CBCC65CD380F262756F77CE0FD89E76A7495C19BCCC918E6E3B73","B104BCA8B55D1962D983DBFD50F87C81674C9AF94DDC5957A218FC40E10DF682"){Archive=Archive};
        var common=new StageCommonConfiguration(2,[2400,2400],null,300,3,[16,21,110,21],null,16,8,1,[83,2],300,[]);
        StageSourceSpan[] phases=[new(RulePath,3382,5178,"B63380F10E12E2E3E0E5B4BB8D07F9025B443B501063D2F824C624F78C0D17B6"),new(RulePath,5180,6828,"8FE89F153627DA10A84E293524BDFBABC48D5D28B7B6E500DC65ABB9C964884A")];
        StageDefinition Phase(byte n,ImmutableArray<StageDungeonDefinition> d)=>new(n,"synthetic",new("synthetic.img",0),2,d,[],[],[],[],[],ImmutableHashSet<StageMechanic>.Empty,phases[n]);
        var p=new StageProgram(6,source,sy.ToImmutable(),common,new(null,[],[],[],[],[]),[Phase(0,ds),Phase(1,[])],ImmutableHashSet<StageMechanic>.Empty){Mode=LocalRaidMode.Hard};
        SirocoBossResourceEvidence E(string path,string hash)=>new(Archive,path,hash);
        var inputs=Specs.Select((s,i)=>
        {
            var room=new LocalDungeonRoom(3,0,s.Map,[new(s.Code,135,3)]);
            var layout=new LocalDungeonDefinition(s.Dungeon,100,0,3,0,room){Rooms=[room],ResourceHash=s.LayoutHash,
                UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,EntryFatigueCost=0,RoomFatigueCost=0};
            var prepared=new LocalRaidDungeonDefinition(6,0,s.Dungeon,s.SourceHash,layout,null){Mode=LocalRaidMode.Hard};
            string root=s.MobPath[..(s.MobPath.LastIndexOf('/')+1)];
            string[] names=["Proc.act","Last.act",$"Etc_0_{i}.act","Etc_1.act","Etc_2.act","Etc_3.act"];
            return new SirocoGateResourceInput(prepared,E(s.DgnPath,s.DgnHash),E(s.MapPath,s.MapHash),E(s.MobPath,s.MobHash),
                names.Select(a=>new SirocoGateActionEvidence("Action/"+a,E(root+"Action/"+a,Acts[a]))).ToImmutableArray());
        }).ToImmutableArray();
        return(p,inputs);
    }
}
