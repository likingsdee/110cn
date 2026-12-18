using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class DuelTrainingArcadeTests
{
    private static readonly string Hash=new('A',64);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Duel training Arcade80 81 82 qualify only their complete resource rounds and exact owner target stage",Rounds);
        yield return("Duel training Arcade refuses missing stages delegation target collisions and mismatched difficulty",Admission);
        yield return("Duel training losses reject stale restarts and ordinary Arcade never qualifies a training callback",Isolation);
        yield return("Duel training native same room revive fences stale attempts budget and unearned wins",Revives);
        yield return("Duel combination C50 kind1 zero difficulty retains its independent native header grammar",PracticeWire);
        yield return("Native N41 custom title length preserves room map mode and self UID for practice and Arcade",RoomTitle);
        yield return("Duel combination WAIT rooms admit only their delegated callback and transfer to Arcade after persisted stage1",PracticeRooms);
        yield return("Duel practice lobby ignores active training targets and fences delegation channel readiness and level",PracticeLobbyIsolation);
    }
    private static Task PracticeWire()
    {
        byte[] body=[0,2,0,0,0,65,73,0,0,0,1,0];
        var request=LocalArcadePackets.ReadCreate(body);Check.True(request.Supported);
        Check.Equal((byte)1,request.Kind);Check.Equal((byte)0,request.Difficulty);Check.Bytes([65,73],request.Title);
        foreach(int offset in new[]{0,7,9,10,11})
        {
            var invalid=body.ToArray();invalid[offset]=offset==10?(byte)2:(byte)1;
            Check.True(!LocalArcadePackets.ReadCreate(invalid).Supported);
        }
        Check.Throws<ProtocolException>(()=>LocalArcadePackets.ReadCreate(body.AsSpan(0,body.Length-1)));
        Check.Throws<ProtocolException>(()=>LocalArcadePackets.ReadCreate([..body,0]));
        // Native037186D6 requires mode6 to show UI578. Kind1/mode1 would
        // skip both that UI and the ordinary room UI on ranked type8.
        var room=new byte[43];room[0]=1;room[2]=1;room[9]=1;room[11]=0x74;room[12]=0xC3;room[13]=6;room[14]=1;room[15]=7;
        for(int at=17;at<38;at++)room[at]=255;
        Check.Bytes(room,LocalArcadePackets.Room(1,7,50036,LocalArcadePackets.PracticeMode));
        Check.Bytes([1,0,6,1,0,255,255,255],LocalArcadePackets.Leave(1,LocalArcadePackets.PracticeMode));
        Check.Bytes([1,0,0,0,0x74,0xC3,6,0,0,0,0],LocalArcadePackets.RemoveRoom(1,50036,LocalArcadePackets.PracticeMode));
        Check.Bytes([1,0,1,0,0x74,0xC3,6,0,0,0,0],LocalArcadePackets.ReturnToWait(1,50036,LocalArcadePackets.PracticeMode));
        Check.Bytes([1,0,1,0,0x74,0xC3,10,0,0,0,0],LocalArcadePackets.ReturnToWait(1,50036));
        foreach(byte mode in new byte[]{0,1,2,3,9,11,255})
        {
            Check.Throws<ProtocolException>(()=>LocalArcadePackets.Room(1,7,50036,mode));
            Check.Throws<ProtocolException>(()=>LocalArcadePackets.Leave(1,mode));
            Check.Throws<ProtocolException>(()=>LocalArcadePackets.RemoveRoom(1,50036,mode));
            Check.Throws<ProtocolException>(()=>LocalArcadePackets.ReturnToWait(1,50036,mode));
        }
        return Task.CompletedTask;
    }
    private static Task RoomTitle()
    {
        // Independent consumer grammar from 0340D4FF..0340D7DB and
        // 04FB420E: preset0 always reads U32, including the fallback title.
        // Captured failing body, character2: missing length shifts map to2
        // and removes self UID from every seat; it also exhausts the tail.
        byte[] reported=Convert.FromHexString("0100010000010074C301010200FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF0000000000");
        Check.Throws<EndOfStreamException>(()=>Consume(reported,1));
        foreach(byte mode in new byte[]{6,10})Consume(LocalArcadePackets.Room(1,2,50036,mode),mode);
        return Task.CompletedTask;

        static void Consume(byte[] body,byte expectedMode)
        {
            using var stream=new MemoryStream(body);using var reader=new BinaryReader(stream);
            ushort count=reader.ReadUInt16();ushort room=reader.ReadUInt16();byte title=reader.ReadByte();
            if(title==0)
            {
                uint length=reader.ReadUInt32();
                if(length is >0 and <64)
                    for(uint i=0;i<length;i++)reader.ReadByte();
            }
            byte state=reader.ReadByte();sbyte master=reader.ReadSByte();ushort map=reader.ReadUInt16();byte mode=reader.ReadByte();
            var seats=new (byte State,ushort Uid)[8];
            for(int i=0;i<8;i++)seats[i]=(reader.ReadByte(),reader.ReadUInt16());
            byte tail=reader.ReadByte();uint last=reader.ReadUInt32();
            Check.Equal(stream.Length,stream.Position);Check.Equal((ushort)1,count);Check.Equal((ushort)1,room);
            Check.Equal((byte)1,state);Check.Equal((sbyte)0,master);Check.Equal((ushort)50036,map);Check.Equal(expectedMode,mode);
            Check.Equal(((byte)1,(ushort)2),seats[0]);Check.True(seats.Skip(1).All(s=>s==((byte)255,ushort.MaxValue)));
            Check.Equal((byte)0,tail);Check.Equal(0u,last);
        }
    }
    private static LocalQuestDefinition Quest(ushort id)=>LocalQuestCatalog.Parse(id,LocalGameplayRulesTests.MeetNpc) with
    {
        Kind=LocalQuestKind.DuelTraining,Subtype=-1,Data=id switch{2672=>[1,1,1,0],2673=>[1,0,0,2],_=>[1,1,1,1]},
        Hash=Hash,MinimumLevel=50,MaximumLevel=100,Required=[],UnsupportedReason=null
    };
    private static readonly ILocalQuestCatalog Quests=new LocalGameplayRulesTests.QuestCatalog(Quest(2672),Quest(2673),Quest(2674));
    private sealed class Arcade:ILocalArcadeCatalog
    {
        public Func<ushort,LocalArcadeDefinition,LocalArcadeDefinition>? Change;
        public LocalArcadeDefinition? Get(LocalCharacter character,byte difficulty)=>new(difficulty,1,99,ImmutableHashSet.Create(1201u),Hash);
        public LocalArcadeDefinition? GetTraining(LocalCharacter character,ushort questId)
        {
            if(questId is not (2672 or 2673 or 2674))return null;
            var definition=new LocalArcadeDefinition(questId==2674?(byte)1:(byte)0,questId==2674?4:2,99,ImmutableHashSet.Create(1201u,1202u),Hash)
            {
                Index=questId switch{2672=>80,2673=>81,_=>82},
                FixedOpponents=ImmutableDictionary<int,uint>.Empty.Add(1,1201),RandomOpponents=ImmutableHashSet.Create(1202u)
            };
            return Change?.Invoke(questId,definition)??definition;
        }
    }
    private static LocalArcadeCreateCommand Create(ushort id=2672)=>new(id==2674?(byte)1:(byte)0,true,
        [0,2,0,0,0,65,73,0,0,0,3,id==2674?(byte)2:(byte)1]);
    private static LocalArcadeCreateCommand Practice()=>new(0,true,[0,2,0,0,0,65,73,0,0,0,1,0]){Kind=1};
    private static LocalArcadeRoundCommand Report(byte phase,byte total,byte round,uint opponent,bool won=true)=>
        new(phase,opponent,total,round,phase==0?0u:500u,0,phase!=0&&won,123,456);
    private sealed class Fixture
    {
        public required QuestCinematicTests.Fixture F;
        public Arcade Catalog {get;}=new();
        public LocalArcadeState? Run;
        public LocalChannelState Channel=new(LocalChannelKind.RankedDuel,true,LocalDuelEntryRules.ArcadeEntrance);
        public bool Delegated=true;
        public ILocalQuestCatalog? QuestCatalog=Quests;
        public CommandContext Context()
        {
            var context=F.Context();var modules=context.Snapshot.Modules!.SetItem(typeof(LocalChannelState),Channel);
            if(Run is not null)modules=modules.SetItem(typeof(LocalArcadeState),Run);
            return context with {Snapshot=context.Snapshot with {Modules=modules}};
        }
        public async Task<LocalArcadeOutcome> Apply(SessionCommand command,LocalArcadeStatus expected)
        {
            string facts=F.Facts();var effect=await new LocalArcadeExecutor(F.Store,Catalog,new FoundationExecutor(),Delegated,QuestCatalog)
                .ExecuteAsync(command,Context(),default);
            Check.True(effect.Prepared is null);var result=(LocalArcadeOutcome)effect.Outcome!;Check.Equal(expected,result.Result);
            if(result.Apply)Run=result.Run;Check.Equal(facts,F.Facts());return result;
        }
        public async Task SetActive(ushort id,ImmutableArray<uint>? remaining=null,string? hash=null)
        {
            ImmutableArray<uint> counters=remaining??(id==2673?[1u,0u,0u]:[0u,0u,1u]);
            var receipts=ImmutableHashSet.Create("duel-accept:"+Guid.NewGuid().ToString("N"));
            for(int stage=0;stage<3;stage++)if(Quest(id).Data[stage]!=0&&counters[stage]==0)receipts=receipts.Add("duel-training:"+stage);
            var active=new LocalActiveQuest(hash??Hash,counters,receipts);
            var character=F.Account.Selected!;
            await F.Save(character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with
                {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(id,active)}}});
        }
        public static async Task<Fixture> Create(ushort id)
        {
            var f=await QuestCinematicTests.Fixture.Create("duel-arcade-"+id);var fixture=new Fixture{F=f};
            await f.Save(f.Account.Selected! with {Level=100});
            using(var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.Selected},false,default))
            {write.Commit();f.Account=write.Proposed;}
            f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
            await fixture.SetActive(id);return fixture;
        }
    }
    private static async Task Rounds()
    {
        foreach(ushort id in new ushort[]{2672,2673,2674})
        {
            var f=await Fixture.Create(id);byte stage=id==2673?(byte)0:(byte)2,total=id==2674?(byte)4:(byte)2;
            await f.Apply(Create(id),LocalArcadeStatus.Created);var created=f.Run!;string key=created.TrainingAcceptanceKey;
            Check.Equal(id,created.TrainingQuestId);Check.Equal(Hash,created.TrainingObjectiveHash);Check.Equal(stage,created.TrainingStage);
            Check.Equal(id==2672?(byte)80:id==2673?(byte)81:(byte)82,created.Definition.Index);
            Check.True(!created.QualifiesTraining(f.F.Account,id,Hash,stage,key));
            await f.Apply(Report(1,total,1,1201),LocalArcadeStatus.Rejected);
            await f.Apply(Report(0,total,1,1202),LocalArcadeStatus.Rejected);
            for(byte round=1;round<=total;round++)
            {
                uint opponent=round==1?1201u:1202u;
                if(round>1)await f.Apply(Report(0,total,round,1201),LocalArcadeStatus.Rejected);
                await f.Apply(Report(0,total,round,opponent),LocalArcadeStatus.RoundStarted);
                var started=f.Run;await f.Apply(Report(0,total,round,opponent),LocalArcadeStatus.ReportReplay);Check.True(ReferenceEquals(started,f.Run));
                await f.Apply(Report(1,total,round,opponent),round==total?LocalArcadeStatus.Completed:LocalArcadeStatus.RoundFinished);
                Check.Equal(round==total,f.Run!.QualifiesTraining(f.F.Account,id,Hash,stage,key));
                var finished=f.Run;await f.Apply(Report(1,total,round,opponent),LocalArcadeStatus.ReportReplay);Check.True(ReferenceEquals(finished,f.Run));
            }
            Check.True(!f.Run!.QualifiesTraining(f.F.Account with {Epoch=f.F.Account.Epoch+1},id,Hash,stage,key));
            Check.True(!f.Run.QualifiesTraining(f.F.Account with {OwnerGuid=Guid.NewGuid()},id,Hash,stage,key));
            Check.True(!f.Run.QualifiesTraining(f.F.Account,(ushort)(id+1),Hash,stage,key));
            Check.True(!f.Run.QualifiesTraining(f.F.Account,id,new string('B',64),stage,key));
            Check.True(!f.Run.QualifiesTraining(f.F.Account,id,Hash,(byte)(stage+1),key));
            Check.True(!f.Run.QualifiesTraining(f.F.Account,id,Hash,stage,"duel-accept:"+Guid.NewGuid().ToString("N")));
            await f.Apply(new LocalArcadeLeaveCommand(0,254),LocalArcadeStatus.Left);
            Check.True(f.Run!.QualifiesTraining(f.F.Account,id,Hash,stage,key));
        }
    }
    private static async Task Admission()
    {
        var f=await Fixture.Create(2672);f.Delegated=false;await f.Apply(Create(),LocalArcadeStatus.Rejected);f.Delegated=true;
        foreach(var channel in new[]{new LocalChannelState(LocalChannelKind.FreeDuel,true,LocalDuelEntryRules.ArcadeEntrance),
            new LocalChannelState(LocalChannelKind.RankedDuel,false,LocalDuelEntryRules.ArcadeEntrance),
            new LocalChannelState(LocalChannelKind.RankedDuel,true,new(10,0,550,300,5))})
        {f.Channel=channel;await f.Apply(Create(),LocalArcadeStatus.Rejected);}
        f.Channel=new(LocalChannelKind.RankedDuel,true,LocalDuelEntryRules.ArcadeEntrance);
        foreach(var remaining in new ImmutableArray<uint>[]{[1,0,1],[0,1,1],[0,0,0]})
        {await f.SetActive(2672,remaining);await f.Apply(Create(),LocalArcadeStatus.Rejected);}
        await f.SetActive(2672,hash:new string('B',64));await f.Apply(Create(),LocalArcadeStatus.Rejected);
        await f.SetActive(2672);f.QuestCatalog=null;await f.Apply(Create(),LocalArcadeStatus.Rejected);f.QuestCatalog=Quests;
        var character=f.F.Account.Selected!;
        await f.F.Save(character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with
            {Active=character.Gameplay.Quests.Active.Add(2673,new(Hash,[1,0,0],ImmutableHashSet<string>.Empty))}}});
        await f.Apply(Create(),LocalArcadeStatus.Rejected);
        await f.SetActive(2674);await f.Apply(Create(),LocalArcadeStatus.Rejected);
        f.Catalog.Change=(_,definition)=>definition with {Index=0};await f.Apply(Create(2674),LocalArcadeStatus.Rejected);
        f.Catalog.Change=(_,definition)=>definition with {SourceHash="unknown"};await f.Apply(Create(2674),LocalArcadeStatus.Rejected);
        f.Catalog.Change=null;await f.Apply(Create(2674),LocalArcadeStatus.Created);
    }
    private static async Task Isolation()
    {
        var f=await Fixture.Create(2672);await f.Apply(Create(),LocalArcadeStatus.Created);
        await f.Apply(Report(0,2,1,1201),LocalArcadeStatus.RoundStarted);
        await f.Apply(Report(1,2,1,1201,false),LocalArcadeStatus.RoundFinished);
        Check.True(f.Run!.Finished&&!f.Run.TrainingQualified);
        await f.Apply(Report(0,2,1,1201),LocalArcadeStatus.Rejected);
        await f.Apply(Report(1,2,1,1201),LocalArcadeStatus.Rejected);
        await f.Apply(Create(),LocalArcadeStatus.Created);Check.Equal((ushort)2,f.Run!.RoomId);
        await f.Apply(Report(0,2,1,1201),LocalArcadeStatus.RoundStarted);
        await f.SetActive(2672,hash:new string('B',64));await f.Apply(Report(1,2,1,1201),LocalArcadeStatus.Rejected);
        await f.SetActive(2672);await f.Apply(Report(1,2,1,1201),LocalArcadeStatus.Rejected); // New acceptance, same objective hash.
        await f.Apply(new LocalArcadeLeaveCommand(0,254),LocalArcadeStatus.Left);
        var character=f.F.Account.Selected!;await f.F.Save(character with {Gameplay=character.Gameplay with
            {Quests=character.Gameplay.Quests with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty}}});
        await f.Apply(Create(),LocalArcadeStatus.Created);await f.Apply(Report(0,1,1,1201),LocalArcadeStatus.RoundStarted);
        await f.Apply(Report(1,1,1,1201),LocalArcadeStatus.Completed);
        Check.Equal((ushort)0,f.Run!.TrainingQuestId);Check.True(!f.Run.QualifiesTraining(f.F.Account,2672,Hash,2,"duel-accept:synthetic"));
    }
    private static async Task Revives()
    {
        var f=await Fixture.Create(2672);
        f.Catalog.Change=(_,definition)=>definition with {MaximumRevives=1};
        await f.Apply(Create(),LocalArcadeStatus.Created);ushort room=f.Run!.RoomId;
        var start=Report(0,2,1,1201);
        var loss=Report(1,2,1,1201,false);
        await f.Apply(start,LocalArcadeStatus.RoundStarted);
        await f.Apply(loss,LocalArcadeStatus.RoundFinished);
        await f.Apply(start,LocalArcadeStatus.Rejected);
        await f.Apply(start with {Elapsed=600,Opponent=1202},LocalArcadeStatus.Rejected);
        await f.Apply(start with {Elapsed=600,Round=2},LocalArcadeStatus.Rejected);
        var retry=start with {Elapsed=600};
        await f.Apply(retry,LocalArcadeStatus.RoundStarted);
        await f.Apply(retry,LocalArcadeStatus.ReportReplay);
        Check.Equal(room,f.Run!.RoomId);Check.Equal(1,f.Run.RevivesUsed);Check.Equal(0,f.Run.CompletedRounds);
        Check.True(!f.Run.TrainingQualified);
        await f.Apply(loss,LocalArcadeStatus.ReportReplay); // Does not end the new attempt.
        await f.Apply(Report(1,2,1,1201),LocalArcadeStatus.Rejected); // Old elapsed value.
        await f.Apply(loss with {Elapsed=700},LocalArcadeStatus.RoundFinished);
        await f.Apply(start with {Elapsed=800},LocalArcadeStatus.Rejected); // Resource revive budget exhausted.
        await f.Apply(Create(),LocalArcadeStatus.Created);Check.Equal(0,f.Run!.RevivesUsed);
        await f.Apply(start,LocalArcadeStatus.RoundStarted);await f.Apply(loss,LocalArcadeStatus.RoundFinished);
        await f.Apply(retry,LocalArcadeStatus.RoundStarted);
        await f.Apply(Report(1,2,1,1201) with {Elapsed=600},LocalArcadeStatus.RoundFinished);
        Check.Equal(1,f.Run!.CompletedRounds);Check.True(!f.Run.TrainingQualified);
        await f.Apply(Report(0,2,2,1202) with {Elapsed=700},LocalArcadeStatus.RoundStarted);
        await f.Apply(Report(1,2,2,1202) with {Elapsed=700},LocalArcadeStatus.Completed);
        Check.True(f.Run!.TrainingQualified);
    }
    private static async Task PracticeLobbyIsolation()
    {
        var f=await Fixture.Create(2672);await f.SetActive(2672,[0,1,1]);
        foreach(var channel in new[]{new LocalChannelState(LocalChannelKind.Town,true,new(10,0,474,234,5)),
            new LocalChannelState(LocalChannelKind.RankedDuel,false,new(10,0,474,234,5)),
            new LocalChannelState(LocalChannelKind.FreeDuel,true,new(10,4,550,300,5))})
        {f.Channel=channel;await f.Apply(Practice(),LocalArcadeStatus.Rejected);}
        f.Channel=new(LocalChannelKind.RankedDuel,true,new(10,0,474,234,5));
        f.Delegated=false;await f.Apply(Practice(),LocalArcadeStatus.Rejected);f.Delegated=true;
        await f.F.Save(f.F.Account.Selected! with {Level=49});await f.Apply(Practice(),LocalArcadeStatus.Rejected);
        await f.F.Save(f.F.Account.Selected! with {Level=100});
        f.QuestCatalog=null; // Practice does not need a training quest catalog.
        await f.Apply(Practice(),LocalArcadeStatus.Created);
        var run=f.Run!;Check.Equal((byte)6,run.Mode);Check.Equal((ushort)0,run.TrainingQuestId);
        Check.Equal((byte)0,run.PracticeIndex);Check.True(!run.TrainingQualified);
        Check.True(!run.QualifiesTraining(f.F.Account,2672,Hash,1,
            LocalQuestDuelTraining.AcceptanceKey(f.F.Account.Selected!.Gameplay.Quests.Active[2672])));
        await f.Apply(Report(0,2,1,1201),LocalArcadeStatus.Rejected);
        await f.Apply(Create(),LocalArcadeStatus.Rejected);
        await f.Apply(new LocalArcadeLeaveCommand(0,254),LocalArcadeStatus.Left);
        Check.True(!f.Run!.TrainingQualified);
    }
    private static async Task PracticeRooms()
    {
        foreach(ushort id in new ushort[]{2672,2674})
        {
            var f=await Fixture.Create(id);await f.Apply(Practice(),LocalArcadeStatus.Rejected);
            await f.SetActive(id,[1,1,1]);await f.Apply(Practice(),LocalArcadeStatus.Rejected);
            await f.SetActive(id,[0,1,1]);f.Delegated=false;await f.Apply(Practice(),LocalArcadeStatus.Rejected);f.Delegated=true;
            await f.Apply(Practice(),LocalArcadeStatus.Created);var practice=f.Run!;
            Check.Equal((byte)6,practice.Mode);Check.Equal(id==2672?(byte)12:(byte)13,practice.PracticeIndex);Check.Equal((byte)1,practice.TrainingStage);
            string key=practice.TrainingAcceptanceKey;
            Check.True(practice.QualifiesTraining(f.F.Account,id,Hash,1,key));
            Check.True(!(practice with {Mode=10}).QualifiesTraining(f.F.Account,id,Hash,1,key));
            Check.True(!(practice with {Mode=1}).QualifiesTraining(f.F.Account,id,Hash,1,key));
            Check.True(!(practice with {PracticeIndex=0}).QualifiesTraining(f.F.Account,id,Hash,1,key));
            Check.True(f.F.Account.Selected!.Gameplay.Quests.Active[id].Remaining.SequenceEqual(new uint[]{0,1,1}));
            await f.Apply(Practice(),LocalArcadeStatus.CreateReplay);Check.True(ReferenceEquals(practice,f.Run));
            await f.Apply(Report(0,(byte)practice.Definition.Rounds,1,1201),LocalArcadeStatus.Rejected);
            await f.Apply(Create(id),LocalArcadeStatus.Rejected);
            if(id==2674)
            {
                await f.Apply(new LocalArcadeLeaveCommand(0,254),LocalArcadeStatus.Left);
                Check.True(f.Run!.QualifiesTraining(f.F.Account,id,Hash,1,key));
            }
            // Simulate only the separately tested durable C33 transaction. Room
            // creation itself must not zero the combination objective.
            await f.F.Save(LocalQuestDuelTraining.Advance(f.F.Account.Selected!,Quests.Get(id)!,1));
            var next=await f.Apply(Create(id),LocalArcadeStatus.Created);
            Check.Equal((byte)10,f.Run!.Mode);Check.Equal((byte)0,f.Run.PracticeIndex);Check.Equal((byte)2,f.Run.TrainingStage);
            Check.True(!f.Run.TrainingQualified);Check.Equal(key,f.Run.TrainingAcceptanceKey);
            Check.Equal(id==2672,ReferenceEquals(practice,next.ReplacedRoom));
        }
        var disabled=await Fixture.Create(2673);await disabled.Apply(Practice(),LocalArcadeStatus.Rejected);
    }
}
