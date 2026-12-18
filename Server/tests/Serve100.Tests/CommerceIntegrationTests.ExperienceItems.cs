using MySqlConnector;
using System.Buffers.Binary;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    internal static async Task ExperienceItemTcp()
    {
        string folder=Path.Combine(Program.Work,"experience-native-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await using var database=await CommerceTestDatabase.CreateAsync();await using var seed=await QuestCinematicTests.Fixture.CreateMySql(database:database.Database);var c=seed.Account.Selected!;
        await seed.Save(c with {Level=2,Stats=c.Stats with {Values=c.Stats.Values.SetItem("hp_max",10000).SetItem("mp_max",8000)},
            Gameplay=c.Gameplay with {Skills=[new(197,1,3)],Quests=LocalQuestState.Empty,
                Progression=c.Gameplay.Progression with {Experience=150,Sp=13,Tp=3,GrowType=0x21,Hp=1000,Mp=500}}});
        var grants=LocalAssetsRules.PlanGrant(seed.Account,seed.Assets,
            [new(ExperienceItemProtocolTests.Template,3,new(0,0)),new(PotionTests.Template(11),3,new(0,0))]);
        using(var write=await seed.AssetsStore.PrepareGameplayChangeAsync(seed.Account,seed.Assets,seed.Account.Selected!,grants,default))
        {write.Commit();seed.Account=write.ProposedAccount;seed.Assets=write.ProposedAssets;}
        await seed.EntryStore.ReleaseOwnerAsync(seed.Account.OwnerGuid,default);
        await seed.DisposeAsync();
        await using var fixture=await Fixture.Create(folder,database,potions:new PotionTests.Catalog(),experienceCatalog:new ExperienceItemProtocolTests.Catalog());
        byte[] use=Convert.FromHexString("03000004030201591B000000000000");
        using(var socket=await fixture.Open())
        {
            await Enter(socket,nativeSequenceStart:797);long revision=fixture.Account.Selected!.Revision;
            var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            var original=LocalItemRules.All(before).Single(i=>i.Template.TemplateId==7001);
            Check.Equal((ushort)3,original.Slot);Check.Equal(150UL,fixture.Account.Selected.Gameplay.Progression.Experience);
            await Send(socket,44,use,801);await ExperienceProjection(socket,801,true);
            Check.Equal((byte)4,fixture.Account.Selected.Level);Check.Equal(600UL,fixture.Account.Selected.Gameplay.Progression.Experience);
            Check.Equal((ushort)17,fixture.Account.Selected.Gameplay.Progression.Sp);Check.Equal((ushort)5,fixture.Account.Selected.Gameplay.Progression.Tp);
            Check.Equal((byte)0x21,fixture.Account.Selected.Gameplay.Progression.GrowType);Check.Equal(revision+1,fixture.Account.Selected.Revision);
            var committed=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            var source=LocalItemRules.All(committed).Single(i=>i.Template.TemplateId==7001);
            Check.Equal(original.InstanceId,source.InstanceId);Check.Equal(2u,source.Count);Check.True(committed.Receipts.IsEmpty);
            Check.Equal(1_010_000L,fixture.Account.Selected.Gameplay.PotionCooldowns["group:0"]);
            await Send(socket,44,use,801);await ExperienceProjection(socket,801,false);
            Check.Equal(revision+1,fixture.Account.Selected.Revision);Check.Equal(600UL,fixture.Account.Selected.Gameplay.Progression.Experience);
            Check.True(LocalItemRules.SameAssets(committed,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            // An independent request still observes the persisted shared cooldown.
            await Send(socket,44,use,802);Check.Bytes(ExperienceItemProtocolTests.Rejected,(await Expected(socket,1,44,802)).Body);
            await CashCartBarrier(socket,803);Check.True(LocalItemRules.SameAssets(committed,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            // Template11 remains an ordinary potion: the wrapper must delegate it
            // to the original44 handler and must not send actor/EXP projections.
            byte[] potion=Convert.FromHexString("040000050302010B00000000000000");
            await Send(socket,44,potion,804);Check.Bytes(Convert.FromHexString("01040000050302010B000000"),(await Expected(socket,1,44,804)).Body);
            await Expected(socket,0,14,804);await CashCartBarrier(socket,805);
            Check.Equal(2000u,fixture.Account.Selected.Gameplay.Progression.Mp);Check.Equal(600UL,fixture.Account.Selected.Gameplay.Progression.Experience);
            Check.Equal(2u,LocalItemRules.All(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Single(i=>i.Template.TemplateId==11).Count);
        }
        using(var reconnect=await fixture.Open())
        {
            await Enter(reconnect);var restored=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal((byte)4,fixture.Account.Selected!.Level);Check.Equal(600UL,fixture.Account.Selected.Gameplay.Progression.Experience);
            Check.Equal((ushort)17,fixture.Account.Selected.Gameplay.Progression.Sp);Check.Equal((ushort)5,fixture.Account.Selected.Gameplay.Progression.Tp);
            Check.Equal(2u,LocalItemRules.All(restored).Single(i=>i.Template.TemplateId==7001).Count);
            Check.Equal(2000u,fixture.Account.Selected.Gameplay.Progression.Mp);
            await Send(reconnect,44,use,806);Check.Bytes(ExperienceItemProtocolTests.Rejected,(await Expected(reconnect,1,44,806)).Body);
            await CashCartBarrier(reconnect,807);Check.True(LocalItemRules.SameAssets(restored,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            // The decoder rejects an unknown inventory list before the wrapper
            // or native failure callback can address it.
            var malformed=use.ToArray();malformed[2]=255;await Send(reconnect,44,malformed,808);
            Check.Equal(0,await reconnect.ReceiveAsync(new byte[1],System.Net.Sockets.SocketFlags.None).WaitAsync(TimeSpan.FromSeconds(5)));
        }
    }

    private static async Task ExperienceProjection(System.Net.Sockets.Socket socket,ushort sequence,bool used)
    {
        Check.Bytes(used?Convert.FromHexString("0103000004030201591B0000"):ExperienceItemProtocolTests.Rejected,(await Expected(socket,1,44,sequence)).Body);
        Check.Equal((byte)0,(await Expected(socket,0,2,sequence)).Body[0]);
        var actor=(await Expected(socket,0,2,sequence)).Body;Check.Equal((byte)1,actor[0]);
        Check.Equal(600UL,BinaryPrimitives.ReadUInt64LittleEndian(actor.AsSpan(23)));
        await Expected(socket,0,19,sequence);
        var cleared=await Read(socket);Check.Equal((byte)0,cleared.Class);Check.Equal((ushort)356,cleared.Opcode);
        Check.True(cleared.Compressed);Check.Equal((ushort)0,cleared.Sequence);
        await Expected(socket,0,561,sequence);await Expected(socket,0,21,sequence);
        Check.ConsumableSlot((await Expected(socket,0,14,sequence)).Body,3,7001,2);
    }
}
