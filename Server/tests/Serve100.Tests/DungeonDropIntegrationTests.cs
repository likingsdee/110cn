using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// Synthetic resources and native-shaped TCP reports; actual GameSession and MySQL
// perform every death and pickup. These tests do not observe the game client's UI.
internal static partial class DungeonDropIntegrationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Initial amplification complete acquisition rejects hidden-state loss and preserves visible sentinel without enabling rolls",AmplificationAcquisitionRules);
        yield return("Pickup death qualification keeps quest-granted items separate from ordinary ground rewards",DeathGrantQualification);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return(LargeHistoryEntryCase,LargeHistoryChannelEntry);
        yield return("General town latency measures full C36 and C1418 replies and cold position recovery",GeneralTownLatency);
        yield return("General latency rich profile above receipt cache limit measures complete selector admission load and queued motion TCP",GeneralEntryLatency);
        yield return("General latency rich profile above receipt cache limit measures bag personal account cargo and motion TCP with cold reconnect",GeneralAssetLatency);
        yield return("Dungeon gold pickup keeps native increment and absolute wallet without rebuilding the ordinary bag and replay restores current inventory",GoldPickupDelta);
        yield return("Dungeon ordinary pickup TCP updates all split stacks without a full bag and replay restores moved current rows",OrdinaryPickupDelta);
        yield return("Battle C39 MySQL commits three hunt steps and reuses unchanged session manual projections",BattleQuestProjectionTcp);
        yield return("Dungeon fixed-rate mixed death pickup TCP across two owners drains complete replies and preserves large receipt histories",MixedPacedDrops);
        yield return("Dungeon fixed-rate mixed death item pickup TCP preserves full bags and large receipt histories",()=>MixedPacedDrops(true));
        yield return("Dungeon fixed-rate rich mailbox avatar gold pickup TCP preserves unrelated profile and full replies",()=>MixedPacedDrops(false,true));
        yield return("Dungeon fixed-rate rich mailbox avatar item pickup TCP preserves unrelated profile and full replies",()=>MixedPacedDrops(true,true));
        yield return("Dungeon pickup reads only gold or bag dependencies inside its durable transaction",PickupReadScope);
        yield return("Dungeon pickup batch commits split pending stacks mixed gold artifacts and receipts once and rolls back all candidates",PickupBatchAtomic);
        yield return("Dungeon buffered pickup batch preserves per-frame traces cumulative gold and position barriers",PickupBatchBarrier);
        yield return("Dungeon pickup batch keeps weight capacity and gold rejections unconsumed while later independent rewards commit",PickupBatchLimits);
        yield return("Dungeon pickup batch unknown COMMIT persists every candidate but stops the original owner without publishing or sending success",()=>PickupBatchDelivery(true));
        yield return("Dungeon pickup batch partial projection failure preserves the full commit and retries without duplicate grants or ground increments",()=>PickupBatchDelivery(false));
        yield return("Town burst of 40 positions with 2905 quests and 70 assets drains TCP and saves the last coordinate",MotionBurst);
        yield return("Dungeon burst of 40 pickups with large history drains all TCP replies and preserves cold balances",PickupBurst);
        yield return("Dungeon burst of 40 pickups with 3349 receipts in 453 append segments drains complete TCP replies and preserves cold balances",PickupBurstSegmentedHistory);
        yield return("Dungeon burst of 40 deaths retains 1600 historical receipts and drains complete TCP replies",DeathBurst);
        yield return("Dungeon burst of 40 deaths retains 2458 large historical receipts and drains complete TCP replies",DeathBurstLargeHistory);
        yield return("Dungeon burst of 40 deaths with 3349 receipts 2905 quests and 70 assets drains complete TCP replies",DeathBurstRichProfile);
        yield return("Native APC summon TCP consumes C44 then confirms FFFF death once with rewards and rejects unbound actor",()=>SummonDeathTcp());
        yield return("Native APC summon unknown COMMIT keeps durable debit but publishes no source or success callback",()=>SummonDeathTcp(true));
        yield return("Dungeon synthetic TCP death rollback frozen equipment gold pickup replay packet order and reconnect",DeathAndPickup);
        yield return("Native ground consumables TCP preserve full core pickup rollback stack UID and replay",ConsumableDrops);
        yield return("Native zero-durability medal TCP freezes equipment core and preserves pickup rollback replay and reconnect",MedalDrops);
        yield return("Native scalar skill weapon TCP pickup preserves full permission through rollback replay and reconnect",QualifiedWeaponDrops);
        yield return("Object inline and external independent equipment TCP preserve core pickup and reconnect",GeneratedObjectEquipmentTcp);
        yield return("Hostile APC independent TCP preserves owner proof zero XP rollback native core pickup replay and reconnect",()=>ApcIndependentTcp());
        yield return("Hostile APC independent unknown COMMIT preserves durable source proof without publishing or duplicating drops",()=>ApcIndependentTcp(true));
        yield return("Monster resource restrictions TCP gate independent and world rewards with rollback replay and unchanged experience",ResourceRestrictionTcp);
        yield return("Independent flag5 base and challenge record pools TCP preserve flag1 rollback pickup and cold replay",IndependentRecordPoolsTcp);
        yield return("Independent zero-weight pools TCP freeze empty deaths and retain subsequent positive card pickup and reconnect",ZeroWeightPoolsTcp);
        yield return("Passive object ground equipment and gold TCP preserve source pickup rollback replay and reconnect",PassiveGroundPickupTcp);
        yield return("Generated reinforced equipment TCP preserves native core frozen death pickup rollback replay and reconnect",ReinforcedEquipmentDrops);
        yield return("Amplified weapon and equipment TCP preserve hidden result death pickup rollback replay and reconnect",AmplificationDropsTcp);
        yield return("Artifact TCP ground and pickup use native item fields and replace pet bag without replaying increments",ArtifactDrops);
        yield return("Dungeon synthetic TCP unknown death COMMIT sends no ground notification and reloads frozen receipt",UnknownDeathCommit);
        yield return("Awakening seals TCP death and pickup rollback replay preserve stack UID and durable quantity",AwakeningSealTransactions);
        yield return("Awakening seals TCP full material bag retains ground reward",AwakeningSealFullBag);
        yield return("Awakening seals TCP excludes disabled drops APC and dummy actors",AwakeningSealExclusions);
        yield return("A21 seals TCP multiple same-ID rewards ordinary boundaries zero wins and policy provenance",A21MultipleSeals);
        yield return("World complete material recipe and emblem TCP preserves additive sources rollback UID replay and reconnect",CompleteWorldTcp);
        yield return("First hunt TCP commits source index together with death preserves rollback pickup replay and reconnect",FirstHuntTransactions);
        yield return("First hunt TCP unknown COMMIT stops owner and reloads committed qualification without repeating first reward",FirstHuntUnknownCommit);
    }
    private static readonly string Hash=new('A',64);
    private static readonly LocalItemTemplate Equipment=new(120,LocalItemKind.Equipment,9,64,14,1,45,1,1,Hash){WornSlotIsNative=true};
    private static readonly LocalDungeonDropReward ItemReward=new(0,Equipment,345678901,45);
    private static readonly LocalDungeonDropReward GoldReward=new(17);
    // Independent constant C43 bodies: first drop of generated actors402/403.
    private static readonly byte[] ItemPickup=Convert.FromHexString("0100920100000000000000000000000000000000");
    private static readonly byte[] GoldPickup=Convert.FromHexString("0100930100000000000000000000000000000000");
    private static byte[] Death(ushort actor,ushort owner)
    {var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);return body;}

    private static async Task DeathAndPickup()
    {
        await using var f=await Fixture.Create();using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"DROPTCP",2);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        byte[] itemDeath=Death(402,id),goldDeath=Death(403,id);
        var before=f.Account;long revision=f.Character.Revision;
        await Sql(f.Database,"""
            CREATE TRIGGER synthetic_drop_death_failure BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
            BEGIN IF OCTET_LENGTH(NEW.receipts_json)>2 THEN
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic death failure';
            END IF; END
            """);
        await LocalEntryTests.Send(socket,39,itemDeath,20);
        Check.Bytes([0,0x92,1],(await LocalEntryTests.ReadExpected(socket,1,39,20)).Body);await Barrier(socket,21);
        Check.Equal(before,f.Account);Check.Equal(revision,f.Character.Revision);Check.Equal(0UL,f.Character.Gameplay.Progression.Experience);
        Check.True(f.Run.DeadActors.IsEmpty&&f.Run.GroundDrops.IsEmpty);Check.Equal(1,f.Run.NextGroundSlot);
        Check.Equal(0,(await f.Store.ReadAssetsAsync(f.Account,f.Token)).Receipts.Count);
        Check.True(!f.Sink.Traces.Any(t=>t.Outcome=="Sent"&&t.Class==0&&t.Opcode==38&&t.Payload?.Sequence==20));
        await Sql(f.Database,"DROP TRIGGER synthetic_drop_death_failure");

        byte[] itemNotice=await Kill(socket,itemDeath,22,10);
        AssertGroundNotice(itemNotice,402,id,0x01920001,1,ItemReward);
        var itemDrop=f.Run.GroundDrops[0x01920001];Check.Equal((ushort)1,itemDrop.SceneSlot);Check.Equal(2,f.Run.NextGroundSlot);
        Check.True(f.Assets.Items.IsEmpty&&f.Assets.Weapons.IsEmpty);Check.Equal(0L,f.Assets.Gold);
        AssertFrozenDeath(f,402,itemDrop,itemDeath);int rolls=f.Drops.Calls;Check.Equal(2,rolls);
        revision=f.Character.Revision;
        await LocalEntryTests.Send(socket,39,itemDeath,24);
        Check.Bytes(Convert.FromHexString("920100000000FF00"),(await LocalEntryTests.ReadExpected(socket,0,38,24)).Body);await Barrier(socket,25);
        Check.Equal(itemDrop,f.Run.GroundDrops[0x01920001]);Check.Equal(1,f.Run.GroundDrops.Count);Check.Equal(2,f.Run.NextGroundSlot);
        Check.Equal(rolls,f.Drops.Calls);Check.Equal(revision,f.Character.Revision);

        // A first-pickup plan can use its published snapshot, but storage must
        // still reject changed durable assets even at equal owner/revision.
        await Sql(f.Database,"UPDATE local_entry_characters SET gold=1");
        await LocalEntryTests.Send(socket,43,ItemPickup,24);
        Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,43,24)).Body);await Barrier(socket,25);
        Check.Equal(revision,f.Character.Revision);Check.Equal(itemDrop,f.Run.GroundDrops[itemDrop.ObjectKey]);
        Check.True(f.Assets.Items.IsEmpty);Check.Equal(1L,await Scalar(f.Database,"SELECT gold FROM local_entry_characters"));
        await Sql(f.Database,"UPDATE local_entry_characters SET gold=0");
        Check.Equal(20,ItemPickup.Length);var picked=await Pickup(socket,ItemPickup,26,id,false,0);
        Check.Bytes(Core(9,120,345678901,45),picked.Update.AsSpan(3,119).ToArray());Check.Equal(0,picked.Bag.Length);
        var item=f.Assets.Items.Single();Guid uid=item.InstanceId;Check.True(uid!=Guid.Empty);
        Check.Equal((ushort)9,item.Slot);Check.Equal(345678901U,item.Attributes.QualitySeed);Check.Equal((ushort)45,item.Attributes.Durability);
        Check.True(f.Run.GroundDrops.IsEmpty);Check.Equal(2,f.Run.NextGroundSlot);
        AssertPickupReceipt(f,itemDrop,ItemPickup,uid);
        revision=f.Character.Revision;
        await LocalEntryTests.Send(socket,39,itemDeath,28);
        Check.Bytes(Convert.FromHexString("920100000000FF00"),(await LocalEntryTests.ReadExpected(socket,0,38,28)).Body);await Barrier(socket,29);
        Check.True(f.Run.GroundDrops.IsEmpty);Check.Equal(rolls,f.Drops.Calls);Check.Equal(revision,f.Character.Revision);
        var replay=await Pickup(socket,ItemPickup,30,id,false,0,replay:true);
        Check.Bytes(picked.Update,replay.Update);AssertBag(replay.Bag,0,true);
        Check.Equal(uid,f.Assets.Items.Single().InstanceId);Check.Equal(revision,f.Character.Revision);
        byte[] altered=(byte[])ItemPickup.Clone();altered[^1]=1;
        await LocalEntryTests.Send(socket,43,altered,32);Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,43,32)).Body);await Barrier(socket,33);
        Check.Equal(revision,f.Character.Revision);Check.Equal(uid,f.Assets.Items.Single().InstanceId);

        byte[] goldNotice=await Kill(socket,goldDeath,34,20);
        AssertGroundNotice(goldNotice,403,id,0x01930001,2,GoldReward);
        var goldDrop=f.Run.GroundDrops[0x01930001];Check.Equal((ushort)2,goldDrop.SceneSlot);Check.Equal(3,f.Run.NextGroundSlot);
        Check.Equal(0L,f.Assets.Gold);AssertFrozenDeath(f,403,goldDrop,goldDeath);Check.Equal(rolls+1,f.Drops.Calls);
        await LocalEntryTests.Send(socket,39,goldDeath,36);
        Check.Bytes(Convert.FromHexString("930100000000FF00"),(await LocalEntryTests.ReadExpected(socket,0,38,36)).Body);await Barrier(socket,37);
        Check.Equal(goldDrop,f.Run.GroundDrops[0x01930001]);Check.Equal(1,f.Run.GroundDrops.Count);Check.Equal(3,f.Run.NextGroundSlot);
        Check.Equal(rolls+1,f.Drops.Calls);
        Check.Equal(20,GoldPickup.Length);var goldPicked=await Pickup(socket,GoldPickup,38,id,true,17);
        Check.Bytes(Core(0,0,17,0),goldPicked.Update.AsSpan(3,119).ToArray());Check.Equal(0,goldPicked.Bag.Length);
        Check.Equal(17L,f.Assets.Gold);Check.True(f.Run.GroundDrops.IsEmpty);AssertPickupReceipt(f,goldDrop,GoldPickup,null);
        revision=f.Character.Revision;
        var goldReplay=await Pickup(socket,GoldPickup,40,id,true,17,replay:true);
        Check.Bytes(goldPicked.Update,goldReplay.Update);AssertBag(goldReplay.Bag,17,true);
        Check.Equal(17L,f.Assets.Gold);Check.Equal(revision,f.Character.Revision);Check.Equal(uid,f.Assets.Items.Single().InstanceId);
        await LocalEntryTests.Send(socket,39,goldDeath,42);
        Check.Bytes(Convert.FromHexString("930100000000FF00"),(await LocalEntryTests.ReadExpected(socket,0,38,42)).Body);await Barrier(socket,43);
        Check.Equal(rolls+1,f.Drops.Calls);Check.Equal(4,f.Assets.Receipts.Count);Check.Equal(3,f.Run.NextGroundSlot);

        var reopened=await f.ColdStoreAsync();
        var durable=await reopened.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        var durableAssets=await reopened.ReadAssetsAsync(durable,f.Token);
        Check.Equal(17L,durableAssets.Gold);Check.Equal(uid,durableAssets.Items.Single().InstanceId);
        Check.Equal(4,durableAssets.Receipts.Count);Check.Equal(20UL,durable.Selected!.Gameplay.Progression.Experience);
        Check.Equal(1L,await Scalar(f.Database,"SELECT COUNT(*) FROM local_item_assets"));
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect,50);var initialized=await SelectTown(f,reconnect,id,51);
        AssertBag(initialized.First(p=>p.Opcode==13&&p.Body[0]==0).Body,17,true);
        Check.Equal(uid,f.Assets.Items.Single().InstanceId);Check.Equal(17L,f.Assets.Gold);Check.Equal(4,f.Assets.Receipts.Count);
        await LocalEntryTests.Send(reconnect,43,ItemPickup,54);
        Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(reconnect,1,43,54)).Body);await Barrier(reconnect,55);
        Check.Equal(17L,(await reopened.ReadAssetsAsync(f.Account,f.Token)).Gold);Check.Equal(1L,await Scalar(f.Database,"SELECT COUNT(*) FROM local_item_assets"));
        Check.True(f.Sink.Traces.Any(t=>t.Outcome=="LocalDungeonPickupReplay"&&t.Detail!.Contains("NOT_OBSERVED",StringComparison.Ordinal)));
    }

    private static async Task UnknownDeathCommit()
    {
        await using var f=await Fixture.Create();using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"DROPLOST",2);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        var owner=f.Owner;var before=owner.Snapshot;var run=f.Run;byte[] death=Death(402,id);
        f.Faults.LoseNextCommit=true;await LocalEntryTests.Send(socket,39,death,20);
        using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            // A notification would produce a byte and fail this assertion.
            try{Check.Equal(0,await socket.ReceiveAsync(new byte[1],SocketFlags.None,timeout.Token));}
            catch(SocketException){Check.True(true);}
        }
        await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));await Check.Eventually(()=>f.Server.ActiveConnections==0);
        Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(f.Faults.Error,owner.UncertainCommit!.Cause));
        Check.True(ReferenceEquals(before.Get<LocalAccountSnapshot>(),owner.Snapshot.Get<LocalAccountSnapshot>()));
        Check.True(owner.Snapshot.Get<LocalDungeonState>()!.GroundDrops.IsEmpty);
        Check.True(!f.Sink.Traces.Any(t=>t.Outcome=="Sent"&&t.Class==0&&t.Opcode==38&&t.Payload?.Sequence==20));
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect,30);await SelectTown(f,reconnect,id,31);
        var reopened=await f.ColdStoreAsync();
        var assets=await reopened.ReadAssetsAsync(f.Account,f.Token);
        Check.True(assets.Items.IsEmpty&&assets.Weapons.IsEmpty);Check.Equal(0L,assets.Gold);Check.Equal(1,assets.Receipts.Count);
        Check.Equal(10UL,f.Character.Gameplay.Progression.Experience);Check.Equal(1,f.Drops.Calls);
        var receipt=assets.Receipts[LocalDungeonCombatRules.DeathKey(run,run.Room!,402)];
        var frozen=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)!;
        Check.Equal(f.Drops.Hash,frozen.DropRuleHash);var drop=frozen.Drops.Single();Check.Equal(ItemReward,drop.Reward);Check.Equal((ushort)1,drop.SceneSlot);
        Check.Bytes(death,Convert.FromBase64String(JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)!.Body));
        Check.True(receipt.Grants.IsEmpty);Check.Equal(0L,await Scalar(f.Database,"SELECT COUNT(*) FROM local_item_assets"));
        await LocalEntryTests.Send(reconnect,43,ItemPickup,34);Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(reconnect,1,43,34)).Body);await Barrier(reconnect,35);
    }
    private static Task DeathGrantQualification()
    {
        var template=new LocalItemTemplate(900001,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,new string('A',64));
        var room=new LocalDungeonRoom(0,0,100,[]);
        var run=LocalDungeonState.Empty with {RunId=Guid.NewGuid(),Definition=new LocalDungeonDefinition(3,1,1,0,0,room){Rooms=[room]}};
        var drop=new LocalDungeonGroundDrop(1,0,0,402,1,LocalDungeonCombatRules.DeathKey(run,room,402),new LocalDungeonDropReward(0,template));
        var questGrant=new LocalRewardReceipt(drop.DeathKey,"in","out",5){Grants=[new(Guid.NewGuid(),900002,0,70,1)]};
        Check.True(!LocalDungeonDropRules.DeathQualificationInvalid(run,room,drop,questGrant,10));
        var sameTemplate=questGrant with {Grants=[new(Guid.NewGuid(),900001,0,70,1)]};
        Check.True(LocalDungeonDropRules.DeathQualificationInvalid(run,room,drop,sameTemplate,10));
        Check.True(LocalDungeonDropRules.DeathQualificationInvalid(run,room,drop,questGrant,4));
        Check.True(LocalDungeonDropRules.DeathQualificationInvalid(run,room,drop,questGrant with {Key="other"},10));
        var gold=new LocalDungeonGroundDrop(2,0,0,402,1,drop.DeathKey,new LocalDungeonDropReward(700));
        Check.True(!LocalDungeonDropRules.DeathQualificationInvalid(run,room,gold,questGrant,10));
        // Legacy passive v1 ground rows keep their monster-style alias key while
        // the validated passive receipt is the actual authority.
        var legacy=new LocalDungeonGroundDrop(3,0,0,900,1,LocalDungeonCombatRules.DeathKey(run,room,900),
            new LocalDungeonDropReward(0,template));
        var passiveReceipt=new LocalRewardReceipt(LocalDungeonCombatRules.PassiveKey(run,room,900),"in","out",5)
            {Grants=[new(Guid.NewGuid(),900002,0,70,1)]};
        Check.True(!LocalDungeonDropRules.DeathQualificationInvalid(run,room,legacy,passiveReceipt,10));
        var nativePassive=new LocalDungeonGroundDrop(4,0,0,900,1,LocalDungeonCombatRules.PassiveKey(run,room,900),
            new LocalDungeonDropReward(0,template));
        Check.True(!LocalDungeonDropRules.DeathQualificationInvalid(run,room,nativePassive,passiveReceipt,10));
        Check.True(!LocalDungeonDropRules.DeathQualificationInvalid(run,room,drop,questGrant with {Grants=default},10));
        return Task.CompletedTask;
    }

    private static async Task ConsumableDrops()
    {
        // Synthetic PVF vectors force one stackable channel. Actual catalog,
        // death owner, packet builders, pickup and MySQL remain in the path.
        const string rarity="1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004";
        string ground="[drop prob count]\n1\n[drop prob]\n1 5 0 10000 0 0 0\n[basis of rarity dicision]\n"
            +string.Join('\n',Enumerable.Repeat(rarity,4))+"\n[party member drop bonusrate]\n"
            +string.Join(' ',Enumerable.Repeat("1",20))+"\n[dungeon difficulty drop bonusrate]\n"
            +string.Join(' ',Enumerable.Repeat("1",25))+"\n[monster type drop bonusrate]\n"
            +string.Join(' ',Enumerable.Repeat("1",20))+"\n[item drop ref table]\n5 0 1\n";
        foreach(var (templateId,type,sourceKind) in new[]{(6001U,"`[throw]` 3",0),(10090091U,"`[recipe]` 1",0),
            (6003U,"`[throw]` 1",1),(6004U,"`[material expert job]` 1",2),(6005U,"`[booster]` 0",3),
            (6006U,"`[etc]` 1",4),(6007U,"`[etc]` 1",5),(6008U,"`[upgradable legacy]` 1",6),
            (6009U,"`[only effect]` 0",7),(6010U,"`[material]` 3",8),(6011U,"`[material]` 3",9),
            (10154434U,"`[material expert job]` 1",10),(10154436U,"`[material expert job]` 1",11)})
        {
            int expiry=sourceKind==3?checked((int)new DateTimeOffset(2030,1,1,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds()):0;
            string script="[grade]\n5\n[rarity]\n0\n[creation rate]\n100\n[minimum level]\n1\n"
                +"[attach type]\n`[free]`\n[usable job]\n`[all]`\n[stack limit]\n100\n[stackable type]\n"+type+"\n";
            if(sourceKind==3)script+="[expiration date]\n`2030-01-01 06:00:00`\n";
            if(sourceKind is >=4 and <=7)script+=MonsterSourceAcquisitionTests.SourceFields(sourceKind-4);
            if(sourceKind>=10)script=script.Replace("[attach type]\n`[free]`\n","",StringComparison.Ordinal)
                +"[item category]\n`monster card`\n[sub type]\n1\n";
            var row=LocalDungeonDropCatalog.ParseStackable(templateId,script,Hash);
            if(sourceKind>=10)row=row with {Template=LocalPvfItemTemplates.Parse(templateId,false,script,Hash)};
            else if(sourceKind>=2)row=row with {Template=LocalPvfGiftItemTemplates.Parse(templateId,false,script,Hash,monsterTemplateSource:true)};
            var definition=new DungeonCatalog().Get(2,3,1)!;
            var local=sourceKind==1?LocalMonsterTemplateDropCatalog.Parse(
                definition.Start.Monsters.Select(m=>(m.Code,$"[item]\n{templateId} 10000\n[/item]\n")),[row.Template!]):null;
            int independentFlag=sourceKind==8?0:sourceKind==9?1:2;
            uint threshold=sourceKind>=8?1_000_000U:100_000_000U,quantity=sourceKind>=9?3U:1U;
            string counts=sourceKind>=9?"7 14 21 28 3":"1 1 1 1 1";
            var independent=sourceKind is >=2 and <=9?LocalIndependentDropCatalog.Parse("[independent drop]\n"
                +string.Concat(definition.Start.Monsters.Select(m=>$"0 {m.Code} {(independentFlag==1?0:templateId)} {string.Join(' ',Enumerable.Repeat(threshold,5))} {counts} 0 0 -1 {independentFlag}\n"
                    +(independentFlag==1?$"[list]\n{templateId} 1\n[/list]\n":"")))
                +"[/independent drop]",[row.Template!]):null;
            var cards=sourceKind>=10?LocalIndependentCardDropCatalog.Parse("[independent drop]\n"
                +string.Concat(definition.Start.Monsters.Select(m=>$"0 {m.Code} {(sourceKind==11?0:templateId)} 1000000 1000000 1000000 1000000 1000000 {counts} 0 0 -1 {(sourceKind==11?4:3)}\n"
                    +(sourceKind==11?$"[list]\n{templateId} 1\n[/list]\n":"")))
                +"[/independent drop]",[row.Template!]):null;
            var drops=LocalDungeonDropCatalog.Parse("[gold drop ref table]\n5 10 0\n",
                sourceKind!=0?ground.Replace("1 5 0 10000 0 0 0","1 5 0 0 0 0 0",StringComparison.Ordinal):ground,
                [row],[definition],monsterTemplates:local,independentDrops:independent,independentCards:cards);
            await using var f=await Fixture.Create(definition:definition,dropCatalog:drops);using var socket=await f.Open();
            await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"CONSUME",2);
            await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
            AssertSealGround(await Kill(socket,Death(402,id),20,10),402,id,0x01920001,1,templateId,expiry,quantity);
            var drop=f.Run.GroundDrops[0x01920001];Check.Equal(row.Template!.PvfGiftItem,drop.Reward.PvfDungeonReward);
            var frozen=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(f.Assets.Receipts[drop.DeathKey].Result)!;
            Check.Equal(drops.Hash,frozen.DropRuleHash);Check.Equal(row.Template,frozen.Drops.Single().Reward.Template);
            Check.Equal((long)expiry,frozen.Drops.Single().Reward.ExpiresAt??0);
            Check.True(f.Assets.Items.IsEmpty);long revision=f.Character.Revision;
            await SealFailure(f,true);
            await LocalEntryTests.Send(socket,43,ItemPickup,22);Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,43,22)).Body);
            await Barrier(socket,23);Check.Equal(revision,f.Character.Revision);Check.Equal(drop,f.Run.GroundDrops[drop.ObjectKey]);
            Check.True((await f.Store.ReadAssetsAsync(f.Account,f.Token)).Items.IsEmpty);await SealFailure(f,false);
            ushort firstSlot=row.Template!.FirstBagSlot;
            var picked=await PickupSeal(socket,ItemPickup,24,id,firstSlot,templateId,quantity,expiry:expiry);var item=f.Assets.Items.Single();
            Guid uid=item.InstanceId;Check.True(uid!=Guid.Empty);Check.Equal(row.Template,item.Template);Check.Equal(119,item.Raw119.Length);
            Check.Equal((byte)0,item.Attributes.Reinforcement);Check.Equal(0U,item.Attributes.Enchantment);Check.True(item.Detail.IsDefaultOrEmpty);
            revision=f.Character.Revision;
            var replay=await PickupSeal(socket,ItemPickup,26,id,firstSlot,templateId,quantity,replay:true,expiry:expiry);
            Check.Bytes(picked.Update,replay.Update);Check.Equal(0,picked.Bag.Length);Check.Equal(revision,f.Character.Revision);
            Check.Equal(uid,f.Assets.Items.Single().InstanceId);
            AssertSealGround(await Kill(socket,Death(403,id),28,20),403,id,0x01930001,2,templateId,expiry,quantity);
            await PickupSeal(socket,GoldPickup,30,id,firstSlot,templateId,quantity*2,expiry:expiry);
            var durable=await f.Store.ReadAssetsAsync(f.Account,f.Token);
            Check.Equal(quantity*2,durable.Items.Single().Count);Check.Equal(uid,durable.Items.Single().InstanceId);Check.Equal(4,durable.Receipts.Count);
            Check.Equal(row.Template,durable.Items.Single().Template);
            Check.Equal((long)expiry,durable.Items.Single().Attributes.ExpiresAt??0);
            socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
            using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,40);
            Check.Equal(quantity*2,f.Assets.Items.Single().Count);Check.Equal(uid,f.Assets.Items.Single().InstanceId);
            Check.Equal(row.Template,f.Assets.Items.Single().Template);Check.Equal(4,f.Assets.Receipts.Count);
            Check.Equal((long)expiry,f.Assets.Items.Single().Attributes.ExpiresAt??0);
            Check.Bytes(durable.Items.Single().Raw119.ToArray(),f.Assets.Items.Single().Raw119.ToArray());
        }
    }

    private static async Task<byte[]> Kill(Socket socket,byte[] body,ushort seq,ulong experience)
    {
        await LocalEntryTests.Send(socket,39,body,seq);byte[] notice=(await LocalEntryTests.ReadExpected(socket,0,38,seq)).Body;
        var exp=await LocalEntryTests.ReadExpected(socket,0,37,seq);Check.Equal(91,exp.Body.Length);
        Check.Equal(experience,BinaryPrimitives.ReadUInt64LittleEndian(exp.Body.AsSpan(1)));return notice;
    }
    private static async Task<(byte[] Update,byte[] Bag)> Pickup(Socket socket,byte[] body,ushort seq,ushort id,bool gold,uint balance,bool replay=false,byte[]? expectedItemCore=null)
    {
        await LocalEntryTests.Send(socket,43,body,seq);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,43,seq)).Body);
        if(!replay)
        {
            var notice=(await LocalEntryTests.ReadExpected(socket,0,39,seq)).Body;
            var expected=new byte[gold?55:19];body.AsSpan(0,4).CopyTo(expected);
            BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(4),id);
            if(gold){expected[6]=1;BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(7),17);expected[11]=1;}
            else {BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(14),id);BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(16),9);}
            Check.Bytes(expected,notice);
        }
        var update=(await LocalEntryTests.ReadExpected(socket,0,14,seq)).Body;
        Check.Equal(156,update.Length);Check.Equal((byte)0,update[0]);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(update.AsSpan(1)));
        if(gold&&!replay){AssertGoldDelta(update,balance);return(update,[]);}
        if(!replay)return(update,[]);
        var bag=(await LocalEntryTests.ReadExpected(socket,0,13,seq)).Body;AssertBag(bag,balance,true,expectedItemCore);return(update,bag);
    }
    private static byte[] Core(ushort slot,uint template,uint quality,ushort durability)
    {
        var core=new byte[119];BinaryPrimitives.WriteUInt16LittleEndian(core,slot);BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),template);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),quality);BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(11),durability);return core;
    }
    private static void AssertGroundNotice(byte[] body,ushort actor,ushort owner,uint key,ushort slot,LocalDungeonDropReward reward)
    {
        var expected=new byte[135];BinaryPrimitives.WriteUInt16LittleEndian(expected,actor);BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(2),1);
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(4),key);
        Core(slot,reward.Template?.TemplateId??0,reward.Template is null?reward.Gold:reward.QualitySeed,reward.Durability).CopyTo(expected,8);
        BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(127),ushort.MaxValue);BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(129),owner);expected[133]=255;
        Check.Bytes(expected,body);
    }
    private static void AssertBag(byte[] body,uint gold,bool item,byte[]? expectedItemCore=null)
    {
        Check.Equal((byte)0,body[0]);Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1)));
        Check.Equal((ushort)(item?3:2),BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3)));Check.Equal(5+(item?3:2)*153,body.Length);
        Check.Bytes(Core(0,0,gold,0),body.AsSpan(5,119).ToArray());Check.Bytes(Core(1,1,10,0),body.AsSpan(158,119).ToArray());
        if(item)Check.Bytes(expectedItemCore??Core(9,120,345678901,45),body.AsSpan(311,119).ToArray());
    }
    private static void AssertFrozenDeath(Fixture f,ushort actor,LocalDungeonGroundDrop drop,byte[] body)
    {
        var receipt=f.Assets.Receipts[LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,actor)];
        var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)!;
        Check.Equal(f.Drops.Hash,result.DropRuleHash);Check.Equal(drop,result.Drops.Single());Check.True(receipt.Grants.IsEmpty);
        var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)!;Check.Bytes(body,Convert.FromBase64String(input.Body));
    }
    private static void AssertPickupReceipt(Fixture f,LocalDungeonGroundDrop drop,byte[] body,Guid? uid)
    {
        var receipt=f.Assets.Receipts[LocalDungeonDropRules.PickupKey(f.Run,f.Run.Room!,drop.ObjectKey)];
        var input=JsonSerializer.Deserialize<LocalDungeonPickupReceiptInput>(receipt.Input)!;
        Check.Bytes(body,Convert.FromBase64String(input.Body));Check.Equal(drop,input.Drop);Check.Equal(f.Drops.Hash,input.DropRuleHash);
        Check.Equal(LocalDungeonDropRules.PickupVersion,input.Version);
        Check.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(f.Assets.Receipts[drop.DeathKey].Input))),input.DeathInput);
        Check.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(f.Assets.Receipts[drop.DeathKey].Result))),input.DeathResult);
        Check.Equal(drop,JsonSerializer.Deserialize<LocalDungeonPickupReceiptResult>(receipt.Result)!.Drop);
        if(uid is {} instance)Check.Equal(instance,receipt.Grants.Single().InstanceId);else Check.True(receipt.Grants.IsEmpty);
    }
    private static async Task Barrier(Socket socket,ushort seq)
    {await LocalEntryTests.Send(socket,120,[],seq);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,seq)).Body);}
    private static async Task<List<WirePacket>> SelectTown(Fixture f,Socket socket,ushort id,ushort seq)
    {
        await LocalEntryTests.Send(socket,4,[0,0],seq);Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian((await LocalEntryTests.ReadExpected(socket,1,4,seq)).Body.AsSpan(9)));
        await LocalEntryTests.ReadExpected(socket,0,1378,seq);await LocalEntryTests.Send(socket,120,[],++seq);await LocalEntryTests.ReadExpected(socket,1,120,seq);
        var packets=new List<WirePacket>();for(int i=0;i<40;i++)
        {
            var p=await LocalEntryTests.Read(socket);Check.Equal((byte)0,p.Class);Check.Equal(p.Compressed?(ushort)0:seq,p.Sequence);packets.Add(p);
            if(p.Opcode==19)break;if(i==39)throw new InvalidDataException("Town projection did not terminate");
        }
        await LocalEntryTests.Send(socket,120,[],++seq);await LocalEntryTests.ReadExpected(socket,1,120,seq);await LocalEntryTests.ReadExpected(socket,0,2,seq);
        Check.Equal(LocalEntryPhase.TownReady,f.Account.Phase);return packets;
    }
    private static async Task Enter(Fixture f,Socket socket,ushort id,ushort seq,bool atEntrance=false,byte difficulty=0)
    {
        await LocalEntryTests.Send(socket,1418,[],seq);await LocalEntryTests.ReadExpected(socket,1,1418,seq);await LocalEntryTests.ReadExpected(socket,0,23,seq);
        Check.Equal(atEntrance?(byte)2:(byte)0,(await LocalEntryTests.ReadExpected(socket,0,24,seq)).Body[1]);
        // This alive reconnect returns directly to the saved entrance. There
        // is no death recovery and no second area transition to acknowledge.
        if(atEntrance)Check.True(f.Owner.Snapshot.Get<LocalTownRecovery>()?.Current(f.Account)!=true);
        if(!atEntrance)
        {
            var gate=new PacketWriter(21).U32(38).U8(2).U16(1085).U16(249).U8(5).U32(38).U8(0).Raw(new byte[6]).Bytes();
            await LocalEntryTests.Send(socket,36,gate,++seq);await LocalEntryTests.ReadExpected(socket,0,23,seq);await LocalEntryTests.ReadExpected(socket,0,24,seq);
        }
        await LocalEntryTests.Send(socket,15,new byte[4],++seq);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,seq)).Body);
        foreach(ushort op in new ushort[]{36,5,27})await LocalEntryTests.ReadExpected(socket,0,op,seq);
        var enter=new byte[21];BinaryPrimitives.WriteUInt32LittleEndian(enter,3);enter[4]=difficulty;enter[9]=255;enter[10]=255;
        await LocalEntryTests.Send(socket,16,enter,++seq);
        foreach(var (cls,op) in new (byte,ushort)[]{(0,9),(1,16),(0,5),(0,2),(0,2),(0,28),(0,29),(0,36),(0,2),(0,9),(0,120)})
        {var p=await LocalEntryTests.ReadExpected(socket,cls,op,seq);if(cls==1)Check.Bytes([1,3,(byte)id,(byte)(id>>8)],p.Body);}
        await LocalEntryTests.Send(socket,37,new byte[8],++seq);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,37,seq)).Body);
        foreach(ushort op in new ushort[]{37,30,120,36,3})await LocalEntryTests.ReadExpected(socket,0,op,seq);
        Check.Equal(LocalDungeonPhase.Ready,f.Run.Phase);
    }
    private static async Task Sql(MySqlTestDatabase database,string text)
    {
        await using var db=await database.Factory.OpenAsync(default,dedicated:true);
        using var sql=db.CreateCommand();sql.CommandText=text;await sql.ExecuteNonQueryAsync();
    }
    private static async Task<long> Scalar(MySqlTestDatabase database,string text)
    {
        await using var db=await database.Factory.OpenAsync(default,dedicated:true);
        using var sql=db.CreateCommand();sql.CommandText=text;return Convert.ToInt64(await sql.ExecuteScalarAsync());
    }
    private sealed class FixedDrops(bool enabled=true) : ILocalDungeonDropCatalog
    {
        public string Hash=>new('D',64);public int Calls {get;private set;}
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
        {Calls++;return !enabled?[]:monster.Code==101?[ItemReward]:monster.Code==102?[GoldReward]:[];}
    }
    private sealed class Experience : ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>10;}
    private sealed class DungeonCatalog(int monsters=2,LocalDungeonDefinition? definition=null) : ILocalDungeonCatalog
    {
        private static readonly LocalDungeonDefinition Definition=new(3,1,0,1,0,new(0,0,100,[new(101,5,0),new(102,5,0)]))
            {Rooms=[new(1,0,101,[new(103,5,3)])],ResourceHash=DungeonDropIntegrationTests.Hash};
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==2&&level>=1?[3U]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>id==3&&Available(gate,level).Contains(id)?definition??(Definition with {Start=Definition.Start with {Monsters=Enumerable.Range(0,monsters).Select(i=>new LocalDungeonMonster((uint)(101+i),5,0)).ToImmutableArray()}}):null;
    }
    private sealed class CommitFaultStore(MySqlStateStore actual) : ILocalAssetsStore
    {
        // Test-only A/B control: the production DI always uses MySqlStateStore directly.
        private readonly bool _fullPickup=Environment.GetEnvironmentVariable("S9A1_TEST_FULL_PICKUP")=="1";
        public bool LoseNextCommit {get;set;}
        public IOException Error {get;}=new("Synthetic death COMMIT result lost after real MySQL commit");
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot? previous,CancellationToken token)
            =>actual.ReadAssetsAsync(expected,previous,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(expected,before,next,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassCombatAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,LocalBattlePassCombatProof proof,CancellationToken token)
            =>PrepareWithCommitFault(()=>actual.PrepareBattlePassCombatAsync(expected,before,character,next,proof,token));
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
            =>PrepareWithCommitFault(()=>actual.PrepareGameplayChangeAsync(expected,before,character,next,token));
        public ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonPickupAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
            =>PrepareWithCommitFault(()=>_fullPickup?actual.PrepareGameplayChangeAsync(expected,before,character,next,token)
                :actual.PrepareDungeonPickupAsync(expected,before,character,next,token));
        private async ValueTask<IPreparedLocalAssetsWrite> PrepareWithCommitFault(Func<ValueTask<IPreparedLocalAssetsWrite>> prepare)
        {
            var prepared=await prepare();
            if(!LoseNextCommit)return prepared;LoseNextCommit=false;return new CommitFaultWrite(prepared,Error);
        }
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassCombatAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,LocalBattlePassCombatProof proof,LocalPetGrowthPlan? growth,CancellationToken token)
        {
            var prepared=await actual.PrepareBattlePassCombatAsync(expected,before,character,next,proof,growth,token);
            if(!LoseNextCommit)return prepared;LoseNextCommit=false;return new CommitFaultWrite(prepared,Error);
        }
    }
    private sealed class CommitFaultWrite(IPreparedLocalAssetsWrite actual,Exception error) : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
        public void Commit(){actual.Commit();throw error;}public void Dispose()=>actual.Dispose();
    }
    private sealed class DiagnosticTap(string path) : IDiagnosticSink,IAsyncDisposable
    {
        private readonly JsonLinesDiagnosticSink _file=new(path);
        private readonly MemorySink _memory=new();
        public IEnumerable<FrameTrace> Traces=>_memory.Traces;
        public async ValueTask RecordAsync(FrameTrace trace,CancellationToken token)
        {await _memory.RecordAsync(trace,token);await _file.RecordAsync(trace,token);}
        public ValueTask DisposeAsync()=>_file.DisposeAsync();
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public required MySqlStateStore Store {get;init;}public required MySqlTestDatabase Database {get;init;}
        public required MySqlWriteLease Lease {get;init;}
        public required TcpServer Server {get;init;}public required LocalEntryModule Entry {get;init;}
        public required DiagnosticTap Sink {get;init;}public required FixedDrops Drops {get;init;}
        public required CommitFaultStore Faults {get;init;}
        private readonly CancellationTokenSource _deadline=new(TimeSpan.FromSeconds(70));
        private readonly List<(Socket Socket,CancellationTokenRegistration Registration)> _sockets=[];
        public List<GameSession> Sessions {get;}=[];public GameSession Owner=>Sessions.Last(s=>s.Snapshot.Get<LocalAccountSnapshot>() is not null);
        public LocalAccountSnapshot Account=>Owner.Snapshot.Get<LocalAccountSnapshot>()!;public LocalCharacter Character=>Account.Selected!;
        public LocalAssetsSnapshot Assets=>Owner.Snapshot.Get<LocalAssetsSnapshot>()!;public LocalDungeonState Run=>Owner.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        public CancellationToken Token=>_deadline.Token;
        public static async Task<Fixture> Create(int monsters=2,ILocalAwakeningMaterialDropCatalog? materials=null,
            LocalDungeonDefinition? definition=null,bool ordinaryDrops=true,ILocalPotionCatalog? potions=null,
            ILocalDungeonDropCatalog? dropCatalog=null,bool acquisitionProjection=false,bool generalLatencyBenchmark=false,bool channelEntryBenchmark=false,
            ILocalQuestCatalog? questCatalog=null)
        {
            var database=await MySqlTestDatabase.CreateAsync();MySqlWriteLease? lease=null;
            Fixture? fixture=null;
            try
            {
                lease=await MySqlLocalEntryTests.Activate(database);
                fixture=Build(database,lease,monsters,materials,definition,ordinaryDrops,potions,dropCatalog,acquisitionProjection,generalLatencyBenchmark,channelEntryBenchmark,questCatalog);
                if(channelEntryBenchmark)fixture._deadline.CancelAfter(TimeSpan.FromMinutes(5));
                await fixture.Server.StartAsync(fixture.Token);
                return fixture;
            }
            catch
            {
                if(fixture is not null)await fixture.DisposeAsync();
                else
                {
                    try{if(lease is not null)await lease.DisposeAsync();}
                    finally{await database.DisposeAsync();}
                }
                throw;
            }
        }
        private static Fixture Build(MySqlTestDatabase database,MySqlWriteLease lease,int monsters,
            ILocalAwakeningMaterialDropCatalog? materials,LocalDungeonDefinition? definition,bool ordinaryDrops,
            ILocalPotionCatalog? potions,ILocalDungeonDropCatalog? dropCatalog,bool acquisitionProjection,bool generalLatencyBenchmark,bool channelEntryBenchmark,
            ILocalQuestCatalog? questCatalog)
        {
            string folder=Path.Combine(Program.Work,"dungeon-drop-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            var store=new MySqlStateStore(lease);var drops=new FixedDrops(ordinaryDrops);var faults=new CommitFaultStore(store);
            var quests=questCatalog??new LocalGameplayRulesTests.QuestCatalog();var skills=new LocalGameplayRulesTests.SkillsCatalog();var progress=new LocalGameplayRulesTests.ProgressionCatalog();
            var templates=new LocalGameplayCharacterTemplates(new LocalEntryTests.SyntheticTemplates(),skills,progress);
            var towns=LocalTownRoutes.Parse("[area]\n0 `synthetic/outdoor.map`\n[need level]\n1\n`[normal]`\n[/area]\n[area]\n1 `synthetic/seria_room.map`\n[need level]\n1\n`[gate]` 450 234\n[/area]\n[area]\n2 `synthetic/entrance.map`\n[need level]\n1\n`[dungeon gate]` 2\n[/area]",
                "[town movable area]\n10 196 90 142 38 2 622 196 0 0 38 1\n[/town movable area]",
                "[town movable area]\n858 103 30 300 38 0 433 311 0 0 -1 -1\n[/town movable area]",
                "[town movable area]\n1 193 80 160 -1 -1 1040 157 90 185 38 0\n[/town movable area]");
            TcpServer? server=null;Fixture? fixture=null;
            const string script="[server]\n0\n19 `#ch.19` 22 `synthetic`\n[/server]\n";
            var channels=channelEntryBenchmark?LocalChannelCatalog.Parse(script.Replace("[/server]","501 `free` 13 `[pvp]`\n252 `ranked` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n[/server]"),includeSpecialLobbies:true):null;
            var entry=new LocalEntryModule(store,channels?.ChannelScript??Encoding.UTF8.GetBytes(script),()=>server!.GamePort,channels,id=>server!.GameChannelPort(id));
            var routes=LocalDungeonDropsModule.Routes(LocalDungeonCombatModule.Routes(LocalSkillsModule.Routes(
                new LocalQuestsModule(quests,LocalAssetsModule.ProjectGameplayAsync).Routes(LocalAssetsModule.Routes(entry.Routes()))),quests));
            // Benchmark-only composition uses the production wrappers inside
            // the same projection gate; ordinary drop fixtures keep their routes.
            if(generalLatencyBenchmark)routes=LocalDungeonSpecialRewardsModule.Routes(routes.Concat(LocalCommerceModule.Routes()));
            routes=LocalRevivalModule.Routes(routes,quests);
            if(potions is not null)routes=routes.Concat(LocalPotionModule.Routes());
            if(acquisitionProjection)routes=LocalInventoryAcquisitionModule.Routes(routes);
            var sink=new DiagnosticTap(Path.Combine(folder,"frames.jsonl"));
            var season=channelEntryBenchmark?BattlePassMissionTests.Definition() with
                {Schedule=new(DateTimeOffset.UtcNow.AddDays(-7).ToUnixTimeSeconds(),DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds())}:null;
            if(season is not null)
            {
                routes=LocalSpecialAssetsModule.Routes(routes).Select(route=>LocalUniqueAvatarModule.WithGauge(route,store));
                routes=LocalBattlePassModule.Routes(routes,()=>season);
            }
            server=new(new(){ChannelPort=0,GamePort=0,AdditionalGameChannels=channels?.Entries.Where(c=>c.Id!=19).ToDictionary(c=>(int)c.Id,_=>0)??[]},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,
                ()=>
                {
                    ICommandExecutor executor=new LocalEntryExecutor(store,templates,channelEntryBenchmark?new BenchmarkTownRoutes(towns):towns);
                    executor=new LocalDungeonExecutor(store,towns,new DungeonCatalog(monsters,definition),executor,store,quests,clientDelegatedCombat:true);
                    executor=new LocalDungeonCombatExecutor(faults,quests,progress,new Experience(),executor,true,dropCatalog??drops,materialDrops:materials,objectDrops:dropCatalog as ILocalDungeonObjectDropCatalog);
                    executor=new LocalAssetsExecutor(store,executor);executor=new LocalSkillsExecutor(store,skills,progress,executor);
                    executor=new LocalQuestsExecutor(store,quests,progress,_=>null,executor);executor=new LocalDungeonPickupExecutor(faults,executor);
                    if(generalLatencyBenchmark)
                    {
                        executor=new LocalCommerceExecutor(store,CommerceTests.FixtureCatalog(),new CommerceIntegrationTests.Items(),executor);
                        executor=new LocalDungeonSpecialRewardCountExecutor(store,new GeneralLatencySpecialRewards(),executor);
                    }
                    if(season is not null)
                    {
                        executor=new LocalMailboxPresentationExecutor(new LocalSpecialAssetsExecutor(store,executor));
                        executor=new LocalBattlePassExecutor(store,season,new CommerceIntegrationTests.Items(),executor);
                    }
                    executor=new LocalRevivalExecutor(store,executor);
                    if(potions is not null)executor=new LocalPotionExecutor(faults,potions,executor,clientDelegatedCombatEnabled:true);
                    var session=new GameSession(8,new ChannelEntryExecutor(executor));fixture!.Sessions.Add(session);return session;
                },new LocalDeathLifecycle(entry));
            fixture=new(){Store=store,Database=database,Lease=lease,Server=server,Entry=entry,Sink=sink,Drops=drops,Faults=faults};
            return fixture;
        }
        public async Task<MySqlStateStore> ColdStoreAsync()
        {
            await Database.Factory.ClearPoolAsync();
            return new MySqlStateStore(Lease);
        }
        public async Task<Socket> Open()
        {
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            var registration=Token.Register(socket.Dispose);_sockets.Add((socket,registration));
            await socket.ConnectAsync(IPAddress.Loopback,Server.GamePort,Token);await LocalEntryTests.ReadLogin(socket,Server.GamePort);return socket;
        }
        public async ValueTask DisposeAsync()
        {
            try
            {
                int channel=Server.ChannelPort,game=Server.GamePort;_deadline.Cancel();foreach(var (socket,registration) in _sockets){socket.Dispose();registration.Dispose();}
                try{await Server.DisposeAsync();}finally{Entry.Dispose();await Sink.DisposeAsync();_deadline.Dispose();}
                Check.Equal(0,Server.ActiveConnections);Check.True(Sessions.All(s=>s.Completion.IsCompleted));
                foreach(int port in new[]{channel,game}.Where(p=>p>0)){using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);socket.Bind(new IPEndPoint(IPAddress.Loopback,port));}
            }
            finally
            {
                try
                {
                    await Lease.DisposeAsync();
                    await using var db=await Database.Factory.OpenAsync(default,dedicated:true);
                    using var query=db.CreateCommand();query.CommandText="SELECT IS_USED_LOCK(@name)";
                    query.Parameters.AddWithValue("@name",MySqlSchemaMigrations.LockName(Database.Factory));
                    Check.True(await query.ExecuteScalarAsync() is null or DBNull);
                }
                finally{await Database.DisposeAsync();}
            }
        }
    }
}
