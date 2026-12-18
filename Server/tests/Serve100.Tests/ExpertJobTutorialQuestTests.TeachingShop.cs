using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class ExpertJobTutorialQuestTests
{
    private sealed record ShopTutorialBoot(LocalSocialParticipant Participant):IModuleOutcome
    {
        public string Status=>"TutorialShopBoot";
        public ImmutableArray<IModuleState> StateChanges=>[Participant.Account,Participant.Assets!,new LocalChannelState(LocalChannelKind.Town){Ready=true},LocalQuestAcceptReplay.Empty];
    }
    private sealed class ShopTutorialOwner:ICommandExecutor
    {
        internal LocalSocialParticipant Participant=null!;internal ICommandExecutor Inner=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand?ValueTask.FromResult(new CommandEffect("TutorialShopBoot",new ShopTutorialBoot(Participant))):Inner.ExecuteAsync(command,context,token);
    }
    private sealed class TutorialClock:TimeProvider
    {public override DateTimeOffset GetUtcNow()=>DateTimeOffset.FromUnixTimeSeconds(ExpertJobOperationTests.Now);}
    private static async Task TeachingShop()
    {
        using var r=new Resources(teaching:true);var commerce=new LocalCommerceCatalog(r.Provider);var equipment=new LocalEquipmentCraftCatalog(r.Provider,commerce);
        equipment.Prepare([18400,3619,r.Expert.FindCard(3619)!.BeadId]);
        await using var db=await MySqlTestDatabase.CreateAsync();await using var lease=await MySqlLocalEntryTests.Activate(db);
        var store=new MySqlStateStore(lease);store.BindAssetCarryPolicy(new PlayerMailTests.Policy());
        var buyerOwner=new ShopTutorialOwner();var keeperOwner=new ShopTutorialOwner();await using var buyerSession=new GameSession(16,buyerOwner);
        await using var keeperSession=new GameSession(16,keeperOwner);
        buyerOwner.Participant=await Create(buyerSession,"cloud:71","TutorialBuyer",false);
        keeperOwner.Participant=await Create(keeperSession,"cloud:72","TutorialKeeper",true);
        buyerOwner.Inner=Quests(store);keeperOwner.Inner=Quests(store);
        await buyerSession.SubmitAsync(new ObserveFrameCommand("Boot"));await keeperSession.SubmitAsync(new ObserveFrameCommand("Boot"));
        var buyerFrames=new List<WirePacket>();var keeperFrames=new List<WirePacket>();RouteContext[] peers=[];
        var buyer=new RouteContext(buyerSession,(bytes,_)=>{buyerFrames.Add(Decode(bytes));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask){OnlinePeers=()=>peers};
        var keeper=new RouteContext(keeperSession,(bytes,_)=>{keeperFrames.Add(Decode(bytes));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask){OnlinePeers=()=>peers};peers=[buyer,keeper];
        var module=new LocalExpertJobShopModule(store,r.Expert,r.Items,equipment,commerce,new TutorialClock()){Quests=r.Quests};
        var routes=module.Routes(new LocalQuestsModule(r.Quests,LocalAssetsModule.ProjectGameplayAsync).Routes(LocalExpertJobModule.Routes([],r.Expert,quests:r.Quests)))
            .ToDictionary(pair=>pair.Key.Opcode,pair=>pair.Value);
        ushort keeperId=keeperOwner.Participant.Account.Selected!.Id;
        await Send(keeper,590,1,new PacketWriter().U8(3).U32(1).U8(1).U32(100).U16(2000).U16(240).U16(0).Bytes());
        Check.Equal((byte)1,keeperFrames.First(frame=>frame.Opcode==590).Body[0]);
        await Send(buyer,591,2,new PacketWriter().U16(keeperId).Bytes());Check.Equal((byte)1,buyerFrames.Last().Body[0]);
        string before=await Facts();await Sql("CREATE TRIGGER tutorial_shop_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF OLD.account='cloud:72' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='tutorial keeper rollback'; END IF; END");
        try{await Send(buyer,593,3,Body());Check.Equal((byte)0,buyerFrames.Single().Body[0]);Check.Equal(before,await Facts());}
        finally{await Sql("DROP TRIGGER tutorial_shop_failure");}
        bool complete=false;ushort sequence=4;
        for(;sequence<24;sequence++)
        {
            await Send(buyer,593,sequence,Body());Check.Equal((byte)1,buyerFrames[0].Body[0]);
            var current=keeperSession.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
            if(current.Gameplay.Quests.Active[11009].Remaining[0]==0){complete=true;break;}
            Check.True(keeperFrames.All(frame=>frame.Opcode!=561));
        }
        Check.True(complete,"Actual enchant service did not produce a bounded successful attempt");
        Check.True(keeperFrames.Any(frame=>frame.Opcode==561));Check.True(keeperFrames.Any(frame=>frame.Opcode==21));Check.True(keeperFrames.Any(frame=>frame.Opcode==356&&frame.Compressed));
        var keeperAccount=keeperSession.Snapshot.Get<LocalAccountSnapshot>()!;var keeperAssets=keeperSession.Snapshot.Get<LocalAssetsSnapshot>()!;
        var quest=r.Quests.Get(11009)!;LocalExpertJobTutorialRules.RequireCompleted(keeperAccount.Selected!,keeperAssets,quest);
        var action=keeperAssets.Receipts.Single(pair=>pair.Key.StartsWith("expert-tutorial-shop:",StringComparison.Ordinal));Check.True(action.Value.Revision>0);
        Check.True(keeperAssets.ReceiptStoreSnapshot is not null);before=await Facts();await Send(buyer,593,sequence,Body());
        Check.Equal((byte)0,buyerFrames.Single().Body[0]);Check.Equal(before,await Facts());
        await db.Factory.ClearPoolAsync();var cold=new MySqlStateStore(lease);cold.BindAssetCarryPolicy(new PlayerMailTests.Policy());
        var restored=await cold.ReadSocialParticipantAsync(keeperAccount,default);Check.True(LocalItemRules.SameReceipt(action.Value,restored.Assets!.Receipts[action.Key]));
        LocalExpertJobTutorialRules.RequireCompleted(restored.Account.Selected!,restored.Assets,quest);
        await store.ReleaseOwnerAsync(keeperSession.Id,default);var newOwner=new ShopTutorialOwner();await using var reconnected=new GameSession(8,newOwner);
        LocalAccountSnapshot account;using(var login=await cold.PrepareLoginAsync(reconnected.Id,"cloud:72",default)){login.Commit();account=login.Proposed;}
        using(var select=await cold.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default)){select.Commit();account=select.Proposed;}
        var assets=await cold.ReadAssetsAsync(account,default);newOwner.Participant=new(account,assets);newOwner.Inner=Quests(cold);
        await reconnected.SubmitAsync(new ObserveFrameCommand("Boot"));var claimed=new List<WirePacket>();
        var context=new RouteContext(reconnected,(bytes,_)=>{claimed.Add(Decode(bytes));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var claim=new LocalQuestsModule(r.Quests,LocalAssetsModule.ProjectGameplayAsync).Routes([]).Single(pair=>pair.Key.Opcode==34).Value;
        await claim.HandleAsync(Request(34,30,new PacketWriter().U16(34).U16(11009).U16(ushort.MaxValue).U16(1).U16(ushort.MaxValue).Bytes()),context,default);
        Check.Bytes(LocalQuestsPackets.Completed(11009,0),claimed[0].Body);Check.Equal((byte)1,reconnected.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Quests.Cleared[11009]);
        Check.Equal(assets.Gold+922,reconnected.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        Check.True(LocalItemRules.SameReceipt(action.Value,reconnected.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts[action.Key]));
        LocalQuestsExecutor Quests(MySqlStateStore target)=>new(target,r.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),r.Items.Get,new FoundationExecutor());
        async Task<LocalSocialParticipant> Create(GameSession session,string identity,string name,bool expert)
        {
            LocalAccountSnapshot current;using(var login=await store.PrepareLoginAsync(session.Id,identity,default)){login.Commit();current=login.Proposed;}
            using(var list=await store.PrepareSaveAsync(current,current with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();current=list.Proposed;}
            var profile=ExpertJobOperationTests.Fixture(1).Account.Selected!.Gameplay with {ExpertJob=expert?r.Quests.Get(2702)!.ExpertJobInitialState:null};
            if(expert)profile=profile with {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(2702,1).Add(11007,1).Add(11019,1),Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(11009,LocalQuestsRules.InitialActive(r.Quests.Get(11009)!))}};
            var sourceTemplate=new LocalEntryTests.SyntheticTemplates().Get(0)!;
            var template=sourceTemplate with {Gameplay=profile,Stats=new(sourceTemplate.Stats.Values.SetItem("inventory_limit",10000))};
            using(var create=await store.PrepareCreateAsync(current,name,template,1,default)){create.Commit();current=create.Proposed;}
            using(var select=await store.PrepareSaveAsync(current,current with {Phase=LocalEntryPhase.TownReady,Selected=current.Characters.Single()},false,default)){select.Commit();current=select.Proposed;}
            var source=await store.ReadAssetsAsync(current,default);var grants=expert?Array.Empty<LocalAssetGrant>():new uint[]{18400,3619,3227,3166}
                .Select(id=>LocalGiftBoxRules.Grant(r.Items.Get(id)!,id==18400?1u:id==3619?30u:1000u,DateTimeOffset.FromUnixTimeSeconds(ExpertJobOperationTests.Now))).ToArray();
            var next=LocalAssetsRules.PlanChange(current,source,[],grants.ToImmutableArray(),new(Gold:100000));
            using(var write=await store.PrepareGameplayChangeAsync(current,source,current.Selected! with {Level=100},next,default))
            {write.Commit();current=write.ProposedAccount;}
            var placed=current.Selected! with {Town=39,Area=0,X=2000,Y=240,Revision=checked(current.Selected!.Revision+1)};
            using(var position=await store.PrepareSaveAsync(current,current with {Selected=placed,Characters=[placed]},false,default))
            {position.Commit();current=position.Proposed;}
            return new(current,await store.ReadAssetsAsync(current,default));
        }
        byte[] Body()
        {
            var source=buyerSession.Snapshot.Get<LocalAssetsSnapshot>()!;
            return new PacketWriter().U16(keeperId).U32(10015129).U8(2).U8(0).U16(LocalItemRules.All(source).First(item=>item.Template.TemplateId==18400).Slot)
                .U8(0).U16(LocalItemRules.All(source).First(item=>item.Template.TemplateId==3619).Slot).Bytes();
        }
        async Task Send(RouteContext context,ushort op,ushort seq,byte[] bytes){buyerFrames.Clear();keeperFrames.Clear();await routes[op].HandleAsync(Request(op,seq,bytes),context,default);}
        async Task<string> Facts()=>JsonSerializer.Serialize(new{Buyer=await store.ReadSocialParticipantAsync(buyerSession.Snapshot.Get<LocalAccountSnapshot>()!,default),Keeper=await store.ReadSocialParticipantAsync(keeperSession.Snapshot.Get<LocalAccountSnapshot>()!,default)});
        async Task Sql(string sql){await using var connection=await db.Factory.OpenAsync(default);using var command=connection.CreateCommand();command.CommandText=sql;await command.ExecuteNonQueryAsync();}
        static WirePacket Request(ushort op,ushort seq,byte[] bytes)=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,seq,bytes),TransportKind.Game,PacketDirection.ClientToServer);
        static WirePacket Decode(byte[] bytes)=>PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient);
    }
}
