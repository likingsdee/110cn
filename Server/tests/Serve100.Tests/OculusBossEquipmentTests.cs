using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class OculusBossEquipmentTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Oculus exclusive equipment intervals reject changed rarity weights quantities and missing mythology state",Refusals);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {yield return("Oculus mythology Boss drop SQL rollback replay pickup and cold load preserve all declared variant bytes",MythologyPickup);}
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Oculus equipment prepares Wisdom epic198 mythic35 PVF options and exact reference rate boundaries",Actual);}
    private static LocalItemTemplate Template=>new(100050897,LocalItemKind.Equipment,9,64,14,1,28,100,ushort.MaxValue,new('A',64))
        {WornSlotIsNative=true,MythologyHash=new('B',64),MythologyOptions=3};
    private static LocalOculusBossEquipmentPlan Mythic()=>new(LocalOculusBossEquipmentRules.Policy,new('C',64),100000,600,0,3,1,0,0,1,
        new LocalDungeonDropReward(0,Template,123,28){Mythology=new(new('B',64),3,7,9,10)});
    private sealed class Catalog:ILocalOculusBossEquipmentCatalog
    {
        public int Calls {get;private set;}
        public string Hash=>new('C',64);
        public LocalOculusBossEquipmentPlan Plan(Guid run,ushort actor,Func<uint,uint>? random=null){Calls++;return Mythic();}
    }
    private static async Task MythologyPickup()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,mySql:true);
        OculusBossDropTests.Configure(f);var catalog=new Catalog();f.BossEquipment=catalog;
        await f.EnterOwner();await OculusBossDropTests.FinalRoom(f,2);
        var account=f.Account;var before=f.Owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER abort_mythic BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='mythic rollback'
            """);
        try
        {
            Check.Equal(LocalDungeonCombatStatus.Rejected,(await OculusBossDropTests.Kill(f)).Result);Check.Equal(account,f.Account);
            Check.True(LocalItemRules.SameAssets(before,f.Owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER abort_mythic");}
        var death=await OculusBossDropTests.Kill(f);Check.Equal(LocalDungeonCombatStatus.Accepted,death.Result);
        var item=death.Drops.Single(drop=>drop.Reward.Template?.TemplateId==100050897);Check.Equal(Mythic().Reward,item.Reward);
        int calls=catalog.Calls;Check.Equal(LocalDungeonCombatStatus.Replay,(await OculusBossDropTests.Kill(f)).Result);Check.Equal(calls,catalog.Calls);
        Check.Equal(LocalDungeonPickupStatus.Accepted,(await OculusBossDropTests.Pickup(f,item.ObjectKey)).Result);
        var cold=await f.ColdMySqlStoreAsync();var actualAccount=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        var saved=await cold.ReadAssetsAsync(actualAccount,f.Token);var row=LocalItemRules.All(saved).Single(item=>item.Template.TemplateId==100050897);
        Check.True(row.InstanceId!=Guid.Empty);Check.True(LocalItemRules.SupportedNew(row));Check.Equal(Mythic().Reward!.Mythology,row.Attributes.Mythology);
        Check.Bytes([7,9,10,0,0],row.Raw119.AsSpan(114,5).ToArray());
        byte[] packet=LocalAssetsPackets.OrdinaryBagUpdate(null,[new(row.Slot,row.Template.TemplateId,row.Attributes.QualitySeed,row.Attributes.Durability,row.Raw119.ToArray(),true)]);
        Check.Equal(156,packet.Length);Check.Bytes([7,9,10,0,0],packet.AsSpan(117,5).ToArray());
        long revision=actualAccount.Selected!.Revision;Check.Equal(LocalDungeonPickupStatus.Replay,(await OculusBossDropTests.Pickup(f,item.ObjectKey)).Result);
        actualAccount=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);Check.Equal(revision,actualAccount.Selected!.Revision);
        var altered=row with {Raw119=row.Raw119.SetItem(114,8)};Check.Throws<InvalidDataException>(()=>LocalMythologyRules.Validate(altered));
        var run=f.Owner.Snapshot.Get<LocalDungeonState>()!;var fact=saved.Receipts[item.DeathKey];
        var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(fact.Result)!;
        var forged=result with {OculusBossPolicy=result.OculusBossPolicy! with {Equipment=Mythic() with {Outcome=600}}};
        string json=JsonSerializer.Serialize(forged);var changes=saved.Receipts.Where(pair=>pair.Value.Input==fact.Input&&pair.Value.Result==fact.Result)
            .Select(pair=>new KeyValuePair<string,LocalRewardReceipt>(pair.Key,pair.Value with {Result=json}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(f.Account,saved with {Receipts=saved.Receipts.SetItems(changes)},run,run.Room!,death.Actor));
    }
    private static Task Refusals()
    {
        var plan=Mythic();LocalOculusBossEquipmentRules.Validate(plan);
        foreach(var changed in new[]{plan with {Outcome=600},plan with {Epic=1000000},plan with {Weight=0},plan with {Draw=1},
            plan with {Reward=plan.Reward! with {StackCount=2}},plan with {Reward=plan.Reward! with {Mythology=null}}})
            Check.Throws<InvalidDataException>(()=>LocalOculusBossEquipmentRules.Validate(changed));
        LocalOculusBossEquipmentRules.Validate(plan with {Outcome=100600,Pool=0,TotalWeight=0,Draw=0,Start=0,Weight=0,Reward=null});
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(provider);var catalog=new LocalOculusBossEquipmentCatalog(provider,items);
        Check.Equal(233,catalog.Prepare());Check.Equal(64,catalog.Hash.Length);
        foreach(var expected in new (uint Draw,byte Pool)[]{(0U,3),(599U,3),(600U,2),(100599U,2),(100600U,0),(999999U,0)})
        {
            int calls=0;var plan=catalog.Plan(Guid.Parse("95397b06-e81d-4ea8-9c27-31b5933cb487"),402,bound=>calls++==0?expected.Draw:bound-1);
            Check.Equal(expected.Pool,plan.Pool);LocalOculusBossEquipmentRules.Validate(plan);
            if(plan.Reward is {} reward)
            {
                var attributes=new LocalItemAttributes(reward.QualitySeed,reward.Durability){Mythology=reward.Mythology};
                var raw=LocalMythologyRules.Raw(reward.Mythology);if(raw.IsDefault)raw=new byte[119].ToImmutableArray();
                Check.True(LocalItemRules.SupportedNew(new(Guid.Empty,reward.Template!,1,0,9,attributes,raw,[])));
            }
        }
        var run=Guid.Parse("ff64c3ec-333b-4908-bdcc-de6edcc9b0ee");
        Check.Equal(JsonSerializer.Serialize(catalog.Plan(run,402)),JsonSerializer.Serialize(catalog.Plan(run,402)));
        return Task.CompletedTask;
    }
}
