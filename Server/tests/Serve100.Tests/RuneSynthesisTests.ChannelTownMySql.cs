using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class RuneSynthesisTests
{
    private static async Task ChannelTownMySql()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var c=f.Account.Selected!;
        await f.Save(c with {Level=100,Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {GrowType=0x11}}});
        c=f.Account.Selected!;
        var candidates=Enumerable.Range(0,4).Select(i=>Candidate(RuneEquipmentTests.Item((ushort)i,(uint)(100400002+i),(uint)(9+i)))).ToImmutableArray();
        var ticketTemplate=PortableTemplate();
        var catalog=new Catalog(candidates){PortableTicket=new(ticketTemplate,1)};
        var grants=Enumerable.Range(0,6).Select(i=>LocalGiftSpecialRewards.Create(candidates[i%4].Product,0,DateTimeOffset.UtcNow,123456)).ToImmutableArray();
        var character=c with {Gameplay=LocalSpecialAssetsRules.PlanGrant(c.Gameplay,grants)};
        var inventory=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(ticketTemplate,2,DateTimeOffset.UtcNow)],new(Gold:200000-f.Assets.Gold),nextCharacter:character);
        using(var seed=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,character,inventory,default))
        {seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;}
        await f.ExecuteMySqlAsync("UPDATE local_entry_accounts SET phase=2 WHERE account='local'");
        f.Account=f.Account with {Phase=LocalEntryPhase.Selected};
        var channel=new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(67,1,500,330,5)){SpecialChannelId=54,SelectionGeneration=7};
        var scene=LocalChannelTownScene.CaptureTown(ChannelTownFeatureTestStore.Context(f.Account,f.Assets,channel),f.Account)
            ??throw new InvalidDataException("The synthesis MySQL fixture did not admit its channel");
        var location=new SceneCatalog(catalog,channel.Position!);
        var saved=LocalTownRules.Point(f.Account.Selected!);
        var plan=LocalRuneSynthesisRules.Plan(f.Account,f.Assets,Request,location,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),123,scene);
        string facts=await f.ReadFactsAsync();
        using(await f.AssetsStore.PrepareRuneSynthesisAsync(f.Account,f.Assets,plan,default)){}
        Check.Equal(facts,await f.ReadFactsAsync());
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await f.AssetsStore.PrepareRuneSynthesisAsync(f.Account,f.Assets,
            plan with {TownScene=scene with {Owner=Guid.NewGuid()}},default);});
        using(var write=await f.AssetsStore.PrepareRuneSynthesisAsync(f.Account,f.Assets,plan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(152000L,f.Assets.Gold);Check.Equal(4,f.Account.Selected!.Gameplay.SpecialAssets.Items.Length);
        var ticket=f.Assets.Items.Single(row=>row.Template.TemplateId==ticketTemplate.TemplateId);
        var portable=Request with {Sequence=2,Slots=[3,4,5,ushort.MaxValue,ushort.MaxValue],TicketTemplate=ticket.Template.TemplateId,TicketSlot=ticket.Slot};
        var portablePlan=LocalRuneSynthesisRules.Plan(f.Account,f.Assets,portable,location,plan.Time,456,scene);
        using(var write=await f.AssetsStore.PrepareRuneSynthesisAsync(f.Account,f.Assets,portablePlan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(152000L,f.Assets.Gold);Check.Equal(1u,f.Assets.Items.Single().Count);
        Check.Equal(2,f.Account.Selected!.Gameplay.SpecialAssets.Items.Length);
        Check.True(f.Account.Selected.Gameplay.SpecialAssets.Items.All(item=>item.InstanceId!=Guid.Empty&&item.Rune!.DetailId!=Guid.Empty));
        var cold=await f.ColdMySqlStoreAsync();var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(LocalEntryPhase.Selected,restored.Phase);Check.Equal(saved,LocalTownRules.Point(restored.Selected!));
        Check.True(LocalSpecialAssetsRules.SameState(f.Account.Selected.Gameplay.SpecialAssets,restored.Selected!.Gameplay.SpecialAssets));
        Check.Equal(152000L,(await cold.ReadAssetsAsync(restored,default)).Gold);
    }

}
