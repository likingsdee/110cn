using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class ExpertJobTutorialQuestTests
{
    private static async Task TeachingTcp()
    {
        using var r=new Resources(teaching:true);var commerce=new LocalCommerceCatalog(r.Provider);commerce.Prepare();commerce.PreheatItems([18400]);
        r.Expert.PrepareDisassembly([18400]);var equipment=new LocalEquipmentCraftCatalog(r.Provider,commerce);
        equipment.Prepare([18400,3619,r.Expert.FindCard(3619)!.BeadId]);
        foreach(var row in TeachingRows)
        {
            var boot=new Boot();await using var owner=new GameSession(8,boot);
            await using var f=await QuestCinematicTests.Fixture.CreateMySql(owner.Id,catalog:r.Quests);await PrepareTeaching(f,r,row.Job);
            var request=await TeachingRequest(f,r,row.Job,50);
            // Plenty for a real probabilistic enchant retry, without replacing its rate table.
            if(row.Job==1)
            {
                await Grant(f,r,3619,20);
                foreach(var material in r.Expert.FindRecipe(request.Recipe)!.Materials)await Grant(f,r,material.ItemId,material.Count*20);
            }
            else if(row.Job==3)await Grant(f,r,18400,1);
            else foreach(var material in r.Expert.FindRecipe(request.Recipe)!.Materials)await Grant(f,r,material.ItemId,material.Count);
            boot.Fixture=f;boot.Inner=new LocalExpertJobExecutor(f.AssetsStore,r.Expert,r.Items,equipment,commerce,Executor(f,r),
                ()=>DateTimeOffset.FromUnixTimeSeconds(ExpertJobOperationTests.Now));
            await owner.SubmitAsync(new ObserveFrameCommand("SyntheticTutorialBoot"));
            using var entry=new LocalEntryModule(f.EntryStore,[],()=>0);var questModule=new LocalQuestsModule(r.Quests,LocalAssetsModule.ProjectGameplayAsync);
            var routes=LocalExpertJobModule.Routes(questModule.Routes(entry.Routes()),r.Expert,quests:r.Quests);
            var sink=new MemorySink();await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
                new RouteRegistry(routes),sink,NullLogger.Instance,()=>owner);
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));await server.StartAsync(deadline.Token);
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};using var cancel=deadline.Token.Register(socket.Dispose);
            await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);ushort sequence=40;
            await LocalEntryTests.Send(socket,33,new PacketWriter().U16(33).U16(row.Id).U8(0).U8(0).Bytes(),sequence);
            Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,1,33,sequence)).Body[0]);
            await Perform(41);ushort action=sequence;f.Sync(owner);Check.Equal(0u,f.Account.Selected!.Gameplay.Quests.Active[row.Id].Remaining[0]);
            string paid=await f.ReadFactsAsync();await LocalEntryTests.Send(socket,Opcode(),Body(),action);
            Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,1,Opcode(),action)).Body[0]);Check.Equal(paid,await f.ReadFactsAsync());
            sequence++;await LocalEntryTests.Send(socket,32,new PacketWriter().U16(32).U16(row.Id).Bytes(),sequence);
            Check.Bytes(LocalQuestsPackets.Abandoned(row.Id),(await LocalEntryTests.ReadExpected(socket,1,32,sequence)).Body);await Projection(0,0);
            sequence++;await LocalEntryTests.Send(socket,31,new PacketWriter().U16(31).U16(row.Id).Bytes(),sequence);
            Check.Bytes(LocalQuestsPackets.Accepted(row.Id,1,[]),(await LocalEntryTests.ReadExpected(socket,1,31,sequence)).Body);await Projection(row.Id,1);
            paid=await f.ReadFactsAsync();await LocalEntryTests.Send(socket,Opcode(),Body(),action);
            Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,1,Opcode(),action)).Body[0]);Check.Equal(paid,await f.ReadFactsAsync());
            await Perform(checked((ushort)(sequence+1)));sequence++;
            await LocalEntryTests.Send(socket,34,new PacketWriter().U16(34).U16(row.Id).U16(ushort.MaxValue).U16(1).U16(ushort.MaxValue).Bytes(),sequence);
            Check.Bytes(LocalQuestsPackets.Completed(row.Id,0),(await LocalEntryTests.ReadExpected(socket,1,34,sequence)).Body);await Projection(0,0);
            bool tail=false;for(int i=0;i<32;i++){var frame=await LocalEntryTests.Read(socket);if(frame.Opcode==13&&frame.Body.AsSpan().SequenceEqual(new byte[]{48,0,0})){tail=true;break;}}
            Check.True(tail);f.Sync(owner);Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[row.Id]);await server.StopAsync();
            await f.Reconnect(Guid.NewGuid());Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[row.Id]);
            ushort Opcode()=>row.Job switch {1=>593,3=>235,_=>238};
            byte[] Body()
            {
                var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;var character=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
                if(row.Job==1)return new PacketWriter().U16(character.Id).U32(request.Recipe).U8(2).U8(0)
                    .U16(LocalItemRules.All(assets).First(item=>item.Location==0&&item.Template.TemplateId==18400).Slot).U8(0)
                    .U16(LocalItemRules.All(assets).First(item=>item.Location==0&&item.Template.TemplateId==3619).Slot).Bytes();
                if(row.Job==3)return new PacketWriter().U16(character.Id).U8(0).U8(1)
                    .U16(LocalItemRules.All(assets).First(item=>item.Location==0&&item.Template.TemplateId==18400).Slot).Bytes();
                return new PacketWriter().U32(request.Recipe).U16(1).U16(ushort.MaxValue).Bytes();
            }
            async Task Perform(ushort start)
            {
                bool success=false;
                for(ushort attempt=0;attempt<20;attempt++)
                {
                    sequence=checked((ushort)(start+attempt));await LocalEntryTests.Send(socket,Opcode(),Body(),sequence);
                    bool ack=false,info=false;
                    for(int i=0;i<40&&!(ack&&info);i++)
                    {
                        var frame=await LocalEntryTests.Read(socket);Check.Equal(sequence,frame.Sequence);
                        if(frame.Class==1&&frame.Opcode==Opcode()){ack=true;Check.True(frame.Body[0]==1,string.Join(" | ",sink.Traces.Where(trace=>trace.Outcome.Contains("Expert",StringComparison.Ordinal)).Select(trace=>trace.Outcome+":"+trace.Detail)));}
                        if(frame.Class==0&&frame.Opcode==205)info=true;
                    }
                    Check.True(ack&&info);var current=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
                    if(current.Gameplay.Quests.Active[row.Id].Remaining[0]==0){await Projection(row.Id,0);success=true;break;}
                    Check.Equal((byte)1,row.Job); // Only the actual enchanter rate can fail this starting recipe.
                }
                Check.True(success,"Actual teaching action did not succeed within the bounded retry");
            }
            async Task Projection(ushort active,uint remaining)
            {
                var wire=(await LocalEntryTests.ReadExpected(socket,0,561,sequence)).Body;
                Check.Bytes(LocalQuestsPackets.Active(active==0?[]:[new(active,remaining)]),wire);
                var manual=await LocalEntryTests.ReadExpected(socket,0,21,sequence);
                Check.Bytes(LocalQuestsPackets.Available(100,active!=0?[active]:owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Quests.Cleared.GetValueOrDefault(row.Id)==0?[row.Id]:[]),manual.Body);
                var flags=await LocalEntryTests.Read(socket);Check.Equal((ushort)356,flags.Opcode);Check.True(flags.Compressed);
                var bytes=Compression.Expand(flags.Body);Check.Equal(30000u,BinaryPrimitives.ReadUInt32LittleEndian(bytes));
                Check.Equal(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Quests.Cleared.GetValueOrDefault(row.Id),bytes[4+row.Id]);
            }
        }
    }
}
