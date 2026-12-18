using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayFullFlowTests
{
    private static async Task ClassTicketTcp()
    {
        await using var f=await Fixture.CreateMySql(skillCatalog:new LocalGameplayRulesTests.ClassChangeSkills());
        using var created=await f.Open();await LocalEntryTests.List(created);ushort id=await LocalEntryTests.Create(created,"TICKETWIRE",2);
        await SelectTown(f,created,id,3);created.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        LocalAccountSnapshot seed;
        using(var login=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();seed=login.Proposed;}
        using(var select=await f.EntryStore.PrepareSaveAsync(seed,seed with {Phase=LocalEntryPhase.TownReady,Selected=seed.Characters.Single()},false,default)){select.Commit();seed=select.Proposed;}
        var assets=await f.AssetsStore.ReadAssetsAsync(seed,default);
        var character=seed.Selected! with {Level=100,Gameplay=seed.Selected!.Gameplay with
            {Skills=[new(12,1,0),new(10,2,9)],Progression=seed.Selected.Gameplay.Progression with {GrowType=0x21,Sp=3,Tp=4}}};
        var planned=LocalAssetsRules.PlanGrant(seed,assets,LocalGiftBoxRules.Grant(LocalGameplayRulesTests.TicketDefinition().Template,1,DateTimeOffset.UtcNow));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(seed,assets,character,planned,default)){write.Commit();seed=write.ProposedAccount;assets=write.ProposedAssets;}
        ushort slot=LocalItemRules.All(assets).Single(i=>i.Template.TemplateId==2660779).Slot;
        await f.EntryStore.ReleaseOwnerAsync(seed.OwnerGuid,default);
        using var socket=await f.Open();await LocalEntryTests.List(socket);await SelectTown(f,socket,id,6);
        byte[] request=[(byte)slot,(byte)(slot>>8),2,0];
        await LocalEntryTests.Send(socket,494,request,10);
        var actor=await LocalEntryTests.ReadExpected(socket,0,2,10);Check.Equal((byte)0,actor.Body[15]);LocalEntryTests.WalkActor(actor.Body,0);
        var full=await LocalEntryTests.ReadExpected(socket,0,2,10);Check.Equal((byte)1,full.Body[0]);LocalEntryTests.WalkActor(full.Body,1);
        await LocalEntryTests.ReadExpected(socket,0,19,10);
        foreach(ushort op in new ushort[]{561,21,356})await LocalEntryTests.ReadExpected(socket,0,op,op==356?(ushort)0:(ushort)10);
        await LocalEntryTests.ReadExpected(socket,0,13,10);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,494,10)).Body);await Barrier(socket,11);
        Check.Equal((byte)0x22,f.Character.Gameplay.Progression.GrowType);Check.Equal((ushort)23,f.Character.Gameplay.Progression.Sp);
        Check.True(LocalItemRules.All(f.Assets).All(i=>i.Template.TemplateId!=2660779));
        string saved=await f.ReadCharacterFactsAsync();
        await LocalEntryTests.Send(socket,494,request,12);
        Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(socket,1,494,12)).Body);await Barrier(socket,13);
        Check.Equal(saved,await f.ReadCharacterFactsAsync());
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,16);
        Check.Equal((byte)0x22,f.Character.Gameplay.Progression.GrowType);Check.Equal((ushort)23,f.Character.Gameplay.Progression.Sp);
        Check.True(LocalItemRules.All(f.Assets).All(i=>i.Template.TemplateId!=2660779));
    }
}
