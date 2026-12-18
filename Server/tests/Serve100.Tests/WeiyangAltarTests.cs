using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class WeiyangAltarTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Weiyang native altar admits its two exact template sets and rejects ordinary or unknown actors",NativeTemplates);
        yield return("Weiyang altar observation preserves the full trusted C39 source and frozen generated identity",CompleteObservation);
        yield return("Weiyang altar observation rejects foreign inactive ungenerated and malformed reports",RejectedObservation);
        yield return("Weiyang altar committed observation rejects changed source identity allocation and unknown body bytes",CommittedObservation);
    }
    private static Task NativeTemplates()
    {
        foreach(uint code in new uint[]{407000676,407000677,407000678,407000683,407000679,407000680,407000681,407000682})
            Check.True(LocalWeiyangAltarRules.NativeSupportsTemplate(code),$"Native altar rejected template {code}");
        foreach(uint code in new uint[]{0,407000675,407000684,407001205,407001206,407001208,uint.MaxValue})
            Check.True(!LocalWeiyangAltarRules.NativeSupportsTemplate(code),$"Native altar accepted unsupported template {code}");
        return Task.CompletedTask;
    }
    private sealed class Catalog:ILocalWeiyangDungeonCatalog
    {
        private static LocalWeiyangDungeonSource Source=>new("fixture/altar.dgn",new('A',64));
        public string Hash=>new('B',64);
        public ImmutableArray<LocalWeiyangBuffResource> Buffs=>[];
        public ImmutableArray<LocalWeiyangCompassTemplate> Compasses=>[new(101,201,6,0,1,[],Source)];
        public ImmutableArray<LocalWeiyangFloorResource> Floors=>[new(6,1,1,0,[],Compasses,[],Source,Source)];
        public ImmutableArray<LocalWeiyangDungeonResource> Dungeons=>[new(201,"miang devil palace",100,100,1,1,1,1,0,1,true,
            [new(0,100,3,2,"BBNNEEAACCAA",[new("map",0,0,[new(11,[new(100,200,0)],"",Source)]),
                new("map",1,0,[new(12,[new(100,200,0)],"",Source)]),new("boss",2,0,[new(13,[],"",Source)]),
                new("map",1,1,[new(14,[new(300,400,0)],"",Source)])],[new(0,0)],[new(2,0)])],
            ImmutableDictionary<string,int>.Empty.Add("follower",1),
            ImmutableDictionary<string,ImmutableArray<uint>>.Empty.Add("follower",[407000679]),[1,1],Source,new('C',64))];
        public LocalWeiyangFloorResource? GetFloor(byte floor)=>Floors.FirstOrDefault(f=>f.Number==floor);
        public LocalWeiyangCompassTemplate? GetCompassTemplate(uint item)=>Compasses.FirstOrDefault(c=>c.ItemId==item);
        public LocalWeiyangDungeonResource? GetDungeonResource(uint id)=>Dungeons.FirstOrDefault(d=>d.Id==id);
        public LocalWeiyangDropResources? GetDropResources(byte floor)=>null;
        public LocalWeiyangBuffResource? GetBuff(int id)=>null;
        public LocalWeiyangStaticProjection Project(uint dungeon,byte maze)
        {
            var start=new LocalDungeonRoom(0,0,11,[],1);
            return new(new('C',64),new(201,100,0,2,0,start){BasisLevel=100,Difficulty=1,EntryFatigueCost=1,
                RoomFatigueCost=0,DisableClearReward=true,MazeIndex=maze,ResourceHash=new('D',64),
                Rooms=[start,new(1,0,12,[],13),new(2,0,13,[new(9,100,3)],4),new(1,1,14,[],2)]});
        }
    }
    private sealed record Fixture(LocalAccountSnapshot Account,LocalDungeonState Run,LocalDungeonRoom Room,
        ushort Actor,LocalDungeonMonster Monster,LocalDungeonDeathCommand Report);
    private static Fixture Create()
    {
        var owner=Guid.NewGuid();var runId=Guid.NewGuid();var catalog=new Catalog();
        var plan=LocalWeiyangRunPlanner.Plan(catalog,101,runId,7,"Test/altar-allocation/v1",_=>0,
            (_,_)=>new(0,[new("follower",new(1,1),new(407000679,100,0))]),catalog.Project,_=>true);
        var room=plan.Definition.Rooms.Single(r=>r.X==1&&r.Y==1);
        var character=new LocalCharacter(1,0,"test",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),125,1,0,0,0,0,new('A',64))
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}}};
        var account=new LocalAccountSnapshot("local",owner,2,LocalEntryPhase.TownReady,[character],character);
        var template=new LocalItemTemplate(101,LocalItemKind.WeiyangCompass,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,new('A',64))
            {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,0,"",6,201)};
        var compass=new LocalItemAsset(Guid.NewGuid(),template,1,48,0,new(0,0){WeiyangCompass=new()},ImmutableArray.Create(new byte[119]),[]);
        var run=new LocalDungeonState(owner,2,1,LocalDungeonPhase.Ready,246,[],plan.Definition,7)
            {RunId=runId,Room=room,InitializedRooms=ImmutableHashSet.Create((room.X,room.Y)),
                WeiyangEntry=new(plan,compass,0,DateTimeOffset.UnixEpoch,LocalWeiyangEntryRules.Key(runId))};
        ushort actor=LocalDungeonNavigation.ActorBase(run);var body=new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),character.Id);
        body[73]=0xA5;
        return new(account,run,room,actor,room.Monsters[0],new(actor,character.Id,body.ToImmutableArray()));
    }
    private static LocalWeiyangAltarObservation Observe(Fixture f)
        =>LocalWeiyangAltarRules.Capture(f.Account,f.Run,f.Room,f.Actor,f.Monster,f.Report);
    private static Task CompleteObservation()
    {
        var f=Create();var proof=Observe(f);
        Check.Equal(LocalDungeonCombatRules.Source,proof.Source);Check.Equal(LocalWeiyangAltarRules.Policy,proof.Policy);
        Check.Equal(f.Account.OwnerGuid,proof.OwnerGuid);Check.Equal(f.Account.Epoch,proof.Epoch);Check.Equal(f.Run.RunId,proof.RunId);
        Check.Equal(f.Actor,proof.Actor);Check.Equal(f.Monster.Code,proof.Template);Check.Equal(f.Monster.Level,proof.Level);
        Check.Equal(f.Run.WeiyangEntry!.RunPlan.Hash,proof.RunPlanHash);Check.Equal(0,proof.RoomIndex);Check.Equal(0,proof.EventPositionIndex);
        Check.Equal(new LocalWeiyangEventPosition(300,400,0),proof.EventPosition);
        Check.Equal(Convert.ToHexString(f.Report.CompleteBody.AsSpan()),proof.BodyHex);
        var roundTrip=JsonSerializer.Deserialize<LocalWeiyangAltarObservation>(JsonSerializer.Serialize(proof))!;
        Check.Equal(proof,roundTrip);LocalWeiyangAltarRules.ValidateRecorded(f.Run,f.Room,f.Actor,f.Monster,roundTrip);
        return Task.CompletedTask;
    }
    private static Task RejectedObservation()
    {
        var f=Create();
        foreach(var changed in new[]{f with {Account=f.Account with {OwnerGuid=Guid.NewGuid()}},f with {Account=f.Account with {Epoch=3}},
            f with {Run=f.Run with {Phase=LocalDungeonPhase.Loading}},f with {Run=f.Run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty}},
            f with {Run=f.Run with {Room=f.Run.Definition!.Start}},f with {Run=f.Run with {DeadActors=ImmutableHashSet.Create(f.Actor)}},
            f with {Run=f.Run with {WeiyangEntry=null}},f with {Actor=checked((ushort)(f.Actor+1))},
            f with {Room=f.Room with {MapId=999}},f with {Monster=f.Monster with {Code=407001205}},
            f with {Report=f.Report with {ActorKey=999}},f with {Report=f.Report with {ReportedOwnerKey=2}},
            f with {Report=f.Report with {CompleteBody=f.Report.CompleteBody.RemoveAt(0)}}})
            Check.Throws<InvalidDataException>(()=>Observe(changed));
        var dead=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {Progression=f.Account.Selected.Gameplay.Progression with {Hp=0}}};
        Check.Throws<InvalidDataException>(()=>Observe(f with {Account=f.Account with {Characters=[dead],Selected=dead}}));
        return Task.CompletedTask;
    }
    private static Task CommittedObservation()
    {
        var f=Create();var proof=Observe(f);
        var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(LocalDungeonCombatRules.Input(f.Account,f.Run,f.Room,f.Actor,f.Monster,f.Report,new('E',64),1))!;
        // History validation may run after another room was loaded; the receipt
        // is still tied to its original owner, allocation and complete C39.
        var history=f.Run with {Phase=LocalDungeonPhase.Loading,Room=f.Run.Definition!.Start,DeadActors=ImmutableHashSet.Create(f.Actor)};
        LocalWeiyangAltarRules.ValidateCommitted(history,f.Room,f.Actor,f.Monster,input,proof);
        foreach(var altered in new[]{proof with {Source="ServerAuthoritative"},proof with {Policy="other"},proof with {OwnerGuid=Guid.NewGuid()},
            proof with {Epoch=3},proof with {RunId=Guid.NewGuid()},proof with {Actor=402},proof with {Template=407000680},
            proof with {MapId=999},proof with {RunPlanHash=new('F',64)},proof with {EventPosition=new(1,2,3)},
            proof with {BodyHex=proof.BodyHex[..^2]+"00"}})
            Check.Throws<InvalidDataException>(()=>LocalWeiyangAltarRules.ValidateCommitted(f.Run,f.Room,f.Actor,f.Monster,input,altered));
        foreach(var altered in new[]{input with {Account="cloud:123"},input with {Epoch=3},input with {OwnerGuid=Guid.NewGuid()},
            input with {Body=input.Body+"AAAA"},input with {Actor=402},input with {Source="ServerAuthoritative"}})
            Check.Throws<InvalidDataException>(()=>LocalWeiyangAltarRules.ValidateCommitted(f.Run,f.Room,f.Actor,f.Monster,altered,proof));
        return Task.CompletedTask;
    }
}
