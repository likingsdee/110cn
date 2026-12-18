using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    internal static async Task AradEconomyRoundTrip()
    {
        string data=Path.Combine(Program.Root,"Data","Pvf");
        using var pvf=new PvfResourceProvider(Path.Combine(data,"Script.pvf"),Path.Combine(data,"Client100Profile.json"));
        var catalog=LocalAradEconomyResources.Read(pvf);
        var directory=LocalAdventureDirectoryCatalog.Read(pvf);
        catalog=catalog with {GradeWeights=[1,0,0,0],Normal=[catalog.Normal[0]]};
        LocalAradRoster Roster(LocalAccountSnapshot account,LocalAradAccountState state)=>new(account.Characters.Select(c=>
        {
            uint exp=state.CharacterExperience.GetValueOrDefault(c.Id);
            return new LocalAradUnit(new(1,c.Id,0),c.Name,4,0,1,catalog.Level(exp),exp,1,state.CharacterRewardLevel.GetValueOrDefault(c.Id),0);
        }).ToImmutableArray(),state.Mercenaries.Values.Select(m=>new LocalAradUnit(new(1,0,m.Id),"",m.Grade,m.Job,m.Grow,m.Level,m.Experience,1,m.RewardLevel,0)).ToImmutableArray());
        var routes=LocalAradEconomyModule.Routes(directory,catalog,_=>Roster);
        var shop=new LocalAdventureEconomyCatalog(40,ImmutableDictionary<int,ulong>.Empty,1,1,1,1,1,100,1,1,
            ImmutableDictionary<byte,LocalAdventureShop>.Empty.Add(3,new(99999,true)),ImmutableDictionary<(byte,uint),LocalAdventureOffer>.Empty);
        await using var db=await MySqlTestDatabase.CreateAsync();
        Guid databaseId;
        ushort first,second;
        await using(var f=await Fixture.Create(db,adventure:directory))
        {
            databaseId=f.DatabaseId;
            using var s=await Open(f);await List(s);await ReadExpected(s,0,1363,1);
            await Send(s,1436,new PacketWriter().Block("AradTeam"u8).Bytes(),2);await ReadExpected(s,1,1436,2);
            await Send(s,1430,new PacketWriter().Block("AradTeam"u8).Bytes(),3);await ReadExpected(s,1,1430,3);
            first=await Create(s,"HeroOne",4);second=await Create(s,"HeroTwo",5,2,"HeroOne");
        }
        uint itemA=catalog.Choices[1].Items[0],itemB=catalog.Choices[1].Items[1];
        Sql(db.Factory,"UPDATE local_entry_characters SET gold=120000");
        Sql(db.Factory,$"UPDATE local_account_adventure SET state_json=JSON_SET(CONVERT(state_json USING utf8mb4),'$.Arad.Items',JSON_OBJECT('{itemA}',2,'{itemB}',8))");
        async Task<Socket> Login(Fixture f,byte slot)
        {
            f.Store.BindAdventureEconomy(shop);
            var s=await Open(f);
            await List(s);
            async Task Through(ushort op,ushort seq)
            {
                for(int i=0;i<64;i++){var packet=await Read(s);if(packet.Class==0&&packet.Opcode==op&&packet.Sequence==seq)return;}
                throw new InvalidDataException("Missing town projection");
            }
            await Send(s,4,[slot,0],2);await Through(1378,2);
            await Send(s,120,[],3);await Through(24,3);
            await Send(s,120,[],4);await Through(1883,4);return s;
        }
        static uint U32(byte[] body,int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset));
        static byte[] Target(ushort op,uint character,uint mercenary,uint count=0)
        {
            var w=new PacketWriter().U8(1).U32(character).U32(mercenary);
            if(op==1802)w.U32(count);
            return [..w.Bytes(),..new byte[op==1802?3:7]];
        }
        async Task<(byte[] Ack,byte[] List,byte[] State)> Successful(Socket s,ushort op,byte[] request,ushort seq,uint gold=0,uint balance=0)
        {
            await Send(s,op,request,seq);
            Check.Equal(1u,U32((await ReadExpected(s,0,1880,seq)).Body,0));
            Check.Equal(1u,U32((await ReadExpected(s,0,1882,seq)).Body,0));
            var items=(await ReadExpected(s,0,13,seq)).Body;
            var state=(await ReadExpected(s,0,1883,seq)).Body;
            if(op==1836)Check.Equal((ulong)balance,BinaryPrimitives.ReadUInt64LittleEndian((await ReadExpected(s,0,1331,seq)).Body.AsSpan(18+5272+24)));
            if(op==1801)Check.Bytes(LocalAradEconomyPackets.Gold(gold),(await ReadExpected(s,0,14,seq)).Body);
            var ack=(await ReadExpected(s,1,op,seq)).Body;Check.Equal((byte)1,ack[0]);
            return (ack,items,state);
        }
        async Task Reject(Socket s,ushort op,byte[] body,ushort seq,ushort error)
        {await Send(s,op,body,seq);Check.Bytes(LocalAdventurePackets.Rejected(error),(await ReadExpected(s,1,op,seq)).Body);}
        async Task Draws(Socket s)
        {
            var free=await Successful(s,1801,[1,..new byte[15]],5,120000);
            Check.Equal(192,free.Ack.Length);Check.Equal(11u,U32(free.Ack,1));Check.Equal((byte)0,free.Ack[21]);Check.Equal((byte)1,free.Ack[38]);
            Check.Equal(10u,U32(free.State,0));Check.Equal((byte)1,free.State[8]);Check.Equal((byte)1,free.State[9]);
            Check.Equal(309,free.List.Length);Check.Equal((byte)255,free.List[3+93]);
            var replay=await Successful(s,1801,[1,0,0,0],5,120000);Check.Bytes(free.Ack,replay.Ack);Check.Bytes(free.State,replay.State);
            await Reject(s,1801,[2,0,0,0],5,19);
            var paid=await Successful(s,1801,[1,0,0,0],6,120000);Check.Bytes([44,0,0],paid.List);Check.Equal(21u,U32(paid.State,0));
            await Reject(s,1801,[0,0,0,0],7,271);
            Sql(db.Factory,"CREATE TRIGGER reject_arad BEFORE UPDATE ON local_account_adventure FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='test Arad rollback'");
            await Reject(s,1801,[2,0,0,0],8,3);
            Check.Equal(120000L,Scalar(db.Factory,$"SELECT gold FROM local_entry_characters WHERE id={first}"));
            Sql(db.Factory,"DROP TRIGGER reject_arad");
            var weekly=await Successful(s,1801,[2,0,0,0],9,20000);Check.Equal(1u,U32(weekly.State,4));Check.Equal(32u,U32(weekly.State,0));
            await Reject(s,1801,[2,0,0,0],10,19);
        }
        await using(var f=await Fixture.Create(db,restartDatabaseId:databaseId,adventure:directory,aradRoutes:routes))
        {
            using var s=await Login(f,0);await Draws(s);
            await Reject(s,1802,Target(1802,first,0,33),11,271);
            var growth=await Successful(s,1802,Target(1802,0,1,6),12);
            Check.Equal(26u,U32(growth.State,0));Check.Bytes([1],growth.Ack);
            var again=await Successful(s,1802,Target(1802,0,1,6),12);Check.Bytes(growth.State,again.State);
            await Successful(s,1836,Target(1836,0,1),13,balance:50);
            await Successful(s,1836,Target(1836,0,1),13,balance:50);
            await Reject(s,1836,Target(1836,0,1),14,273);
            await Successful(s,1802,Target(1802,first,0,13),15);
            var a=f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!;
            Check.Equal(0u,a.Adventure.Arad.CharacterRewardLevel.GetValueOrDefault(first));
            Check.Equal(650000u,a.Adventure.Arad.CharacterExperience[first]);Check.Equal((byte)1,a.Selected!.Level);
            var thursday=new DateTimeOffset(2026,11,19,6,0,0,TimeSpan.FromHours(8));
            var previousWeek=a.Adventure.Arad with {GoldPickCount=1,GoldPickWeek=LocalAradRecruitment.Week(thursday.AddTicks(-1))};
            Check.Equal(1u,LocalAradRecruitment.RefreshWeek(previousWeek,thursday.AddTicks(-1)).GoldPickCount);
            Check.Equal(0u,LocalAradRecruitment.RefreshWeek(previousWeek,thursday).GoldPickCount);
        }
        await using(var f=await Fixture.Create(db,restartDatabaseId:databaseId,adventure:directory,aradRoutes:routes))
        {
            using var s=await Login(f,1);
            await Successful(s,1836,Target(1836,first,0),5,balance:250);
            await Reject(s,1836,Target(1836,first,0),6,273);
            await Reject(s,1836,Target(1836,second,0),7,273);
            var a=f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!;
            Check.Equal(10u,a.Adventure.Arad.CharacterRewardLevel[first]);Check.Equal(10u,a.Adventure.Arad.Mercenaries[1].RewardLevel);
            Check.Equal(20000L,Scalar(db.Factory,$"SELECT gold FROM local_entry_characters WHERE id={first}"));
            Check.Equal(120000L,Scalar(db.Factory,$"SELECT gold FROM local_entry_characters WHERE id={second}"));
        }
    }
}
