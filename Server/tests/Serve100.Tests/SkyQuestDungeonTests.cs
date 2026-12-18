using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class GranForestTests
{
    private static LocalQuestDefinition SkyObjective(ushort id,uint target,ushort predecessor) =>
        LocalQuestCatalog.Parse(id,LocalGameplayRulesTests.MeetNpc.Replace("normal","epic",StringComparison.Ordinal)
            .Replace("meet npc","clear map",StringComparison.Ordinal).Replace("100\n[/int data]",target+"\n[/int data]",StringComparison.Ordinal)
            .Replace("[level]\n1 90","[level]\n20 90",StringComparison.Ordinal)
            +"[dungeon info]\n11 -1\n[/dungeon info]\n[pre required quest]\n"+predecessor+"\n[/pre required quest]\n");
    private static readonly LocalQuestDefinition Sky3163=SkyObjective(3163,57887,3162);
    private static readonly LocalQuestDefinition Sky3164=SkyObjective(3164,57894,3163);
    private static LocalGameplayRulesTests.QuestCatalog SkyQuests()=>new(
        LocalQuestCatalog.Parse(3162,LocalGameplayRulesTests.MeetNpc),Sky3163,Sky3164);
    private static LocalQuestState SkyPending(ushort id=3163)
    {
        var q=id==3163?Sky3163:Sky3164;
        return LocalQuestState.Empty with
        {
            Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(id,new(q.Hash,[1],ImmutableHashSet<string>.Empty)),
            Cleared=id==3163?ImmutableDictionary<ushort,byte>.Empty.Add(3162,1):ImmutableDictionary<ushort,byte>.Empty.Add(3162,1).Add(3163,1)
        };
    }
    private sealed class SkyTowns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==40&&area is 3 or 7&&x<=short.MaxValue&&y<=short.MaxValue;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>AllowsPosition(to.Town,to.Area,level,to.X,to.Y);
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public int? DungeonGate(ushort town,ushort area)=>town==40&&area==7?185:null;
    }
    // Only entry metadata is needed here; actual nine/seven-room resource graphs
    // are checked in resource tests. These small branches contain synthetic actors.
    private sealed class SkyCatalog : ILocalDungeonCatalog
    {
        public bool BypassQualification {get;set;}
        public ImmutableArray<ushort> LastEligible {get;private set;}=[];
        public uint LastHint {get;private set;}
        public LocalDungeonDefinition First {get;}=Branch(2,4,1,57879,3,0,57887,3163);
        public LocalDungeonDefinition Second {get;}=Branch(3,3,1,57888,0,0,57894,3164);
        private static LocalDungeonDefinition Branch(byte maze,byte x,byte y,uint map,byte bossX,byte bossY,uint target,ushort quest)
        {
            var start=new LocalDungeonRoom(x,y,map,[new(1,20,0)]){Companions=[new(65006,20,5,0)]};
            var end=new LocalDungeonRoom(bossX,bossY,target,[new(2,20,3)]);
            return new(11,20,maze,bossX,bossY,start){Rooms=[start,end],ResourceHash="SYNTHETIC-SKY-"+quest,QuestConnections=[quest]};
        }
        public ImmutableArray<uint> Available(int gate,byte level)=>[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>null;
        public ImmutableArray<uint> AvailableForCharacter(int gate,LocalCharacter c)=>gate==185
            &&(BypassQualification||Qualified(c,3163)||Qualified(c,3164))?[11U]:[];
        private static bool Qualified(LocalCharacter c,ushort id)
        {
            var q=id==3163?Sky3163:Sky3164;
            return c.Gameplay.Initialized&&c.Level>=20&&c.Gameplay.Quests.Cleared.GetValueOrDefault(id)==0
                &&c.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)(id-1))!=0
                &&c.Gameplay.Quests.Active.TryGetValue(id,out var active)&&active.ObjectiveHash==q.Hash
                &&!active.Remaining.IsDefault&&active.Remaining.Length==1&&active.Remaining[0]<=1&&active.Receipts is not null;
        }
        public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter c,uint hint,ImmutableArray<ushort> eligible)
        {
            LastEligible=eligible;LastHint=hint;
            if(gate!=185||id!=11)return null;
            if(BypassQualification)return First;
            if(hint!=0&&(hint>ushort.MaxValue||!eligible.Contains((ushort)hint)))
                throw new InvalidDataException("Synthetic direct catalog refuses an unqualified quest hint");
            if((hint==0||hint==3163)&&eligible.Contains(3163)&&Qualified(c,3163))return First;
            if((hint==0||hint==3164)&&eligible.Contains(3164)&&Qualified(c,3164))return Second;
            return null;
        }
    }
    private static async Task<LocalAccountSnapshot> SeedSky(SqliteStateStore store,LocalQuestState state)
    {
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
        var template=new InitializedTemplates().Get(0)!;
        using(var create=await store.PrepareCreateAsync(account,"SkyQuest",template,1,default)){create.Commit();account=create.Proposed;}
        using(var selected=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {selected.Commit();account=selected.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var c=account.Selected! with {Level=23,Gameplay=account.Selected.Gameplay with {Quests=state}};
        using(var profile=await store.PrepareGameplayChangeAsync(account,assets,c,assets,default)){profile.Commit();account=profile.ProposedAccount;}
        c=account.Selected! with {Town=40,Area=7,X=1200,Y=250,Revision=checked(account.Selected.Revision+1)};
        using(var position=await store.PrepareSaveAsync(account,account with {Selected=c,Characters=[c]},false,default)){position.Commit();account=position.Proposed;}
        return account;
    }
    private static async Task SkyQuestQualification()
    {
        var towns=new SkyTowns();var catalog=new SkyCatalog();var quests=SkyQuests();
        await using var f=await Fixture.Create(towns,catalog,quests:quests);
        var account=await SeedSky(f.Store,SkyPending());var assets=await f.Store.ReadAssetsAsync(account,default);
        var executor=new LocalDungeonExecutor(f.Store,towns,catalog,new FoundationExecutor(),f.Store,quests);
        var run=LocalDungeonState.Empty;
        try
        {
            Check.True(catalog.Available(185,23).IsEmpty);
            foreach(ushort id in new ushort[]{3163,3164})
            {
                await SaveQuestState(SkyPending(id));run=LocalDungeonState.Empty;
                var selector=(LocalDungeonOutcome)(await executor.ExecuteAsync(new LocalDungeonSelectCommand(0),Context(),default)).Outcome!;
                Check.Equal(LocalDungeonStatus.SelectorOpened,selector.Result);Check.Equal(185,selector.Run.Gate);Check.True(selector.Run.Permissions.SequenceEqual(new uint[]{11}));run=selector.Run;
                long revision=account.Selected!.Revision;ushort fatigue=account.Selected.Gameplay.Progression.Fatigue;
                var repeated=(LocalDungeonOutcome)(await executor.ExecuteAsync(new LocalDungeonSelectCommand(11),Context(),default)).Outcome!;
                Check.Equal(LocalDungeonStatus.SelectorAcknowledged,repeated.Result);Check.Equal(run,repeated.Run);Check.True(!repeated.Apply);
                var entry=await executor.ExecuteAsync(new LocalDungeonEnterCommand(11,true,id),Context(),default);
                Check.True(entry.Prepared is not null);
                using(entry.Prepared!)
                {
                    var proposed=(LocalDungeonOutcome)entry.Prepared!.Success.Outcome!;Check.Equal(LocalDungeonStatus.EntryStarted,proposed.Result);
                    Check.Equal(id==3163?(byte)2:(byte)3,proposed.Run.Definition!.MazeIndex);
                    Check.Equal(id==3163?57879U:57888U,proposed.Run.Definition.Start.MapId);
                    Check.Equal((byte)20,proposed.Run.Definition.Start.Monsters.Single().Level);
                    Check.Equal(revision+1,proposed.Account.Selected!.Revision);Check.Equal((ushort)(fatigue-1),proposed.Account.Selected.Gameplay.Progression.Fatigue);
                }
                await Unchanged(revision,fatigue);
            }
            await SaveQuestState(SkyPending());run=LocalDungeonState.Empty;
            run=((LocalDungeonOutcome)(await executor.ExecuteAsync(new LocalDungeonSelectCommand(0),Context(),default)).Outcome!).Run;
            var valid=SkyPending();
            foreach(var invalid in new[]{valid with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty},
                valid with {Cleared=valid.Cleared.Add(3163,1)},valid with {Cleared=ImmutableDictionary<ushort,byte>.Empty},
                valid with {Active=valid.Active.SetItem(3163,valid.Active[3163] with {ObjectiveHash="STALE-OBJECTIVE"})},
                valid with {Active=valid.Active.SetItem(3163,valid.Active[3163] with {Remaining=[]})}})
            {
                await SaveQuestState(invalid);Check.True(catalog.AvailableForCharacter(185,account.Selected!).IsEmpty);
                await RejectEntry(3163);
                // Game must also reject a malformed catalog's connected branch;
                // an accepted key alone is insufficient qualification.
                catalog.BypassQualification=true;await RejectEntry(3163);catalog.BypassQualification=false;
            }
            await SaveQuestState(valid);
            foreach(uint staleHint in new[]{0U,3164U,uint.MaxValue})
            {
                long revision=account.Selected!.Revision;ushort fatigue=account.Selected.Gameplay.Progression.Fatigue;
                var entry=await executor.ExecuteAsync(new LocalDungeonEnterCommand(11,true,staleHint),Context(),default);
                Check.True(entry.Prepared is not null);
                using(entry.Prepared!)
                {
                    var proposed=(LocalDungeonOutcome)entry.Prepared!.Success.Outcome!;
                    Check.Equal(LocalDungeonStatus.EntryStarted,proposed.Result);Check.Equal((byte)2,proposed.Run.Definition!.MazeIndex);
                    Check.Equal(0U,catalog.LastHint);Check.True(catalog.LastEligible.SequenceEqual(new ushort[]{3163}));
                }
                await Unchanged(revision,fatigue);
            }
            await RejectEntry(65536);
            Check.Throws<InvalidDataException>(()=>catalog.GetForCharacter(185,11,account.Selected!,3164,[3163]));
            var c=account.Selected! with {Area=3,Revision=checked(account.Selected.Revision+1)};
            using(var position=await f.Store.PrepareSaveAsync(account,account with {Selected=c,Characters=[c]},false,default)){position.Commit();account=position.Proposed;}
            assets=await f.Store.ReadAssetsAsync(account,default);await RejectEntry(3163);
            await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await executor.ExecuteAsync(new LocalDungeonEnterCommand(11,true,3163),
                new(Guid.NewGuid(),Context().Snapshot),default));
        }
        finally{await f.Store.ReleaseOwnerAsync(account.OwnerGuid,default);}
        CommandContext Context()=>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run)));
        async Task SaveQuestState(LocalQuestState state)
        {
            var c=account.Selected! with {Gameplay=account.Selected.Gameplay with {Quests=state}};
            using var write=await f.Store.PrepareGameplayChangeAsync(account,assets,c,assets,default);write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;
        }
        async Task RejectEntry(uint hint)
        {
            long revision=account.Selected!.Revision;ushort fatigue=account.Selected.Gameplay.Progression.Fatigue;
            var effect=await executor.ExecuteAsync(new LocalDungeonEnterCommand(11,true,hint),Context(),default);
            Check.True(effect.Prepared is null);var outcome=(LocalDungeonOutcome)effect.Outcome!;
            Check.Equal(LocalDungeonStatus.Rejected,outcome.Result);Check.True(!outcome.Apply);Check.Equal(run,outcome.Run);
            await Unchanged(revision,fatigue);
        }
        async Task Unchanged(long revision,ushort fatigue)
        {
            var saved=await f.Store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
            Check.Equal(revision,saved.Selected!.Revision);Check.Equal(fatigue,saved.Selected.Gameplay.Progression.Fatigue);
            Check.True(LocalAssetsRules.SameAccountFacts(account,saved));Check.True(LocalItemRules.SameAssets(assets,await f.Store.ReadAssetsAsync(saved,default)));
        }
    }
    private static async Task SkyQuestTcp()
    {
        var catalog=new SkyCatalog();await using var f=await Fixture.Create(new SkyTowns(),catalog,assetsFactory:s=>s,quests:SkyQuests());
        var seeded=await SeedSky(f.Store,SkyPending());ushort id=seeded.Selected!.Id;await f.Store.ReleaseOwnerAsync(seeded.OwnerGuid,default);
        using var socket=await f.Open();await LocalEntryTests.List(socket);await Ready(socket,3);
        Check.Equal((byte)23,f.Account.Selected!.Level);Check.Equal((ushort)40,f.Account.Selected.Town);Check.Equal((ushort)7,f.Account.Selected.Area);
        await LocalEntryTests.Send(socket,15,new byte[4],80);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,80)).Body);await LocalEntryTests.ReadExpected(socket,0,36,80);
        Check.Bytes([1,0,11,0,0,0,1],(await LocalEntryTests.ReadExpected(socket,0,5,80)).Body);
        Check.Equal(47,(await LocalEntryTests.ReadExpected(socket,0,27,80)).Body.Length);
        var selector=f.Owner.Snapshot.Get<LocalDungeonState>()!;Check.Equal(185,selector.Gate);
        await LocalEntryTests.Send(socket,15,[11,0,0,0],81);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,81)).Body);
        byte[] staleHint=Convert.FromHexString("0B0000000000000000FFFF00000000005C0C000000");
        byte[] tooWide=staleHint.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(tooWide.AsSpan(16),65536);
        await LocalEntryTests.Send(socket,16,tooWide,82);Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,82)).Body);
        Check.Equal(selector,f.Owner.Snapshot.Get<LocalDungeonState>()!);
        Check.Equal(21,staleHint.Length);ushort fatigue=f.Account.Selected!.Gameplay.Progression.Fatigue;long revision=f.Account.Selected.Revision;
        await LocalEntryTests.Send(socket,16,staleHint,83);await SkyEntryReplies(socket,83,id);Check.Equal(0U,catalog.LastHint);
        var run=f.Owner.Snapshot.Get<LocalDungeonState>()!;Check.Equal((byte)2,run.Definition!.MazeIndex);Check.Equal(57879U,run.Definition.Start.MapId);
        Check.Equal(1,run.Definition.Start.Monsters.Length);Check.Equal(1,run.Definition.Start.Companions.Length);
        Check.Equal(revision+1,f.Account.Selected!.Revision);Check.Equal((ushort)(fatigue-1),f.Account.Selected.Gameplay.Progression.Fatigue);
        byte[] body=Convert.FromHexString("0B0000000000000000FFFF00000000005B0C000000");
        await LocalEntryTests.Send(socket,16,body,84);Check.Bytes([1,3,(byte)id,(byte)(id>>8)],(await LocalEntryTests.ReadExpected(socket,1,16,84)).Body);
        await LocalEntryTests.Send(socket,120,[],85);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,85)).Body);
        Check.Equal(run.RunId,f.Owner.Snapshot.Get<LocalDungeonState>()!.RunId);Check.Equal(revision+1,f.Account.Selected.Revision);
        Check.Equal((ushort)(fatigue-1),f.Account.Selected.Gameplay.Progression.Fatigue);
        var saved=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(revision+1,saved.Selected!.Revision);Check.Equal((ushort)40,saved.Selected.Town);Check.Equal((ushort)7,saved.Selected.Area);
        Check.True(saved.Selected.Gameplay.Quests.Active.ContainsKey(3163));Check.True(!saved.Selected.Gameplay.Quests.Cleared.ContainsKey(3163));
    }
    private static async Task SkyEntryReplies(Socket socket,ushort sequence,ushort id)
    {
        foreach(var pair in new (byte Class,ushort Op)[]{(0,9),(1,16),(0,5),(0,2),(0,2),(0,28),(0,29),(0,36),(0,2),(0,9),(0,120)})
        {
            var packet=await LocalEntryTests.ReadExpected(socket,pair.Class,pair.Op,sequence);
            if(pair.Class==1)Check.Bytes([1,3,(byte)id,(byte)(id>>8)],packet.Body);
            if(pair.Op==28)
            {Check.Equal(11U,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body));Check.Equal((byte)2,packet.Body[7]);Check.Equal((byte)3,packet.Body[8]);Check.Equal((byte)0,packet.Body[9]);}
            if(pair.Op==29)
            {
                Check.Equal((byte)4,packet.Body[0]);Check.Equal((byte)1,packet.Body[1]);Check.Equal(57879U,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(14)));
                Check.Equal((byte)2,packet.Body[18]);Check.Equal(65,packet.Body.Length);Check.Equal((byte)20,packet.Body[31]);
                Check.Equal(0U,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(42)));
                Check.Equal((ushort)403,BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(46)));
                Check.Equal(65006U,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(48)));Check.Equal((byte)20,packet.Body[52]);Check.Equal((byte)5,packet.Body[53]);
            }
        }
    }
}
