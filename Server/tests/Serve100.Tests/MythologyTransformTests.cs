using Serve100.Host;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;
using System.Collections.Immutable;

namespace Serve100.Tests;

internal static partial class MythologyTransformTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Equipment crafting mythology transformation accepts confirmed special and native lobbies without changing saved town",ChannelLobbies);
        yield return ("Equipment crafting native lobby cannot borrow its saved town NPC or bypass lobby readiness",ChannelNpcGuards);
        yield return ("Equipment crafting frozen lobby plans revalidate NPC location exact costs and retired owners",ChannelPlans);
        yield return ("Selection lobby candidates require the paid channel area and selection generation",ChannelSelection);
        yield return ("Mythology transformation registers the actual C1908 confirmation",()=>
        {
            Check.True(LocalEquipmentCraftModule.Routes().Any(route=>route.Key.Opcode==1908),
                "Native mythology transformation C1908 has no handler");
            return Task.CompletedTask;
        });
        yield return ("Mythology transformation native bytes exclude malformed and trailing payloads",()=>
        {
            var request=LocalMythologyTransformPackets.Read(Convert.FromHexString("001300B442F7054100"));
            Check.Equal((byte)0,request.List);Check.Equal((ushort)19,request.Slot);Check.Equal(100090548u,request.TemplateId);Check.Equal((ushort)65,request.SourceSlot);
            Check.Bytes(Convert.FromHexString("01001300"),LocalMythologyTransformPackets.Succeeded(19));
            Check.Throws<ProtocolException>(()=>LocalMythologyTransformPackets.Read(new byte[8]));
            Check.Throws<ProtocolException>(()=>LocalMythologyTransformPackets.Read(new byte[10]));
            return Task.CompletedTask;
        });
        yield return ("Mythology transformation atomic reset rejects stale forbidden and tampered targets",()=>RoundTrip(null));
        yield return ("Mythology transformation accepts legacy synthetic durability inherited and unsealed targets",LegacyDurabilityAndInherited);
        yield return ("Mythology transformation source rejects incomplete ambiguous and reweighted groups",()=>
        {
            const string text="[name]\n`voucher`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade]`\n"
                +"[stackable type]\n`[waste]` 0\n[action type]\n`[transformation mythology]` 283\n[/action type]\n"
                +"[except input item]\n[action usable place]\n`[seria room]` `[village]`\n[/action usable place]\n"
                +"[transformation mythology info]\n[transformation input]\n100050897\n[/transformation input]\n"
                +"[transformation output]\n100050897 50 100050898 100\n[/transformation output]\n[/transformation mythology info]\n";
            var parsed=LocalEquipmentCraftCatalog.ParseMythologyTransformSource(490023508,text,new string('A',64));
            Check.Equal(1,parsed.Groups.Count);Check.Equal(100,parsed.Groups[100050897][1].Weight);
            foreach(string malformed in new[]{text.Replace("100050898 100","100050898 0"),text.Replace("100050898 100","100050898"),
                text.Replace("[except input item]\n",""),text.Replace("[/transformation mythology info]",""),
                text.Replace("100050897\n[/transformation input]","100050897 100050897\n[/transformation input]"),
                text+"[transformation output]\n100050899 1\n[/transformation output]\n",text+"[unknown conversion rule]\n1\n"})
                Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseMythologyTransformSource(490023508,malformed,new string('A',64)));
            return Task.CompletedTask;
        });
    }
    private const uint Voucher=7114,Input=7109,Output=7210;
    private sealed class Catalog:ILocalEquipmentCraftCatalog,ILocalItemTemplates
    {
        private readonly EquipmentCraftTests.Catalog _craft=new();
        private readonly EquipmentCraftTests.Templates _templates=new();
        public LocalItemTemplate? Get(uint id)=>id==Output?_templates.Get(Input)! with {TemplateId=Output}:_templates.Get(id);
        public LocalMythologyTransformDefinition? FindMythologyTransform(uint source)=>source!=Voucher?null:new(Get(Voucher)!,
            ImmutableDictionary<uint,ImmutableArray<LocalMythologyTransformRow>>.Empty.Add(Input,[new(Input,50),new(Output,100)]),
            new[]{Input,Output}.ToImmutableDictionary(id=>id,id=>new LocalMythologyTransformProduct(Get(id)!,[[1,4],[2,5],[3,6]])));
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)=>_craft.FindEquipment(id);
        public LocalEquipmentEnchantDefinition? FindEnchant(uint id)=>null;
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte level,LocalEquipmentCraftMethod method)=>throw new NotSupportedException();
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment,byte level)=>throw new NotSupportedException();
        public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command)=>throw new InvalidDataException("Voucher does not use a fabricated NPC");
    }
    private static LocalAccountSnapshot LobbyAccount(LocalAccountSnapshot account,LocalEntryPhase phase)
    {
        var quests=account.Selected!.Gameplay.Quests.Cleared;
        foreach(ushort quest in LocalSpecialChannelRules.Channels.Select(row=>row.RequiredQuest).Append((ushort)12167))
            if(quest!=0)quests=quests.SetItem(quest,1);
        var selected=account.Selected with {Level=100,Town=39,Area=0,Gameplay=account.Selected.Gameplay with
            {Quests=account.Selected.Gameplay.Quests with {Cleared=quests}}};
        return account with {Phase=phase,Selected=selected,Characters=[selected]};
    }
    private static CommandContext LobbyContext(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalChannelState channel,
        params IModuleState[] extra)=>new(account.OwnerGuid,new(true,0,null,
            new IModuleState[]{account,assets,channel}.Concat(extra).ToImmutableDictionary(state=>state.GetType())));
    private sealed class LobbyStore(LocalAssetsSnapshot assets):ILocalAssetsStore
    {
        public LocalChannelTownScene? Scene;public int Writes;public LocalAssetsSnapshot Saved=assets;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>Task.FromResult(Saved);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalAssetsSnapshot next,CancellationToken token)=>throw new InvalidDataException("Crafting lost its dedicated proof");
        public ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentCraftAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalAssetsSnapshot next,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,CancellationToken token)
            =>Prepare(expected,before,next,catalog,templates,null);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareEquipmentCraftAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalAssetsSnapshot next,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,CancellationToken token,LocalChannelTownScene? scene)
            =>Prepare(expected,before,next,catalog,templates,scene);
        private ValueTask<IPreparedLocalAssetsWrite> Prepare(LocalAccountSnapshot account,LocalAssetsSnapshot before,
            LocalAssetsSnapshot next,ILocalEquipmentCraftCatalog catalog,ILocalItemTemplates templates,LocalChannelTownScene? scene)
        {
            Scene=scene;Writes++;
            LocalEquipmentCraftRules.ValidateTransition(account,before,account.Selected!,next,catalog,templates,scene);
            next=next with {Revision=before.Revision+1,Receipts=next.Receipts.ToImmutableDictionary(pair=>pair.Key,pair=>
                before.Receipts.ContainsKey(pair.Key)?pair.Value:pair.Value with {Revision=before.Revision+1})};
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new LobbyWrite(LocalAssetsRules.ProposedGameplayAccount(account,before,account.Selected!,next),next,()=>Saved=next));
        }
    }
    private sealed class LobbyWrite(LocalAccountSnapshot account,LocalAssetsSnapshot assets,Action committed):IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount=>account;public LocalAssetsSnapshot ProposedAssets=>assets;
        public void Commit()=>committed();public void Dispose(){}
    }
    private static async Task ChannelLobbies()
    {
        await using var f=await EquipmentCraftTests.Seed("channel-mythology");var catalog=new Catalog();
        var myth=new LocalMythologyState(catalog.Get(Input)!.MythologyHash!,3,1,2,3);
        var before=LocalAssetMutations.PlanGrant(f.Account,f.Assets,
            new(catalog.Get(Input)!,1,new(4567,50){Mythology=myth},LocalMythologyRules.Raw(myth)),new(catalog.Get(Voucher)!,2,new(0,0)));
        before=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.InstanceId==Guid.Empty?row with {InstanceId=Guid.NewGuid()}:row));
        var target=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==Input);
        var source=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==Voucher);
        var request=new LocalEquipmentCraftCommand(11,LocalEquipmentCraftMethod.MythologyTransform,0,target.Slot,Input,SourceSlot:source.Slot);
        var channels=LocalSpecialChannelRules.Channels.Select(definition=>new LocalChannelState(LocalChannelKind.SpecialLobby,true,
            new(definition.Town,definition.LobbyArea,500,330,5)){SpecialChannelId=definition.Id,SelectionGeneration=7})
            .Concat(new[]{(LocalChannelKind.Oculus,(ushort)81),(LocalChannelKind.Prey,(ushort)59),
                (LocalChannelKind.Siroco,(ushort)83),(LocalChannelKind.Ozma,(ushort)98)}.Select(pair=>
                    new LocalChannelState(pair.Item1,true,new(pair.Item2,1,500,330,5)){SelectionGeneration=7}));
        foreach(var channel in channels)
        {
            var account=LobbyAccount(f.Account,channel.Kind==LocalChannelKind.SpecialLobby?LocalEntryPhase.Selected:LocalEntryPhase.TownReady);
            var context=LobbyContext(account,before,channel);
            Check.True(LocalChannelTownScene.CaptureTown(context,account) is not null,"Synthetic lobby did not qualify");
            var store=new LobbyStore(before);var executor=new LocalEquipmentCraftExecutor(store,catalog,catalog,new FoundationExecutor(),()=>0);
            var effect=await executor.ExecuteAsync(request,context,default);
            using var prepared=effect.Prepared;
            Check.True(prepared is not null,$"Confirmed {channel.Kind}/{channel.SpecialChannelId} rejected: {((LocalEquipmentCraftOutcome?)effect.Outcome)?.Reason}");
            Check.True(prepared!.Commit() is null);
            var result=(LocalEquipmentCraftOutcome)prepared.Success.Outcome!;
            Check.Equal(account.Phase,result.Account.Phase);Check.Equal(LocalTownRules.Point(account.Selected!),LocalTownRules.Point(result.Account.Selected!));
            Check.True(store.Scene is not null);Check.Equal(channel.Position,store.Scene!.Position);Check.Equal(1,store.Writes);
            Check.Equal(Output,LocalItemRules.All(result.Assets!).Single(row=>row.InstanceId==target.InstanceId).Template.TemplateId);
            Check.Equal(1u,LocalItemRules.All(result.Assets!).Single(row=>row.InstanceId==source.InstanceId).Count);
            var replayContext=LobbyContext(result.Account,result.Assets!,channel,result.Replay!);
            var replay=await executor.ExecuteAsync(request,replayContext,default);
            Check.True(((LocalEquipmentCraftOutcome)replay.Outcome!).Replayed);Check.Equal(1,store.Writes);
            var changedGeneration=await executor.ExecuteAsync(request,
                LobbyContext(result.Account,result.Assets!,channel with {SelectionGeneration=8},result.Replay!),default);
            Check.True(changedGeneration.Prepared is null);Check.True(!((LocalEquipmentCraftOutcome)changedGeneration.Outcome!).Replayed);
        }
    }
    private static async Task ChannelNpcGuards()
    {
        await using var f=await EquipmentCraftTests.Seed("channel-npc");
        var account=LobbyAccount(f.Account,LocalEntryPhase.TownReady);
        var channel=new LocalChannelState(LocalChannelKind.Oculus,true,new(81,1,500,330,5)){SelectionGeneration=7};
        var target=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==EquipmentCraftTests.Weapon);
        var material=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==EquipmentCraftTests.Material);
        var request=new LocalEquipmentCraftCommand(12,LocalEquipmentCraftMethod.Reinforce,0,target.Slot,target.Template.TemplateId,
            MaterialSlot:checked((short)material.Slot),Npc:1);
        var store=new LobbyStore(f.Assets);var catalog=new EquipmentCraftTests.Catalog();
        var executor=new LocalEquipmentCraftExecutor(store,catalog,new EquipmentCraftTests.Templates(),new FoundationExecutor(),()=>99999);
        var effect=await executor.ExecuteAsync(request,LobbyContext(account,f.Assets,channel),default);
        Check.True(effect.Prepared is null,"Native lobby borrowed the NPC at the saved ordinary town");Check.Equal(0,store.Writes);
        foreach(var invalid in new[]{channel with {Ready=false},channel with {PendingPlacement=true}})
        {
            effect=await executor.ExecuteAsync(request,LobbyContext(account,f.Assets,invalid),default);
            Check.True(effect.Prepared is null);Check.Equal(0,store.Writes);
        }
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Loading,246,[],null,0);
        var recovery=new LocalTownRecovery(account.OwnerGuid,account.Epoch,account.Selected.Id,Guid.NewGuid());
        foreach(IModuleState blocked in new IModuleState[]{run,recovery})
        {
            effect=await executor.ExecuteAsync(request,LobbyContext(account,f.Assets,channel,blocked),default);
            Check.True(effect.Prepared is null);Check.Equal(0,store.Writes);
        }
        effect=await executor.ExecuteAsync(request,LobbyContext(account,f.Assets,channel) with {SessionId=Guid.NewGuid()},default);
        Check.True(effect.Prepared is null);Check.True(((LocalEquipmentCraftOutcome)effect.Outcome!).LeaseLost);Check.Equal(0,store.Writes);
    }
    private static async Task ChannelPlans()
    {
        await using var f=await EquipmentCraftTests.Seed("channel-plan");
        var templates=new EquipmentCraftTests.Templates();
        var target=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==EquipmentCraftTests.Weapon);
        var material=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==EquipmentCraftTests.Material);
        var request=new LocalEquipmentCraftCommand(14,LocalEquipmentCraftMethod.Reinforce,0,target.Slot,target.Template.TemplateId,
            MaterialSlot:checked((short)material.Slot),Npc:1);
        foreach(var (kind,id,town) in new[]{(LocalChannelKind.SpecialLobby,(ushort)69,(ushort)126),(LocalChannelKind.Oculus,(ushort)63,(ushort)81)})
        {
            var account=LobbyAccount(f.Account,kind==LocalChannelKind.SpecialLobby?LocalEntryPhase.Selected:LocalEntryPhase.TownReady);
            var channel=new LocalChannelState(kind,true,new(town,0,500,330,5)){SpecialChannelId=id,SelectionGeneration=7};
            var scene=LocalChannelTownScene.CaptureTown(LobbyContext(account,f.Assets,channel),account)!;
            var catalog=new EquipmentCraftTests.Catalog(town);
            var plan=LocalEquipmentCraftRules.Plan(account,f.Assets,request,catalog,templates,99999,townScene:scene);
            Check.True(plan.Result.Succeeded);Check.Equal(f.Assets.Gold-100,plan.Assets.Gold);
            Check.Equal(18u,LocalItemRules.All(plan.Assets).Single(row=>row.Template.TemplateId==EquipmentCraftTests.Material).Count);
            LocalEquipmentCraftRules.ValidateTransition(account,f.Assets,account.Selected!,plan.Assets,catalog,templates,scene);
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.ValidateTransition(account,f.Assets,account.Selected!,
                plan.Assets with {Gold=plan.Assets.Gold+1},catalog,templates,scene));
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(account,f.Assets,request,new EquipmentCraftTests.Catalog(),templates,99999,townScene:scene));
            foreach(var stale in new[]{scene with {Owner=Guid.NewGuid()},scene with {Epoch=scene.Epoch+1},scene with {CharacterId=2}})
                Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.ValidateTransition(account,f.Assets,account.Selected!,plan.Assets,catalog,templates,stale));
            Check.Equal((ushort)39,account.Selected!.Town);Check.Equal((ushort)0,account.Selected.Area);
        }
    }
    private static Task ChannelSelection()
    {
        var original=EquipmentSelectionTests.Fixture();var account=LobbyAccount(original.Account,LocalEntryPhase.Selected);
        var channel=new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(126,1,500,330,5)){SpecialChannelId=69,SelectionGeneration=7};
        var scene=LocalChannelTownScene.CaptureTown(LobbyContext(account,original.Assets,channel),account)!;
        var catalog=new EquipmentSelectionTests.Catalog();var request=EquipmentSelectionTests.Command(original.Assets);
        var roll=LocalEquipmentCraftRules.Plan(account,original.Assets,request,catalog,EquipmentSelectionTests.Items,0,townScene:scene);
        var paid=EquipmentSelectionTests.Commit(new(account,original.Assets),roll);var result=roll.Result.SelectionResult!;
        var target=LocalItemRules.All(paid.Assets).Single(row=>row.InstanceId==result.InstanceId);
        var pending=new LocalEquipmentSelectionPending(paid.Account.OwnerGuid,paid.Account.Epoch,paid.Assets.CharacterId,
            paid.Assets.Revision,paid.Assets.AccountRevision,target.InstanceId,target.Location,target.Slot,target.Template.TemplateId,
            result.Candidate,LocalEquipmentCraftRules.SelectionScene(paid.Account,scene),$"equipment-craft:{paid.Assets.CharacterId}:{paid.Assets.Revision}");
        var apply=EquipmentSelectionTests.Command(paid.Assets,operation:1) with {SelectionPending=pending};
        var applied=LocalEquipmentCraftRules.Plan(paid.Account,paid.Assets,apply,catalog,EquipmentSelectionTests.Items,0,townScene:scene);
        Check.True(!applied.Result.SelectionResult!.Pending);
        foreach(var stale in new[]{scene with {SelectionGeneration=8},scene with {Position=scene.Position with {Area=0}}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(paid.Account,paid.Assets,apply,catalog,EquipmentSelectionTests.Items,0,townScene:stale));
        return Task.CompletedTask;
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"MythologyBoot";
        public LocalChannelState? Channel {get;init;}
        public ImmutableArray<IModuleState> StateChanges=>Channel is null?[Account,Assets]:[Account,Assets,Channel];
    }
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner,Func<LocalChannelState?>? channel=null):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand?ValueTask.FromResult(new CommandEffect("Boot",new Boot(f.Account,f.Assets){Channel=channel?.Invoke()})):inner.ExecuteAsync(command,context,token);
    }
    internal static async Task MySql()
    {await using var database=await MySqlTestDatabase.CreateAsync();await RoundTrip(database);}
    internal static async Task MySqlChannelLobby()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var f=await EquipmentCraftTests.Seed("mythology-channel",database:database);var catalog=new Catalog();
        await f.Save(LobbyAccount(f.Account,LocalEntryPhase.TownReady).Selected!);
        var myth=new LocalMythologyState(catalog.Get(Input)!.MythologyHash!,3,1,2,3);
        var added=LocalAssetMutations.PlanGrant(f.Account,f.Assets,
            new(catalog.Get(Input)!,1,new(4567,50){Mythology=myth},LocalMythologyRules.Raw(myth)),new(catalog.Get(Voucher)!,2,new(0,0)));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,added,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.ExecuteMySqlAsync("UPDATE local_entry_accounts SET phase=2 WHERE account='local'");
        f.Account=f.Account with {Phase=LocalEntryPhase.Selected};
        var before=f.Assets;var account=f.Account;var savedTown=LocalTownRules.Point(account.Selected!);
        var target=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==Input);
        var source=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==Voucher);
        var request=new LocalEquipmentCraftCommand(15,LocalEquipmentCraftMethod.MythologyTransform,0,target.Slot,Input,SourceSlot:source.Slot)
            {MythologyRolls=[0,0,0]};
        var channel=new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(126,1,500,330,5)){SpecialChannelId=69,SelectionGeneration=7};
        var context=LobbyContext(account,before,channel);var scene=LocalChannelTownScene.CaptureTown(context,account)!;
        var plan=LocalEquipmentCraftRules.Plan(account,before,request,catalog,catalog,0,123,townScene:scene);
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var denied=await f.AssetsStore.PrepareGameplayChangeAsync(account,before,account.Selected!,plan.Assets,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var denied=await f.AssetsStore.PrepareEquipmentCraftAsync(account,before,plan.Assets,catalog,catalog,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var denied=await f.AssetsStore.PrepareEquipmentCraftAsync(account,before,plan.Assets with {Gold=plan.Assets.Gold+1},catalog,catalog,default,scene);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var denied=await f.AssetsStore.PrepareEquipmentCraftAsync(account,before,plan.Assets,catalog,catalog,default,scene with {Epoch=scene.Epoch+1});});
        var executor=new LocalEquipmentCraftExecutor(f.AssetsStore,catalog,catalog,new FoundationExecutor(),()=>0);
        using(var discarded=(await executor.ExecuteAsync(request,context,default)).Prepared)
            Check.True(discarded is not null);
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(account,default)));
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_channel_craft BEFORE UPDATE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='channel craft failure'");
        try
        {
            var failed=await executor.ExecuteAsync(request,context,default);using var pending=failed.Prepared;
            var failure=pending?.Commit()??failed;
            Check.True(failure.Outcome is LocalEquipmentCraftOutcome {Result:null});
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_channel_craft");}
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(account,default)));
        var effect=await executor.ExecuteAsync(request,context,default);LocalEquipmentCraftOutcome outcome;
        using(var prepared=effect.Prepared??throw new InvalidOperationException($"Lobby craft failed: {((LocalEquipmentCraftOutcome?)effect.Outcome)?.Reason}"))
        {Check.True(prepared.Commit() is null);outcome=(LocalEquipmentCraftOutcome)prepared.Success.Outcome!;}
        f.Account=outcome.Account;f.Assets=outcome.Assets!;
        Check.Equal(LocalEntryPhase.Selected,f.Account.Phase);Check.Equal(savedTown,LocalTownRules.Point(f.Account.Selected!));
        Check.Equal(Output,LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==target.InstanceId).Template.TemplateId);
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==source.InstanceId).Count);
        var replay=await executor.ExecuteAsync(request,LobbyContext(f.Account,f.Assets,channel,outcome.Replay!),default);
        Check.True(((LocalEquipmentCraftOutcome)replay.Outcome!).Replayed);
        var cold=await f.ColdMySqlStoreAsync();var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var restoredAssets=await ((ILocalAssetsStore)cold).ReadAssetsAsync(restored,default);
        Check.Equal(LocalEntryPhase.Selected,restored.Phase);Check.Equal(savedTown,LocalTownRules.Point(restored.Selected!));
        Check.True(LocalItemRules.SameAssets(f.Assets,restoredAssets));
        await f.Reconnect(Guid.NewGuid());
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
        {using var denied=await f.AssetsStore.PrepareEquipmentCraftAsync(account,before,plan.Assets,catalog,catalog,default,scene);});
    }
    private static async Task RoundTrip(MySqlTestDatabase? database)
    {
        await using var f=await EquipmentCraftTests.Seed("mythology-transform",database:database);
        var catalog=new Catalog();var myth=new LocalMythologyState(catalog.Get(Input)!.MythologyHash!,3,1,2,3);
        var added=LocalAssetMutations.PlanGrant(f.Account,f.Assets,
            new(catalog.Get(Input)!,1,new(4567,50){Mythology=myth},LocalMythologyRules.Raw(myth)),new(catalog.Get(Voucher)!,2,new(0,0)));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,added,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var before=f.Assets;var target=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==Input);
        var voucher=LocalItemRules.All(before).Single(row=>row.Template.TemplateId==Voucher);
        var command=new LocalEquipmentCraftCommand(11,LocalEquipmentCraftMethod.MythologyTransform,0,target.Slot,Input,SourceSlot:voucher.Slot){MythologyRolls=[1,1,1]};
        var decorated=LocalEquipmentCraftRules.WithAttributes(target,target.Attributes with {Reinforcement=12,AmplificationType=1,AmplificationValue=10,Enchantment=123});
        LocalAssetsSnapshot Replace(LocalItemAsset row)=>LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(old=>old.InstanceId==row.InstanceId?row:old));
        var plan=LocalEquipmentCraftRules.Plan(f.Account,Replace(decorated),command,catalog,catalog,99,1234);
        var changed=LocalItemRules.All(plan.Assets).Single(row=>row.InstanceId==target.InstanceId);
        Check.Equal(Output,changed.Template.TemplateId);Check.Equal(target.Slot,changed.Slot);
        Check.Equal((byte)0,changed.Attributes.Reinforcement);Check.Equal((byte)0,changed.Attributes.AmplificationType);Check.Equal(0u,changed.Attributes.Enchantment);
        Check.Bytes(new byte[]{4,5,6,0,0},changed.Attributes.Mythology!.Bytes());Check.Equal(before.Gold,plan.Assets.Gold);
        LocalEquipmentCraftRules.ValidateTransition(f.Account,Replace(decorated),f.Account.Selected!,plan.Assets,catalog,catalog);
        foreach(var invalid in new[]{target with {Attributes=target.Attributes with {Locked=true}},target with {Attributes=target.Attributes with {DisjointRestricted=true}},
            target with {Attributes=target.Attributes with {BanTransportStone=true}},target with {Attributes=target.Attributes with {EpicExchangeInstance=true}},
            target with {Raw119=target.Raw119.SetItem(35,1)}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,Replace(invalid),command,catalog,catalog,99,1));
        foreach(var bad in new[]{command with {TemplateId=Output},command with {List=3},command with {SourceSlot=64},command with {MythologyRolls=[2,0,0]}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,bad,catalog,catalog,99,1));
        var forged=LocalItemRules.WithItems(plan.Assets,LocalItemRules.All(plan.Assets).Select(row=>row.InstanceId==target.InstanceId?row with {Attributes=row.Attributes with {QualitySeed=999}}:row));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.ValidateTransition(f.Account,Replace(decorated),f.Account.Selected!,forged,catalog,catalog));
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalEquipmentCraftExecutor(f.AssetsStore,catalog,catalog,new FoundationExecutor(),()=>0)));
        await f.Reconnect(owner.Id);
        before=f.Assets;
        await owner.SubmitAsync(new ObserveFrameCommand("Boot"));
        var handler=LocalEquipmentCraftModule.Routes().Single(route=>route.Key.Opcode==1908).Value;
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var body=new PacketWriter(9).U8(0).U16(target.Slot).U32(Input).U16(voucher.Slot).Bytes();
        async Task Send(){frames.Clear();await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1908,11,false,body,[]),context,default);}
        async Task Sql(string sql)
        {
            if(database is null){f.Sql(sql);return;}
            await using var connection=await database.Factory.OpenAsync(default);using var query=connection.CreateCommand();query.CommandText=sql;await query.ExecuteNonQueryAsync();
        }
        await Sql("CREATE TRIGGER fail_mythology BEFORE UPDATE ON local_item_assets "+(database is null?"BEGIN SELECT RAISE(ABORT,'rollback mythology'); END":"FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rollback mythology'"));
        try{await Send();Check.Equal((byte)0,frames.Single().Body[0]);}
        finally{await Sql("DROP TRIGGER fail_mythology");}
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        await Send();Check.True(frames.Select(frame=>(frame.Class,frame.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,13),(1,1908)}));
        Check.Bytes(LocalMythologyTransformPackets.Succeeded(target.Slot),frames[1].Body);
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;var saved=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        Check.Equal(1u,LocalItemRules.All(saved).Single(row=>row.InstanceId==voucher.InstanceId).Count);
        Check.Equal(Output,LocalItemRules.All(saved).Single(row=>row.InstanceId==target.InstanceId).Template.TemplateId);
        await Send();Check.Equal((byte)0,frames.Last().Body[0]);Check.True(LocalItemRules.SameAssets(saved,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        await f.Reconnect(Guid.NewGuid());Check.True(LocalItemRules.Same(LocalItemRules.All(saved).Single(row=>row.InstanceId==target.InstanceId),
            LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==target.InstanceId)));
    }
    internal static async Task ActualResources()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var items=new LocalPvfItemTemplates(provider);var mythology=new LocalOculusBossEquipmentCatalog(provider,items);mythology.Prepare();
        var catalog=new LocalEquipmentCraftCatalog(provider);catalog.ConfigureMythologyTransform(mythology);catalog.Prepare([490022925,490023508,490023669]);
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var f=await EquipmentCraftTests.Seed("mythology-real",database:database);
        foreach(uint source in new uint[]{490022925,490023508})
        {
            var definition=catalog.FindMythologyTransform(source)??throw new InvalidDataException("Actual voucher was not prepared");
            Check.Equal(111,definition.Groups.Count);Check.Equal(111,definition.Products.Count);
            foreach(uint input in definition.Groups.Keys)
            {
                Check.True(definition.Groups[input].All(row=>row.Weight==100));
                Check.True(definition.Products[input].Options.All(options=>!options.IsEmpty));
            }
            var template=definition.Products[100090548].Template;
            var state=mythology.CreateMythology(template,_=>0)!;
            var granted=LocalAssetMutations.PlanGrant(f.Account,f.Assets,new(template,1,new(12345,template.MaximumDurability){Mythology=state},LocalMythologyRules.Raw(state)),
                LocalGiftBoxRules.Grant(definition.Source,1,DateTimeOffset.UtcNow));
            using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var target=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==template.TemplateId);
            var voucher=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==source);
            var request=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.MythologyTransform,0,target.Slot,template.TemplateId,SourceSlot:voucher.Slot);
            var product=LocalEquipmentCraftRules.MythologyTransformProduct(f.Assets,request,catalog,0);
            request=request with {MythologyRolls=Enumerable.Repeat(0,product.Options.Length).ToImmutableArray()};
            var expiredCore=voucher.Raw119.ToArray();System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(expiredCore.AsSpan(56),1);
            var expired=voucher with {Attributes=voucher.Attributes with {ExpiresAt=1},Raw119=expiredCore.ToImmutableArray()};
            var expiredAssets=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row.InstanceId==voucher.InstanceId?expired:row));
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,expiredAssets,request,catalog,items,0,999));
            var plan=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,request,catalog,items,0,999);
            using(var write=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,f.Assets,plan.Assets,catalog,items,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            await f.Reconnect(Guid.NewGuid());
            var changed=LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==target.InstanceId);
            Check.Equal(product.Template.TemplateId,changed.Template.TemplateId);Check.True(changed.Template.TemplateId!=target.Template.TemplateId);
            Check.Equal(target.Slot,changed.Slot);Check.True(changed.Attributes.Mythology!.Bytes().SequenceEqual(changed.Raw119.AsSpan(114,5).ToArray()));
            Check.True(LocalItemRules.All(f.Assets).All(row=>row.InstanceId!=voucher.InstanceId));
        }
        foreach(uint freeId in new uint[]{100312844,100390339})
        {
            uint source=freeId==100390339?490023669u:490023508u;
            var definition=catalog.FindMythologyTransform(source)!;
            var expected=definition.Products[freeId].Template;
            Check.Equal((ushort)0,expected.MaximumDurability);
            var state=mythology.CreateMythology(expected,_=>0)!;
            var granted=LocalAssetMutations.PlanGrant(f.Account,f.Assets,
                new(expected,1,new(54321,0){Mythology=state},LocalMythologyRules.Raw(state)),
                LocalGiftBoxRules.Grant(definition.Source,1,DateTimeOffset.UtcNow));
            using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var target=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==freeId);
            var legacyRaw=LocalMythologyRules.Raw(state).ToArray();
            if(freeId==100312844)System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(legacyRaw.AsSpan(11,2),45);
            var legacyRow=LocalEquipmentCraftRules.WithAttributes(target with {Template=expected with {MaximumDurability=45},
                Attributes=target.Attributes with {Durability=45},Raw119=legacyRaw.ToImmutableArray()},
                target.Attributes with {Durability=45,Reinforcement=10,Enchantment=123,Inherited=true});
            await using(var db=await database.Factory.OpenAsync(default))
            {
                using var sql=db.CreateCommand();
                sql.CommandText="UPDATE local_item_assets SET template_json=@tpl,attributes_json=@attr,raw119=@raw WHERE instance_id=@id";
                sql.Parameters.AddWithValue("@tpl",System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(legacyRow.Template));
                sql.Parameters.AddWithValue("@attr",System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(legacyRow.Attributes));
                sql.Parameters.AddWithValue("@raw",legacyRow.Raw119.ToArray());
                sql.Parameters.AddWithValue("@id",target.InstanceId.ToString("N"));
                await sql.ExecuteNonQueryAsync();
            }
            await f.Reconnect(Guid.NewGuid());
            var voucher=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==source);
            var request=new LocalEquipmentCraftCommand(2,LocalEquipmentCraftMethod.MythologyTransform,0,target.Slot,freeId,SourceSlot:voucher.Slot);
            var product=LocalEquipmentCraftRules.MythologyTransformProduct(f.Assets,request,catalog,0);
            request=request with {MythologyRolls=Enumerable.Repeat(0,product.Options.Length).ToImmutableArray()};
            var plan=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,request,catalog,items,0,777);
            using(var write=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,f.Assets,plan.Assets,catalog,items,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var reset=LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==target.InstanceId);
            Check.Equal(product.Template.TemplateId,reset.Template.TemplateId);
            Check.Equal(product.Template.MaximumDurability,reset.Template.MaximumDurability);
            Check.Equal(product.Template.MaximumDurability,reset.Attributes.Durability);
            Check.True(!reset.Attributes.Inherited);Check.Equal((byte)0,reset.Attributes.Reinforcement);
        }
    }
    private static async Task LegacyDurabilityAndInherited()
    {
        await using var f=await EquipmentCraftTests.Seed("mythology-legacy-free");
        var baseCatalog=new Catalog();
        var braceletInput=baseCatalog.Get(Input)! with {WornSlot=20,MaximumDurability=0,InitialSealed=true};
        var braceletOutput=braceletInput with {TemplateId=Output,InitialSealed=false};
        var catalog=new FreeBraceletCatalog(baseCatalog,braceletInput,braceletOutput);
        var myth=new LocalMythologyState(braceletInput.MythologyHash!,3,1,2,3);
        var added=LocalAssetMutations.PlanGrant(f.Account,f.Assets,
            new(braceletInput with {InitialSealed=false},1,new(4567,0,Binding:0){Mythology=myth},LocalMythologyRules.Raw(myth)),
            new(catalog.Get(Voucher)!,2,new(0,0)));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,added,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=added=write.ProposedAssets;}
        var grantedRow=LocalItemRules.All(added).Single(row=>row.Template.TemplateId==Input);
        var voucher=LocalItemRules.All(added).Single(row=>row.Template.TemplateId==Voucher);
        var legacyRaw=grantedRow.Raw119.ToArray();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(legacyRaw.AsSpan(11,2),45);
        legacyRaw[13]=0;
        var target=grantedRow with {Template=braceletInput with {MaximumDurability=45},
            Attributes=grantedRow.Attributes with {Durability=45,Binding=0,Inherited=true},Raw119=legacyRaw.ToImmutableArray()};
        var decorated=LocalEquipmentCraftRules.WithAttributes(target,target.Attributes with {AmplificationType=1,AmplificationValue=10,Inherited=true});
        var before=LocalItemRules.WithItems(added,LocalItemRules.All(added).Select(row=>row.InstanceId==target.InstanceId?decorated:row));
        var command=new LocalEquipmentCraftCommand(12,LocalEquipmentCraftMethod.MythologyTransform,0,target.Slot,Input,SourceSlot:voucher.Slot){MythologyRolls=[1,1,1]};
        var plan=LocalEquipmentCraftRules.Plan(f.Account,before,command,catalog,catalog,99,1234);
        LocalEquipmentCraftRules.ValidateTransition(f.Account,before,f.Account.Selected!,plan.Assets,catalog,catalog);
        var changed=LocalItemRules.All(plan.Assets).Single(row=>row.InstanceId==target.InstanceId);
        Check.Equal(Output,changed.Template.TemplateId);Check.Equal((ushort)0,changed.Template.MaximumDurability);
        Check.Equal((ushort)0,changed.Attributes.Durability);Check.True(!changed.Attributes.Inherited);
        var sparse=decorated with {Raw119=decorated.Raw119.SetItem(11,0)};
        var sparseAssets=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.InstanceId==target.InstanceId?sparse:row));
        var sparsePlan=LocalEquipmentCraftRules.Plan(f.Account,sparseAssets,command,catalog,catalog,99,1234);
        LocalEquipmentCraftRules.ValidateTransition(f.Account,sparseAssets,f.Account.Selected!,sparsePlan.Assets,catalog,catalog);
        Check.Equal(Output,LocalItemRules.All(sparsePlan.Assets).Single(row=>row.InstanceId==target.InstanceId).Template.TemplateId);
        var partial=sparse with {Raw119=sparse.Raw119.SetItem(2,123)};
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,
            LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.InstanceId==target.InstanceId?partial:row)),
            command,catalog,catalog,99,1234));
        var badSocket=sparse with {Raw119=sparse.Raw119.SetItem(60,3)};
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,
            LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.InstanceId==target.InstanceId?badSocket:row)),
            command,catalog,catalog,99,1234));
        var tamperedDurability=decorated with {Raw119=decorated.Raw119.SetItem(11,44)};
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,
            LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.InstanceId==target.InstanceId?tamperedDurability:row)),
            command,catalog,catalog,99,1234));
        var arbitraryMax=decorated with {Template=decorated.Template with {MaximumDurability=40}};
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,
            LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.InstanceId==target.InstanceId?arbitraryMax:row)),
            command,catalog,catalog,99,1234));
    }
    private sealed class FreeBraceletCatalog(Catalog inner,LocalItemTemplate input,LocalItemTemplate output):ILocalEquipmentCraftCatalog,ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==Input?input:id==Output?output:inner.Get(id);
        public LocalMythologyTransformDefinition? FindMythologyTransform(uint source)=>source!=Voucher?null:new(inner.Get(Voucher)!,
            ImmutableDictionary<uint,ImmutableArray<LocalMythologyTransformRow>>.Empty.Add(Input,[new(Input,50),new(Output,100)]),
            new[]{Input,Output}.ToImmutableDictionary(id=>id,id=>new LocalMythologyTransformProduct(Get(id)!,[[1,4],[2,5],[3,6]])));
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)=>inner.FindEquipment(id);
        public LocalEquipmentEnchantDefinition? FindEnchant(uint id)=>null;
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte level,LocalEquipmentCraftMethod method)=>throw new NotSupportedException();
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment,byte level)=>throw new NotSupportedException();
        public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command)=>inner.RequireAccess(character,command);
    }
}
