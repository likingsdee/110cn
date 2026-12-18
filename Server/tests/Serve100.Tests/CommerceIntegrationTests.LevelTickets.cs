using MySqlConnector;
using System.Buffers.Binary;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    internal static async Task LevelTicketTcp()
    {
        string folder=Path.Combine(Program.Work,"level-ticket-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await using var database=await CommerceTestDatabase.CreateAsync();await using var seed=await QuestCinematicTests.Fixture.CreateMySql(database:database.Database);var c=seed.Account.Selected!;
        await seed.Save(c with {Level=47,Gameplay=c.Gameplay with {Quests=LocalQuestState.Empty,
            Progression=c.Gameplay.Progression with {Experience=111000,Sp=13,Tp=3}}});
        var grant=LocalAssetsRules.PlanGrant(seed.Account,seed.Assets,[new(LevelTicketTests.Template,3,new(0,0))]);
        using(var write=await seed.AssetsStore.PrepareGameplayChangeAsync(seed.Account,seed.Assets,seed.Account.Selected!,grant,default))
        {write.Commit();seed.Account=write.ProposedAccount;seed.Assets=write.ProposedAssets;}
        await seed.EntryStore.ReleaseOwnerAsync(seed.Account.OwnerGuid,default);
        await seed.DisposeAsync();
        await using var fixture=await Fixture.Create(folder,database,levelTickets:new());
        byte[] use=Convert.FromHexString("030000");
        using(var socket=await fixture.Open())
        {
            await Enter(socket);long revision=fixture.Account.Selected!.Revision;
            await Send(socket,410,use,811);await LevelTicketProjection(socket,811,true);
            Check.Equal((byte)48,fixture.Account.Selected.Level);Check.Equal(112800UL,fixture.Account.Selected.Gameplay.Progression.Experience);
            Check.Equal(revision+1,fixture.Account.Selected.Revision);
            var committed=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(2u,LocalItemRules.All(committed).Single(i=>i.Template.TemplateId==LevelTicketTests.Id).Count);
            await Send(socket,410,use,811);await LevelTicketProjection(socket,811,false);
            Check.True(LocalItemRules.SameAssets(committed,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            await Send(socket,410,use,812);Check.Bytes([0,0,0],(await Expected(socket,1,410,812)).Body);
            await CashCartBarrier(socket,813);Check.Equal(revision+1,fixture.Account.Selected.Revision);
        }
        using(var reconnect=await fixture.Open())
        {
            await Enter(reconnect);Check.Equal((byte)48,fixture.Account.Selected!.Level);
            Check.Equal(112800UL,fixture.Account.Selected.Gameplay.Progression.Experience);
            Check.Equal(2u,LocalItemRules.All(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Single(i=>i.Template.TemplateId==LevelTicketTests.Id).Count);
            await Send(reconnect,410,Convert.FromHexString("030002"),814);Check.Bytes([0,0,0],(await Expected(reconnect,1,410,814)).Body);
            await CashCartBarrier(reconnect,815);
            await Send(reconnect,410,[3,0],816);
            Check.Equal(0,await reconnect.ReceiveAsync(new byte[1],System.Net.Sockets.SocketFlags.None).WaitAsync(TimeSpan.FromSeconds(5)));
        }
    }
    private static async Task LevelTicketProjection(System.Net.Sockets.Socket socket,ushort sequence,bool used)
    {
        Check.Bytes(used?Convert.FromHexString("010300000807000002000100"):[0,0,0],(await Expected(socket,1,410,sequence)).Body);
        Check.Equal((byte)0,(await Expected(socket,0,2,sequence)).Body[0]);
        var actor=(await Expected(socket,0,2,sequence)).Body;Check.Equal((byte)1,actor[0]);
        Check.Equal(112800UL,BinaryPrimitives.ReadUInt64LittleEndian(actor.AsSpan(23)));
        await Expected(socket,0,19,sequence);
        var cleared=await Read(socket);Check.Equal((ushort)356,cleared.Opcode);Check.True(cleared.Compressed);Check.Equal((ushort)0,cleared.Sequence);
        await Expected(socket,0,561,sequence);await Expected(socket,0,21,sequence);
        await Expected(socket,0,13,sequence);await Expected(socket,0,14,sequence);await Expected(socket,0,53,sequence);AssertMileageSnapshot((await Expected(socket,0,413,sequence)).Body);
        Check.Equal((byte)2,(await Expected(socket,0,13,sequence)).Body[0]);
        Check.Equal(LocalWeiyangAssetRules.OddInventory,(await Expected(socket,0,13,sequence)).Body[0]);
        Check.Equal(LocalWeiyangAssetRules.CompassInventory,(await Expected(socket,0,13,sequence)).Body[0]);
    }
}
