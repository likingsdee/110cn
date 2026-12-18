using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// Synthetic resources, actual native-shaped TCP requests, isolated storage.
// No fixture command creates a kill, a room clear, quest progress or a reward.
internal static partial class GameplayFullFlowTests
{
    private static readonly string Hash=new('A',64);
    private const ushort FirstQuest=3145,NextQuest=4873;
    private const uint RewardItem=10165055;
    public static IEnumerable<(string,Func<Task>)> Cases()
    {yield break;}

    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Episode saved objectives TCP login preserves pending completed counters and receipts through reconnect",EpisodeSavedLogin);
        yield return("Gameplay new character ten revival coins TCP projection reconnect and existing balance preservation",NewCharacterRevivalCoins);
        yield return("Tournament native TCP four rounds fixed material claim rollback replay and reconnect",TournamentTcp);
        yield return("Gameplay synthetic real TCP create quest room clears settlement town reward reconnect coin replay and idle return",FullFlow);
        yield return("Gameplay native solo entry dungeon return and reconnect emit zero N9 party notices",()=>FullFlow(true));
        yield return("Gameplay synthetic real TCP settlement retry and select-other without town35 consume previous run",ExitTransitions);
        yield return("Gameplay synthetic real TCP in-room level-up sends only native EXP delta before upper door and restores saved level skills",RoomLevelTransition);
        yield return("Gameplay synthetic real TCP quest accept replay is ACK-only once then silent without blocking town movement",QuestAcceptReplay);
        yield return("Gameplay duel quest projection TCP preserves active tasks across both channels bootstrap replay and town return",DuelQuestProjection);
        yield return("Gameplay duel NPC dialogue TCP scene guards rollback claim replay and owner reconnect",DuelQuestDialogue);
        yield return("Gameplay synthetic real TCP unbound skill swap clear shortcut and refused move persist through reconnect",SkillSlots);
        yield return("Gameplay synthetic real TCP skill drag and native training errors keep connection and reconnect one saved collection",SkillSlotDrag);
        yield return("Gameplay dungeon skill slots TCP move swap rollback and reconnect preserve loaded run and learned skills",DungeonSkillSlotsTcp);
        yield return("Gameplay mixed SP TP training TCP rollback reset and reconnect",TpSkillsTcp);
        yield return("Gameplay native483 reset then automatic29 preserves SP rollback order repeat and reconnect",SkillAutoResetTcp);
        yield return("Gameplay duel lobby automatic skills TCP loading guards rollback repeat and town reconnect",DuelSkillAutoTcp);
        yield return("Gameplay attack conversion native439 reselect reconnect ready376 and repeat",AttackTypePersistenceTcp);
        yield return("BUFF registration real TCP bag move identical item reselect character isolation rollback and cold restore",BuffRegistrationTcp);
        yield return("Gameplay skill command lock native439 TCP normal duel isolation rollback unlock and reconnect376",SkillCommandLocksTcp);
        yield return("Gameplay skill command C331 save ack relogin N19 restore delete and empty projection",SkillCommandsTcp);
        yield return("Level100 real TCP high EXP kill rollback retry replay and owner reconnect preserve native64 state",HighExperienceTcp);
        yield return("Class change native1880 real TCP publishes committed branch skills before ACK and restores once",ClassChangeTcp);
        yield return("Class replacement native777 real TCP free paid replay failure projections and reconnect retain count gold SP",ClassReplacementTcp);
        yield return("Class ticket native494 real TCP awakening skills inventory projection and reconnect",ClassTicketTcp);
        yield return("Awakening native34 real TCP publishes grow before kind2 skill presets and persists third-stage refund once",AwakeningTcp);
        yield return ("First quest 3145 MySQL TCP before C143 commits once after TownReady and admits the task maze", FirstQuestBeforeTownReady);
        yield return ("First quest 3145 MySQL TCP disconnect before TownReady requires a fresh accept after reconnect", FirstQuestDisconnectBeforeTownReady);
        yield return ("First quest 3145 MySQL TCP claim rollback, replay and reconnect preserve run and reward UID", DungeonQuestClaim);
    }
    private static async Task ClassChangeTcp()
    {
        await using var f=await Fixture.CreateMySql(skillCatalog:new LocalGameplayRulesTests.ClassChangeSkills());
        using var socket=await f.Open();await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"CLASSWIRE",2);
        await SelectTown(f,socket,id,3);
        byte[] request=Convert.FromHexString("00112233445566778899AABBCC01");
        // Save a native-sized option block before the class change. Its reread
        // allocates a different immutable array even though every byte is equal.
        var options=new byte[376];options[0]=0x74;options[1]=1;options[108]=1;options[^2]=0x34;
        await LocalEntryTests.Send(socket,197,options,8);await Barrier(socket,9);
        await LocalEntryTests.Send(socket,1880,request,10);await Projection(10);
        Check.Equal((byte)1,f.Character.Gameplay.Progression.GrowType);
        Check.True(f.Character.Gameplay.Skills.Any(s=>s.Id==10&&s.Level==1));
        long revision=f.Character.Revision;string facts=await f.ReadCharacterFactsAsync();
        await LocalEntryTests.Send(socket,1880,request,11);await Projection(11);
        Check.Equal(revision,f.Character.Revision);Check.Equal(facts,await f.ReadCharacterFactsAsync());
        request[^1]=2;await LocalEntryTests.Send(socket,1880,request,12);
        Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(socket,1,1880,12)).Body);await Barrier(socket,13);
        Check.Equal(facts,await f.ReadCharacterFactsAsync());
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();
        var restoredOptions=await LocalEntryTests.ReadExpected(reconnect,0,173,0);
        Check.Bytes(options,restoredOptions.Body[..376]);
        await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,20);
        Check.Equal((byte)1,f.Character.Gameplay.Progression.GrowType);
        Check.True(f.Character.Gameplay.Skills.Any(s=>s.Id==10&&s.Level==1));
        async Task Projection(ushort sequence)
        {
            var actor=await LocalEntryTests.ReadExpected(socket,0,2,sequence);Check.Equal((byte)0,actor.Body[0]);
            LocalEntryTests.WalkActor(actor.Body,0);
            await LocalEntryTests.ReadExpected(socket,0,19,sequence);
            foreach(ushort opcode in new ushort[]{561,21,356})await LocalEntryTests.ReadExpected(socket,0,opcode,opcode==356?(ushort)0:sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1880,sequence)).Body);
        }
    }
    private static async Task HighExperienceTcp()
    {
        await using var f=await Fixture.CreateMySql(progressionCatalog:new HighProgression());using var created=await f.Open();
        await LocalEntryTests.List(created);ushort id=await LocalEntryTests.Create(created,"HIGHEXP",2);
        await SelectTown(f,created,id,3);created.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        // Only seed this fixture's own database through the production store.
        // All subsequent kills, rollbacks, projections and replacement owners
        // use native-shaped inputs over the same actual TCP server.
        LocalAccountSnapshot seed;
        using(var login=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();seed=login.Proposed;}
        using(var select=await f.EntryStore.PrepareSaveAsync(seed,seed with {Phase=LocalEntryPhase.TownReady,Selected=seed.Characters.Single()},false,default))
        {select.Commit();seed=select.Proposed;}
        var assets=await f.AssetsStore.ReadAssetsAsync(seed,default);
        var character=seed.Selected! with {Level=99,Gameplay=seed.Selected!.Gameplay with
            {Progression=seed.Selected.Gameplay.Progression with {Experience=5317313721UL,Sp=10,Tp=3}}};
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(seed,assets,character,assets,default))
        {write.Commit();seed=write.ProposedAccount;}
        await f.EntryStore.ReleaseOwnerAsync(seed.OwnerGuid,default);
        using var socket=await f.Open();await LocalEntryTests.List(socket);var initial=await SelectTown(f,socket,id,6);
        var player=initial.Last(p=>p.Opcode==2&&p.Body[0]==1).Body;
        Check.Equal(5317313721UL,BinaryPrimitives.ReadUInt64LittleEndian(player.AsSpan(23)));
        await Entrance(f,socket,9);await Enter(f,socket,id,11);
        ushort actor=LocalDungeonNavigation.ActorBase(f.Run);byte[] death=Death(actor,id);
        string before=await f.ReadCharacterFactsAsync();var run=f.Run;
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_high_exp BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF NEW.gameplay_json<>OLD.gameplay_json THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic high EXP failure'; END IF; END");
        await RejectDeath(f,socket,death,14);await Barrier(socket,15);
        Check.Equal(before,await f.ReadCharacterFactsAsync());Check.Equal(run,f.Run);Check.Equal(5317313721UL,f.Character.Gameplay.Progression.Experience);
        await f.ExecuteMySqlAsync("DROP TRIGGER fail_high_exp");
        await LocalEntryTests.Send(socket,39,death,16);await DeathNotice(socket,16,actor);
        var notice=await LocalEntryTests.ReadExpected(socket,0,37,16);
        // Independently frozen B/Q/I/H/H/H/H header; 70 native conditional
        // tail bytes remain zero. No production packet builder makes this vector.
        var expected=new byte[91];Convert.FromHexString("64C3C4EF3C01000000000000001801180104000400").CopyTo(expected,0);
        Check.Bytes(expected,notice.Body);await Barrier(socket,17);
        Check.Equal((byte)100,f.Character.Level);Check.Equal(5317313731UL,f.Character.Gameplay.Progression.Experience);
        Check.Equal((ushort)280,f.Character.Gameplay.Progression.Sp);Check.Equal((ushort)4,f.Character.Gameplay.Progression.Tp);
        string committed=await f.ReadCharacterFactsAsync(),durable=await Durable();long revision=f.Character.Revision;
        await LocalEntryTests.Send(socket,39,death,18);await DeathNotice(socket,18,actor);await Barrier(socket,19);
        Check.Equal(committed,await f.ReadCharacterFactsAsync());Check.Equal(revision,f.Character.Revision);
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var recovered=await f.Open();await LocalEntryTests.List(recovered);var projection=await SelectTown(f,recovered,id,20);
        var mode1=projection.Last(p=>p.Opcode==2&&p.Body[0]==1).Body;
        Check.Equal(5317313731UL,BinaryPrimitives.ReadUInt64LittleEndian(mode1.AsSpan(23)));
        Check.Equal((byte)100,f.Character.Level);Check.Equal((ushort)280,f.Character.Gameplay.Progression.Sp);Check.Equal((ushort)4,f.Character.Gameplay.Progression.Tp);
        Check.Equal(durable,await Durable());Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);
        Task<string> Durable()=>f.ReadFactsAsync("SELECT level,json_extract(CONVERT(gameplay_json USING utf8mb4),'$.Progression.Experience'),json_extract(CONVERT(gameplay_json USING utf8mb4),'$.Progression.Sp'),json_extract(CONVERT(gameplay_json USING utf8mb4),'$.Progression.Tp'),(SELECT r.receipts_json FROM local_character_receipts r WHERE r.character_id=local_entry_characters.id) FROM local_entry_characters");
    }
    private sealed class HighProgression : ILocalProgressionCatalog
    {
        private readonly LocalGameplayRulesTests.ProgressionCatalog _low=new();
        public long ThresholdForNext(byte level)=>level==99?5317313722:_low.ThresholdForNext(level);
        public ushort SkillPointsAtLevel(byte level)=>level==100?(ushort)270:_low.SkillPointsAtLevel(level);
        public ushort TraitPointsAtLevel(byte level)=>level==100?(ushort)1:(ushort)0;
        public LocalCharacterStats Growth(byte job,byte level,byte grow,LocalCharacterStats saved)=>_low.Growth(job,level,grow,saved);
    }
    private static async Task SkillSlots()
    {
        await using var f=await Fixture.CreateMySql(unboundSkills:true);using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"SLOTTCP",2);
        await SelectTown(f,socket,id,3);var before=f.Character.Gameplay;
        async Task Move(byte tree,byte source,byte destination,ushort sequence,bool accepted)
        {
            byte[] business=new PacketWriter(8).U8(tree).U8(source).U8(destination).I32(-1).U8(0).Bytes();
            await LocalEntryTests.Send(socket,28,[..business,..VerificationTail.Compute(business)],sequence);
            Check.Bytes(accepted?new byte[]{1,tree,source,destination}:new byte[]{0,7,0},
                (await LocalEntryTests.ReadExpected(socket,1,28,sequence)).Body);
            // ACK28 itself updates the native slot pointers. A full NOTI19
            // after it would rebuild skill objects and undo the drag operation.
            if(accepted)await Barrier(socket,checked((ushort)(sequence+100)));
        }
        await Move(0,122,7,6,true);
        Check.Equal((ushort)7,f.Character.Gameplay.Skills.Single(s=>s.Id==12).Slot);
        Check.Equal((ushort)122,f.Character.Gameplay.Skills.Single(s=>s.Id==10).Slot);
        await Move(255,7,8,7,true);await Move(0,8,124,8,true);
        Check.True(!f.Character.Gameplay.Skills.Any(s=>s.Slot==8));
        Check.Equal((ushort)124,f.Character.Gameplay.Skills.Single(s=>s.Id==12).Slot);
        await Move(0,124,4,16,true);
        // Dragging a shortcut to the unbound tree uses slot21 and persists it.
        await LocalEntryTests.Send(socket,28,Convert.FromHexString("000415FFFFFFFF00FA3FBEC6"),17);
        Check.Bytes([1,0,4,21],(await LocalEntryTests.ReadExpected(socket,1,28,17)).Body);await Barrier(socket,117);
        Check.True(!f.Character.Gameplay.Skills.Any(s=>s.Slot==4));
        Check.Equal((ushort)21,f.Character.Gameplay.Skills.Single(s=>s.Id==12).Slot);
        Check.Equal(before.Skills.Single(s=>s.Id==12).Level,f.Character.Gameplay.Skills.Single(s=>s.Id==12).Level);
        Check.True(LocalItemRules.SameProfile(before with {Skills=f.Character.Gameplay.Skills},f.Character.Gameplay));
        string committed=await f.ReadCharacterFactsAsync();long revision=f.Character.Revision;
        await Move(0,101,7,9,false);await Barrier(socket,10);
        Check.Equal(committed,await f.ReadCharacterFactsAsync());Check.Equal(revision,f.Character.Revision);
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnected=await f.Open();await LocalEntryTests.List(reconnected);await SelectTown(f,reconnected,id,12);
        Check.Equal((ushort)21,f.Character.Gameplay.Skills.Single(s=>s.Id==12).Slot);
        Check.True(!f.Character.Gameplay.Skills.Any(s=>s.Slot==4));
        Check.Equal((ushort)122,f.Character.Gameplay.Skills.Single(s=>s.Id==10).Slot);
        Check.True(LocalItemRules.SameProfile(before with {Skills=f.Character.Gameplay.Skills},f.Character.Gameplay));
        await Barrier(reconnected,15);
    }
    private static async Task SkillSlotDrag()
    {
        await using var f=await Fixture.CreateMySql(skillCatalog:new LocalGameplayRulesTests.SlotSkillsCatalog());using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"SLOTTCP",2);
        var initial=await SelectTown(f,socket,id,3);Projection(initial.Single(p=>p.Opcode==19).Body,8,2);
        // Synthetic fixture identities. This complete request freezes the native
        // 12-byte shape and observed 8 -> 14 endpoints, independently of ReadSlot.
        await Move(Convert.FromHexString("00080EFFFFFFFF00D4188AE0"),[1,0,8,14],6,14,2);
        await Reject(Convert.FromHexString("00080EFFFFFFFF00D4188AE0"),8); // Source is now empty.
        await Move(Convert.FromHexString("010E05FFFFFFFF00D4188AE0"),[1,1,14,5],10,5,2);
        await Reject(Convert.FromHexString("006603FFFFFFFF00D4188AE0"),12); // Passive source.
        await Reject(Convert.FromHexString("00050EFFFFFFFF02D4188AE0"),14); // Unsupported duel mode.
        await Move(Convert.FromHexString("FF0502FFFFFFFF00D4188AE0"),[1,255,5,2],16,2,5);
        // 282 exists in this synthetic catalog, but the level1 character cannot
        // buy its level15 rank. An absent ID has the separate native error21.
        await Reject(Convert.FromHexString("01011A01000100"),18,29,217);
        await Reject(Convert.FromHexString("0001FFFF000100"),20,29,21);
        // Both final shortcut positions accept active skills; swapping them
        // preserves the entire learned set; reconnect projects the saved NOTI19 trees.
        await Move(Convert.FromHexString("00020CFFFFFFFF00D4188AE0"),[1,0,2,12],22,12,5);
        await Move(Convert.FromHexString("01050DFFFFFFFF00D4188AE0"),[1,1,5,13],24,12,13);
        await Move(Convert.FromHexString("FF0C0DFFFFFFFF00D4188AE0"),[1,255,12,13],26,13,12);
        await Reject(Convert.FromHexString("00660CFFFFFFFF00D4188AE0"),28); // Passive cannot replace an active shortcut.
        string committed=await f.ReadCharacterFactsAsync();
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnected=await f.Open();await LocalEntryTests.List(reconnected);
        var restored=await SelectTown(f,reconnected,id,30);Projection(restored.Single(p=>p.Opcode==19).Body,13,12);
        Check.Equal(committed,await f.ReadCharacterFactsAsync());
        Check.True(f.Character.Gameplay.Skills.SequenceEqual(new LocalLearnedSkill[]{new(10,2,13),new(11,1,12),new(12,1,102)}));
        Check.Equal((ushort)13,f.Character.Gameplay.Progression.Sp);Check.Equal((ushort)0,f.Character.Gameplay.Progression.Tp);
        async Task Move(byte[] request,byte[] ack,ushort seq,byte active,byte other)
        {
            await LocalEntryTests.Send(socket,28,request,seq);Check.Bytes(ack,(await LocalEntryTests.ReadExpected(socket,1,28,seq)).Body);
            await Barrier(socket,checked((ushort)(seq+1)));
            Check.Equal((ushort)active,f.Character.Gameplay.Skills.Single(s=>s.Id==10).Slot);
            Check.Equal((ushort)other,f.Character.Gameplay.Skills.Single(s=>s.Id==11).Slot);
        }
        async Task Reject(byte[] request,ushort seq,ushort opcode=28,ushort error=7)
        {
            string before=await f.ReadCharacterFactsAsync();var profile=f.Character.Gameplay;long revision=f.Character.Revision;
            await LocalEntryTests.Send(socket,opcode,request,seq);
            Check.Bytes([0,(byte)error,(byte)(error>>8)],(await LocalEntryTests.ReadExpected(socket,1,opcode,seq)).Body);
            // This ordered ACK verifies both continued use of the same TCP
            // connection and the absence of a success skill projection.
            await Barrier(socket,checked((ushort)(seq+1)));
            Check.Equal(before,await f.ReadCharacterFactsAsync());Check.Equal(revision,f.Character.Revision);Check.Equal(profile,f.Character.Gameplay);
        }
        static void Projection(byte[] body,byte active,byte other)
        {
            // Independent NOTI19 protobuf vector: three sorted IDs, original
            // levels/SP/TP, and identical ordinary rows in both display trees.
            string tree=$"080D10001A0608{active:X2}100A18021A0608{other:X2}100B18011A060866100C1801";
            Check.Bytes(Convert.FromHexString("3E0000000813121C"+tree+"121C"+tree),body);
        }
    }
    private static async Task FirstQuestBeforeTownReady()
    {
        await using var f=await Fixture.CreateMySql();using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"FIRSTQUEST",2);
        await LocalEntryTests.Send(socket,4,[0,0],3);
        await LocalEntryTests.ReadExpected(socket,1,4,3);await LocalEntryTests.ReadExpected(socket,0,1378,3);
        string before=await f.ReadCharacterFactsAsync();long revision=f.Character.Revision;
        ulong experience=f.Character.Gameplay.Progression.Experience;
        await LocalEntryTests.Send(socket,31,Id(NextQuest),20);
        Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(socket,1,31,20)).Body);

        await LocalEntryTests.Send(socket,31,Convert.FromHexString("1F00490C"),4);
        await LocalEntryTests.Send(socket,143,Convert.FromHexString("002400000001"),5);
        var firstReply=await LocalEntryTests.Read(socket);
        bool rejectedBeforeBootstrap=firstReply is {Class:1,Opcode:31,Sequence:4};
        if(rejectedBeforeBootstrap)
        {
            Check.Bytes([0,7,0],firstReply.Body);
            firstReply=await LocalEntryTests.Read(socket);
        }
        Check.Equal(((byte)1,(ushort)143,(ushort)5),(firstReply.Class,firstReply.Opcode,firstReply.Sequence));
        var loading=await Until(socket,5,19);
        await LocalEntryTests.ReadExpected(socket,0,1141,5);
        Check.Bytes([0,0,0,0],loading.Single(p=>p.Opcode==561).Body);
        Check.True(Available(loading.Single(p=>p.Opcode==21).Body).Contains(FirstQuest));
        Check.Equal(LocalEntryPhase.TownLoading,f.Account.Phase);
        Check.Equal(before,await f.ReadCharacterFactsAsync());

        await LocalEntryTests.Send(socket,120,[],6);
        await LocalEntryTests.ReadExpected(socket,1,120,6);
        await LocalEntryTests.ReadExpected(socket,0,2,6);
        Check.Equal(LocalEntryPhase.TownReady,f.Account.Phase);
        // The next request is a dispatch barrier. A missing deferred ACK
        // fails without requiring a client retry or waiting on a read timeout.
        await LocalEntryTests.Send(socket,120,[],7);
        var accepted=await LocalEntryTests.Read(socket);
        Check.True(accepted is {Class:1,Opcode:31,Sequence:4},
            $"Missing original C31 ACK after TownReady (early rejection: {rejectedBeforeBootstrap}, next opcode: {accepted.Opcode})");
        Check.Bytes(Convert.FromHexString("01490C0100000000"),accepted.Body);
        await QuestProjection(socket,4,FirstQuest,1,false);
        Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,7)).Body);
        Check.True(!rejectedBeforeBootstrap);
        Check.Equal(1U,f.Character.Gameplay.Quests.Active[FirstQuest].Remaining[0]);
        Check.Equal(revision+1,f.Character.Revision);
        Check.Equal(experience,f.Character.Gameplay.Progression.Experience);
        Check.True(f.Character.Gameplay.Quests.Cleared.IsEmpty);
        Check.True(f.Assets.Receipts.IsEmpty);
        string committed=await f.ReadCharacterFactsAsync();

        await LocalEntryTests.Send(socket,31,Id(FirstQuest),8);
        Check.Bytes(accepted.Body,(await LocalEntryTests.ReadExpected(socket,1,31,8)).Body);
        await Barrier(socket,9);
        Check.Equal(committed,await f.ReadCharacterFactsAsync());
        await Entrance(f,socket,10);await Enter(f,socket,id,12);
        Check.Equal((byte)1,f.Run.Definition!.MazeIndex);
        Check.True(f.Run.Definition.QuestConnections.Contains(FirstQuest));
    }
    private static async Task FirstQuestDisconnectBeforeTownReady()
    {
        await using var f=await Fixture.CreateMySql();using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"QUESTRELOG",2);
        await LocalEntryTests.Send(socket,4,[0,0],3);
        await LocalEntryTests.ReadExpected(socket,1,4,3);await LocalEntryTests.ReadExpected(socket,0,1378,3);
        var owner=f.Owner;var original=f.Account;string before=await f.ReadCharacterFactsAsync();

        await LocalEntryTests.Send(socket,31,Convert.FromHexString("1F00490C"),4);
        // The read-only C63 replies after C31 dispatch without entering town.
        await LocalEntryTests.Send(socket,63,[],5);
        await LocalEntryTests.ReadExpected(socket,1,63,5);await LocalEntryTests.ReadExpected(socket,0,53,5);
        Check.Equal(LocalEntryPhase.Selected,f.Account.Phase);
        Check.Equal(before,await f.ReadCharacterFactsAsync());
        socket.Dispose();
        await owner.Completion.WaitAsync(f.Token);
        await Check.Eventually(()=>f.Server.ActiveConnections==0);

        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);
        var loading=await SelectTown(f,reconnect,id,10);
        Check.True(f.Account.OwnerGuid!=original.OwnerGuid&&f.Account.Epoch>original.Epoch);
        Check.Bytes([0,0,0,0],loading.Single(p=>p.Opcode==561).Body);
        Check.True(Available(loading.Single(p=>p.Opcode==21).Body).Contains(FirstQuest));
        // Any stale ACK or task projection must precede this dispatch barrier.
        await Barrier(reconnect,13);
        Check.Equal(before,await f.ReadCharacterFactsAsync());
        Check.True((await f.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token))
            .Selected!.Gameplay.Quests.Active.IsEmpty);

        await LocalEntryTests.Send(reconnect,31,Id(FirstQuest),14);
        byte[] accepted=Convert.FromHexString("01490C0100000000");
        Check.Bytes(accepted,(await LocalEntryTests.ReadExpected(reconnect,1,31,14)).Body);
        await QuestProjection(reconnect,14,FirstQuest,1,false);
        var saved=(await f.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token)).Selected!;
        Check.Equal(original.Selected!.Revision+1,saved.Revision);
        Check.Equal(1U,saved.Gameplay.Quests.Active[FirstQuest].Remaining[0]);
        Check.Equal(original.Selected.Gameplay.Progression.Experience,saved.Gameplay.Progression.Experience);
        Check.True(saved.Gameplay.Quests.Cleared.IsEmpty);
        Check.True((await f.AssetsStore.ReadAssetsAsync(f.Account,f.Token)).Receipts.IsEmpty);
        string committed=await f.ReadCharacterFactsAsync();

        await LocalEntryTests.Send(reconnect,31,Id(FirstQuest),15);
        Check.Bytes(accepted,(await LocalEntryTests.ReadExpected(reconnect,1,31,15)).Body);
        await Barrier(reconnect,16);
        Check.Equal(committed,await f.ReadCharacterFactsAsync());
    }
    private static async Task QuestAcceptReplay()
    {
        await using var f=await Fixture.CreateMySql();using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"REPLAYTCP",2);
        await SelectTown(f,socket,id,3);
        await Accept(socket,6);
        string accepted=await f.ReadCharacterFactsAsync();long revision=f.Character.Revision;
        await Replay(socket,7);
        for(ushort seq=9;seq<17;seq++)await LocalEntryTests.Send(socket,31,Convert.FromHexString("1F00490C"),seq);
        // The next frame must be the barrier ACK, so any extra accept ACK or
        // complete task projection fails deterministically without a timeout poll.
        await Barrier(socket,17);Check.Equal(accepted,await f.ReadCharacterFactsAsync());
        Check.Equal(revision,f.Character.Revision);
        Check.True(f.Owner.Snapshot.Get<LocalQuestAcceptReplay>()!.SuppressedIds.Contains(FirstQuest));
        await LocalEntryTests.Send(socket,35,LocalEntryTests.Position(450,242),18);await Barrier(socket,19);
        Check.Equal((ushort)450,f.Character.X);Check.Equal((ushort)242,f.Character.Y);
        Check.Equal(revision+1,f.Character.Revision);
        string moved=await f.ReadCharacterFactsAsync();
        await LocalEntryTests.Send(socket,31,Convert.FromHexString("1F00490C"),20);await Barrier(socket,21);
        Check.Equal(moved,await f.ReadCharacterFactsAsync());

        await LocalEntryTests.Send(socket,32,Id(FirstQuest),22);
        Check.Bytes(Convert.FromHexString("01490C"),(await LocalEntryTests.ReadExpected(socket,1,32,22)).Body);
        await QuestProjection(socket,22,0,0,false);
        Check.True(!f.Owner.Snapshot.Get<LocalQuestAcceptReplay>()!.SuppressedIds.Contains(FirstQuest));
        await Accept(socket,23);await Replay(socket,24);
        await LocalEntryTests.Send(socket,31,Convert.FromHexString("1F00490C"),26);await Barrier(socket,27);

        await LocalEntryTests.Send(socket,7,[],28);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,7,28)).Body);
        LocalEntryTests.AssertRoster(await LocalEntryTests.ReadExpected(socket,0,2,28),1,"REPLAYTCP");
        Check.Equal(LocalQuestAcceptReplay.Empty,f.Owner.Snapshot.Get<LocalQuestAcceptReplay>()!);
        await SelectTown(f,socket,id,29);await Replay(socket,32);
        await LocalEntryTests.Send(socket,31,Convert.FromHexString("1F00490C"),34);await Barrier(socket,35);

        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnected=await f.Open();await LocalEntryTests.List(reconnected);
        await SelectTown(f,reconnected,id,36);await Replay(reconnected,39);
        await LocalEntryTests.Send(reconnected,31,Convert.FromHexString("1F00490C"),41);await Barrier(reconnected,42);
        Check.True(f.Owner.Snapshot.Get<LocalQuestAcceptReplay>()!.Current(f.Account));
        Check.True(f.Character.Gameplay.Quests.Active.ContainsKey(FirstQuest));

        async Task Accept(Socket client,ushort seq)
        {
            await LocalEntryTests.Send(client,31,Convert.FromHexString("1F00490C"),seq);
            Check.Bytes(Convert.FromHexString("01490C0100000000"),(await LocalEntryTests.ReadExpected(client,1,31,seq)).Body);
            await QuestProjection(client,seq,FirstQuest,1,false);
        }
        static async Task Replay(Socket client,ushort seq)
        {
            await LocalEntryTests.Send(client,31,Convert.FromHexString("1F00490C"),seq);
            Check.Bytes(Convert.FromHexString("01490C0100000000"),(await LocalEntryTests.ReadExpected(client,1,31,seq)).Body);
            await Barrier(client,checked((ushort)(seq+1)));
        }
    }
    private static async Task DungeonQuestClaim()
    {
        await using var f=await Fixture.CreateMySql();using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"QUESTTCP",2);
        await SelectTown(f,socket,id,3);
        await LocalEntryTests.Send(socket,31,Id(FirstQuest),5);
        Check.Bytes(Convert.FromHexString("01490C0100000000"),(await LocalEntryTests.ReadExpected(socket,1,31,5)).Body);
        await QuestProjection(socket,5,FirstQuest,1,false);
        await Entrance(f,socket,6);await Enter(f,socket,id,8);
        // A native-shaped completion request cannot turn an unfinished objective into a reward.
        string pending=await f.ReadCharacterFactsAsync();
        await LocalEntryTests.Send(socket,34,Complete(),11);
        Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(socket,1,34,11)).Body);await Barrier(socket,12);
        Check.Equal(pending,await f.ReadCharacterFactsAsync());
        await Kill(f,socket,Death(LocalDungeonNavigation.ActorBase(f.Run),id),13,10,false);
        await Move(f,socket,1,1,14,true,58549,0);await Loaded(socket,15,true);
        await Move(f,socket,2,1,16,true,76126,1);await Loaded(socket,17);
        await Kill(f,socket,Death(LocalDungeonNavigation.ActorBase(f.Run),id),18,30,true);
        Check.Equal(0U,f.Character.Gameplay.Quests.Active[FirstQuest].Remaining.Single());
        string progressed=await f.ReadCharacterFactsAsync();var run=f.Run;
        // Independent synthetic vector from the native C33 field contract; no client increments.
        await LocalEntryTests.Send(socket,33,Convert.FromHexString("2100490C0000"),19);
        Check.Bytes(Convert.FromHexString("01490C00000000"),(await LocalEntryTests.ReadExpected(socket,1,33,19)).Body);
        await Barrier(socket,20);
        Check.Equal(progressed,await f.ReadCharacterFactsAsync());Check.Equal(run,f.Run);
        await LocalEntryTests.Send(socket,33,Convert.FromHexString("2100490C0100"),21);
        Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(socket,1,33,21)).Body);await Barrier(socket,22);
        Check.Equal(progressed,await f.ReadCharacterFactsAsync());
        byte[] entryResult=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(entryResult,id);BinaryPrimitives.WriteUInt16LittleEndian(entryResult.AsSpan(2),LocalDungeonNavigation.ActorBase(f.Run));
        await LocalEntryTests.Send(socket,117,entryResult,23);
        Check.Bytes([1,1,(byte)LocalDungeonNavigation.ActorBase(f.Run),(byte)(LocalDungeonNavigation.ActorBase(f.Run)>>8)],
            (await LocalEntryTests.ReadExpected(socket,0,115,23)).Body);
        Check.Bytes([0],(await LocalEntryTests.ReadExpected(socket,0,31,23)).Body);
        await Settlement(socket,Result(),23,30);
        Check.True(f.Owner.Snapshot.Get<LocalDungeonSettlementState>()!.Current(f.Account,f.Run));
        string settled=await f.ReadCharacterFactsAsync();
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER synthetic_quest_claim_failure BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic quest claim failure'
            """);
        await LocalEntryTests.Send(socket,34,Complete(),24);
        Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(socket,1,34,24)).Body);await Barrier(socket,25);
        Check.Equal(settled,await f.ReadCharacterFactsAsync());Check.True(!f.Assets.Receipts.ContainsKey("quest:3145"));
        Check.True(LocalItemRules.All(f.Assets).IsEmpty);Check.Equal(run,f.Run);
        await f.ExecuteMySqlAsync("DROP TRIGGER synthetic_quest_claim_failure");
        await CompleteQuest(f,socket,26,coin:10,inDungeon:true);await Barrier(socket,27);
        Check.Equal(LocalDungeonPhase.Ready,f.Run.Phase);Check.Equal(run,f.Run);
        Check.True(f.Owner.Snapshot.Get<LocalDungeonSettlementState>()!.Current(f.Account,f.Run));
        var reward=LocalItemRules.All(f.Assets).Single();Check.Equal(RewardItem,reward.Template.TemplateId);
        Check.True(reward.InstanceId!=Guid.Empty);Check.Equal((ushort)9,reward.Slot);
        string committed=await f.ReadCharacterFactsAsync(),items=await f.ReadItemFactsAsync();
        await CompleteQuest(f,socket,28,coin:10,inDungeon:true);await Barrier(socket,29);
        Check.Equal(committed,await f.ReadCharacterFactsAsync());Check.Equal(items,await f.ReadItemFactsAsync());
        Check.Equal(reward.InstanceId,LocalItemRules.All(f.Assets).Single().InstanceId);
        Check.Equal(1,f.Assets.Receipts.Values.Count(receipt=>receipt.Key=="quest:3145"));
        await LocalEntryTests.Send(socket,31,Id(NextQuest),30);
        Check.Bytes([0,7,0],(await LocalEntryTests.ReadExpected(socket,1,31,30)).Body);await Barrier(socket,31);
        Check.Equal(committed,await f.ReadCharacterFactsAsync());
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var recovered=await f.Open();await LocalEntryTests.List(recovered);await SelectTown(f,recovered,id,33);
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);Check.True(f.Character.Gameplay.Quests.Cleared.ContainsKey(FirstQuest));
        Check.True(!f.Character.Gameplay.Quests.Active.ContainsKey(FirstQuest));Check.Equal(280U,f.Character.Gameplay.Progression.Experience);
        Check.Equal(items,await f.ReadItemFactsAsync());Check.Equal(reward.InstanceId,LocalItemRules.All(f.Assets).Single().InstanceId);
        long revision=f.Character.Revision;await CompleteQuest(f,recovered,36,coin:10);
        Check.Equal(revision,f.Character.Revision);Check.Equal(items,await f.ReadItemFactsAsync());
    }
    private static async Task RoomLevelTransition()
    {
        // Independent synthetic boundary: level1 ends at100 EXP, this ordinary
        // spawn awards10, and level2 adds4 to the initial13 SP. TP stays3.
        await using var f=await Fixture.CreateMySql(initialExperience:95,initialTp:3,upperExit:true);using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"LEVELTCP",2);
        var initial=await SelectTown(f,socket,id,3);
        Check.Equal((byte)1,LocalEntryTests.WalkActor(initial.First(p=>p.Opcode==2&&p.Body[0]==0).Body,0).Level);
        AssertSkills(initial.Single(p=>p.Opcode==19).Body,13,3);
        await Entrance(f,socket,6);await Enter(f,socket,id,8);
        Check.Equal(95U,f.Character.Gameplay.Progression.Experience);
        Check.Equal((byte)2,f.Run.Room!.X);Check.Equal((byte)1,f.Run.Room.Y);
        ushort actor=LocalDungeonNavigation.ActorBase(f.Run);
        await LocalEntryTests.Send(socket,39,Death(actor,id),11);await DeathNotice(socket,11,actor);
        var level=await LocalEntryTests.ReadExpected(socket,0,37,11);
        var expected=new byte[91];Convert.FromHexString("026900000000000000000000001100110003000300").CopyTo(expected,0);
        Check.Bytes(expected,level.Body);Check.Equal((byte)2,f.Character.Level);
        Check.Equal(105U,f.Character.Gameplay.Progression.Experience);Check.Equal((ushort)17,f.Character.Gameplay.Progression.Sp);
        Check.Equal((ushort)3,f.Character.Gameplay.Progression.Tp);Check.True(f.Run.ClearedRooms.Contains((2,1)));
        // The next ordered reply must be the barrier ACK. A queued Mode0,
        // Mode1 or skill table here fails without a timing-dependent poll.
        await Barrier(socket,12);
        await Move(f,socket,2,0,13,true,60004,1);await Loaded(socket,14);await Barrier(socket,15);
        Check.Equal((byte)2,f.Run.Room!.X);Check.Equal((byte)0,f.Run.Room.Y);
        await LocalEntryTests.Send(socket,42,[],16);await LocalEntryTests.ReadExpected(socket,0,23,16);await LocalEntryTests.ReadExpected(socket,0,24,16);
        var restored=await Restore(f,socket,id,17,0,0,false,10,null,sp:17,tp:3);
        Check.Equal((byte)2,restored.Actor.Level);Check.Equal(105U,restored.Player.Experience);
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);var recovered=await SelectTown(f,reconnect,id,19);
        Check.Equal((byte)2,LocalEntryTests.WalkActor(recovered.First(p=>p.Opcode==2&&p.Body[0]==0).Body,0).Level);
        Check.Equal(105U,LocalEntryTests.WalkActor(recovered.Last(p=>p.Opcode==2&&p.Body[0]==1).Body,1).Experience);
        AssertSkills(recovered.Single(p=>p.Opcode==19).Body,17,3);
        Check.Equal((byte)2,f.Character.Level);Check.Equal((ushort)17,f.Character.Gameplay.Progression.Sp);
        Check.Equal((ushort)3,f.Character.Gameplay.Progression.Tp);Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);
    }
    private static Task FullFlow()=>FullFlow(false);
    private static async Task FullFlow(bool nativePartyNotices)
    {
        string tracePath;
        await using(var fixture=await Fixture.CreateMySql(nativePartyNotices:nativePartyNotices))
        {
            tracePath=fixture.TracePath;
            await FullFlow(fixture);
        }
        if(nativePartyNotices)
        {
            // The stopped fixture has drained all traces, including reconnect and timer recovery.
            int notices=0;
            foreach(string line in File.ReadLines(tracePath))
            {
                using var row=JsonDocument.Parse(line);
                var fields=row.RootElement;
                if(fields.GetProperty("Outcome").GetString()=="Sent" && fields.GetProperty("Transport").GetString()=="Game"
                    && fields.GetProperty("Class").GetInt32()==0 && fields.GetProperty("Opcode").GetInt32()==9)notices++;
            }
            Check.Equal(0,notices);
        }
    }
    private static async Task FullFlow(Fixture f)
    {
        using var created=await f.Open();
        await LocalEntryTests.List(created);ushort id=await LocalEntryTests.Create(created,"FLOWTCP",2);
        await SelectTown(f,created,id,3);
        Check.Equal((ushort)38,f.Character.Town);Check.Equal((ushort)1,f.Character.Area);
        Check.Equal(0,f.Character.Gameplay.Quests.Cleared.Count);
        // Explicit synthetic initial wallet only. The real reconnected owner reads
        // it before all combat, task, settlement and revival inputs below.
        var oldAccount=f.Account;var priorAssets=f.Assets;
        using(var wallet=await f.AssetsStore.PrepareGameplayChangeAsync(oldAccount,priorAssets,oldAccount.Selected!,priorAssets with {Coin=2},f.Token))wallet.Commit();
        created.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var socket=await f.Open();await LocalEntryTests.List(socket,5);await SelectTown(f,socket,id,6);
        Check.Equal(2L,f.Assets.Coin);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await f.AssetsStore.ReadAssetsAsync(oldAccount,f.Token));
        await Barrier(socket,9);
        await LocalEntryTests.Send(socket,31,Id(NextQuest),10);
        Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,1,31,10)).Body[0]);
        await LocalEntryTests.Send(socket,31,Id(FirstQuest),11);
        Check.Bytes(Convert.FromHexString("01490C0100000000"),(await LocalEntryTests.ReadExpected(socket,1,31,11)).Body);
        await QuestProjection(socket,11,FirstQuest,1,false);
        await Entrance(f,socket,12);await Enter(f,socket,id,14);
        await Barrier(socket,17);
        var first=f.Run;Check.Equal(2,first.Room!.Monsters.Length);
        Check.Equal((byte)1,first.Definition!.MazeIndex);Check.True(first.Definition.QuestConnections.Contains(FirstQuest));
        ushort regular=LocalDungeonNavigation.ActorBase(first),friendly=checked((ushort)(regular+1));
        long beforeRejected=f.Character.Revision;
        await RejectDeath(f,socket,Death(60000,id),18);
        await RejectDeath(f,socket,Death(regular,checked((ushort)(id+1))),19);
        Check.Equal(beforeRejected,f.Character.Revision);
        byte[] regularDeath=Death(regular,id);
        await Kill(f,socket,regularDeath,20,10,false);
        Check.True(f.Run.ClearedRooms.Contains((first.Room!.X,first.Room.Y)));
        Check.True(!f.Run.DeadActors.Contains(friendly)); // The team0 fixture is non-blocking.
        Check.Equal(1U,f.Character.Gameplay.Quests.Active[FirstQuest].Remaining.Single());
        long killedRevision=f.Character.Revision;
        await LocalEntryTests.Send(socket,39,regularDeath,21);
        await DeathNotice(socket,21,regular);await Barrier(socket,22);
        Check.Equal(killedRevision,f.Character.Revision);Check.Equal(10U,f.Character.Gameplay.Progression.Experience);
        await Move(f,socket,1,1,23,true,58549,0);await Loaded(socket,24,true);
        await RejectDeath(f,socket,Death(friendly,id),25); // Previously unaccepted old-room actor.
        await Move(f,socket,0,1,26,false,58548,0);await Loaded(socket,27);
        Check.True(f.Run.DeadActors.Contains(regular));Check.True(f.Run.ClearedRooms.Contains((0,1)));
        await Move(f,socket,1,1,28,false,58549,0);await Loaded(socket,29,true);
        await Move(f,socket,2,1,30,true,76126,1);await Loaded(socket,31);
        ushort boss=LocalDungeonNavigation.ActorBase(f.Run);
        await Kill(f,socket,Death(boss,id),32,30,true);
        Check.True(f.Run.DungeonCleared);Check.Equal(0U,f.Character.Gameplay.Quests.Active[FirstQuest].Remaining.Single());
        Check.Equal(30U,f.Character.Gameplay.Progression.Experience);
        byte[] entryResult=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(entryResult,id);BinaryPrimitives.WriteUInt16LittleEndian(entryResult.AsSpan(2),boss);
        await LocalEntryTests.Send(socket,117,entryResult,33);
        Check.Bytes([1,1,(byte)boss,(byte)(boss>>8)],(await LocalEntryTests.ReadExpected(socket,0,115,33)).Body);
        Check.Bytes([0],(await LocalEntryTests.ReadExpected(socket,0,31,33)).Body);
        byte[] result=Result();await Settlement(socket,result,34,30);
        string committed=await f.ReadCharacterFactsAsync();await Settlement(socket,result,35,30);
        Check.Equal(committed,await f.ReadCharacterFactsAsync());
        await CardsAndExit(f,socket,36);
        await LocalEntryTests.Send(socket,34,Complete(),37);
        Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,1,34,37)).Body[0]);
        await Restore(f,socket,id,38,FirstQuest,0,false,2,null);
        await CompleteQuest(f,socket,39);
        Check.Equal((byte)3,f.Character.Level);Check.Equal(280U,f.Character.Gameplay.Progression.Experience);
        Check.Equal((ushort)23,f.Character.Gameplay.Progression.Sp);
        var reward=LocalItemRules.All(f.Assets).Single();Check.Equal(RewardItem,reward.Template.TemplateId);
        Check.True(reward.InstanceId!=Guid.Empty);Check.Equal(1U,reward.Count);
        long rewardRevision=f.Character.Revision;string completed=await f.ReadCharacterFactsAsync();
        await CompleteQuest(f,socket,40);Check.Equal(rewardRevision,f.Character.Revision);
        Check.Equal(completed,await f.ReadCharacterFactsAsync());Check.Equal(reward.InstanceId,LocalItemRules.All(f.Assets).Single().InstanceId);
        Check.Equal(1,f.Assets.Receipts.Values.Count(r=>r.Key=="quest:3145"));
        await LocalEntryTests.Send(socket,31,Id(NextQuest),41);
        Check.Bytes(Convert.FromHexString("0109130100000000"),(await LocalEntryTests.ReadExpected(socket,1,31,41)).Body);
        await QuestProjection(socket,41,NextQuest,1,true);
        await LocalEntryTests.Send(socket,19,Equip(reward),42);
        Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(socket,1,19,42)).Body[0]);
        await LocalEntryTests.ReadExpected(socket,0,13,42);var worn=await LocalEntryTests.ReadExpected(socket,0,14,42);
        AssertWorn(worn.Body,reward);var actor=LocalEntryTests.WalkActor((await LocalEntryTests.ReadExpected(socket,0,2,42)).Body,1);
        Check.Equal(RewardItem,actor.Wear[14]);var equipped=LocalItemRules.All(f.Assets).Single();
        var reconnect=socket; // Preserve the connection's actor high-water for old-run rejection.
        Check.Equal(2L,f.Assets.Coin);Check.True(LocalItemRules.Same(equipped,LocalItemRules.All(f.Assets).Single()));
        Check.Equal(280U,f.Character.Gameplay.Progression.Experience);Check.True(f.Character.Gameplay.Quests.Cleared.ContainsKey(FirstQuest));
        Check.Equal(1U,f.Character.Gameplay.Quests.Active[NextQuest].Remaining.Single());
        Check.Equal((ushort)2,f.Character.Area);await Enter(f,reconnect,id,43);
        Check.Equal((byte)0,f.Run.Definition!.MazeIndex);Check.True(f.Run.Definition.QuestConnections.IsEmpty);
        Check.Equal(58550U,f.Run.Definition.Rooms.Single(r=>r.X==2&&r.Y==1).MapId);
        Check.True(first.RunId!=f.Run.RunId);await RejectDeath(f,reconnect,regularDeath,46);
        string itemFacts=await f.ReadItemFactsAsync();var savedQuests=f.Character.Gameplay.Quests;
        byte[] playerDeath=Convert.FromHexString("BB021C010000");
        await LocalEntryTests.Send(reconnect,40,playerDeath,47);
        Check.Bytes([(byte)id,(byte)(id>>8),0,0],(await LocalEntryTests.ReadExpected(reconnect,0,32,47)).Body);
        await Revive(reconnect,id,48);Check.Equal(1L,f.Assets.Coin);long revivedRevision=f.Character.Revision;
        // A repeated C41 must not replay N32, which would reset native potion
        // cooldowns and restore client HP a second time.
        await LocalEntryTests.Send(reconnect,41,Id(id),48);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(reconnect,1,41,48)).Body);
        await Barrier(reconnect,49);Check.Equal(1L,f.Assets.Coin);Check.Equal(revivedRevision,f.Character.Revision);
        await LocalEntryTests.Send(reconnect,42,[],50);await LocalEntryTests.ReadExpected(reconnect,0,23,50);await LocalEntryTests.ReadExpected(reconnect,0,24,50);
        await Restore(f,reconnect,id,51,NextQuest,1,true,1,equipped);Check.Equal(itemFacts,await f.ReadItemFactsAsync());
        await Enter(f,reconnect,id,52);
        var watch=Stopwatch.StartNew();await LocalEntryTests.Send(reconnect,40,Convert.FromHexString("BC021C010000"),55);
        await LocalEntryTests.ReadExpected(reconnect,0,32,55);
        // No C42, ping, synthetic expiry command or fake clock advances this return.
        var area=await ClockPacket(reconnect,f.Token);Check.Equal((ushort)23,area.Opcode);Check.Equal((ushort)0,area.Sequence);
        Check.True(watch.Elapsed>=TimeSpan.FromSeconds(9.9));var town=await LocalEntryTests.Read(reconnect);
        Check.Equal((ushort)24,town.Opcode);Check.Equal((byte)0,town.Body[^1]);
        await Restore(f,reconnect,id,56,NextQuest,1,true,1,equipped);
        Check.Equal(itemFacts,await f.ReadItemFactsAsync());Check.True(LocalItemRules.Same(equipped,LocalItemRules.All(f.Assets).Single()));
        Check.Equal(1L,f.Assets.Coin);Check.Equal(0L,f.Assets.Gold);Check.Equal(0L,f.Assets.Cera);
        Check.Equal(280U,f.Character.Gameplay.Progression.Experience);
        Check.Equal(JsonSerializer.Serialize(savedQuests),JsonSerializer.Serialize(f.Character.Gameplay.Quests));
        Check.Equal(1003U,f.Character.Gameplay.Progression.Hp);Check.Equal(80U,f.Character.Gameplay.Progression.Mp);
        Check.Equal(2,f.Assets.Receipts.Keys.Count(k=>k.StartsWith("death:",StringComparison.Ordinal)));
        Check.Equal(1,f.Assets.Receipts.Keys.Count(k=>k.StartsWith("revive:",StringComparison.Ordinal)));
        Check.Equal(1,f.Assets.Receipts.Keys.Count(k=>k=="quest:3145"));
        reconnect.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var recovered=await f.Open();await LocalEntryTests.List(recovered);await SelectTown(f,recovered,id,63);
        Check.Equal(1L,f.Assets.Coin);Check.True(LocalItemRules.Same(equipped,LocalItemRules.All(f.Assets).Single()));
        Check.Equal(1003U,f.Character.Gameplay.Progression.Hp);Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);
        Check.Equal(itemFacts,await f.ReadItemFactsAsync());
    }
    private static async Task ExitTransitions()
    {
        await using var f=await Fixture.CreateMySql();using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"EXITTCP",2);
        await SelectTown(f,socket,id,3);await Entrance(f,socket,6);await Enter(f,socket,id,8);
        await ClearOrdinary(f,socket,id,12,58549,58550,0);
        Guid completedRun=f.Run.RunId;
        await LocalEntryTests.Send(socket,72,[1,0],19);await LocalEntryTests.ReadExpected(socket,0,36,19);
        Check.Bytes([1,1,0],(await LocalEntryTests.ReadExpected(socket,1,72,19)).Body);
        await LocalEntryTests.ReadExpected(socket,0,23,19);await LocalEntryTests.ReadExpected(socket,0,24,19);
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);Check.Equal((byte)0,f.Owner.Snapshot.Get<LocalDungeonSettlementState>()!.ExitOption);
        Check.True(f.Owner.Snapshot.Get<LocalTownRecovery>()?.Current(f.Account)!=true);
        // After native teardown, retry sends real15/16 without a town35 barrier.
        await Enter(f,socket,id,20,selector:3);
        Check.True(f.Run.RunId!=completedRun);Check.Equal(3U,f.Run.Definition!.Id);
        Check.Equal(LocalDungeonSettlementState.Empty,f.Owner.Snapshot.Get<LocalDungeonSettlementState>()!);
        await LocalEntryTests.Send(socket,42,[],23);await LocalEntryTests.ReadExpected(socket,0,23,23);await LocalEntryTests.ReadExpected(socket,0,24,23);
        await Restore(f,socket,id,24,0,0,false,10,null);
        // The new run consumed the retry restriction. After its ordinary42/35
        // return, selecting a different synthetic dungeon must remain legal.
        await Enter(f,socket,id,25,4,60001);
        Check.Equal(4U,f.Run.Definition!.Id);await ClearOrdinary(f,socket,id,29,60002,60003,30);
        await LocalEntryTests.Send(socket,70,[],36);
        var layout=await LocalEntryTests.ReadExpected(socket,1,70,36);
        Check.Bytes(new PacketWriter(17).U8(1).U16(149).Raw(Enumerable.Repeat((byte)255,14).ToArray()).Bytes(),layout.Body);
        Guid otherCompleted=f.Run.RunId;
        await LocalEntryTests.Send(socket,72,[1,1],37);
        Check.Bytes([1,1,1],(await LocalEntryTests.ReadExpected(socket,1,72,37)).Body);
        await LocalEntryTests.ReadExpected(socket,0,23,37);await LocalEntryTests.ReadExpected(socket,0,24,37);
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);Check.True(f.Owner.Snapshot.Get<LocalTownRecovery>()?.Current(f.Account)!=true);
        // The select-other consumer uses15(0)/16 with no intervening town35.
        await Enter(f,socket,id,38);
        Check.True(f.Run.RunId!=otherCompleted);Check.Equal(3U,f.Run.Definition!.Id);
        Check.Equal(LocalDungeonSettlementState.Empty,f.Owner.Snapshot.Get<LocalDungeonSettlementState>()!);
        Check.Equal(60U,f.Character.Gameplay.Progression.Experience);Check.Equal((ushort)148,f.Character.Gameplay.Progression.Fatigue);
        Check.Equal(10L,f.Assets.Coin);Check.Equal(0L,f.Assets.Gold);Check.True(LocalItemRules.All(f.Assets).IsEmpty);
        Check.Equal(4,f.Assets.Receipts.Keys.Count(k=>k.StartsWith("dungeon-settlement:",StringComparison.Ordinal)));
        await LocalEntryTests.Send(socket,42,[],41);await LocalEntryTests.ReadExpected(socket,0,23,41);await LocalEntryTests.ReadExpected(socket,0,24,41);
        await Restore(f,socket,id,42,0,0,false,10,null);
    }
    private static async Task ClearOrdinary(Fixture f,Socket socket,ushort id,ushort seq,uint transitMap,uint bossMap,uint priorExperience)
    {
        await Kill(f,socket,Death(LocalDungeonNavigation.ActorBase(f.Run),id),seq,priorExperience+10,false);
        await Move(f,socket,1,1,++seq,true,transitMap,0);await Loaded(socket,++seq);
        await QuestProjection(socket,seq,0,0,false);
        await Move(f,socket,2,1,++seq,true,bossMap,1);await Loaded(socket,++seq);
        ushort boss=LocalDungeonNavigation.ActorBase(f.Run);await Kill(f,socket,Death(boss,id),++seq,priorExperience+30,false);
        Check.True(f.Run.DungeonCleared);var result=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(result,id);BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2),boss);
        await LocalEntryTests.Send(socket,117,result,++seq);
        Check.Bytes([1,1,(byte)boss,(byte)(boss>>8)],(await LocalEntryTests.ReadExpected(socket,0,115,seq)).Body);
        Check.Bytes([0],(await LocalEntryTests.ReadExpected(socket,0,31,seq)).Body);await Settlement(socket,Result(),++seq,priorExperience+30);
    }
    private static byte[] Id(ushort id)=>[(byte)id,(byte)(id>>8)];
    private static byte[] Complete()=>Convert.FromHexString("2200490CFFFF0100FFFF");
    private static byte[] EnterBody(uint dungeon=3){var b=new byte[21];BinaryPrimitives.WriteUInt32LittleEndian(b,dungeon);b[9]=255;b[10]=255;return b;}
    private static byte[] Death(uint actor,ushort owner)
    {
        var b=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(b,actor);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4),owner);
        b[30]=1;BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(31),owner);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(33),1);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(35),99);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(43),1);
        b[^4]=0x12;b[^3]=0x34;b[^2]=0x56;b[^1]=0x78;return b;
    }
    private static byte[] Result(){var b=new byte[46];b[0]=46;return b;}
    private static byte[] Equip(LocalItemAsset item)=>new PacketWriter(28).U8(0).U16(item.Slot).U32(item.Template.TemplateId).U32(0)
        .U8(3).U16(14).U32(0).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
    private static async Task Barrier(Socket socket,ushort seq)
    {await LocalEntryTests.Send(socket,120,[],seq);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,seq)).Body);}
    private static async Task<List<WirePacket>> SelectTown(Fixture f,Socket socket,ushort id,ushort seq,IReadOnlyDictionary<ushort,byte>? expectedCleared=null,uint expectedGold=0)
    {
        await LocalEntryTests.Send(socket,4,[0,0],seq);var selected=await LocalEntryTests.ReadExpected(socket,1,4,seq);
        Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(selected.Body.AsSpan(9)));await LocalEntryTests.ReadExpected(socket,0,1378,seq);
        await LocalEntryTests.Send(socket,120,[],++seq);await LocalEntryTests.ReadExpected(socket,1,120,seq);
        var initialized=await Until(socket,seq,19);
        var replacementState=await LocalEntryTests.ReadExpected(socket,0,1141,seq);initialized.Add(replacementState);
        Check.Bytes([f.Character.Gameplay.ClassReplacementCount,f.Character.Gameplay.Progression.GrowType>5?(byte)50:(byte)0,0,0,0,0],replacementState.Body);
        var town=initialized.Single(p=>p.Opcode==24);Check.Equal((byte)38,town.Body[0]);Check.Equal((byte)1,town.Body[1]);
        if(f.Server.NativePartyNotices)Check.True(!initialized.Any(p=>p.Opcode==9));
        Check.Equal((ushort)450,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(6)));
        AssertBag(initialized.First(p=>p.Opcode==13).Body,expectedGold,checked((uint)f.Assets.Coin));
        Check.True(initialized.Any(p=>p.Opcode==561));Check.True(initialized.Any(p=>p.Opcode==21));
        AssertCleared(initialized.Single(p=>p.Opcode==356),f.Character.Gameplay.Quests.Cleared.ContainsKey(FirstQuest),expectedCleared);
        await LocalEntryTests.Send(socket,120,[],++seq);await LocalEntryTests.ReadExpected(socket,1,120,seq);
        var actor=LocalEntryTests.WalkActor((await LocalEntryTests.ReadExpected(socket,0,2,seq)).Body,1);Check.Equal(id,actor.Id);
        if(f.Character.Gameplay.CommandLocks is {} configuration
            && LocalSkillsPackets.HasAttackTypeOverride(configuration.AsSpan()))
        {
            // The second native configuration follows the final ready Mode1,
            // not merely precede N19 on the first loading synchronization.
            var restored=await LocalEntryTests.ReadExpected(socket,0,376,seq);
            byte[] expected=new byte[516];expected[1]=2;configuration.CopyTo(expected,4);
            Check.Bytes(expected,restored.Body);
            Check.Equal((ushort)376,LauncherCompatibility.ReceiveView(restored).NativeOpcode);
        }
        Check.Equal(LocalEntryPhase.TownReady,f.Account.Phase);
        return initialized;
    }
    private static async Task Entrance(Fixture f,Socket socket,ushort seq)
    {
        await LocalEntryTests.Send(socket,1418,[],seq);await LocalEntryTests.ReadExpected(socket,1,1418,seq);
        await LocalEntryTests.ReadExpected(socket,0,23,seq);var outdoor=await LocalEntryTests.ReadExpected(socket,0,24,seq);
        if(outdoor.Body[1]==2){Check.Equal((ushort)2,f.Character.Area);return;}
        Check.Equal((byte)0,outdoor.Body[1]);
        var b=new PacketWriter(21).U32(38).U8(2).U16(1085).U16(249).U8(5).U32(38).U8(0).Raw(new byte[6]).Bytes();
        await LocalEntryTests.Send(socket,36,b,++seq);await LocalEntryTests.ReadExpected(socket,0,23,seq);await LocalEntryTests.ReadExpected(socket,0,24,seq);
        Check.Equal((ushort)2,f.Character.Area);
    }
    private static async Task Enter(Fixture f,Socket socket,ushort id,ushort seq,uint dungeon=3,uint startMap=58548,uint selector=0)
    {
        await LocalEntryTests.Send(socket,15,new PacketWriter(4).U32(selector).Bytes(),seq);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,seq)).Body);
        foreach(ushort op in new ushort[]{36,5,27})await LocalEntryTests.ReadExpected(socket,0,op,seq);
        await LocalEntryTests.Send(socket,16,EnterBody(dungeon),++seq);
        var entryPackets=new (byte,ushort)[]{(0,9),(1,16),(0,5),(0,2),(0,2),(0,28),(0,29),(0,36),(0,2),(0,9),(0,120)};
        foreach(var (cls,op) in f.Server.NativePartyNotices?entryPackets.Where(packet=>packet.Item2!=9):entryPackets)
        {
            var p=await LocalEntryTests.ReadExpected(socket,cls,op,seq);
            if(op==29)AssertMap(p.Body,true,startMap,2);
            if(cls==1)Check.Bytes([1,3,(byte)id,(byte)(id>>8)],p.Body);
        }
        await Loaded(socket,++seq);Check.Equal(LocalDungeonPhase.Ready,f.Run.Phase);
    }
    private static async Task Loaded(Socket socket,ushort seq,bool emptyRoom=false)
    {
        await LocalEntryTests.Send(socket,37,new byte[8],seq);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,37,seq)).Body);
        foreach(ushort op in new ushort[]{37,30,120,36,3})await LocalEntryTests.ReadExpected(socket,0,op,seq);
        if(emptyRoom)await QuestProjection(socket,seq,FirstQuest,1,false);
    }
    private static async Task Move(Fixture f,Socket socket,byte x,byte y,ushort seq,bool created,uint map,byte count)
    {
        var b=new byte[64];b[0]=x;b[1]=y;await LocalEntryTests.Send(socket,45,b,seq);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,45,seq)).Body);AssertMap((await LocalEntryTests.ReadExpected(socket,0,29,seq)).Body,created,map,count);Check.Equal(map,f.Run.Room!.MapId);
        await LocalEntryTests.ReadExpected(socket,0,36,seq);Check.Equal(LocalDungeonPhase.Loading,f.Run.Phase);
    }
    private static void AssertMap(byte[] body,bool create,uint map,byte count)
    {
        Check.Equal(create?(byte)1:(byte)0,body[13]);
        if(!create)
        {
            // Cached scenes omit the map/spawn vector; the fixed suffix is
            // mode2, reserved0, group1, create0, groupCount0, ownerFF.
            Check.Equal(16,body.Length);Check.Equal((byte)0,count);
            Check.Bytes(Convert.FromHexString("0200010000000000FF"),body[7..]);return;
        }
        Check.Equal(map,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(14)));Check.Equal(count,body[18]);Check.Equal(23+count*21,body.Length);}
    private static async Task RejectDeath(Fixture f,Socket socket,byte[] body,ushort seq)
    {
        string before=await f.ReadCharacterFactsAsync();await LocalEntryTests.Send(socket,39,body,seq);
        ushort actor=checked((ushort)BinaryPrimitives.ReadUInt32LittleEndian(body));Check.Bytes([0,(byte)actor,(byte)(actor>>8)],(await LocalEntryTests.ReadExpected(socket,1,39,seq)).Body);
        Check.Equal(before,await f.ReadCharacterFactsAsync());
    }
    private static async Task DeathNotice(Socket socket,ushort seq,ushort actor)
    {Check.Bytes([(byte)actor,(byte)(actor>>8),0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(socket,0,38,seq)).Body);}
    private static async Task Kill(Fixture f,Socket socket,byte[] body,ushort seq,uint experience,bool progressed)
    {
        await LocalEntryTests.Send(socket,39,body,seq);await DeathNotice(socket,seq,checked((ushort)BinaryPrimitives.ReadUInt32LittleEndian(body)));
        var exp=await LocalEntryTests.ReadExpected(socket,0,37,seq);Check.Equal(91,exp.Body.Length);Check.Equal((ulong)experience,BinaryPrimitives.ReadUInt64LittleEndian(exp.Body.AsSpan(1)));
        if(progressed)await QuestProjection(socket,seq,FirstQuest,0,false);
        Check.Equal(experience,f.Character.Gameplay.Progression.Experience);
    }
    private static async Task Settlement(Socket socket,byte[] body,ushort seq,uint experience)
    {
        await LocalEntryTests.Send(socket,46,body,seq);Check.Equal(16,(await LocalEntryTests.ReadExpected(socket,0,34,seq)).Body.Length);
        var exp=await LocalEntryTests.ReadExpected(socket,0,37,seq);Check.Equal((ulong)experience,BinaryPrimitives.ReadUInt64LittleEndian(exp.Body.AsSpan(1)));
        Check.Equal(269,(await LocalEntryTests.ReadExpected(socket,0,35,seq)).Body.Length);Check.Equal(10,(await LocalEntryTests.ReadExpected(socket,0,36,seq)).Body.Length);
    }
    private static async Task CardsAndExit(Fixture f,Socket socket,ushort seq)
    {
        string before=await f.ReadCharacterFactsAsync();await LocalEntryTests.Send(socket,69,[],seq);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,69,seq)).Body);
        await LocalEntryTests.Send(socket,70,[],seq);var layout=await LocalEntryTests.ReadExpected(socket,1,70,seq);
        Check.Bytes(Convert.FromHexString("019900FFFFFFFFFFFFFFFFFFFFFFFFFFFF"),layout.Body);
        await LocalEntryTests.Send(socket,71,[0],seq);
        Check.Bytes(Convert.FromHexString("0100FF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000"),
            (await LocalEntryTests.ReadExpected(socket,1,71,seq)).Body);
        Check.Equal(before,await f.ReadCharacterFactsAsync());
        await LocalEntryTests.Send(socket,72,[1,2,1],seq);Check.Bytes([1,1,2],(await LocalEntryTests.ReadExpected(socket,1,72,seq)).Body);
        await LocalEntryTests.ReadExpected(socket,0,23,seq);await LocalEntryTests.ReadExpected(socket,0,24,seq);
        string returned=await f.ReadCharacterFactsAsync();
        await LocalEntryTests.Send(socket,72,[1,3,1],seq);
        await LocalEntryTests.Send(socket,120,[],seq);
        Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,seq)).Body);
        Check.Equal(returned,await f.ReadCharacterFactsAsync());
    }
    private static async Task CompleteQuest(Fixture f,Socket socket,ushort seq,uint coin=2,bool inDungeon=false)
    {
        await LocalEntryTests.Send(socket,34,Complete(),seq);
        Check.Bytes(Convert.FromHexString("01490C00FA000000000000"),(await LocalEntryTests.ReadExpected(socket,1,34,seq)).Body);
        await QuestProjection(socket,seq,0,0,true);
        if(inDungeon)
        {
            var experience=await LocalEntryTests.ReadExpected(socket,0,37,seq);
            var expected=new byte[91];Convert.FromHexString("031801000000000000000000001700170000000000").CopyTo(expected,0);
            Check.Bytes(expected,experience.Body);
        }
        else
        {
            AssertSkills((await LocalEntryTests.ReadExpected(socket,0,19,seq)).Body,23);
            await LocalEntryTests.ReadExpected(socket,0,2,seq);
        }
        AssertBag((await LocalEntryTests.ReadExpected(socket,0,13,seq)).Body,0,coin);
        foreach(ushort op in new ushort[]{14,53,413,13})
        {var packet=await LocalEntryTests.ReadExpected(socket,0,op,seq);if(op==413)Check.Bytes(new byte[13],packet.Body);}
        Check.Equal(280U,f.Character.Gameplay.Progression.Experience);
    }
    private static async Task QuestProjection(Socket socket,ushort seq,ushort active,uint remaining,bool cleared)
    {
        var packet=await LocalEntryTests.ReadExpected(socket,0,561,seq);Check.Equal(active==0?4:10,packet.Body.Length);
        Check.Equal(active==0?0U:1U,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body));
        if(active!=0){Check.Equal(active,BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(4)));Check.Equal(remaining,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(6)));}
        var available=await LocalEntryTests.ReadExpected(socket,0,21,seq);var manual=Available(available.Body);
        Check.Equal(cleared,manual.Contains(NextQuest));
        if(active!=0)Check.True(manual.Contains(active),"The native task manual must retain the accepted quest");
        AssertCleared(await LocalEntryTests.ReadExpected(socket,0,356,0),cleared);
    }
    private static HashSet<uint> Available(byte[] body)
    {
        Check.Equal((uint)(body.Length-4),BinaryPrimitives.ReadUInt32LittleEndian(body));int at=4;var ids=new HashSet<uint>();
        uint Var(){uint n=0;int shift=0;while(at<body.Length&&shift<=28){byte b=body[at++];n|=(uint)(b&127)<<shift;if(b<128)return n;shift+=7;}throw new InvalidDataException("Truncated quest varint");}
        while(at<body.Length){uint field=Var();Check.Equal(0U,field&7);uint value=Var();if(field>>3==4)ids.Add(value);}return ids;
    }
    private static void AssertCleared(WirePacket packet,bool firstCleared,IReadOnlyDictionary<ushort,byte>? additional=null)
    {
        Check.True(packet.Compressed);Check.Equal((byte)1,packet.Raw[15]);Check.Equal(1U,BinaryPrimitives.ReadUInt32LittleEndian(packet.Raw.AsSpan(7)));
        using var input=new MemoryStream(packet.Body,false);using var zlib=new ZLibStream(input,CompressionMode.Decompress);using var output=new MemoryStream();zlib.CopyTo(output);
        var expected=new byte[30004];BinaryPrimitives.WriteUInt32LittleEndian(expected,30000);if(firstCleared)expected[4+FirstQuest]=1;
        if(additional is not null)foreach(var row in additional)expected[4+row.Key]=row.Value;
        Check.Bytes(expected,output.ToArray());
    }
    private static void AssertSkills(byte[] body,byte sp,byte tp=0)
    {var expected=Convert.FromHexString("1E0000000813120C080D10001A060800100C1801120C080D10001A060800100C1801");expected[9]=sp;expected[23]=sp;expected[11]=tp;expected[25]=tp;Check.Bytes(expected,body);}
    private static void AssertBag(byte[] body,uint gold,uint coin)
    {Check.Equal((byte)0,body[0]);ushort count=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3));Check.True(count>=2);Check.Equal(5+count*153,body.Length);Check.Equal(gold,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(11)));Check.Equal(coin,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(164)));}
    private static void AssertWorn(byte[] body,LocalItemAsset reward)
    {
        Check.Equal((byte)3,body[0]);Check.Equal((ushort)15,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1)));Check.Equal(3+15*153,body.Length);
        var row=body.AsSpan(3+2*153,119);Check.Equal((ushort)14,BinaryPrimitives.ReadUInt16LittleEndian(row));Check.Equal(RewardItem,BinaryPrimitives.ReadUInt32LittleEndian(row[2..]));
        Check.Equal(reward.Attributes.QualitySeed,BinaryPrimitives.ReadUInt32LittleEndian(row[6..]));Check.Equal(reward.Attributes.Durability,BinaryPrimitives.ReadUInt16LittleEndian(row[11..]));
    }
    private static async Task<(LocalEntryTests.ActorFields Actor,LocalEntryTests.ActorFields Player)> Restore(Fixture f,Socket socket,ushort id,ushort seq,ushort active,uint remaining,bool cleared,uint coin,LocalItemAsset? item,byte? sp=null,byte tp=0)
    {
        await LocalEntryTests.Send(socket,35,LocalEntryTests.Position(699,284),seq);
        var mode0=await LocalEntryTests.ReadExpected(socket,0,2,seq);var appearance=LocalEntryTests.WalkActor(mode0.Body,0);Check.Equal(id,appearance.Id);
        var mode1=await LocalEntryTests.ReadExpected(socket,0,2,seq);var actor=LocalEntryTests.WalkActor(mode1.Body,1);Check.Equal(id,actor.Id);
        AssertBag((await LocalEntryTests.ReadExpected(socket,0,13,seq)).Body,0,coin);
        var worn=await LocalEntryTests.ReadExpected(socket,0,14,seq);if(item!=null)AssertWorn(worn.Body,item);
        foreach(ushort op in new ushort[]{53,413,13})
        {var packet=await LocalEntryTests.ReadExpected(socket,0,op,seq);if(op==413)Check.Bytes(new byte[13],packet.Body);}
        var completeActor=LocalEntryTests.WalkActor((await LocalEntryTests.ReadExpected(socket,0,2,seq)).Body,1);
        if(item!=null)Check.Equal(RewardItem,completeActor.Wear[14]);
        foreach(ushort op in new ushort[]{13,13,105,14,14,14,97})await LocalEntryTests.ReadExpected(socket,0,op,seq);
        AssertSkills((await LocalEntryTests.ReadExpected(socket,0,19,seq)).Body,sp??(item is null?(byte)13:(byte)23),tp);
        await QuestProjection(socket,seq,active,remaining,cleared);await LocalEntryTests.ReadExpected(socket,0,120,seq);
        Check.True(f.Owner.Snapshot.Get<LocalTownRecovery>()?.Current(f.Account)!=true);Check.Equal((byte)0,f.Character.State);
        return(appearance,completeActor);
    }
    private static async Task Revive(Socket socket,ushort id,ushort seq)
    {
        await LocalEntryTests.Send(socket,41,Id(id),seq);Check.Bytes([1,(byte)id,(byte)(id>>8),0],(await LocalEntryTests.ReadExpected(socket,1,41,seq)).Body);
        Check.Bytes([(byte)id,(byte)(id>>8),1,0],(await LocalEntryTests.ReadExpected(socket,0,32,seq)).Body);
        var coin=await LocalEntryTests.ReadExpected(socket,0,14,seq);Check.Equal(156,coin.Body.Length);Check.Equal(1U,BinaryPrimitives.ReadUInt32LittleEndian(coin.Body.AsSpan(9)));
    }
    private static async Task<List<WirePacket>> Until(Socket socket,ushort seq,ushort last)
    {var packets=new List<WirePacket>();for(int i=0;i<40;i++){var p=await LocalEntryTests.Read(socket);Check.Equal((byte)0,p.Class);Check.Equal(p.Compressed?(ushort)0:seq,p.Sequence);packets.Add(p);if(p.Opcode==last)return packets;}throw new InvalidDataException("Projection did not terminate");}
    private static async Task<WirePacket> ClockPacket(Socket socket,CancellationToken token)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(14));
        async Task Exact(Memory<byte> bytes){int n=0;while(n<bytes.Length){int read=await socket.ReceiveAsync(bytes[n..],SocketFlags.None,deadline.Token);if(read==0)throw new EndOfStreamException();n+=read;}}
        byte[] header=new byte[16];await Exact(header);int length=BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(3));Check.True(length is >=16 and <=65536);
        byte[] raw=new byte[length];header.CopyTo(raw,0);await Exact(raw.AsMemory(16));return PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
    }
    private const string CharacterFactsSql = "SELECT revision,stats_json,gameplay_json,gold,coin,(SELECT r.receipts_json FROM local_character_receipts r WHERE r.character_id=local_entry_characters.id),state FROM local_entry_characters ORDER BY id";
    private const string ItemFactsSql = "SELECT instance_id,template_json,count,location,slot,attributes_json,hex(raw119),hex(detail) FROM local_item_assets ORDER BY instance_id";
    private sealed class DungeonCatalog(bool upperExit=false) : ILocalDungeonCatalog
    {
        private static readonly LocalDungeonDefinition Ordinary=new(3,1,0,2,1,new(0,1,58548,[new(101,5,0),new(102,5,0,false)]))
        {Rooms=[new(1,1,58549,[]),new(2,1,58550,[new(103,5,3)])],ResourceHash=Hash};
        private static readonly LocalDungeonDefinition QuestMaze=Ordinary with {MazeIndex=1,
            Rooms=[new(1,1,58549,[]),new(2,1,76126,[new(103,5,3)])],QuestConnections=ImmutableHashSet.Create(FirstQuest)};
        // A second strictly synthetic dungeon distinguishes select-other from a
        // retry. These immutable definitions are shared across isolated fixtures.
        private static readonly LocalDungeonDefinition Other=Ordinary with {Id=4,
            Start=new(0,1,60001,Ordinary.Start.Monsters),Rooms=[new(1,1,60002,[]),new(2,1,60003,[new(103,5,3)])]};
        private static readonly LocalDungeonDefinition UpperExit=Ordinary with {BossX=2,BossY=0,
            Start=new(2,1,58548,Ordinary.Start.Monsters,2),Rooms=[new(2,0,60004,[new(103,5,3)],8)]};
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==2&&level>=1?[3U,4U]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>!Available(gate,level).Contains(id)?null:id==3?(upperExit?UpperExit:Ordinary):Other;
        public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests)
            =>Get(gate,id,character.Level) is not {} definition?null:id==3&&eligibleQuests.Contains(FirstQuest)?QuestMaze:definition;
    }
    private sealed class Experience : ILocalDungeonExperienceCatalog
    {public string Hash=>GameplayFullFlowTests.Hash;public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>type==3?20U:10U;}
    private sealed class InitialProgressionTemplates(ILocalCharacterTemplates inner,ulong experience,ushort tp) : ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)=>inner.Get(job) is not {} template?null:template with
            {Gameplay=template.Gameplay with {Progression=template.Gameplay.Progression with {Experience=experience,Tp=tp}}};
    }
    private sealed class UnboundInitialSkills(ILocalSkillCatalog inner) : ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>inner.Get(job,id);
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[new(12,1,122),new(10,1,7)];
    }
    private sealed class TournamentTownRoutes(ILocalTownRoutes inner) : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>inner.IsRoom(town,area);
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>inner.AllowsPosition(town,area,level,x,y);
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>inner.AllowsTransition(from,to,level);
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>inner.RoomExit(town,area,level);
        public LocalTownPoint? RoomEntry(ushort town,byte level)=>inner.RoomEntry(town,level);
        public LocalTownPoint? RoomEntry(ushort town,ushort area,byte level)=>inner.RoomEntry(town,area,level);
        public int? DungeonGate(ushort town,ushort area)=>inner.DungeonGate(town,area)==2?16:inner.DungeonGate(town,area);
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public required ILocalEntryStore EntryStore {get;init;}
        public required ILocalAssetsStore AssetsStore {get;init;}
        public required MySqlTestDatabase Database {get;init;}
        public required TcpServer Server {get;init;}
        public required LocalEntryModule Entry {get;init;}
        public required JsonLinesDiagnosticSink Sink {get;init;}
        public required string TracePath {get;init;}
        public CancellationTokenSource Deadline {get;}=new(TimeSpan.FromSeconds(70));
        private readonly List<(Socket Socket,CancellationTokenRegistration Registration)> _sockets=[];
        public List<GameSession> Sessions {get;}=[];
        public GameSession Owner=>Sessions.Last(s=>s.Snapshot.Get<LocalAccountSnapshot>() is not null);
        public LocalAccountSnapshot Account=>Owner.Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalCharacter Character=>Account.Selected!;
        public LocalAssetsSnapshot Assets=>Owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        public LocalDungeonState Run=>Owner.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        public CancellationToken Token=>Deadline.Token;
        private MySqlWriteLease? _ownedLease;

        public static async Task<Fixture> CreateMySql(ulong initialExperience=0,ushort initialTp=0,bool upperExit=false,
            ILocalSkillCatalog? skillCatalog=null,ILocalProgressionCatalog? progressionCatalog=null,ILocalQuestCatalog? questCatalog=null,
            bool tournament=false,bool unboundSkills=false,bool duelChannels=false,bool nativePartyNotices=false)
        {
            var database = await MySqlTestDatabase.CreateAsync();
            MySqlWriteLease? lease = null;
            try
            {
                lease = await MySqlLocalEntryTests.Activate(database);
                var fixture = await StartMySql(database,lease,initialExperience,initialTp,upperExit,skillCatalog,
                    progressionCatalog,questCatalog,tournament,unboundSkills,duelChannels,nativePartyNotices);
                fixture._ownedLease = lease;
                return fixture;
            }
            catch
            {
                try { if (lease is not null) await lease.DisposeAsync(); }
                finally { await database.DisposeAsync(); }
                throw;
            }
        }

        public static async Task<Fixture> StartMySql(MySqlTestDatabase database,MySqlWriteLease lease,ulong initialExperience=0,
            ushort initialTp=0,bool upperExit=false,ILocalSkillCatalog? skillCatalog=null,ILocalProgressionCatalog? progressionCatalog=null,
            ILocalQuestCatalog? questCatalog=null,bool tournament=false,bool unboundSkills=false,bool duelChannels=false,
            bool nativePartyNotices=false,bool buffRegistration=false)
        {
            if(!ReferenceEquals(database.Factory,lease.Factory))throw new InvalidOperationException("The fixture database must own its writer lease.");
            string folder=Path.Combine(Program.Work,"gameplay-full-flow-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            var store=new MySqlStateStore(lease);
            ILocalAssetsStore assetsStore=store;
            await store.InitializeLocalEntryAsync(default);
            string tracePath=Path.Combine(folder,"frames.jsonl");
            var sink=new JsonLinesDiagnosticSink(tracePath);
            var quests=questCatalog??new LocalGameplayRulesTests.QuestCatalog(
                LocalQuestCatalog.Parse(FirstQuest,LocalGameplayRulesTests.MeetNpc.Replace("[normal]","[epic]",StringComparison.Ordinal)
                    .Replace("meet npc","clear map",StringComparison.Ordinal).Replace("100\n[/int data]","76126\n[/int data]",StringComparison.Ordinal)
                    +"[dungeon info]\n3 -1\n[/dungeon info]\n[reward type]\n`[item]`\n[reward int data]\n10165055 1\n[/reward int data]\n"),
                LocalQuestCatalog.Parse(NextQuest,LocalGameplayRulesTests.MeetNpc+"[pre required quest]\n3145\n[/pre required quest]\n"));
            ILocalSkillCatalog skills=skillCatalog??new LocalGameplayRulesTests.SkillsCatalog();if(unboundSkills)skills=new UnboundInitialSkills(skills);var progress=progressionCatalog??new LocalGameplayRulesTests.ProgressionCatalog();
            var templates=new InitialProgressionTemplates(new LocalGameplayCharacterTemplates(new LocalEntryTests.SyntheticTemplates(),skills,progress),initialExperience,initialTp);
            ILocalTownRoutes towns=LocalTownRoutes.Parse("[area]\n0 `synthetic/outdoor.map`\n[need level]\n1\n`[normal]`\n[/area]\n[area]\n1 `synthetic/seria_room.map`\n[need level]\n1\n`[gate]` 450 234\n[/area]\n[area]\n2 `synthetic/entrance.map`\n[need level]\n1\n`[dungeon gate]` 2\n[/area]",
                "[town movable area]\n10 196 90 142 38 2 622 196 0 0 38 1\n[/town movable area]",
                "[town movable area]\n858 103 30 300 38 0 433 311 0 0 -1 -1\n[/town movable area]",
                "[town movable area]\n1 193 80 160 -1 -1 1040 157 90 185 38 0\n[/town movable area]");
            if(tournament)towns=new TournamentTownRoutes(towns);
            var reward=new LocalItemTemplate(RewardItem,LocalItemKind.Equipment,9,64,14,1,45,1,1,Hash){WornSlotIsNative=true};
            const string channelScript="[server]\n0\n19 `#ch.19` 22 `synthetic`\n[/server]\n";
            var channels=duelChannels?LocalChannelCatalog.Parse(channelScript.Replace("[/server]","501 `free` 13 `[pvp]`\n252 `ranked` 8 `[pvp]` 0 0 0 0 0 50 90 0 0 0 0 ``\n[/server]",StringComparison.Ordinal)):null;
            TcpServer? server=null;Fixture? fixture=null;var entry=new LocalEntryModule(store,channels?.ChannelScript??Encoding.UTF8.GetBytes(channelScript),()=>server!.GamePort,channels,id=>server!.GameChannelPort(id));
            var routes=LocalRevivalModule.Routes(LocalTournamentModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(LocalSkillsModule.Routes(new LocalQuestsModule(quests,LocalAssetsModule.ProjectGameplayAsync)
                .Routes(LocalSpecialAssetsModule.Routes(LocalAssetsModule.Routes(entry.Routes())))),quests))),quests)
                .Select(LocalClassChangeModule.WithReplacementState).Concat(new LocalClassChangeModule(quests).Routes());
            if(buffRegistration)routes=LocalBuffRegistrationModule.Routes(routes);
            server=new(new(){ChannelPort=0,GamePort=0,AdditionalGameChannels=duelChannels?new(){[251]=0,[252]=0}:[]},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,
                ()=>
                {
                    ICommandExecutor executor=new LocalEntryExecutor(store,templates,towns);
                    executor=new LocalDungeonExecutor(store,towns,tournament?new TournamentCatalog():new DungeonCatalog(upperExit),executor,assetsStore,quests,clientDelegatedCombat:true);
                    executor=new LocalDungeonCombatExecutor(assetsStore,quests,progress,new Experience(),executor,true);
                    executor=new LocalAssetsExecutor(assetsStore,executor);executor=new LocalSpecialAssetsExecutor(assetsStore,executor);
                    executor=new LocalSkillsExecutor(assetsStore,skills,progress,executor);
                    if(buffRegistration)executor=new LocalBuffRegistrationExecutor(assetsStore,skills,executor);
                    executor=new LocalClassChangeExecutor(assetsStore,skills,progress,executor);
                    executor=new LocalClassTicketExecutor(assetsStore,id=>id==2660779?LocalGameplayRulesTests.TicketDefinition():null,
                        skills,progress,quests,towns,executor);
                    executor=new LocalQuestsExecutor(assetsStore,quests,progress,n=>n==RewardItem?reward:null,executor,skills:skills);
                    executor=new LocalRevivalExecutor(assetsStore,executor);executor=new LocalDungeonSettlementExecutor(store,assetsStore,executor);
                    executor=new LocalTournamentExitExecutor(assetsStore,new LocalTournamentExecutor(assetsStore,new TournamentItems(),executor));
                    var session=new GameSession(8,new ChannelEntryExecutor(new LocalMailboxPresentationExecutor(executor)));fixture!.Sessions.Add(session);return session;
                },new LocalDeathLifecycle(entry),nativePartyNotices:nativePartyNotices);
            fixture=new(){EntryStore=store,AssetsStore=assetsStore,Database=database,Server=server,Entry=entry,Sink=sink,TracePath=tracePath};
            try{await server.StartAsync(fixture.Token);return fixture;}catch{await fixture.DisposeAsync();throw;}
        }

        public Task<string> ReadCharacterFactsAsync() => ReadFactsAsync(CharacterFactsSql);
        public Task<string> ReadItemFactsAsync() => ReadFactsAsync(ItemFactsSql);
        public Task<MySqlConnection> OpenMySqlAsync()=>Database.Factory.OpenAsync(Token,dedicated:true);

        public async Task<string> ReadFactsAsync(string sql)
        {
            await using var db=await OpenMySqlAsync();
            using var command = db.CreateCommand();
            command.CommandText = sql.Contains("local_character_receipts", StringComparison.Ordinal)
                ? sql + "; SELECT character_id,append_no,receipts_json FROM local_character_receipt_appends ORDER BY character_id,append_no"
                : sql;
            await using var reader = await command.ExecuteReaderAsync(Token);
            var rows = new List<object[]>();
            do
            {
                while (await reader.ReadAsync(Token))
                {
                    var row = new object[reader.FieldCount];
                    reader.GetValues(row);
                    rows.Add(row);
                }
            }
            while (await reader.NextResultAsync(Token));
            return JsonSerializer.Serialize(rows);
        }

        public async Task<int> ExecuteMySqlAsync(string sql,params (string Name,object Value)[] parameters)
        {
            await using var db=await OpenMySqlAsync();
            using var command = db.CreateCommand();
            command.CommandText = sql;
            foreach(var (name,value) in parameters)command.Parameters.AddWithValue(name,value);
            return await command.ExecuteNonQueryAsync(Token);
        }
        public async Task<Socket> Open(int channel=19)
        {
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            var registration=Token.Register(socket.Dispose);_sockets.Add((socket,registration));
            int port=Server.GameChannelPort(channel);await socket.ConnectAsync(IPAddress.Loopback,port,Token);
            if(channel==19)await LocalEntryTests.ReadLogin(socket,port);
            else Check.Bytes(LocalEntryPackets.Login((uint)port,channel==251?(byte)13:(byte)8),(await LocalEntryTests.ReadExpected(socket,1,1,0)).Body);
            return socket;
        }
        public async ValueTask DisposeAsync()
        {
            try
            {
                int channel=Server.ChannelPort,game=Server.GamePort;Deadline.Cancel();foreach(var (socket,registration) in _sockets){socket.Dispose();registration.Dispose();}
                try{await Server.DisposeAsync();}finally{Entry.Dispose();await Sink.DisposeAsync();Deadline.Dispose();}
                Check.Equal(0,Server.ActiveConnections);Check.True(Sessions.All(s=>s.Completion.IsCompleted));
                foreach(int port in new[]{channel,game}.Where(p=>p>0)){using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);socket.Bind(new IPEndPoint(IPAddress.Loopback,port));}
            }
            finally
            {
                if(_ownedLease is not null)
                {
                    try{await _ownedLease.DisposeAsync();}
                    finally{await Database.DisposeAsync();}
                }
            }
        }
    }
}
