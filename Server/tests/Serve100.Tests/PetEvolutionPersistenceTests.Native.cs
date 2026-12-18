using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class PetEvolutionPersistenceTests
{
    private static async Task NativeFlow(bool mysql,bool sharedProjection=false)
    {
        const uint converter=490708136,input=10001,output=10002,filler=10003;
        const string gear="[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[free]`\n[equipment type]\n`[coat]`\n[rarity]\n4\n[minimum level]\n1\n[durability]\n25\n";
        const string source="[name]\n`Converter`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[attach type]\n`[account]`\n[stackable type]\n`[waste]` 0\n[action type]\n`[item change]`\n[/action type]\n[transformation input]\n1 10001 10002\n[/transformation input]\n[transformation output]\n1 10001 500 10002 500\n[/transformation output]\n";
        var catalog=new LocalPetEvolutionCatalog(new CommerceResourceTexts(new Dictionary<string,string>
        { ["stone.stk"]=source,["input.equ"]=gear,["output.equ"]=gear,["filler.equ"]=gear },
            new Dictionary<string,IReadOnlyDictionary<long,string>>
            {
                ["stackable"]=new Dictionary<long,string>{{converter,"stone.stk"}},
                ["equipment"]=new Dictionary<long,string>{{input,"input.equ"},{output,"output.equ"},{filler,"filler.equ"}}
            }));
        _=LocalPetEvolutionCatalog.ParseSource(converter,source,new string('A',64));
        Check.True(catalog.IsCandidate(converter));
        var bootstrap=new Bootstrap(catalog){SharedProjection=sharedProjection};await using var owner=new GameSession(8,bootstrap);
        await using var f=mysql?await QuestCinematicTests.Fixture.CreateMySql(owner.Id):await QuestCinematicTests.Fixture.Create("native-item-converter",owner.Id);
        bootstrap.Fixture=f;
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,
            LocalItemRules.All(f.Assets).Select(row=>new LocalAssetDebit(row.InstanceId,row.Count,row)).ToImmutableArray(),
            [new(catalog.GetEquipmentTemplate(filler)!,1,new(100,25)),new(catalog.GetEquipmentTemplate(input)!,1,new(101,25)),
                LocalGiftBoxRules.Grant(catalog.GetEvolution(converter)!.Source,2,DateTimeOffset.UtcNow)],new());
        await Save(seeded);
        var gap=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==filler);
        await Save(LocalAssetMutations.PlanChange(f.Account,f.Assets,[new(gap.InstanceId,1,gap)],[],new()));
        var target=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==input);
        var voucher=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==converter);
        Check.True(gap.Slot<target.Slot);
        await owner.SubmitAsync(new ObserveFrameCommand("PetEvolutionBootstrap"));
        string original=await f.ReadFactsAsync();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalPetEvolutionModule.Routes([],catalog)),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync(timeout.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=timeout.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,timeout.Token);
        byte[] body=new PacketWriter(9).U8(0).U16(target.Slot).U32(input).U16(voucher.Slot).Bytes();
        if(sharedProjection)
        {
            var run=owner.Snapshot.Get<LocalDungeonState>();
            for(ushort sequence=1;sequence<=2;sequence++)
            {
                await LocalEntryTests.Send(socket,874,body,sequence);
                Check.Bytes([0,22,0],(await LocalEntryTests.ReadExpected(socket,1,874,sequence)).Body);
                Check.Equal(original,await f.ReadFactsAsync());
                Check.True(owner.Snapshot.Active&&ReferenceEquals(run,owner.Snapshot.Get<LocalDungeonState>()));
            }
            await server.StopAsync();return;
        }
        foreach(byte[] bad in new[]{body[..8],body.Concat(new byte[]{0}).ToArray(),
            new PacketWriter(9).U8(0).U16(target.Slot).U32(filler).U16(voucher.Slot).Bytes(),
            new PacketWriter(9).U8(3).U16(target.Slot).U32(input).U16(voucher.Slot).Bytes()})
        {
            await LocalEntryTests.Send(socket,874,bad,9);
            Check.Bytes([0,22,0],(await LocalEntryTests.ReadExpected(socket,1,874,9)).Body);
            Check.Equal(original,await f.ReadFactsAsync());
        }
        await Sql(mysql?"CREATE TRIGGER reject_converter BEFORE UPDATE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='converter rollback'"
            :"CREATE TRIGGER reject_converter BEFORE UPDATE ON local_item_assets BEGIN SELECT RAISE(ABORT,'converter rollback'); END;");
        try
        {
            await LocalEntryTests.Send(socket,874,body,10);
            Check.Bytes([0,22,0],(await LocalEntryTests.ReadExpected(socket,1,874,10)).Body);
            Check.Equal(original,await f.ReadFactsAsync());
        }
        finally{await Sql("DROP TRIGGER reject_converter");}
        await Success();
        var after=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(1u,LocalItemRules.All(after).Single(row=>row.InstanceId==voucher.InstanceId).Count);
        var product=LocalItemRules.All(after).Single(row=>row.Template.TemplateId==output);
        Check.Equal(gap.Slot,product.Slot);Check.True(product.InstanceId!=target.InstanceId);
        string committed=await f.ReadFactsAsync();await Success();Check.Equal(committed,await f.ReadFactsAsync());
        await LocalEntryTests.Send(socket,874,body,12);
        Check.Bytes([0,22,0],(await LocalEntryTests.ReadExpected(socket,1,874,12)).Body);
        Check.Equal(committed,await f.ReadFactsAsync());
        await server.StopAsync();await f.Reconnect(Guid.NewGuid());
        Check.True(LocalItemRules.Same(product,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==output)));
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==voucher.InstanceId).Count);

        async Task Success()
        {
            await LocalEntryTests.Send(socket,874,body,11);
            var bag=await LocalEntryTests.Read(socket);
            Check.Equal((byte)0,bag.Class);Check.Equal((ushort)13,bag.Opcode);
            Check.Bytes([1,0,0,(byte)gap.Slot,(byte)(gap.Slot>>8)],(await LocalEntryTests.ReadExpected(socket,1,874,11)).Body);
        }
        async Task Save(LocalAssetsSnapshot planned)
        {
            using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,planned,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        async Task Sql(string sql){if(mysql)await f.ExecuteMySqlAsync(sql);else f.Sql(sql);}
    }
}
