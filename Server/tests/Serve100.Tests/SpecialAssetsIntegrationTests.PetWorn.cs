using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class SpecialAssetsIntegrationTests
{
    private static async Task PetWornTcp()
    {
        string folder=Path.Combine(Program.Work,"pet-worn-tcp");Directory.CreateDirectory(folder);await using var path=await CommerceTestDatabase.CreateAsync();
        var seed=await Seed(path);var first=seed.Items.Single(x=>x.Pet is not null);byte[] core=first.Core153.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),201);BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),2);
        var second=first with {InstanceId=Guid.NewGuid(),Template=first.Template with {TemplateId=201},Slot=1,Core153=core.ToImmutableArray(),
            Pet=first.Pet! with {DetailId=Guid.NewGuid(),NativeSerial=2,Name="SECOND"}};
        // Independent offline synthetic fixture. No running player database is used.
        WriteSpecialSeed(path,profile=>profile with {SpecialAssets=seed with {Items=seed.Items.Add(second)}});
        static byte[] Request(byte from,ushort slot,uint template,byte to,ushort destination,uint target=0)=>new PacketWriter()
            .U8(from).U16(slot).U32(template).U32(1).U8(to).U16(destination).U32(target).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
        static void Worn(WirePacket packet,uint template,uint serial)
        {
            Check.Equal(156,packet.Body.Length);Check.Bytes([3,1,0,26,0],packet.Body[..5]);
            Check.Equal(template,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(5)));
            Check.Equal(serial,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(9)));
            Check.Equal(template==uint.MaxValue?0:-1,BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(25)));
        }
        static void ActorPet(WirePacket packet,uint template,uint serial)
        {
            Check.True(packet.Body[0] is 1 or 3);int at=packet.Body[0]==1?129:121;int count=packet.Body[at-1];bool found=false;
            for(int i=0;i<count;i++)
            {
                byte slot=packet.Body[at];int length=slot==26?60:slot<=11?69:56;
                if(slot==26)
                {
                    Check.True(!found);found=true;Check.Equal(template,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(at+1)));
                    Check.Equal(serial,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(at+5)));
                    Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(at+24)));
                }
                at+=length;
            }
            Check.Equal(template!=uint.MaxValue,found);
        }
        static async Task Updated(Socket socket,ushort sequence,uint template,uint serial)
        {
            await Expected(socket,1,19,sequence);await Expected(socket,0,13,sequence);ActorPet(await Expected(socket,0,2,sequence),template,serial);
            await Expected(socket,0,13,sequence);await Expected(socket,0,14,sequence);
            Worn(await Expected(socket,0,14,sequence),template,serial);
            await Expected(socket,0,105,sequence);await Expected(socket,0,2,sequence);
        }
        await using(var fixture=await Fixture.Create(folder,path))
        {
            using var socket=await fixture.Open();var entry=await Enter(socket);
            Worn(entry.Single(x=>x.Opcode==14&&x.Body.Length==156),uint.MaxValue,0);
            await Send(socket,19,Request(7,0,200,3,26),90);await Updated(socket,90,200,first.Pet!.NativeSerial);
            // The observed broken UI sent an empty target despite an equipped pet. It must stay rejected.
            long revision=fixture.Account.Selected!.Revision;
            await Send(socket,19,Request(7,1,201,3,26),91);Check.Bytes(LocalAssetsPackets.MoveRejected(7,3),(await Expected(socket,1,19,91)).Body);
            Check.Equal(revision,fixture.Account.Selected.Revision);
            await Send(socket,19,Request(7,1,201,3,26,200),92);await Updated(socket,92,201,2);
            var wornView=Serve100.Host.LocalEntryModule.View(fixture.Account.Selected!);
            Check.True(wornView.Pet is {TownDisplay:true,RemainingSeconds:-1});
            Check.True(LocalEntryPackets.Mode0(wornView).AsSpan().IndexOf("SECOND"u8)>=0);
            var rows=fixture.Account.Selected.Gameplay.SpecialAssets.Items;
            Check.True(LocalSpecialAssetsRules.Same(first with {Slot=1},rows.Single(x=>x.InstanceId==first.InstanceId)));
            Check.True(LocalSpecialAssetsRules.Same(second with {Location=3,Slot=26},rows.Single(x=>x.InstanceId==second.InstanceId)));
        }
        await using(var restarted=await Fixture.Create(folder,path))
        {
            using var socket=await restarted.Open();var entry=await Enter(socket);
            Worn(entry.Single(x=>x.Opcode==14&&x.Body.Length==156),201,2);
            var ready=entry.Single(x=>x is {Class:0,Opcode:2,Sequence:12});
            Check.Equal((byte)1,ready.Body[0]);ActorPet(ready,201,2);
            await Send(socket,19,Request(3,26,201,7,0),93);await Updated(socket,93,uint.MaxValue,0);
            Check.True(Serve100.Host.LocalEntryModule.View(restarted.Account.Selected!).Pet is null);
            var rows=restarted.Account.Selected!.Gameplay.SpecialAssets.Items;
            Check.True(LocalSpecialAssetsRules.Same(second with {Slot=0},rows.Single(x=>x.InstanceId==second.InstanceId)));
            Check.True(LocalSpecialAssetsRules.Same(first with {Slot=1},rows.Single(x=>x.InstanceId==first.InstanceId)));
        }
    }
}
