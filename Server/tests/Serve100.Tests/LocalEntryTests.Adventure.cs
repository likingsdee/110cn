using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    internal static async Task PermanentMarriageProjection()
    {
        await using var fixture=new InspectionFixture();
        var subject=await fixture.Add(16);
        var viewer=await fixture.Add(38);
        var effects=ImmutableDictionary<string,int>.Empty;
        await fixture.Change(subject,account=>account with {MarriageBonuses=new(5,1000,effects,effects)});
        var account=subject.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var actor=Serve100.Host.LocalEntryModule.View(account.Selected!);
        foreach(bool extended in new[]{false,true})
        {
            foreach(var target in new[]{subject,viewer})
            {
                var frame=Serve100.Host.LocalActorProjection.Mode0(target with {NativeTownProfile140=extended},subject.Session.Snapshot,actor);
                Check.Bytes([4,5,0xe8,3,0,0],frame.AsSpan(5+22,6).ToArray());
                Check.Bytes(new byte[4],frame.AsSpan(5+18,4).ToArray());
            }
            var other=Serve100.Host.LocalEntryModule.View(viewer.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!);
            var unbound=Serve100.Host.LocalActorProjection.Mode0(subject with {NativeTownProfile140=extended},viewer.Session.Snapshot,other);
            Check.Bytes(new byte[6],unbound.AsSpan(5+22,6).ToArray());
        }
        Check.Equal(0,fixture.Stores.Values.Sum(store=>store.Writes));
        var room=new LocalDungeonRoom(0,0,100,[new(11,1,0)]);
        var definition=new LocalDungeonDefinition(3,1,0,0,0,room);
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,actor.Id,LocalDungeonPhase.Loading,0,[3],definition,1234);
        await Serve100.Host.LocalDungeonFlow.SendSharedEntryAsync(new(LocalDungeonStatus.EntryStarted,account,run,true),subject,20,true,default);
        var scene=fixture.Frames[subject.Session];
        var actorInDungeon=scene.Single(frame=>frame.Opcode==2&&frame.Body[0]==0);
        Check.Bytes([4,5,0xe8,3,0,0],actorInDungeon.Body.AsSpan(5+22,6).ToArray());
        Check.True(scene.Any(frame=>frame.Opcode==29));
    }

    internal static async Task AdventureLevelBuff()
    {
        await using var fixture=new InspectionFixture();
        var context=await fixture.Add(16);
        var owner=context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var catalog=new LocalAdventureEconomyCatalog(40,ImmutableDictionary<int,ulong>.Empty.Add(3,530_000_000).Add(4,561_800_000),
            0.3m,1,1,1,50,94,1,1,ImmutableDictionary<byte,LocalAdventureShop>.Empty,ImmutableDictionary<(byte,uint),LocalAdventureOffer>.Empty);
        var account=owner with {AdventureEconomy=catalog,Adventure=new() {Level=2}};
        await fixture.Change(context,_=>account);
        var actor=Serve100.Host.LocalEntryModule.View(account.Selected!);
        foreach(bool full in new[]{false,true})
        {
            var body=Serve100.Host.LocalActorProjection.Mode1(context,actor,full);
            Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(body.Length-10)));
            Check.Bytes(actor.Stats,body.AsSpan(35,LocalEntryPackets.StatsBytes).ToArray());
        }
        var visitor=await fixture.Add(38);
        var observed=Serve100.Host.LocalActorProjection.TownMode1(visitor,context.Session.Snapshot,context.Session.Id,actor);
        Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(observed.AsSpan(observed.Length-10)));
        var inspection=Serve100.Host.LocalActorProjection.Mode3(visitor,context.Session.Snapshot,context.Session.Id,actor);
        Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(inspection.AsSpan(5)));
        var sent=fixture.Frames[context.Session];
        await Serve100.Host.LocalAdventureModule.SynchronizeAsync(context,account,LocalAdventureDirectory.Empty,17,default);
        var progress=sent.SingleOrDefault(frame=>frame.Opcode==LocalAdventurePackets.ProgressNotice);
        Check.True(progress!=null,"An unnamed account with a level bonus must restore it on selection");
        Check.Equal((ushort)16,BinaryPrimitives.ReadUInt16LittleEndian(progress!.Body));
        Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(progress.Body.AsSpan(6)));
        Check.True(sent.All(frame=>frame.Opcode!=LocalAdventurePackets.ProfileNotice));
        sent.Clear();
        await Serve100.Host.LocalAdventureEconomyModule.SendProgressAsync(context,account with {Adventure=new() {Level=3}},18,default);
        var leveled=sent.Single();
        Check.Equal((ushort)18,leveled.Sequence);
        Check.Equal(3u,BinaryPrimitives.ReadUInt32LittleEndian(leveled.Body.AsSpan(6)));
        sent.Clear();
        await Serve100.Host.LocalAdventureModule.SynchronizeAsync(context,account with {Selected=null},LocalAdventureDirectory.Empty,19,default);
        Check.True(sent.All(frame=>frame.Opcode!=LocalAdventurePackets.ProgressNotice));
    }

    internal static async Task AdventurePublicProfile()
    {
        await using var f=new InspectionFixture();var caller=await f.Add(16);var target=await f.Add(38);
        await f.Change(target,a=>a with {Adventure=a.Adventure with {Name="Other",CreatedDate=20261118,Level=8,Points0=123,CapsuleCharge=456,Purchases=ImmutableDictionary<uint,uint>.Empty.Add(777,3)}});
        using var module=new Serve100.Host.LocalEntryModule(f.Stores[caller.Session],[],()=>0);
        var handler=module.Routes().Single(p=>p.Key.Opcode==1395).Value;
        var req=PacketCodec.Decode(Frame(1395,[38,0],13),TransportKind.Game,PacketDirection.ClientToServer);
        await handler.HandleAsync(req,caller,default);
        var response=f.Frames[caller.Session].Single();Check.Equal((byte)1,response.Body[0]);
        Check.Equal((ushort)38,BinaryPrimitives.ReadUInt16LittleEndian(response.Body.AsSpan(1)));Check.Equal(8u,BinaryPrimitives.ReadUInt32LittleEndian(response.Body.AsSpan(19)));
        Check.Bytes(new byte[40],response.Body.AsSpan(19+5272,40).ToArray());Check.Bytes(new byte[8],response.Body.AsSpan(19+5312,8).ToArray());
        Check.Bytes(new byte[12],response.Body.AsSpan(19+7424,12).ToArray());
        Check.Equal((ushort)13,response.Sequence);Check.Equal((ushort)1395,response.Opcode);
        f.Frames[caller.Session].Clear();
        f.Hold=true;
        await handler.HandleAsync(req,caller,default);
        var guard=f.Guards.Last();Check.True(guard());
        await f.Change(target,a=>a with {Adventure=a.Adventure with {Name=null,CreatedDate=0}});
        Check.True(!guard());Check.Equal(0,f.Frames[caller.Session].Count);
        await handler.HandleAsync(req,caller,default);
        Check.Bytes([0],f.Frames[caller.Session].Single().Body);
        Check.Equal(0,f.Stores.Values.Sum(s=>s.Writes));
    }
    internal static async Task AdventureChallengeDelta()
    {
        await using var f=new InspectionFixture();
        var caller=await f.Add(16);
        var account=caller.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var before=account with {Adventure=account.Adventure with {Name="Named",Level=29}};
        var after=before with {Adventure=before.Adventure with {Level=30}};
        var directory=new LocalAdventureDirectory(ImmutableDictionary<ushort,byte>.Empty)
            {Challenges=[new(54,3001,3,30),new(9,1003,1,null)]};
        await Serve100.Host.LocalAdventureModule.SendChallengeLevelChangesAsync(caller,before,after,directory,14,default);
        var delta=f.Frames[caller.Session].Single();
        Check.Equal((ushort)1765,delta.Opcode);Check.Equal((byte)0,delta.Class);Check.Equal((ushort)14,delta.Sequence);
        Check.Bytes([3,54,0,30,0,0,0,1,1,0,0xb9,0x0b],delta.Body);
        await Serve100.Host.LocalAdventureModule.SendChallengeLevelChangesAsync(caller,after,after,directory,14,default);
        Check.Equal(1,f.Frames[caller.Session].Count);
    }

    internal static async Task AdventureRosterChallenges()
    {
        string data=Path.Combine(Program.Root,"Data","Pvf");
        using var provider=new Serve100.Infrastructure.Resources.PvfResourceProvider(Path.Combine(data,"Script.pvf"),Path.Combine(data,"Client100Profile.json"));
        var directory=Serve100.Infrastructure.Resources.LocalAdventureDirectoryCatalog.Read(provider);
        await using var fixture=new InspectionFixture();
        var caller=await fixture.Add(16);
        var owner=caller.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var selected=owner.Selected! with {Level=100};
        var before=owner with {Adventure=owner.Adventure with {Name="Roster",Level=1},Selected=selected};
        LocalAccountSnapshot WithRoster(int level100)=>before with
        {
            Characters=[selected,..Enumerable.Range(1,49).Select(i=>selected with {Id=checked((ushort)(100+i)),
                StorageSlot=checked((byte)i),Level=(byte)(i<level100?100:99)})]
        };
        foreach(int count in new[]{5,10,20,50})
        {
            fixture.Frames[caller.Session].Clear();
            await Serve100.Host.LocalAdventureModule.SendChallengeLevelChangesAsync(caller,WithRoster(count-1),WithRoster(count),directory,15,default);
            var deltas=fixture.Frames[caller.Session].Where(frame=>frame.Opcode==1765).ToArray();
            Check.Equal(4,deltas.Length);
            ushort[] unlocks=count==50?[(ushort)1002]:[];
            int[] goals=[5,10,20,50];
            for(int stage=0;stage<goals.Length;stage++)
            {
                var expected=new LocalAdventureChallengeView(1,checked((ushort)(5+stage)),checked((uint)count),count>=goals[stage]);
                Check.Bytes(LocalAdventurePackets.ChallengeDelta(expected,unlocks),deltas[stage].Body);
            }
        }
        fixture.Frames[caller.Session].Clear();
        await Serve100.Host.LocalAdventureModule.SendChallengeLevelChangesAsync(caller,WithRoster(4),WithRoster(4),directory,16,default);
        Check.Equal(0,fixture.Frames[caller.Session].Count);
    }

    internal static async Task AdventureRoundTrip()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        var progression=new Level100ProgressionTests.Catalog();
        var directory=new LocalAdventureDirectory(ImmutableDictionary<ushort,byte>.Empty.Add(1,0),progression)
            {DailyAradTokens=100,Challenges=[new(54,3001,3,30),new(55,3002,3,35),new(56,3003,3,40),
                new(5,1002,1,null){RequiredMaxLevelCharacters=1}]};
        byte[] name=ActorText().GetBytes("远征团"),nameRequest=new PacketWriter().Block(name).Bytes();
        Guid databaseId;
        ushort first,second;
        await using(var f=await Fixture.Create(database,adventure:directory))
        {
            databaseId=f.DatabaseId;
            using var s=await Open(f);
            await List(s);Check.Bytes([0,0,0,0,0],(await ReadExpected(s,0,1363,1)).Body);
            await Send(s,1430,nameRequest,2);Check.Bytes([0,3,0],(await ReadExpected(s,1,1430,2)).Body);
            await Send(s,1436,new PacketWriter().Block("?"u8).Bytes(),3);Check.Bytes([0,159,0],(await ReadExpected(s,1,1436,3)).Body);
            await Send(s,1436,[..nameRequest,..new byte[6]],4);Check.Bytes([1,..nameRequest],(await ReadExpected(s,1,1436,4)).Body);
            await Send(s,1430,[..nameRequest,..new byte[6]],5);Check.Bytes([1,..nameRequest],(await ReadExpected(s,1,1430,5)).Body);
            first=await Create(s,"HeroOne",6);second=await Create(s,"HeroTwo",7,2,"HeroOne");
        }
        await using var restarted=await Fixture.Create(database,restartDatabaseId:databaseId,adventure:directory);
        restarted.Store.BindMarriageBonuses(new(5,1000,ImmutableDictionary<string,int>.Empty,ImmutableDictionary<string,int>.Empty));
        restarted.Store.BindAdventureEconomy(new(40,ImmutableDictionary<int,ulong>.Empty,1,1,1,1,1,100,1,1,
            ImmutableDictionary<byte,LocalAdventureShop>.Empty.Add(3,new(99999,true)),ImmutableDictionary<(byte,uint),LocalAdventureOffer>.Empty));
        Sql(restarted.Database,"UPDATE local_account_adventure SET state_json=JSON_SET(CONVERT(state_json USING utf8mb4),'$.Level',30)");
        Sql(restarted.Database,"UPDATE local_entry_characters SET level=100,gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.Progression.GrowType',33,'$.Progression.Experience',7642189785) WHERE storage_slot=1");
        using var socket=await Open(restarted);await List(socket);
        async Task<WirePacket> Through(byte kind,ushort opcode,ushort seq)
        {
            for(int i=0;i<64;i++){var packet=await Read(socket);if(packet.Class==kind&&packet.Opcode==opcode&&packet.Sequence==seq)return packet;}
            throw new InvalidDataException("Adventure projection is missing");
        }
        async Task Enter(byte index,ushort seq,ushort id,ushort selectedCategory=0,bool claimed=false)
        {
            await Send(socket,4,[index,0],seq);await Through(0,1378,seq);
            await Send(socket,120,[],++seq);
            var appearance=(await Through(0,2,seq)).Body;
            Check.Equal((byte)0,appearance[0]);
            Check.Bytes([4,5,0xe8,3,0,0],appearance.AsSpan(27,6).ToArray());
            var player=(await Through(0,2,seq)).Body;
            Check.Equal((byte)1,player[0]);
            Check.Equal(30u,BinaryPrimitives.ReadUInt32LittleEndian(player.AsSpan(player.Length-10)));
            await Through(0,24,seq);
            await Send(socket,120,[],++seq);
            var projection=(await Through(0,1331,seq)).Body;
            Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(projection));
            Check.Bytes(name,projection[7546..^9]);
            Check.Bytes([..nameRequest,0],(await Through(0,1363,seq)).Body);
            var list=(await Through(0,1763,seq)).Body;
            Check.Bytes([5,1,1,0,5,0,1,0,0,0,1,2,0,0,3,3,0,54,0,30,0,0,0,1,55,0,30,0,0,0,0,56,0,30,0,0,0,0,
                4,0,0,2,0,0xea,0x03,0xb9,0x0b],list[..^4]);
            Check.Equal((uint)selectedCategory,BinaryPrimitives.ReadUInt32LittleEndian(list.AsSpan(list.Length-4)));
            Check.Bytes([..new byte[10],claimed?(byte)1:(byte)0],(await Through(0,1883,seq)).Body);
        }

        await Enter(0,2,first);
        async Task Claim(ushort sequence,uint award)
        {
            await Send(socket,1805,[],sequence);
            Check.Bytes([44,0,0],(await ReadExpected(socket,0,13,sequence)).Body);
            Check.Bytes([..new byte[10],1],(await ReadExpected(socket,0,1883,sequence)).Body);
            var accountInfo=await ReadExpected(socket,0,1331,sequence);
            Check.Equal(100UL,BinaryPrimitives.ReadUInt64LittleEndian(accountInfo.Body.AsSpan(18+5272+3*8)));
            var claim=await ReadExpected(socket,1,1805,sequence);
            Check.Bytes(new PacketWriter().U8(1).U32(award).Bytes(),claim.Body);
        }
        await Claim(5,100);await Claim(5,100);await Claim(6,0);
        var loggedIn=restarted.Sessions.Last().Snapshot.Get<LocalAccountSnapshot>()!;
        uint mastery=progression.ExperiencePresentation.Project(100,7642189785).MasteryLevel;
        Check.True(mastery>0);
        var at=new DateTimeOffset(2026,12,1,5,59,59,TimeSpan.FromHours(8));
        var old=loggedIn with {Adventure=loggedIn.Adventure with {Points3=1000,PurchaseMonth=202611,
            Purchases=ImmutableDictionary<uint,uint>.Empty.Add(12,1),Arad=new()}};
        var november=LocalAradDailyRules.Plan(old,new(100,50,true,at))!;
        Check.Equal(1100u,november.State.Points3);Check.Equal(1,november.State.Purchases.Count);
        var december=LocalAradDailyRules.Plan(old with {Adventure=november.State},new(100,51,true,at.AddSeconds(1)))!;
        Check.Equal(100u,december.State.Points3);Check.Equal(0,december.State.Purchases.Count);
        var oldRequest=LocalAradDailyRules.Plan(old with {Adventure=november.State},new(100,50,false,at.AddSeconds(1)))!;
        Check.True(oldRequest.State.Same(november.State));Check.Equal(100u,oldRequest.Award);
        await Send(socket,1723,[0xba,0x0b],7);Check.Bytes([0],(await ReadExpected(socket,1,1723,7)).Body);
        await Send(socket,1723,[0xb9,0x0b,0,0,0,0,0,0],8);Check.Bytes([1,0xb9,0x0b],(await ReadExpected(socket,1,1723,8)).Body);
        var challenge=(await ReadExpected(socket,0,1763,8)).Body;
        Check.Equal(3001u,BinaryPrimitives.ReadUInt32LittleEndian(challenge.AsSpan(challenge.Length-4)));
        await Send(socket,1723,[0xb9,0x0b],9);Check.Bytes([1,0xb9,0x0b],(await ReadExpected(socket,1,1723,9)).Body);
        Check.Bytes(challenge,(await ReadExpected(socket,0,1763,9)).Body);
        await Send(socket,1395,new PacketWriter().U16(second).Bytes(),10);Check.Bytes([0],(await ReadExpected(socket,1,1395,10)).Body);
        await Send(socket,1468,[0,0x21],11);
        var candidates=(await ReadExpected(socket,1,1468,11)).Body;
        Check.Equal(56,candidates.Length);Check.Bytes([1,1,1,1],candidates[..4]);Check.Equal(100u,BinaryPrimitives.ReadUInt32LittleEndian(candidates.AsSpan(12)));
        Check.Equal(mastery,BinaryPrimitives.ReadUInt32LittleEndian(candidates.AsSpan(8)));
        Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(candidates.AsSpan(54)));
        uint member=BinaryPrimitives.ReadUInt32LittleEndian(candidates.AsSpan(16));
        var registration=new PacketWriter().U8(1).U32(member).U8(0).U8(0x21).Bytes();
        await Send(socket,1469,registration,12);
        var ack=(await ReadExpected(socket,1,1469,12)).Body;
        Check.Equal(64,ack.Length);Check.Bytes([1,3,0,0,0,0,1,1,52,0,0,0],ack[..12]);
        Check.Equal(mastery,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(16)));
        var updated=(await ReadExpected(socket,0,1331,12)).Body;
        Check.Equal((byte)1,updated[18+7362]);Check.Equal(100u,BinaryPrimitives.ReadUInt32LittleEndian(updated.AsSpan(18+72+48)));
        Check.Equal(mastery,BinaryPrimitives.ReadUInt32LittleEndian(updated.AsSpan(18+72+4)));
        await Send(socket,1469,registration,13);Check.Bytes([0,3,0],(await ReadExpected(socket,1,1469,13)).Body);
        await Send(socket,7,[],14);await Through(0,2,14);
        await Enter(1,15,second,3001,true);
        await Claim(18,0);
        await Send(socket,1395,new PacketWriter().U16(second).Bytes(),19);
        var own=(await ReadExpected(socket,1,1395,19)).Body;
        Check.Equal((byte)1,own[0]);Check.Equal((byte)1,own[1+18+7362]);Check.Bytes(name,own[7547..^9]);
        await Send(socket,1470,[0,0x31],20);Check.Bytes([0,3,0],(await ReadExpected(socket,1,1470,20)).Body);
        await Send(socket,1470,[0,0x21],21);Check.Bytes([1],(await ReadExpected(socket,1,1470,21)).Body);
        var cleared=(await ReadExpected(socket,0,1331,21)).Body;Check.Equal((byte)0,cleared[18+7362]);Check.Equal((byte)0,cleared[18+72+12]);
        await Send(socket,1470,[0,0x21],22);Check.Bytes([1],(await ReadExpected(socket,1,1470,22)).Body);
        var replay=(await ReadExpected(socket,0,1331,22)).Body;Check.Bytes(cleared,replay);
        await Send(socket,1468,[0,0x21],23);
        var offered=(await ReadExpected(socket,1,1468,23)).Body;
        uint stale=BinaryPrimitives.ReadUInt32LittleEndian(offered.AsSpan(16));
        Sql(restarted.Database,"UPDATE local_entry_characters SET gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.Progression.Experience',5317313722) WHERE storage_slot=1");
        await Send(socket,1469,new PacketWriter().U8(1).U32(stale).U8(0).U8(0x21).Bytes(),24);
        Check.Bytes([0,3,0],(await ReadExpected(socket,1,1469,24)).Body);
        await Send(socket,1395,new PacketWriter().U16(second).Bytes(),25);
        Check.Equal((byte)0,(await ReadExpected(socket,1,1395,25)).Body[1+18+7362]);
        await Send(socket,7,[],26);await Through(0,2,26);
        await Enter(0,27,first,3001,true);
        await Send(socket,1723,[0xea,0x03],30);
        Check.Bytes([1,0xea,0x03],(await ReadExpected(socket,1,1723,30)).Body);
        var rosterCategory=(await ReadExpected(socket,0,1763,30)).Body;
        Check.Equal(1002u,BinaryPrimitives.ReadUInt32LittleEndian(rosterCategory.AsSpan(rosterCategory.Length-4)));
    }
}
