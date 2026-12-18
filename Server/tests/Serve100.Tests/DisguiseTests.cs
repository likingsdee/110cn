using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
namespace Serve100.Tests;

internal static class DisguiseTests
{
    private sealed class Catalog:ILocalDisguiseCatalog
    {
        public LocalDisguiseDefinition? Definition {get;}=new(new(LocalDisguiseRules.Book,LocalItemKind.Stackable,65,120,
            ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new string('A',64)),[new(2,2,600),new(2,5002,600)]);
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort t,ushort a)=>false;
        public bool AllowsPosition(ushort t,ushort a,byte l,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint f,LocalTownPoint t,byte l)=>false;
        public LocalTownPoint? RoomExit(ushort t,ushort a,byte l)=>null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Disguise211 independent request and Mode0 native form field vector",Wire);
        yield return("Disguise source rollback pending follow-up whitelist replay expiry and cold reload",Storage);
        yield return("Disguise native44 committed send failure suppresses duplicate callback and follows211/212",Handler);
        yield return("Disguise pending211 fences character and account asset versions without cancelling applied form",PendingVersionFence);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 random disguise complete vectors and client-owned appendage qualifiers",Actual);}
    private static Task Wire()
    {
        // Actual failing C211 captured on 2026-10-20 after a committed book use.
        var r=LocalDisguisePackets.Read(Convert.FromHexString("02020000009E9C3F1D"));
        Check.Equal((byte)2,r.Kind);Check.Equal(2u,r.Form);Check.Equal(LocalDisguiseRules.Book,r.Source);
        foreach(int length in new[]{0,8,10})Check.Throws<ProtocolException>(()=>LocalDisguisePackets.Read(new byte[length]));
        LocalDisguisePackets.ReadCancel([]);Check.Throws<ProtocolException>(()=>LocalDisguisePackets.ReadCancel([0]));
        var c=new LocalCharacterView(7,"Actor",0,1,0,0,new byte[92],false);
        var plain=LocalEntryPackets.Mode0(c);var changed=LocalEntryPackets.Mode0(c with {Disguise=new(2,5002)});
        // Existing launcher skips the U16 at 0374AA1E without consuming bytes.
        // Independent empty-pet fixture: kind417 and form418..421, not419/420.
        Check.Equal(plain.Length,changed.Length);Check.Equal((byte)2,changed[417]);
        Check.Bytes(Convert.FromHexString("8A130000"),changed.AsSpan(418,4).ToArray());
        for(int i=0;i<plain.Length;i++)if(i<417||i>421)Check.Equal(plain[i],changed[i]);
        {
            var packet=LocalEntryPackets.Mode0(c with {Disguise=new(2,5002)});
            Check.Equal(((byte)2,5002u),ReadSceneDisguise(packet));
            Check.Equal(((byte)0,0u),ReadSceneDisguise(LocalEntryPackets.Mode0(c)));
            var named=c with {Name="测试角色",Pet=new(200,1,"测试宠物名称",1,0,100,0,0,0,0,true),Disguise=new(2,1052)};
            Check.Equal(((byte)2,1052u),ReadSceneDisguise(LocalEntryPackets.Mode0(named)));
        }
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Mode0(c with {Disguise=new(4,1)}));
        return Task.CompletedTask;
    }
    // Independent consumer cursor: 0374B690 plus existing SceneCompatSites, not writer offsets.
    internal static (byte Kind,uint Form) ReadSceneDisguise(byte[] body)
    {
        var r=new PacketReader(body);Check.Equal((byte)0,r.U8());Check.Equal((ushort)1,r.U16());r.Raw(2);
        r.Raw(71);r.U16();r.Block(255);r.Raw(6);
        int equipment=r.U8();r.Raw(equipment*19);r.Raw(22);
        r.U32();r.Block(31);r.U8(); // 03749D90 town pet.
        r.U8();r.U8();r.U32(); // CD40, BC67, BCD1.
        r.Block(64);r.U32(); // A930: AA1E is Absent16 and does not consume input.
        r.U32();r.U8();r.U8();r.U8();r.U8();r.U32(); // BCF4, BD4E, CB60, A5A0.
        var form=(r.U8(),r.U32()); // BD8E/BD98.
        Check.Equal(0u,r.U32());Check.Equal((ushort)0,r.U16()); // BDC9/BDE3.
        Check.Equal(0u,r.U32());Check.Equal(0UL,r.U64()); // BDF9/BE08.
        Check.Equal((byte)7,r.U8()); // Native menu bit0 plus the existing bits1/2; same field boundary.
        return form;
    }
    private static LocalPotionUseCommand Use(LocalAssetsSnapshot assets)=>new(44,
        LocalItemRules.All(assets).Single(x=>x.Template.TemplateId==LocalDisguiseRules.Book).Slot,0,0x1234,LocalDisguiseRules.Book,0);
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create()
    {
        var f=await QuestCinematicTests.Fixture.Create("disguise");var c=new Catalog();
        var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(c.Definition!.Source,3,DateTimeOffset.UtcNow));
        using(var w=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        return(f,c);
    }
    private static CommandContext Context(QuestCinematicTests.Fixture f,LocalDisguiseState? state=null)
    {
        var context=f.Context();var modules=context.Snapshot.Modules!.SetItem(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town));
        if(state is not null)modules=modules.SetItem(typeof(LocalDisguiseState),state);
        return context with {Snapshot=context.Snapshot with {Modules=modules}};
    }
    private static uint Count(LocalAssetsSnapshot a)=>LocalItemRules.All(a).Single(x=>x.Template.TemplateId==LocalDisguiseRules.Book).Count;
    private static async Task Storage()
    {
        var(f,c)=await Create();var request=Use(f.Assets);long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var executor=new LocalDisguiseExecutor(f.Store,c,new Towns(),new FoundationExecutor(),()=>now);
        var next=LocalDisguiseRules.Consume(f.Account,f.Assets,request,c.Definition!,now);
        Check.Equal(2u,Count(next));
        foreach(var bad in new[]{request with {List=7},request with {TemplateId=1},request with {Reserved=1},request with {NativeReference=0}})
            Check.Throws<InvalidDataException>(()=>LocalDisguiseRules.Consume(f.Account,f.Assets,bad,c.Definition!,now));
        f.Sql("CREATE TRIGGER reject_disguise BEFORE UPDATE ON local_item_assets BEGIN SELECT RAISE(ABORT,'disguise rollback'); END");
        var failed=await executor.ExecuteAsync(new LocalDisguiseUseCommand(request),Context(f),default);
        if(failed.Prepared is {} failureWrite){using(failureWrite){Check.True(failureWrite.Commit() is not null);}}
        else Check.Equal(LocalDisguiseStatus.PersistenceFailure,((LocalDisguiseOutcome)failed.Outcome!).Result);
        f.Sql("DROP TRIGGER reject_disguise");Check.Equal(3u,Count(await f.Store.ReadAssetsAsync(f.Account,default)));
        var effect=await executor.ExecuteAsync(new LocalDisguiseUseCommand(request),Context(f),default);LocalDisguiseState receipt;
        using(var p=effect.Prepared!)
        {Check.True(p.Commit() is null);var saved=(LocalDisguiseOutcome)p.Success.Outcome!;f.Account=saved.Account;f.Assets=saved.Assets!;receipt=saved.Receipt!;}
        var replay=await executor.ExecuteAsync(new LocalDisguiseUseCommand(request),Context(f,receipt),default);
        Check.Equal(LocalDisguiseStatus.Replay,((LocalDisguiseOutcome)replay.Outcome!).Result);Check.Equal(2u,Count(f.Assets));
        var apply=new LocalDisguiseApplyCommand(211,2,5002,LocalDisguiseRules.Book);
        var active=LocalDisguiseRules.Apply(f.Account,f.Assets,receipt,apply,c.Definition!,now);Check.Equal(5002u,active.Form);
        Check.Equal(now+600,active.EndsAt);
        Check.Equal(active,LocalDisguiseRules.Apply(f.Account,f.Assets,active,apply,c.Definition!,now));
        foreach(var bad in new[]{apply with {Form=999},apply with {Source=1},apply with {Kind=1},apply with {Kind=3}})
            Check.Throws<InvalidDataException>(()=>LocalDisguiseRules.Apply(f.Account,f.Assets,receipt,bad,c.Definition!,now));
        Check.Throws<InvalidDataException>(()=>LocalDisguiseRules.Apply(f.Account,f.Assets,receipt,apply,c.Definition!,now+31));
        Check.Throws<InvalidDataException>(()=>LocalDisguiseRules.Apply(f.Account,f.Assets,active,apply,c.Definition!,now+600));
        await f.Reconnect(Guid.NewGuid());Check.Equal(2u,Count(f.Assets));
        Check.Throws<InvalidDataException>(()=>LocalDisguiseRules.Apply(f.Account,f.Assets,receipt,apply,c.Definition!,now));
    }
    private static async Task PendingVersionFence()
    {
        foreach(bool accountAsset in new[]{false,true})
        {
            var(f,c)=await Create();long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var executor=new LocalDisguiseExecutor(f.Store,c,new Towns(),new FoundationExecutor(),()=>now);
            var effect=await executor.ExecuteAsync(new LocalDisguiseUseCommand(Use(f.Assets)),Context(f),default);
            LocalDisguiseState receipt;
            using(var pending=effect.Prepared!)
            {
                Check.True(pending.Commit() is null);var used=(LocalDisguiseOutcome)pending.Success.Outcome!;
                f.Account=used.Account;f.Assets=used.Assets!;receipt=used.Receipt!;
            }
            var request=new LocalDisguiseApplyCommand(211,2,5002,LocalDisguiseRules.Book);
            var immediate=await executor.ExecuteAsync(request,Context(f,receipt),default);
            var active=(LocalDisguiseOutcome)immediate.Outcome!;
            Check.Equal(LocalDisguiseStatus.Applied,active.Result);Check.Equal(2u,Count(f.Assets));
            // Real unrelated asset commits advance the corresponding durable version.
            var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],accountAsset?new(Cera:1):new(Gold:1));
            using(var update=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
            {update.Commit();f.Account=update.ProposedAccount;f.Assets=update.ProposedAssets;}
            Check.True(accountAsset?receipt.AccountRevision!=f.Assets.AccountRevision:receipt.Revision!=f.Assets.Revision);
            // Isolate each comparison too, so checking only one counter cannot pass.
            var oneStaleVersion=accountAsset?receipt with {Revision=f.Assets.Revision}
                :receipt with {AccountRevision=f.Assets.AccountRevision};
            Check.Throws<InvalidDataException>(()=>LocalDisguiseRules.Apply(f.Account,f.Assets,oneStaleVersion,request,c.Definition!,now));
            string facts=f.Facts();now++;
            var late=await executor.ExecuteAsync(request,Context(f,receipt),default);
            Check.True(late.Prepared is null);var denied=(LocalDisguiseOutcome)late.Outcome!;
            Check.Equal(LocalDisguiseStatus.Rejected,denied.Result);Check.True(denied.StateChanges.IsEmpty);
            Check.Equal(facts,f.Facts());Check.Equal(2u,Count(await f.Store.ReadAssetsAsync(f.Account,default)));
            // Once applied, ordinary inventory changes must not cancel or extend it.
            var repeat=await executor.ExecuteAsync(request,Context(f,active.Receipt),default);
            var replay=(LocalDisguiseOutcome)repeat.Outcome!;
            Check.Equal(LocalDisguiseStatus.Replay,replay.Result);Check.Equal(active.Receipt,replay.Receipt);
            Check.True(replay.StateChanges.IsEmpty);Check.Equal(facts,f.Facts());
        }
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"DisguiseBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,new LocalChannelState(LocalChannelKind.Town)];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand c,CommandContext context,CancellationToken token)=>c is ObserveFrameCommand {Name:"DisguiseBoot"}
        ?ValueTask.FromResult(new CommandEffect("DisguiseBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(c,context,token);}
    private static async Task Handler()
    {
        var(f,c)=await Create();await using var owner=new GameSession(8,new Bootstrap(f,new LocalDisguiseExecutor(f.Store,c,new Towns(),new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("DisguiseBoot"));var use=Use(f.Assets);
        var routes=LocalDisguiseModule.Routes(LocalPotionModule.Routes()).ToDictionary(x=>x.Key.Opcode,x=>x.Value);
        var frames=new List<WirePacket>();bool fail=true;
        var context=new RouteContext(owner,(raw,_)=>{if(fail)throw new IOException("disguise send failed");frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask){NativeChannelInformation=true,ChannelId=19};
        WirePacket Packet(ushort op,byte[] body)=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,op,body),TransportKind.Game,PacketDirection.ClientToServer);
        var packet=Packet(44,new PacketWriter().U16(use.Slot).U8(0).U32(use.NativeReference).U32(use.TemplateId).U32(0).Bytes());
        await Check.ThrowsAsync<IOException>(async()=>await routes[44].HandleAsync(packet,context,default));Check.Equal(2u,Count(owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        fail=false;await routes[44].HandleAsync(packet,context,default);Check.Equal((byte)0,frames[0].Body[0]);Check.Equal((ushort)13,frames[1].Opcode);
        frames.Clear();await routes[211].HandleAsync(Packet(211,Convert.FromHexString("02020000009E9C3F1D")),context,default);
        Check.Equal(1,frames.Count);Check.Equal((ushort)2,frames[0].Opcode);Check.Equal(2u,owner.Snapshot.Get<LocalDisguiseState>()!.Form);
        Check.Equal(((byte)2,2u),ReadSceneDisguise(frames[0].Body));
        Check.Equal((byte)0,frames[0].Body[3]);Check.Equal((byte)19,frames[0].Body[4]);
        var view=LocalEntryModule.View(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!);
        Check.Equal(2u,LocalDisguiseModule.Decorate(context,view).Disguise!.TemplateId);
        Check.Equal((byte)2,LocalDisguiseModule.Decorate(context,view).Disguise!.Kind);
        // Merged clock identity and active disguise must coexist in the shared Host projection.
        // Mode1/3 must retain all existing equipment/name-tag lifetime bytes as well.
        var tagged=view with {NameTag=new(490700001,1922997600)};
        foreach(bool native in new[]{false,true})
        foreach(int channel in new[]{19,251,252,63})
        {
            var bound=context with {NativeChannelInformation=native,ChannelId=channel};
            byte identity=native?(byte)channel:(byte)0;
            var appearance=LocalActorProjection.Mode0(bound,tagged);
            Check.Equal((byte)0,appearance[3]);Check.Equal(identity,appearance[4]);
            Check.Equal(((byte)2,2u),ReadSceneDisguise(appearance));
            appearance[4]=0;Check.Bytes(LocalEntryPackets.Mode0(tagged with {Disguise=new(2,2)}),appearance);
            foreach(bool full in new[]{false,true})
            {
                var attributes=LocalActorProjection.Mode1(bound,tagged,full);
                Check.Equal((byte)0,attributes[3]);Check.Equal(identity,attributes[4]);
                attributes[4]=0;Check.Bytes(LocalEntryPackets.Mode1(tagged,full),attributes);
            }
            var ready=LocalActorProjection.Mode3(bound,tagged);
            Check.Equal((byte)0,ready[3]);Check.Equal(identity,ready[4]);
            ready[4]=0;Check.Bytes(LocalEntryPackets.Mode3(tagged),ready);
        }
        Check.True(LocalDisguiseModule.Decorate(context,view with {Id=(ushort)(view.Id+1)}).Disguise is null);
        Check.True(LocalDisguiseModule.Decorate(context,view with {Area=(byte)(view.Area+1)}).Disguise is null);
        frames.Clear();await routes[212].HandleAsync(Packet(212,[]),context,default);Check.Equal(1,frames.Count);Check.Equal(0u,owner.Snapshot.Get<LocalDisguiseState>()!.Form);
        Check.True(LocalDisguiseModule.Decorate(context,view).Disguise is null);
        Check.Equal((byte)19,frames[0].Body[4]);Check.Equal(((byte)0,0u),ReadSceneDisguise(frames[0].Body));
        Check.Equal(2u,Count(owner.Snapshot.Get<LocalAssetsSnapshot>()!));
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalDisguiseCatalog(pvf);catalog.Prepare();var d=catalog.Definition!;
        Check.Equal(54,d.Forms.Length);Check.True(d.Forms.All(x=>x.Kind==2&&x.Seconds==600));Check.Equal(5002u,d.Forms[^1].Template);
        // Five observed native requests must match the actual PVF, not a synthetic catalog.
        foreach(string hex in new[]{"02040000009E9C3F1D","02F80300009E9C3F1D","021D0400009E9C3F1D","02470000009E9C3F1D","02020000009E9C3F1D",
            "021C0400009E9C3F1D","020E0000009E9C3F1D","02070100009E9C3F1D","02250000009E9C3F1D"})
        {
            var request=LocalDisguisePackets.Read(Convert.FromHexString(hex));
            Check.True(d.Forms.Any(x=>x.Kind==request.Kind&&x.Template==request.Form));
            Check.True(!d.Forms.Any(x=>x.Kind==1&&x.Template==request.Form));
        }
        Check.Equal((ushort)65,d.Source.FirstBagSlot);Check.Equal((ushort)120,d.Source.LastBagSlot);Check.True(d.Source.ResourceExpiration is null);
        string path=pvf.ReadCommerceIndex("stackable").Entries[LocalDisguiseRules.Book];string text=pvf.ReadCommerceText(path),hash=pvf.Probe(path).Sha256;
        Check.Throws<InvalidDataException>(()=>LocalDisguiseCatalog.Parse(text+"\n[unknown server effect]\n1\n",hash));
        Check.Throws<InvalidDataException>(()=>LocalDisguiseCatalog.Parse(text.Replace("`%` 10","`%` 99",StringComparison.Ordinal),hash));
        return Task.CompletedTask;
    }
}
