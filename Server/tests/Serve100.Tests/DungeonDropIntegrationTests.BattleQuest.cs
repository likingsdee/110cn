using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    private sealed class BattleDirectory:ILocalQuestCatalog
    {
        private readonly ImmutableArray<LocalQuestDefinition> _rows;
        private readonly Dictionary<ushort,LocalQuestDefinition> _byId;
        public int ManualScans {get;private set;}
        public BattleDirectory()
        {
            var hunt=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc) with
                {Kind=LocalQuestKind.HuntEnemy,Data=[3,0,101,1,3]};
            _rows=[hunt,hunt with {Id=9000},..Enumerable.Range(200,128).Select(id=>hunt with {Id=(ushort)id,Required=[[9000]]})];
            _byId=_rows.ToDictionary(q=>q.Id);
        }
        public ImmutableArray<LocalQuestDefinition> All=>_rows;
        public ImmutableArray<LocalQuestDefinition> ManualCandidates {get {ManualScans++;return _rows;}}
        public LocalQuestDefinition? Get(ushort id)=>_byId.GetValueOrDefault(id);
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;
    }
    private static async Task BattleQuestProjectionTcp()
    {
        var catalog=new BattleDirectory();
        var room=new LocalDungeonRoom(0,0,100,Enumerable.Repeat(new LocalDungeonMonster(101,5,0),4).ToImmutableArray());
        var definition=new LocalDungeonDefinition(3,1,0,1,0,room){Rooms=[new(1,0,101,[new(103,5,3)])],ResourceHash=Hash};
        await using var f=await Fixture.Create(definition:definition,questCatalog:catalog);using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"BATTLECACHE",2);await SelectTown(f,socket,id,3);
        Check.Equal("Accepted",(await f.Owner.SubmitAsync(new LocalQuestAcceptCommand(100),f.Token)).Status);
        await Enter(f,socket,id,6);int firstScans=-1;byte[]? manual=null,cleared=null;
        for(int index=0;index<3;index++)
        {
            ushort sequence=(ushort)(20+index);
            await Kill(socket,Death((ushort)(402+index),id),sequence,(ulong)(10*(index+1)));
            var active=(await LocalEntryTests.ReadExpected(socket,0,561,sequence)).Body;
            var expected=new byte[10];expected[0]=1;expected[4]=100;
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(6),(uint)(2-index));Check.Bytes(expected,active);
            var currentManual=(await LocalEntryTests.ReadExpected(socket,0,21,sequence)).Body;
            var currentCleared=(await LocalEntryTests.ReadExpected(socket,0,356,0)).Body;
            if(index==0){firstScans=catalog.ManualScans;manual=currentManual;cleared=currentCleared;}
            else {Check.Equal(firstScans,catalog.ManualScans);Check.Bytes(manual!,currentManual);Check.Bytes(cleared!,currentCleared);}
            Check.Equal((uint)(2-index),f.Character.Gameplay.Quests.Active[100].Remaining.Single());
        }
        await Barrier(socket,24);
        var cold=await f.ColdStoreAsync();var stored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        Check.Equal(0U,stored.Selected!.Gameplay.Quests.Active[100].Remaining.Single());
        Check.Equal(3,stored.Selected.Gameplay.Quests.Active[100].Receipts.Count);
    }
}
