using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalCollectBoxTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("CollectBox 100 native select add remove extension and notice byte vectors",()=>
        {
            Check.Equal(new LocalCollectBoxRequest(10,0,0),LocalCollectBoxPackets.Read(1015,[10]));
            Check.Equal(new LocalCollectBoxRequest(10,65,0x12345678),LocalCollectBoxPackets.Read(1016,[10,0,65,0,0x78,0x56,0x34,0x12]));
            Check.Equal(new LocalCollectBoxRequest(11,0,0x12345678),LocalCollectBoxPackets.Read(1017,[11,0x78,0x56,0x34,0x12]));
            Check.Bytes([1,11],LocalCollectBoxPackets.Accepted(1015,new(11,0,0)));
            Check.Bytes([1],LocalCollectBoxPackets.Accepted(1016,new(10,65,4)));
            Check.Bytes([1,1,0x78,0x56,0x34,0x12],LocalCollectBoxPackets.Accepted(1018,new(1,65,0x12345678)));
            Check.Bytes([10,1,0,0,0,0,1,1,0x78,0x56,0x34,0x12],LocalCollectBoxPackets.State(10,true,0,true,[0x12345678]));
            Check.Throws<ProtocolException>(()=>LocalCollectBoxPackets.Read(1016,[10,1,65,0,1,0,0,0]));
            Check.Throws<ProtocolException>(()=>LocalCollectBoxPackets.Read(1017,[10,0,0,0,0]));
            return Task.CompletedTask;
        });
    }
    public static IEnumerable<(string,Func<Task>)> Full()
    {
        yield return ("CollectBox historical recovery preserves original item without activation",Legacy);
        yield return ("CollectBox real eleven PVF pages and twenty 2021 bead templates",Resources);
        yield return ("CollectBox MySQL 2021 atomic transfers cold reconnect character ownership and shared effects",Storage);
    }
    private static PvfResourceProvider Provider()=>new(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
        Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
    private static Task Resources()
    {
        using var p=Provider();var catalog=new LocalCollectBoxCatalog(p);Check.Equal(11,catalog.Boxes.Count);
        var open=catalog.Boxes.Where(b=>b.Enabled).ToArray();Check.True(open.Select(b=>b.Index).SequenceEqual(new byte[]{10,11}));
        var templates=new LocalPvfItemTemplates(p);
        var ids=open.SelectMany(b=>b.Slots).Where(i=>i>0).Select(i=>(uint)i).ToArray();
        Check.Equal(20,ids.Length);templates.Prepare(ids);
        foreach(uint id in ids)Check.True(templates.Get(id) is {Kind:LocalItemKind.Stackable},$"Missing collection template {id}");
        Check.Equal((uint)1,catalog.Boxes[0].Extensions[10007344]);
        Check.True(open[0].OptionTags.SequenceEqual(new[]{8,8,8,8,8,0,9,9,0,9,9,9}));
        Check.True(open[1].OptionTags.SequenceEqual(new[]{10,10,10,10,10,0,11,11,0,11,11,11}));
        return Task.CompletedTask;
    }

    private static async Task Legacy()
    {
        using var p=Provider();var catalog=new LocalCollectBoxCatalog(p);var oldBox=catalog.Boxes[7];
        uint id=(uint)oldBox.Slots[0];var templates=new LocalPvfItemTemplates(p);templates.Prepare([id]);
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var asset=LocalAssetMutations.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(templates.Get(id)!,1,new(0,0)))
            .Items.Single(row=>row.Template.TemplateId==id) with {InstanceId=Guid.NewGuid()};
        var historical=asset with {Attributes=asset.Attributes with {ExpiresAt=1},Raw119=asset.Raw119.SetItem(45,0xAB)};
        var state=new LocalCollectBoxState(11,[new LocalCollectBoxBead(8,0,historical)]);
        var who=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {CollectBox=state}};
        var account=f.Account with {Selected=who,Characters=[who]};
        var now=DateTimeOffset.UtcNow;
        var recover=LocalCollectBoxRules.Plan(account,f.Assets,new(LocalCollectBoxAction.Remove,8,0,id),oldBox,now,null);
        Check.Equal((byte)11,recover.Character.Gameplay.CollectBox!.Selected);Check.True(recover.Character.Gameplay.CollectBox.Beads.IsEmpty);
        var returned=recover.Assets.Items.Single(r=>r.Template.TemplateId==id);
        Check.True(LocalItemRules.Same(historical with {Slot=returned.Slot},returned));
        foreach(var op in new[]{LocalCollectBoxAction.Select,LocalCollectBoxAction.Add,LocalCollectBoxAction.Extend})
            Check.Throws<InvalidDataException>(()=>LocalCollectBoxRules.Plan(account,f.Assets,new(op,8,asset.Slot,id),oldBox,now,null));
        Check.Equal(0,LocalCollectBoxRules.Fame(account,catalog,now));
        var full=LocalItemQuickSlots.AcquisitionSlots(asset.Template,f.Assets)
            .Select(slot=>asset with {InstanceId=Guid.NewGuid(),Slot=(ushort)slot,Attributes=asset.Attributes with {Locked=true}}).ToImmutableArray();
        Check.Throws<InvalidDataException>(()=>LocalCollectBoxRules.Plan(account,f.Assets with {Items=full},
            new(LocalCollectBoxAction.Remove,8,0,id),oldBox,now,null));
        Check.True(LocalItemRules.Same(historical,state.Beads.Single().Item));

        // Import a historical profile into the disposable schema, then use the production
        // owner and store to prove that a formerly selected page recovers the frozen UID.
        await using(var db=await f.OpenMySqlAsync())
        using(var sql=db.CreateCommand())
        {
            sql.CommandText="UPDATE local_entry_characters SET gameplay_json=@profile WHERE id=@id";
            sql.Parameters.AddWithValue("@id",who.Id);
            sql.Parameters.AddWithValue("@profile",JsonSerializer.Serialize(who.Gameplay with {CollectBox=state with {Selected=8}}));
            Check.Equal(1,await sql.ExecuteNonQueryAsync());
        }
        await using var owner=new GameSession(4,new Bootstrap(new LocalCollectBoxExecutor(f.AssetsStore,catalog,new FoundationExecutor())));
        await f.Reconnect(owner.Id);
        await owner.SubmitAsync(new Boot(f.Account,f.Assets));
        Check.Equal(0,LocalCollectBoxRules.Fame(f.Account,catalog,now));
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(bytes,_)=>{
            frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var townRoute=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,120);
        var routes=LocalCollectBoxModule.Routes([new(townRoute,new TownEntered())],catalog).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        async Task Call(ushort op,byte[] body)
        {
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,1,body),TransportKind.Game,PacketDirection.ClientToServer);
            await routes[op].HandleAsync(packet,context,default);
        }
        await Call(120,[]);
        Check.Equal(12,frames.Count);
        Check.Bytes([8,0,0,0,0,0,0,1,..BitConverter.GetBytes(id)],frames.Single(p=>p.Body[0]==8).Body);
        Check.Bytes([0,1,0,0,0,0,0,0],frames[^1].Body);
        frames.Clear();await Call(1017,[8,..BitConverter.GetBytes(id)]);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{14,1018,1017}));
        Check.Bytes([8,0,0,0,0,0,0,0],frames[1].Body);
        var cold=await f.ColdMySqlStoreAsync();var snapshot=await cold.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,default);
        var inventory=await cold.ReadAssetsAsync(snapshot,default);
        var saved=inventory.Items.Single(r=>r.Template.TemplateId==id);
        Check.True(LocalItemRules.Same(historical with {Slot=saved.Slot},saved));
        Check.True(snapshot.Selected!.Gameplay.CollectBox!.Beads.IsEmpty);
        Check.Equal(0,LocalCollectBoxRules.Fame(snapshot,catalog,now));

        await Call(1015,[11]);
        var selected=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        await owner.SubmitAsync(new Boot(selected,assets,LocalChannelKind.FreeDuel));
        frames.Clear();await Call(120,[]);
        Check.Bytes([11,0,0,0,0,0,1,0],frames.Single(p=>p.Body[0]==11).Body);
        Check.Bytes([0,1,0,0,0,0,0,0],frames[^1].Body);
        frames.Clear();await Call(1015,[10]);
        Check.Equal((byte)0,frames.Single().Body[0]);
        await owner.SubmitAsync(new Boot(selected,assets));
        frames.Clear();await Call(120,[]);
        Check.Equal(11,frames.Count);
        Check.Bytes([11,1,0,0,0,0,1,0],frames[^1].Body);
    }
    private sealed class TownEntered:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("TownEntered"));
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalChannelKind Channel=LocalChannelKind.Town):SessionCommand,IModuleOutcome
    {
        public string Status=>"CollectionTestBoot";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,new LocalChannelState(Channel)];
    }
    private sealed class Bootstrap(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand cmd,CommandContext context,CancellationToken token)
            =>cmd is Boot b?ValueTask.FromResult(new CommandEffect("Boot",b))
                :inner.ExecuteAsync(cmd,context,token);
    }
    private static async Task Storage()
    {
        using var provider=Provider();var catalog=new LocalCollectBoxCatalog(provider);
        uint rare=(uint)catalog.Boxes.Single(b=>b.Index==10).Slots[0];
        var templates=new LocalPvfItemTemplates(provider);templates.Prepare([rare]);var template=templates.Get(rare)!;
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var grants=LocalAssetMutations.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(template,2,new(0,0)));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,grants,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await using var owner=new GameSession(8,new Bootstrap(new LocalCollectBoxExecutor(f.AssetsStore,catalog,new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new Boot(f.Account,f.Assets));ushort first=f.Account.Selected!.Id;
        var routes=LocalCollectBoxModule.Routes([],catalog).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        var frames=new List<WirePacket>();var ctx=new RouteContext(owner,(bytes,_)=>{frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        async Task Call(ushort op,byte[] body)
        {
            frames.Clear();var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,1,body),TransportKind.Game,PacketDirection.ClientToServer);
            await routes[op].HandleAsync(packet,ctx,default);
            f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        }
        var row=f.Assets.Items.Single(r=>r.Template.TemplateId==rare);
        foreach(var (index,expected) in new (byte,int)[]{(10,175),(11,90)})
        {
            var box=catalog.Boxes.Single(b=>b.Index==index);
            var beads=box.Slots.Select((id,position)=>(id,position)).Where(s=>s.id!=0).Select(s=>
                new LocalCollectBoxBead(index,(byte)s.position,row with {Template=row.Template with {TemplateId=(uint)s.id},Count=1})).ToImmutableArray();
            var character=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {CollectBox=new(index,beads)}};
            var account=f.Account with {Selected=character,Characters=[character,character with {Id=(ushort)(character.Id+1)}]};
            int fame=LocalCollectBoxRules.Fame(account,catalog,DateTimeOffset.UtcNow);
            Check.Equal(expected,fame);
            var threshold=character with {Stats=new(character.Stats.Values.SetItem("fame",LocalFarmingDungeonRules.ChallengeFameRequirement-fame))};
            Check.True(!LocalFarmingDungeonRules.ChallengeFameEligible(threshold));
            Check.True(LocalFarmingDungeonRules.ChallengeFameEligible(threshold,fame));
        }
        byte[] add=[10,0,(byte)row.Slot,0,..BitConverter.GetBytes(rare)];
        byte[] remove=[10,..BitConverter.GetBytes(rare)];
        await Call(1015,[8]);Check.Equal(1,frames.Count);Check.Bytes([0,95,0],frames[0].Body);
        await Call(1015,[10]);Check.Bytes([1,10],frames[^1].Body);
        long revision=f.Account.Selected!.Revision;
        await Call(1018,[10,0,(byte)row.Slot,0,..BitConverter.GetBytes(rare)]);
        Check.Bytes([0,95,0],frames.Single().Body);Check.Equal(revision,f.Account.Selected!.Revision);
        var pending=LocalCollectBoxRules.Plan(f.Account,f.Assets,new(LocalCollectBoxAction.Add,10,row.Slot,rare),catalog.Boxes[9],DateTimeOffset.UtcNow,null);
        var expiredBead=pending.Character.Gameplay.CollectBox!.Beads.Single();
        var now=DateTimeOffset.UtcNow;
        var expired=expiredBead with {Item=expiredBead.Item with {InstanceId=Guid.NewGuid(),Attributes=row.Attributes with {ExpiresAt=now.ToUnixTimeSeconds()}}};
        var oldCharacter=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {CollectBox=new(10,[expired])}};
        var expiredAccount=f.Account with {Selected=oldCharacter,Characters=[oldCharacter]};
        Check.Equal(0,LocalCollectBoxRules.Fame(expiredAccount,catalog,now));
        var replacement=LocalCollectBoxRules.Plan(expiredAccount,f.Assets,pending.Command,catalog.Boxes[9],now,null);
        Check.True(replacement.Character.Gameplay.CollectBox!.Beads.Single().Item.Attributes.ExpiresAt!=expired.Item.Attributes.ExpiresAt);
        var closedSlot=row with {Slot=checked((ushort)(LocalItemRules.BagLastSlot(row,f.Assets)+1))};
        Check.Throws<InvalidDataException>(()=>LocalCollectBoxRules.Plan(f.Account,f.Assets with {Items=[closedSlot]},
            pending.Command with {Slot=closedSlot.Slot},catalog.Boxes[9],now,null));
        using(var aborted=await f.AssetsStore.PrepareCollectBoxAsync(f.Account,f.Assets,pending,catalog,default)){}
        Check.Equal(2u,(await f.AssetsStore.ReadAssetsAsync(f.Account,default)).Items.Single(i=>i.Template.TemplateId==rare).Count);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var forged=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,pending.Character,pending.Assets,default);});
        await Call(1016,add);
        Check.True(frames.Select(p=>(p.Class,p.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,14),(0,1018),(1,1016)}),f.Account.Selected!.Gameplay.CollectBox?.Beads.Length.ToString()??"none");
        var stored=f.Account.Selected.Gameplay.CollectBox!.Beads.Single().Item;
        Check.True(stored.InstanceId!=Guid.Empty&&stored.InstanceId!=row.InstanceId);
        Check.True(LocalItemRules.Same(row with {InstanceId=stored.InstanceId,Count=1},stored));
        Check.Equal(15,LocalCollectBoxRules.Fame(f.Account,catalog,DateTimeOffset.UtcNow));
        Check.Bytes([10,1,0,0,0,0,1,1,..BitConverter.GetBytes(rare)],frames[1].Body);
        revision=f.Account.Selected.Revision;
        await Call(1016,add);Check.Bytes([0,0x17,0],frames.Single().Body);Check.Equal(revision,f.Account.Selected!.Revision);
        await Call(1015,[11]);Check.Equal(0,LocalCollectBoxRules.Fame(f.Account,catalog,DateTimeOffset.UtcNow));
        Check.Bytes([11,1,0,0,0,0,1,0],frames[0].Body);
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new Boot(f.Account,f.Assets));Check.Equal((byte)11,f.Account.Selected!.Gameplay.CollectBox!.Selected);
        await Select(null);
        var alt=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        using(var create=await f.EntryStore.PrepareCreateAsync(f.Account,"CollectAlt",alt,1,default)){create.Commit();f.Account=create.Proposed;}
        await Select(f.Account.Characters.Single(c=>c.Id!=first).Id);await Call(1015,[10]);
        Check.Equal(15,LocalCollectBoxRules.Fame(f.Account,catalog,DateTimeOffset.UtcNow));
        await Call(1017,remove);Check.Equal((byte)0,frames.Single().Body[0]);
        await Select(first);await Call(1015,[10]);await Call(1017,remove);
        Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{14,1018,1017}));
        Check.Equal(2u,f.Assets.Items.Single(i=>i.Template.TemplateId==rare).Count);
        Check.Equal(0,LocalCollectBoxRules.Fame(f.Account,catalog,DateTimeOffset.UtcNow));
        var cold=await f.ColdMySqlStoreAsync();var saved=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(saved.Selected!.Gameplay.CollectBox!.Beads.IsEmpty);

        async Task Select(ushort? id)
        {
            if(f.Account.Selected is not null)
            {
                using var list=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default);
                list.Commit();f.Account=list.Proposed;
            }
            if(id is null)return;
            using(var select=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with
                {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(c=>c.Id==id)},false,default))
            {select.Commit();f.Account=select.Proposed;}
            f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);await owner.SubmitAsync(new Boot(f.Account,f.Assets));
        }
    }
}
