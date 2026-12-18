using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

// Real business executors and isolated synthetic SQLite. These cases do not load
// the production PVF, modify player saves or claim client UI acceptance.
internal static partial class SharedMaterialSourcesTests
{
    private static readonly string Hash=new('A',64);
    private static readonly (uint Id,ushort Slot)[] Native=[(3033,363),(3034,364),(3035,365),(3036,366),(3037,367),(3262,368),
        (10100115,369),(10100116,370),(10099773,371),(10099774,372),(10099775,373),(10158124,374)];
    private static LocalItemTemplate Material(uint id)=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,1,Hash);
    private static LocalItemTemplate Weapon=>new(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,Hash);
    private sealed class Items : ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>Native.Any(p=>p.Id==id)?Material(id):id==120?Weapon:null;}
    private sealed class MailPolicy : ILocalPlayerMailPolicy
    {
        public long GoldCarryLimit(byte level)=>100000000;
        public long ItemWeight(uint templateId)=>0;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id)=>Native.Any(p=>p.Id==id)?new(id,Hash,LocalMailAttachmentRule.Free):null;
    }
    private sealed class Catalog : ILocalCommerceCatalog
    {
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint id)
        {RequireNpc(character,npc);if(shop!=1 || id!=3037)throw new InvalidDataException("Unknown synthetic offer");return new(id,1,false);}
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>throw new InvalidDataException("No synthetic cash offer");
        public uint SalePrice(uint id)=>1;
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint id,Random? random=null)
            =>id==120?new Dictionary<uint,uint>{{3033,2},{10158124,3}}:throw new InvalidDataException("Unknown synthetic recipe");
        public void RequireNpc(LocalCharacter character,uint npc){if(npc!=1)throw new InvalidDataException("Unknown synthetic NPC");}
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Shared material real GM twelve item intents retain fixed-slot UIDs through durable replay new grants and character switch",Gm);
        yield return("Shared material system mail claims merge encoded legacy cores retain attachment identity and reject duplicate claims",SystemMail);
        yield return("Shared material player mail escrow and receiver claim merge one account stack with exact source receipt and replay",PlayerMail);
        yield return("Shared material actual shop and disassembly outputs use one atomic ordinary asset grant path",ShopAndDisassembly);
        yield return("Shared material quest3181 merges legacy permission metadata preserves UID and replays once after restart",QuestLegacyTemplate);
        yield return("Shared material receipt slots accept old ordinary bags and exact native slots while rejecting wrong and unknown slots",ReceiptSlots);
    }
    private static Task<LocalGmGameTests.Fixture> New(string name)=>LocalGmGameTests.New("shared-source-"+name,carry:new MailPolicy());
    private static LocalCommerceExecutor Commerce(LocalGmGameTests.Fixture f)=>new(f.Store,new Catalog(),new Items(),new FoundationExecutor());
    private static async Task<IModuleOutcome> Execute(LocalGmGameTests.Fixture f,ICommandExecutor executor,SessionCommand command,IModuleState? replay=null)
    {
        var context=f.Context;if(replay is not null)context=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(replay.GetType(),replay)}};
        return f.Apply(await executor.ExecuteAsync(command,context,default)).Outcome!;
    }
    private static async Task Switch(LocalGmGameTests.Fixture f,int index)
    {
        if(f.Account.Selected is not null)
            using(var roster=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,default))
            {roster.Commit();f.Account=roster.Proposed;}
        using(var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=f.Account.Characters[index],Phase=LocalEntryPhase.TownReady},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
    }
    private static async Task Buddy(LocalGmGameTests.Fixture f)
    {
        var template=new LocalCharacterTemplate(0,f.Account.Selected!.Stats,Hash){Gameplay=LocalGameplayProfile.Empty with {Initialized=true}};
        using(var roster=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,default))
        {roster.Commit();f.Account=roster.Proposed;}
        using(var create=await f.Store.PrepareCreateAsync(f.Account,"SourcesBuddy",template,1,default)){create.Commit();f.Account=create.Proposed;}
        await Switch(f,0);
    }
    private static LocalItemAsset Encoded(uint id,ushort slot,uint count)
    {
        var raw=new byte[119];BinaryPrimitives.WriteUInt16LittleEndian(raw,slot);BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2),id);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6),count);return new(Guid.Empty,Material(id),count,0,slot,new(0,0),ImmutableArray.CreateRange(raw),[]);
    }
    private static async Task SeedMailStack(LocalGmGameTests.Fixture f,bool legacySource=false)
    {
        var rows=ImmutableArray.Create(Encoded(3033,363,5));if(legacySource)rows=rows.Add(Encoded(3033,121,2));
        await f.Save(f.Account.Selected! with {Level=5},f.Assets with {Gold=10000,Items=rows});
    }
    private static async Task Gm()
    {
        var f=await New("gm");var executor=new LocalGmExecutor(f.Store,new LocalGameplayRulesTests.QuestCatalog(),new Items().Get,new(["local"]),new FoundationExecutor());
        long initial=f.Account.AssetRevision;var identities=new Dictionary<uint,Guid>();
        foreach(var (id,slot) in Native)
        {
            var command=new LocalGmCommand("//item "+id+" 2",Guid.NewGuid().ToString("N"));
            var granted=(LocalGmOutcome)await Execute(f,executor,command);Check.Equal(LocalGmStatus.Granted,granted.Result);
            var row=f.Assets.Items.Single(r=>r.Template.TemplateId==id);identities.Add(id,row.InstanceId);
            Check.Equal(slot,row.Slot);Check.Equal(2u,row.Count);Check.True(row.InstanceId!=Guid.Empty);
            var grant=granted.Grants.Single();Check.Equal(row.InstanceId,grant.InstanceId);Check.Equal(slot,grant.Slot);Check.Equal(2u,grant.Granted);
            var receipt=f.Assets.Receipts["gm:"+Guid.Parse(command.OperationId).ToString("N")];Check.True(receipt.Grants.SequenceEqual(granted.Grants));
            Check.Equal(id,JsonSerializer.Deserialize<LocalGmAuditInput>(receipt.Input)!.Grant!.Template.TemplateId);
            var before=f.Assets;var replay=(LocalGmOutcome)await Execute(f,executor,command);Check.Equal(LocalGmStatus.Replay,replay.Result);Check.True(replay.Grants.SequenceEqual(granted.Grants));await f.ColdUnchanged(before);
            var fresh=(LocalGmOutcome)await Execute(f,executor,new LocalGmCommand("//item "+id,Guid.NewGuid().ToString("N")));Check.Equal(LocalGmStatus.Granted,fresh.Result);
            row=f.Assets.Items.Single(r=>r.Template.TemplateId==id);Check.Equal(3u,row.Count);Check.Equal(identities[id],row.InstanceId);
            Check.Equal(1u,fresh.Grants.Single().Granted);before=f.Assets;
            replay=(LocalGmOutcome)await Execute(f,executor,command);Check.Equal(LocalGmStatus.Replay,replay.Result);await f.ColdUnchanged(before);
        }
        Check.Equal(initial+24,f.Account.AssetRevision);Check.Equal(24,f.Assets.Receipts.Count);var committed=f.Assets.Items;
        await Buddy(f);await Switch(f,1);Check.Equal(12,f.Assets.Items.Length);Check.True(f.Assets.Receipts.IsEmpty);
        Check.True(committed.All(old=>f.Assets.Items.Any(row=>LocalItemRules.Same(old,row))));
    }
    private static async Task SystemMail()
    {
        var f=await New("system-mail");await Buddy(f);await SeedMailStack(f);var target=f.Assets.Items.Single();var commerce=Commerce(f);
        var delivery=new LocalSystemMailCommand("shared:system:one",new("SYSTEM","Materials","Synthetic reward",10,
            [new(Material(3033),2,new(0,0)),new(Material(10158124),4,new(0,0))]),1);
        var delivered=(LocalCommerceOutcome)await Execute(f,commerce,delivery);Check.Equal(LocalCommerceStatus.MailDelivered,delivered.Result);
        var mail=f.Account.Selected!.Gameplay.Mailbox.Mails.Single();var crystal=mail.Attachments.Single(a=>a.Asset.Template.TemplateId==3033);var soul=mail.Attachments.Single(a=>a.Asset.Template.TemplateId==10158124);
        Check.True(crystal.Asset.InstanceId!=Guid.Empty && soul.Asset.InstanceId!=Guid.Empty);long accountRevision=f.Account.AssetRevision;
        var claim=new LocalMailClaimCommand(51,mail.Attachments.Select(a=>a.ClaimId).ToImmutableArray());
        var claimed=(LocalCommerceOutcome)await Execute(f,commerce,claim);Check.Equal(LocalCommerceStatus.MailClaimed,claimed.Result);
        var actual=f.Assets.Items.Single(r=>r.Template.TemplateId==3033);Check.Equal(target.InstanceId,actual.InstanceId);Check.Equal(7u,actual.Count);Check.Equal((ushort)363,actual.Slot);Check.True(LocalItemRules.Bytes(target.Raw119,actual.Raw119));
        actual=f.Assets.Items.Single(r=>r.Template.TemplateId==10158124);Check.Equal(soul.Asset.InstanceId,actual.InstanceId);Check.Equal(4u,actual.Count);Check.Equal((ushort)374,actual.Slot);
        Check.Equal(accountRevision+1,f.Account.AssetRevision);Check.Equal(10010L,f.Assets.Gold);Check.True(f.Account.Selected!.Gameplay.Mailbox.Mails.Single().FullyClaimed);
        var transfer=f.Account.Selected.Gameplay.Mailbox.ClaimTransfers[crystal.ClaimId];Check.True(LocalItemRules.Same(crystal.Asset,transfer.Source));Check.Equal(target.InstanceId,transfer.Targets.Single().InstanceId);Check.Equal((ushort)363,transfer.Targets.Single().Slot);
        var before=f.Assets;Check.Equal(LocalCommerceStatus.Replayed,((LocalCommerceOutcome)await Execute(f,commerce,claim,claimed.Replay)).Result);await f.ColdUnchanged(before);
        Check.Equal(LocalCommerceStatus.Rejected,((LocalCommerceOutcome)await Execute(f,commerce,new LocalMailClaimCommand(52,claim.Ids))).Result);await f.ColdUnchanged(before);
        Check.Equal(LocalCommerceStatus.MailDelivered,((LocalCommerceOutcome)await Execute(f,commerce,delivery with {Created=999})).Result);await f.ColdUnchanged(before);
        var shared=f.Assets.Items;await Switch(f,1);Check.True(shared.All(old=>f.Assets.Items.Any(row=>LocalItemRules.Same(old,row))));
    }
    private static async Task PlayerMail()
    {
        var f=await New("player-mail");await Buddy(f);await SeedMailStack(f,legacySource:true);var target=f.Assets.Items.Single(r=>r.Slot==363);var source=f.Assets.Items.Single(r=>r.Slot==121);
        string recipient=f.Account.Characters[1].Name;var sender=new LocalPlayerMailExecutor(f.Store,new MailPolicy(),new FoundationExecutor());
        var request=new LocalPlayerMailSendCommand(61,recipient,0,[new(0,121,3033,2)],"Synthetic material mail");
        var sent=(LocalPlayerMailOutcome)await Execute(f,sender,request);Check.Equal(LocalPlayerMailStatus.Sent,sent.Result);Check.Equal(9000L,f.Assets.Gold);
        Check.True(LocalItemRules.Same(target,f.Assets.Items.Single()));var mail=f.Account.Characters[1].Gameplay.Mailbox.Mails.Single();var attachment=mail.Attachments.Single();Check.True(LocalItemRules.Same(source,attachment.Asset));
        var before=f.Assets;Check.Equal(LocalPlayerMailStatus.Replayed,((LocalPlayerMailOutcome)await Execute(f,sender,request,sent.Replay)).Result);await f.ColdUnchanged(before);
        await Switch(f,1);var claim=new LocalMailClaimCommand(62,[attachment.ClaimId]);var claimed=(LocalCommerceOutcome)await Execute(f,Commerce(f),claim);
        Check.Equal(LocalCommerceStatus.MailClaimed,claimed.Result);var actual=f.Assets.Items.Single();Check.Equal(target.InstanceId,actual.InstanceId);Check.Equal((ushort)363,actual.Slot);Check.Equal(7u,actual.Count);Check.True(LocalItemRules.Bytes(target.Raw119,actual.Raw119));
        var transfer=f.Account.Selected!.Gameplay.Mailbox.ClaimTransfers[attachment.ClaimId];Check.True(LocalItemRules.Same(source,transfer.Source));Check.Equal(target.InstanceId,transfer.Targets.Single().InstanceId);
        before=f.Assets;Check.Equal(LocalCommerceStatus.Replayed,((LocalCommerceOutcome)await Execute(f,Commerce(f),claim,claimed.Replay)).Result);await f.ColdUnchanged(before);
        Check.Equal(LocalCommerceStatus.Rejected,((LocalCommerceOutcome)await Execute(f,Commerce(f),new LocalMailClaimCommand(63,claim.Ids))).Result);await f.ColdUnchanged(before);
        await Switch(f,0);Check.Equal(target.InstanceId,f.Assets.Items.Single().InstanceId);Check.Equal(7u,f.Assets.Items.Single().Count);Check.Equal(9000L,f.Assets.Gold);
    }
    private static async Task ShopAndDisassembly()
    {
        var f=await New("commerce");await f.Save(f.Account.Selected!,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(Weapon,1,new(77,45))],new(Gold:100)));
        var commerce=Commerce(f);var bought=(LocalCommerceOutcome)await Execute(f,commerce,new LocalNpcBuyCommand(71,3037,4,1,1));Check.Equal(LocalCommerceStatus.Bought,bought.Result);
        Check.Equal((ushort)367,f.Assets.Items.Single().Slot);Check.Equal(4u,f.Assets.Items.Single().Count);Check.Equal(96L,f.Assets.Gold);
        var disassembled=(LocalCommerceOutcome)await Execute(f,commerce,new LocalDisassembleCommand(72,0,ushort.MaxValue,1,[9]));Check.Equal(LocalCommerceStatus.Disassembled,disassembled.Result);
        Check.True(f.Assets.Weapons.IsEmpty);Check.Equal(2u,f.Assets.Items.Single(r=>r.Template.TemplateId==3033).Count);Check.Equal((ushort)363,f.Assets.Items.Single(r=>r.Template.TemplateId==3033).Slot);
        Check.Equal(3u,f.Assets.Items.Single(r=>r.Template.TemplateId==10158124).Count);Check.Equal((ushort)374,f.Assets.Items.Single(r=>r.Template.TemplateId==10158124).Slot);
        Check.True(disassembled.Grants.All(g=>g.InstanceId!=Guid.Empty && g.Location==0 && Native.Any(p=>p.Id==g.TemplateId && p.Slot==g.Slot)));await f.ColdUnchanged(f.Assets);
    }
    private static Task ReceiptSlots()
    {
        foreach(var (id,slot) in Native)
        {
            var template=Material(id);Check.True(LocalSharedMaterialRules.GrantSlot(template,121));Check.True(LocalSharedMaterialRules.GrantSlot(template,176));
            Check.True(LocalSharedMaterialRules.GrantSlot(template,slot));
            foreach(ushort invalid in new ushort[]{345,354,362,375,slot==363?(ushort)364:(ushort)363})Check.True(!LocalSharedMaterialRules.GrantSlot(template,invalid));
        }
        Check.True(LocalSharedMaterialRules.GrantSlot(Material(3038),121));Check.True(!LocalSharedMaterialRules.GrantSlot(Material(3038),363));
        Check.True(LocalSharedMaterialRules.GrantSlot(Weapon,9));Check.True(!LocalSharedMaterialRules.GrantSlot(Weapon,363));return Task.CompletedTask;
    }
}
