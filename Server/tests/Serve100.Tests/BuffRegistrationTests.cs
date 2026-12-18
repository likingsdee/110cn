using System.Buffers.Binary;
using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class BuffRegistrationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("BUFF registration independent native1421 1360 1361 bytes and UID source rules",Rules);
        yield return("BUFF registration Mode1 full and lightweight preserve learned selection in native field",ActorSelection);
        yield return("BUFF registration restores equipment after town and dungeon actor rebuild without toggling selection",ActorRefresh);
        yield return("BUFF registration SQLite repeat no writes rollback released preparation and retired owner",Transaction);
        yield return("BUFF registration unknown COMMIT retires owner and reads actual saved preference",Unknown);
    }
    internal sealed class NativeView
    {
        public ushort Skill;
        public readonly Dictionary<byte,(byte List,ushort Slot)> Items=[];
        public void Apply(ushort opcode,byte[] body)
        {
            int at=0;
            if(opcode==1361){ushort value=BinaryPrimitives.ReadUInt16LittleEndian(body);Skill=Skill==value?(ushort)0:value;at=2;}
            else Check.Equal((ushort)1360,opcode);
            int count=body[at++];
            for(int i=0;i<count;i++)
            {
                byte enabled=body[at++],part=body[at++],list=body[at++];ushort slot=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(at));at+=2;
                if(enabled==0)Items.Remove(part);else Items[part]=(list,slot);
            }
            Check.Equal(body.Length,at);
        }
    }
    private static async Task ActorSelection()
    {
        var f=await LocalGmGameTests.New("buff-actor-selection");var original=f.Account.Selected!;
        var selected=original with {Gameplay=original.Gameplay with {BuffRegistration=new(12,ImmutableDictionary<byte,Guid>.Empty)}};
        var view=LocalEntryModule.View(selected);Check.Equal((ushort)12,view.BuffSkill);Check.Equal(0,view.Worn.Count);
        foreach(bool full in new[]{false,true})
        {
            byte[] body=LocalEntryPackets.Mode1(view,full),empty=LocalEntryPackets.Mode1(view with {BuffSkill=0},full);
            // Native Mode1:21-byte header, actorId2, EXP8, stats block4+92,
            // mask1, empty worn count1, U32 tail and jade count0. Skill is U16@134.
            Check.Bytes([12,0,0],body[134..137]);Check.Equal(body.Length,empty.Length);
            Check.Equal((ushort)12,LocalEntryTests.WalkActor(body,1).BuffSkill);
            body[134]=body[135]=0;Check.Bytes(empty,body);
        }
        Check.Equal((ushort)0,LocalEntryModule.View(original).BuffSkill);
        Check.Equal((ushort)0,LocalEntryModule.View(selected with {Gameplay=selected.Gameplay with {Skills=[]}}).BuffSkill);
        Check.True(original.Gameplay.BuffRegistration is null);Check.Equal(12,selected.Gameplay.BuffRegistration!.Skill);
    }
    private static async Task Rules()
    {
        var dto=LocalBuffRegistrationPackets.Read(Convert.FromHexString("05010C000900"));
        Check.Equal((ushort)261,dto.Skill);Check.Equal((byte)12,dto.Part);Check.Equal((byte)0,dto.List);Check.Equal((ushort)9,dto.Slot);
        Check.Bytes([1],LocalBuffRegistrationPackets.Accepted());Check.Bytes([0,0,0],LocalBuffRegistrationPackets.Rejected());
        foreach(int size in new[]{0,5,7,12})Check.Throws<ProtocolException>(()=>LocalBuffRegistrationPackets.Read(new byte[size]));
        byte[] wire=LocalBuffRegistrationPackets.Equipment([new(12,0,11),new(26,7,2)]);
        Check.Equal(191,wire.Length);Check.Equal((byte)38,wire[0]);Check.Bytes([1,12,0,11,0],wire[(1+12*5)..(1+13*5)]);
        Check.Bytes([0,13,49,255,255],wire[(1+13*5)..(1+14*5)]);
        foreach(ushort current in new ushort[]{0,12,261})
        {
            var view=new NativeView{Skill=current};view.Items[13]=(0,50);
            view.Apply(1361,LocalBuffRegistrationPackets.Selection(0,wire));
            view.Apply(1361,LocalBuffRegistrationPackets.Selection(261,wire));
            Check.Equal((ushort)261,view.Skill);Check.Equal(((byte)0,(ushort)11),view.Items[12]);Check.True(!view.Items.ContainsKey(13));
        }
        var f=await New("rules");var original=f.Account.Selected!;var source=LocalItemRules.All(f.Assets).First();
        var next=LocalBuffRegistrationRules.Plan(f.Account,f.Assets,new(12,12,0,source.Slot),new LocalGameplayRulesTests.SkillsCatalog(),1);
        Check.Equal(source.InstanceId,next.Gameplay.BuffRegistration!.Items[12]);Check.True(original.Gameplay.BuffRegistration is null);
        var rows=LocalItemRules.All(f.Assets).Select(r=>r.InstanceId==source.InstanceId?r with {Slot=11}:r);
        var moved=LocalItemRules.WithItems(f.Assets,rows);var slots=LocalBuffRegistrationRules.Slots(next,moved,1);
        Check.Equal((ushort)11,slots.Single().Slot);Check.Equal(2,LocalItemRules.All(moved).Length);
        var missing=LocalItemRules.WithItems(moved,LocalItemRules.All(moved).Where(r=>r.InstanceId!=source.InstanceId));
        Check.True(LocalBuffRegistrationRules.Slots(next,missing,1).IsEmpty);
        Check.Throws<InvalidDataException>(()=>LocalBuffRegistrationRules.Plan(f.Account,f.Assets,new(12,13,0,source.Slot),new LocalGameplayRulesTests.SkillsCatalog(),1));
        Check.Throws<InvalidDataException>(()=>LocalBuffRegistrationRules.Plan(f.Account,f.Assets,new(999,38,49,ushort.MaxValue),new LocalGameplayRulesTests.SkillsCatalog(),1));
        Check.Throws<InvalidDataException>(()=>LocalBuffRegistrationRules.Validate(new(0,ImmutableDictionary<byte,Guid>.Empty.Add(12,Guid.Empty))));
        var avatar=SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar);var pet=SpecialAssetsTests.Asset(LocalSpecialItemKind.Pet,2,200) with {Slot=2};
        var special=original with {Gameplay=original.Gameplay with {SpecialAssets=new([avatar,pet])}};
        var a=LocalBuffRegistrationRules.Plan(f.Account with {Selected=special},f.Assets,new(12,0,1,0),new LocalGameplayRulesTests.SkillsCatalog(),1);
        var both=LocalBuffRegistrationRules.Plan(f.Account with {Selected=a},f.Assets,new(12,26,7,2),new LocalGameplayRulesTests.SkillsCatalog(),1);
        Check.Equal(avatar.InstanceId,both.Gameplay.BuffRegistration!.Items[0]);Check.Equal(pet.InstanceId,both.Gameplay.BuffRegistration.Items[26]);
        Check.True(ReferenceEquals(special.Gameplay.SpecialAssets,both.Gameplay.SpecialAssets));
        var relocated=both with {Gameplay=both.Gameplay with {SpecialAssets=new([avatar with {Slot=15},pet with {Slot=3}])}};
        var specialSlots=LocalBuffRegistrationRules.Slots(relocated,f.Assets,1);Check.Equal((ushort)15,specialSlots.Single(x=>x.Part==0).Slot);Check.Equal((ushort)3,specialSlots.Single(x=>x.Part==26).Slot);

    }
    private sealed class ActorRefreshHandler(LocalGmGameTests.Fixture fixture):IFrameHandler
    {
        public bool Refresh=true;
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(Refresh)
                foreach(bool full in new[]{false,true})
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,
                        LocalActorProjection.Mode1(context,LocalEntryModule.View(fixture.Account.Selected!),full)),token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,120,packet.Sequence,LocalEntryPackets.TownScene()),token);
            return new("BuffActorRefresh");
        }
    }
    private static async Task ActorRefresh()
    {
        var bootstrap=new Bootstrap();await using var owner=new GameSession(4,bootstrap);
        var f=bootstrap.F=await New("actor-refresh",owner.Id);var source=LocalItemRules.All(f.Assets).First();
        var selected=LocalBuffRegistrationRules.Plan(f.Account,f.Assets,new(12,12,0,source.Slot),new LocalGameplayRulesTests.SkillsCatalog(),1);
        f.Account=f.Account with {Selected=selected};
        var actorHandler=new ActorRefreshHandler(f);
        var handler=LocalBuffRegistrationModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,16),actorHandler)],
            ()=>DateTimeOffset.FromUnixTimeSeconds(1)).Single(r=>r.Key.Opcode==16).Value;
        var frames=new List<WirePacket>();var native=new NativeView();
        var context=new RouteContext(owner,(bytes,_)=>
        {
            var wire=PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient);frames.Add(wire);
            if(wire is {Class:0,Opcode:2}&&wire.Body[0]==1)
            {native.Skill=LocalEntryTests.WalkActor(wire.Body,1).BuffSkill;native.Items.Clear();}
            if(wire.Opcode is 1360 or 1361)native.Apply(wire.Opcode,wire.Body);
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,16,1,[]),TransportKind.Game,PacketDirection.ClientToServer);
        await owner.SubmitAsync(new ObserveFrameCommand("BuffBoot"));await handler.HandleAsync(request,context,default);
        Check.Equal((ushort)12,native.Skill);Check.Equal(((byte)0,source.Slot),native.Items[12]);
        foreach(var phase in new[]{LocalDungeonPhase.Loading,LocalDungeonPhase.Ready,LocalDungeonPhase.Idle})
        {
            f.Run=new(owner.Id,f.Account.Epoch,selected.Id,phase,1,[]);
            // Progress writes may advance the character revision without replacing inventory.
            f.Account=f.Account with {Selected=selected with {Revision=selected.Revision+1}};
            await owner.SubmitAsync(new ObserveFrameCommand("BuffBoot"));frames.Clear();
            await handler.HandleAsync(request,context,default);
            Check.Equal(2,frames.Count(p=>p.Opcode==2));Check.Equal(0,frames.Count(p=>p.Opcode==1361));
            Check.Equal(1,frames.Count(p=>p.Opcode==1360));Check.Equal((ushort)1360,frames[^1].Opcode);
            Check.Equal((ushort)12,native.Skill);Check.Equal(((byte)0,source.Slot),native.Items[12]);
            actorHandler.Refresh=false;frames.Clear();await handler.HandleAsync(request,context,default);
            Check.Equal(0,frames.Count(p=>p.Opcode is 1360 or 1361));actorHandler.Refresh=true;
        }
        f.Assets=f.Assets with {Epoch=f.Account.Epoch+1};
        await owner.SubmitAsync(new ObserveFrameCommand("BuffBoot"));frames.Clear();await handler.HandleAsync(request,context,default);
        Check.Equal(0,frames.Count(p=>p.Opcode is 1360 or 1361));
    }
    internal static async Task<LocalGmGameTests.Fixture> New(string name,Guid? owner=null)
    {
        var f=await LocalGmGameTests.New("buff-"+name,owner);
        Check.Equal(LocalGmStatus.Granted,(await f.Gm(new LocalGmCommand("//item 120",Guid.NewGuid().ToString("N")))).Result);
        Check.Equal(LocalGmStatus.Granted,(await f.Gm(new LocalGmCommand("//item 120",Guid.NewGuid().ToString("N")))).Result);
        return f;
    }
    private static async Task Transaction()
    {
        var f=await New("transaction");var executor=new LocalBuffRegistrationExecutor(f.Store,new LocalGameplayRulesTests.SkillsCatalog(),new FoundationExecutor());
        var request=new LocalBuffRegistrationCommand(12,12,0,9);string initial=Facts(f.Path);
        var abandoned=await executor.ExecuteAsync(request,f.Context,default);Check.True(abandoned.Prepared is not null);abandoned.Prepared!.Dispose();Check.Equal(initial,Facts(f.Path));
        Sql(f.Path,"CREATE TRIGGER buff_fail BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'buff save rollback'); END");
        var failed=await executor.ExecuteAsync(request,f.Context,default);Check.Equal(LocalGameplayStatus.PersistenceFailure,((LocalGameplayOutcome)failed.Outcome!).Result);Check.Equal(initial,Facts(f.Path));
        Sql(f.Path,"DROP TRIGGER buff_fail");
        var outcome=(LocalGameplayOutcome)f.Apply(await executor.ExecuteAsync(request,f.Context,default)).Outcome!;Check.Equal(LocalGameplayStatus.Accepted,outcome.Result);
        var saved=f.Account.Selected!.Gameplay.BuffRegistration!;string facts=Facts(f.Path);
        Check.Equal(LocalGameplayStatus.Unchanged,((LocalGameplayOutcome)(await executor.ExecuteAsync(request,f.Context,default)).Outcome!).Result);Check.Equal(facts,Facts(f.Path));
        var stale=f.Context;await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default))
        {login.Commit();Check.True(LocalBuffRegistrationRules.Same(saved,login.Proposed.Characters.Single().Gameplay.BuffRegistration));}
        var rejected=await executor.ExecuteAsync(request,stale,default);Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)rejected.Outcome!).Result);
        Check.Equal(facts,Facts(f.Path));
    }
    private sealed record Boot(LocalGmGameTests.Fixture F):IModuleOutcome
    {public string Status=>"BuffBoot";public ImmutableArray<IModuleState> StateChanges=>[F.Account,F.Assets,F.Run??LocalDungeonState.Empty];}
    private sealed class Bootstrap:ICommandExecutor
    {
        public LocalGmGameTests.Fixture F=null!;public ICommandExecutor Inner=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"BuffBoot"}?ValueTask.FromResult(new CommandEffect("BuffBoot",new Boot(F))):Inner.ExecuteAsync(command,context,token);
    }
    private static async Task Unknown()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var bootstrap=new Bootstrap();await using var owner=new GameSession(4,bootstrap);var f=bootstrap.F=await New("unknown",owner.Id);
            var store=new PotionTests.FaultStore(f.Store){Next=fault};bootstrap.Inner=new LocalBuffRegistrationExecutor(store,new LocalGameplayRulesTests.SkillsCatalog(),new FoundationExecutor());
            await owner.SubmitAsync(new ObserveFrameCommand("BuffBoot"));Exception? error=null;
            try{await owner.SubmitAsync(new LocalBuffRegistrationCommand(12,12,0,9));}catch(Exception e){error=e;}
            Check.True(ReferenceEquals(error,store.Cause));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.True(!owner.Snapshot.Active);
            var cold=await new SqliteStateStore(f.Path).ReadLocalEntryAsync(owner.Id,f.Account.Epoch,default);
            Check.Equal(fault==PotionTests.Fault.After,cold.Characters.Single().Gameplay.BuffRegistration is not null);
            Check.Equal(2,LocalItemRules.All(await f.Store.ReadAssetsAsync(cold,default)).Length);
        }
    }
    internal static void Sql(string path,string text)
    {using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());db.Open();using var cmd=db.CreateCommand();cmd.CommandText=text;cmd.ExecuteNonQuery();}
    private static string Facts(string path)
    {using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());db.Open();using var cmd=db.CreateCommand();cmd.CommandText="SELECT revision||':'||gameplay_json FROM local_entry_characters";return (string)cmd.ExecuteScalar()!;}
}
