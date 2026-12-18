using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>Independent minimal wire vectors; no DNF UI or transition business state is inferred.</summary>
internal static class TownProtocolTests
{
    // SourceDerived body only: fixed fae Regression/ClientRequests.TownChange.
    // This literal was not found byte-for-byte in the independent pcaps/logs;
    // it is deliberately not wrapped in a generated frame and called captured.
    private static readonly byte[] SourceTownChange=Convert.FromHexString("26000000005602F100052600000001000000000006");
    // Independently constructed public protocol vectors, not captured frames.
    private static readonly byte[] SyntheticRoomRequest=ProtocolTests.Sample("synthetic_C2S_room_return.bin");
    private static readonly byte[] SyntheticRoomReply=ProtocolTests.Sample("synthetic_S2C_room_return.bin");
    private static readonly byte[] SyntheticArea=ProtocolTests.Sample("synthetic_S2C_area.bin");
    private static readonly byte[] SyntheticTown=ProtocolTests.Sample("synthetic_S2C_town.bin");
    private static readonly byte[] SyntheticMotion=ProtocolTests.Sample("synthetic_C2S_motion.bin");
    private static readonly byte[] SyntheticMotionEight=ProtocolTests.Sample("synthetic_C2S_motion_eight.bin");
    private static readonly byte[] SyntheticPositionEight=ProtocolTests.Sample("synthetic_C2S_position_eight.bin");

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Dungeon native C15 result fallback opens the current selector without granting a target",NativeSelectorFallback);
        yield return("Town source-derived request21 preserves opaque6 and signed identifier boundaries",TownChangeBoundaries);
        yield return("Town native airship reserved destination decodes in its observed form", AirshipReservedDestination);
        yield return("Town native Seria Warp seq483 and497 bodies distinguish canonical kind5 and6 from opaque legacy tails",SeriaWarpRequestVectors);
        yield return("Town native36 rejection consumes resultU8 errorU16 and destinationU32U8 without launcher widening",TownChangeFailureView);
        yield return("Town synthetic complete1418 request and response retain independent CRC and no-match selector",RoomReturnVectors);
        yield return("Town source-derived1418 rejection uses legacyU8 error and one nativeU16 launcher expansion",RoomReturnFailureView);
        yield return("Town synthetic native623 complete frames parse13 axis1to9 and exact reserved tail",MotionVectors);
        yield return("Town synthetic native35 complete frame parses7 axis8 independently of stored scene direction",PositionVectors);
        yield return("Town synthetic complete23 and legacy24 consume all fields without repeated launcher widening",TownNotificationVectors);
        if(!string.IsNullOrWhiteSpace(Program.ExternalFixtures))
            yield return("External original1418 return sequence and native623 remain byte-identical to independent pcap vectors",ExternalReturnAndMotion);
    }

    private static Task NativeSelectorFallback()
    {
        // Observed run a733..., C15 sequence856 body FFFFFFFF. The matched
        // result option0 producer at4F3703A/4F37053..4F37062 sends this value
        // after reopening its selector window, rather than cancelling it.
        Check.Equal(0U,LocalDungeonPackets.ReadSelector(Convert.FromHexString("FFFFFFFF")));
        Check.Equal(0U,LocalDungeonPackets.ReadSelector(new byte[4]));
        foreach(string invalid in new[]{"FEFFFFFF","00000080","FFFFFFFF0000"})
            Check.Throws<ProtocolException>(()=>LocalDungeonPackets.ReadSelector(Convert.FromHexString(invalid)));
        return Task.CompletedTask;
    }

    private static Task TownChangeBoundaries()
    {
        var request=LocalEntryPackets.ReadTownChangeRequest(SourceTownChange);
        Check.Equal(38u,request.Town);Check.Equal((byte)0,request.Area);
        Check.Equal((ushort)598,request.X);Check.Equal((ushort)241,request.Y);Check.Equal((byte)5,request.Direction);
        Check.Equal(38u,request.PreviousTown);Check.Equal((byte)1,request.PreviousArea);
        Check.Bytes([0,0,0,0,0,6],request.OpaqueTail);
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.ReadTownChangeRequest(SourceTownChange[..20]));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.ReadTownChangeRequest([..SourceTownChange,0]));
        foreach(int offset in new[]{0,10})
        {
            foreach(uint value in new[]{0u,(uint)int.MaxValue})
            {
                byte[] body=(byte[])SourceTownChange.Clone();BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset),value);
                var parsed=LocalEntryPackets.ReadTownChangeRequest(body);
                Check.Equal(value,offset==0?parsed.Town:parsed.PreviousTown);
            }
            foreach(uint value in new[]{0x80000000u,uint.MaxValue})
            {
                byte[] body=(byte[])SourceTownChange.Clone();BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset),value);
                Check.Throws<ProtocolException>(()=>LocalEntryPackets.ReadTownChangeRequest(body));
            }
        }
        // Unknown bytes are preserved, never guessed or normalized. The DTO
        // owns its copy after the receive frame/buffer is reused.
        byte[] changed=(byte[])SourceTownChange.Clone();new byte[]{1,2,3,4,5,255}.CopyTo(changed,15);
        var retained=LocalEntryPackets.ReadTownChangeRequest(changed);changed[15]=0;
        Check.Bytes([1,2,3,4,5,255],retained.OpaqueTail);
        // Wire decoding preserves the numeric widths; real door, coordinate,
        // phase and facing validity are separately enforced by the Game owner.
        changed=(byte[])SourceTownChange.Clone();changed[4]=255;changed[9]=255;changed[14]=255;
        BinaryPrimitives.WriteUInt16LittleEndian(changed.AsSpan(5),ushort.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(changed.AsSpan(7),ushort.MaxValue);
        var widths=LocalEntryPackets.ReadTownChangeRequest(changed);
        Check.Equal(byte.MaxValue,widths.Area);Check.Equal(byte.MaxValue,widths.PreviousArea);
        Check.Equal(ushort.MaxValue,widths.X);Check.Equal(ushort.MaxValue,widths.Y);Check.Equal(byte.MaxValue,widths.Direction);
        return Task.CompletedTask;
    }

    private static Task AirshipReservedDestination()
    {
        byte[] body = Convert.FromHexString("FEFFFFFFFE00000000054C00000000000000000000");
        var request = LocalEntryPackets.ReadTownChangeRequest(body);
        Check.Equal(unchecked((uint)-2), request.Town);
        Check.Equal((byte)254, request.Area);
        Check.Equal(76u, request.PreviousTown);
        Check.Equal((byte)0, request.PreviousArea);
        return Task.CompletedTask;
    }

    private static Task SeriaWarpRequestVectors()
    {
        // Original observed body bytes: run635b7e4174e44c4ba980da2aa423aa53,
        // native seq483 (Five Tombs) and497 (Hendon training entrance).
        // The private complete capture remains outside Git. These envelopes
        // are independently synthesized, retaining the observed sequence.
        foreach(var (hex,sequence,town,area,x,y) in new (string,ushort,uint,byte,ushort,ushort)[]
        {
            ("75000000018203FF00052600000001000000000005",483,117,1,898,255),
            ("2700000000E9060D01052600000001000000000005",497,39,0,1769,269)
        })
        {
            byte[] body=Convert.FromHexString(hex),raw=new byte[34];raw[0]=1;
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(1),36);
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(3),raw.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11),sequence);body.CopyTo(raw,13);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(7),IndependentCrc(raw.AsSpan(11)));
            var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer);
            Check.Equal((byte)1,packet.Class);Check.Equal((ushort)36,packet.Opcode);Check.Equal(sequence,packet.Sequence);
            Check.Bytes(body,packet.Body);var request=LocalEntryPackets.ReadTownChangeRequest(packet.Body);
            Check.Equal(town,request.Town);Check.Equal(area,request.Area);Check.Equal(x,request.X);Check.Equal(y,request.Y);
            Check.Equal((byte)5,request.Direction);Check.Equal(38u,request.PreviousTown);Check.Equal((byte)1,request.PreviousArea);
            Check.Bytes([0,0,0,0,0,5],request.OpaqueTail);Check.Equal((byte)5,request.CanonicalSeriaWarpKind);
        }
        Check.Equal((byte)6,LocalEntryPackets.ReadTownChangeRequest(SourceTownChange).CanonicalSeriaWarpKind);
        foreach(byte kind in new byte[]{0,4,7,255})
        {
            byte[] body=(byte[])SourceTownChange.Clone();body[20]=kind;
            var request=LocalEntryPackets.ReadTownChangeRequest(body);
            Check.Equal((byte)0,request.CanonicalSeriaWarpKind);Check.Equal(kind,request.OpaqueTail[5]);
        }
        // Previous area's native U16 high byte and the opaque U32 retain their
        // bytes. A recognizable final flag cannot normalize an unknown prefix.
        foreach(int offset in new[]{15,16,17,18,19})
        {
            byte[] body=(byte[])SourceTownChange.Clone();body[offset]=1;
            var request=LocalEntryPackets.ReadTownChangeRequest(body);
            Check.Equal((byte)0,request.CanonicalSeriaWarpKind);Check.Equal((byte)1,request.OpaqueTail[offset-15]);
            Check.Equal((byte)6,request.OpaqueTail[5]);
        }
        return Task.CompletedTask;
    }

    private static Task TownChangeFailureView()
    {
        // Synthetic literals from the matched native dispatch03A41C50 and
        // opcode36 consumer033C2BE0, independently encoded from that layout.
        byte[] body=Convert.FromHexString("0000002600000003");
        Check.Bytes(body,LocalEntryPackets.TownChangeRejected(38,3));
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,36,6036,body),TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal(24,packet.Raw.Length);Check.Equal((ushort)6036,packet.Sequence);
        var view=LauncherCompatibility.ReceiveView(packet);Check.Bytes(body,view.Body);Check.Equal(0,view.Adaptations.Count);
        Check.Equal((ushort)36,view.NativeOpcode);
        var reader=new PacketReader(view.Body);Check.Equal((byte)0,reader.U8());Check.Equal((ushort)0,reader.U16());
        Check.Equal(38u,reader.U32());Check.Equal((byte)3,reader.U8());reader.End();
        Check.Bytes(Convert.FromHexString("0000002700000000"),LocalEntryPackets.TownChangeRejected(39,0));
        return Task.CompletedTask;
    }

    private static Task RoomReturnVectors()
    {
        CheckFrame(SyntheticRoomRequest,1,1418,13,3418,"1F3CEB4744D346A5A52B4F19427C954BE0D07E3253155DA0BC0D36492411D9F4");
        CheckFrame(SyntheticRoomReply,1,1418,21,4418,"00BE0AAE9D8B4A414A2B9F3BB87D5841EC7EE4AE2C55E881F049CC9958A5453B");
        var request=PacketCodec.Decode(SyntheticRoomRequest,TransportKind.Game,PacketDirection.ClientToServer);
        LocalEntryPackets.ReadRoomReturnRequest(request.Body);Check.Bytes([],request.Body);
        var reply=PacketCodec.Decode(SyntheticRoomReply,TransportKind.Game,PacketDirection.ServerToClient);
        Check.Bytes([1,255,255,255,255],reply.Body);Check.Bytes(reply.Body,LocalEntryPackets.RoomReturnAccepted());
        Check.Equal((byte)1,reply.Body[0]);Check.Equal(uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(reply.Body.AsSpan(1)));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.ReadRoomReturnRequest([0]));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.ReadRoomReturnRequest([0,0]));
        Check.Equal((ushort)1418,LocalEntryPackets.RoomReturnOpcode);
        return Task.CompletedTask;
    }

    private static Task MotionVectors()
    {
        CheckFrame(SyntheticMotion,1,623,26,3623,"A2DFF61CAB3F26EAE3450024C8B0ED402A0D50787226B42D52BB9661D4AEC26C");
        CheckFrame(SyntheticMotionEight,1,623,26,3624,"48E02B769A4FEB61F1D36FDC559A79D6A9637EF6783B67B9E9A0415F408AC59C");
        var packet=PacketCodec.Decode(SyntheticMotion,TransportKind.Game,PacketDirection.ClientToServer);
        var motion=LocalEntryPackets.ReadMotionRequest(packet.Body);
        Check.Equal((ushort)449,motion.X);Check.Equal((ushort)235,motion.Y);Check.Equal((byte)4,motion.GridDirection);
        Check.Equal((ushort)100,motion.Speed);Check.Equal((byte)3,motion.VisualState);Check.Equal((ushort)0,motion.StateParameter);
        var eight=LocalEntryPackets.ReadMotionRequest(SyntheticMotionEight[13..]);
        Check.Equal((ushort)451,eight.X);Check.Equal((ushort)232,eight.Y);Check.Equal((byte)8,eight.GridDirection);
        for(byte code=1;code<=9;code++)
        {
            byte[] body=SyntheticMotion[13..];body[4]=code;Check.Equal(code,LocalEntryPackets.ReadMotionRequest(body).GridDirection);
        }
        foreach(byte invalid in new byte[]{0,10,255})
        {
            byte[] body=SyntheticMotion[13..];body[4]=invalid;Check.Throws<ProtocolException>(()=>LocalEntryPackets.ReadMotionRequest(body));
        }
        foreach(int offset in new[]{10,11,12})
        {
            byte[] body=SyntheticMotion[13..];body[offset]=1;Check.Throws<ProtocolException>(()=>LocalEntryPackets.ReadMotionRequest(body));
        }
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.ReadMotionRequest(SyntheticMotion[13..^1]));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.ReadMotionRequest([..SyntheticMotion[13..],0]));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.ReadMotionRequest(SyntheticMotion[13..20]));
        byte[] wide=SyntheticMotion[13..];
        BinaryPrimitives.WriteUInt16LittleEndian(wide,ushort.MaxValue);BinaryPrimitives.WriteUInt16LittleEndian(wide.AsSpan(2),ushort.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(wide.AsSpan(5),ushort.MaxValue);wide[7]=6;
        BinaryPrimitives.WriteUInt16LittleEndian(wide.AsSpan(8),ushort.MaxValue);
        var boundary=LocalEntryPackets.ReadMotionRequest(wide);
        Check.Equal(ushort.MaxValue,boundary.X);Check.Equal(ushort.MaxValue,boundary.Y);Check.Equal(ushort.MaxValue,boundary.Speed);
        Check.Equal((byte)6,boundary.VisualState);Check.Equal(ushort.MaxValue,boundary.StateParameter);
        Check.Equal((ushort)623,LocalEntryPackets.MotionOpcode);
        return Task.CompletedTask;
    }

    private static Task PositionVectors()
    {
        CheckFrame(SyntheticPositionEight,1,35,20,3035,
            "294CC1201FF51497849E7DD9E5066EDBD10C80F1B8673DC77FE26F321ACF306C");
        var packet=PacketCodec.Decode(SyntheticPositionEight,TransportKind.Game,PacketDirection.ClientToServer);
        Check.Bytes(Convert.FromHexString("6E02C300086400"),packet.Body);
        var position=LocalEntryPackets.ReadPositionRequest(packet.Body);
        Check.Equal((ushort)622,position.X);Check.Equal((ushort)195,position.Y);
        Check.Equal((byte)8,position.GridDirection);Check.Equal((ushort)100,position.Speed);
        for(byte code=1;code<=9;code++)
        {
            byte[] body=SyntheticPositionEight[13..];body[4]=code;
            Check.Equal(code,LocalEntryPackets.ReadPositionRequest(body).GridDirection);
        }
        foreach(byte invalid in new byte[]{0,10,255})
        {
            byte[] body=SyntheticPositionEight[13..];body[4]=invalid;
            Check.Throws<ProtocolException>(()=>LocalEntryPackets.ReadPositionRequest(body));
        }
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.ReadPositionRequest(SyntheticPositionEight[13..^1]));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.ReadPositionRequest([..SyntheticPositionEight[13..],0]));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.ReadPositionRequest(SyntheticMotion[13..]));
        byte[] wide=SyntheticPositionEight[13..];
        BinaryPrimitives.WriteUInt16LittleEndian(wide,ushort.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(wide.AsSpan(2),ushort.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(wide.AsSpan(5),ushort.MaxValue);
        var boundary=LocalEntryPackets.ReadPositionRequest(wide);
        Check.Equal(ushort.MaxValue,boundary.X);Check.Equal(ushort.MaxValue,boundary.Y);Check.Equal(ushort.MaxValue,boundary.Speed);
        // Protocol preserves the input grid; the Game regression independently
        // verifies actual XY/speed save without copying grid8 into sceneDirection.
        // The fixed fae report saved XY only and did not use byte4 as facing.
        return Task.CompletedTask;
    }

    private static Task RoomReturnFailureView()
    {
        // SourceDerived: fae GameHandler catches1418 and GameSession.Fail
        // writes00/00; native033B4E47 rejects result0 without reading selector.
        // No independently captured1418 failure was found. The envelope is
        // synthesized here with the independent bitwise CRC, not represented
        // as an original client/pcap sample or persistence failure result.
        byte[] raw=new byte[18];raw[0]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(1),1418);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(3),raw.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(7),IndependentCrc(raw.AsSpan(11)));
        var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
        Check.Bytes([0,0],packet.Body);Check.Bytes(packet.Body,LocalEntryPackets.Failure(0));
        var native=LauncherCompatibility.ReceiveView(packet);
        Check.Equal((ushort)1418,native.NativeOpcode);Check.Bytes([0,0,0],native.Body);
        Check.Equal(1,native.Adaptations.Count);Check.Equal("LegacyFailureErrorU8ToU16",native.Adaptations[0]);
        var result=LauncherCompatibility.WireResult(packet);Check.Equal((byte)0,result.Result);Check.Equal((ushort?)0,result.Error);
        // A server-written native three-byte failure must remain unchanged;
        // this guards against a second expansion while preserving raw input.
        byte[] nativeRaw=new byte[19];raw.AsSpan(0,16).CopyTo(nativeRaw);
        BinaryPrimitives.WriteInt32LittleEndian(nativeRaw.AsSpan(3),nativeRaw.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(nativeRaw.AsSpan(7),IndependentCrc(nativeRaw.AsSpan(11)));
        var alreadyNative=LauncherCompatibility.ReceiveView(PacketCodec.Decode(nativeRaw,TransportKind.Game,PacketDirection.ServerToClient));
        Check.Bytes([0,0,0],alreadyNative.Body);Check.Equal(0,alreadyNative.Adaptations.Count);
        Check.Bytes([0,0],packet.Body);
        return Task.CompletedTask;
    }

    private static Task TownNotificationVectors()
    {
        CheckFrame(SyntheticArea,0,23,29,4023,"54E1E53607219F208328943084A22ECB7DC014CB4E4A02F3B702F0413F32EF62");
        CheckFrame(SyntheticTown,0,24,28,4024,"81423DA0213A9C033F89E0014372F4B720A1D80245B8C9A4358BECE4C5619EB7");
        var area=PacketCodec.Decode(SyntheticArea,TransportKind.Game,PacketDirection.ServerToClient);
        var town=PacketCodec.Decode(SyntheticTown,TransportKind.Game,PacketDirection.ServerToClient);
        ReadArea(area.Body,55,38,2,184,333,5,0);ReadTown(town.Body,55,38,2,184,333,5,0);
        // Synthetic identity, coordinates and return point are regression constants;
        // it is not the empty local database's source/resource38/0 fallback.
        var character=new LocalCharacterView(55,"TESTER",0,1,0,1,new byte[92],true,38,2,184,333,5,0);
        Check.Bytes(area.Body,LocalEntryPackets.Area(character));Check.Bytes(town.Body,LocalEntryPackets.Town(character));
        var width=character with {Id=65535,Town=255,Area=255,X=32767,Y=32767,Direction=7,AreaState=255};
        ReadArea(LocalEntryPackets.Area(width),65535,255,255,32767,32767,7,255);
        ReadTown(LocalEntryPackets.Town(width),65535,255,255,32767,32767,7,255);
        Check.Equal(LocalEntryPackets.FatigueOpcode,LocalEntryPackets.TownChangeOpcode); // Same opcode, opposite direction/meaning.
        return Task.CompletedTask;
    }
    private static void ReadArea(byte[] body,ushort id,uint town,byte area,ushort x,ushort y,byte direction,byte state)
    {
        Check.Equal(13,body.Length);Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(body));
        Check.Equal(town,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(2)));Check.Equal(area,body[6]);
        Check.Equal(x,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(7)));Check.Equal(y,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(9)));
        Check.Equal(direction,body[11]);Check.Equal(state,body[12]);
    }
    private static void ReadTown(byte[] body,ushort id,byte town,byte area,ushort x,ushort y,byte direction,byte state)
    {
        Check.Equal(12,body.Length);Check.Equal(town,body[0]);Check.Equal(area,body[1]);
        Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2)));Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(4)));
        Check.Equal(x,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(6)));Check.Equal(y,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(8)));
        Check.Equal(direction,body[10]);Check.Equal(state,body[11]);
    }

    private static Task ExternalReturnAndMotion()
    {
        using var retry=EvidenceTests.Json("retry-decoded-frames.json");
        var rows=retry.RootElement.EnumerateArray().ToArray();
        foreach(var (pcap,expected) in new[]{(674,"B92D06DD8D0142FD61D3C531AFA2895D807A3CEB517290AC17158A185AA599D1"),(726,"2AADCC97249D6F4075394A44DB5686415E06CBC718FD2E4A7E7A9D8C1B80AC31"),(728,"C1407FB9B4C00B044949161EE20050B50D5517C63D306A04B4FEDAE36976C134"),(730,"C3640AF0E89FCF7CD1B8EBA7AE3AA3A8B78E4B592516CFA146AA461E22D44B64"),(732,"16CB6E44019BB751CC32DCD43FA8D33AD9107F360C36E54A3ABD14CC09CC3BBF")})
        {
            var row=rows.Single(r=>r.GetProperty("pcap_packets").EnumerateArray().Any(x=>x.GetInt32()==pcap));
            Check.Equal(1,row.GetProperty("tcp_stream").GetInt32());
            byte[] raw=Convert.FromHexString(row.GetProperty("frame").GetString()!);Check.Equal(expected,Convert.ToHexString(SHA256.HashData(raw)));
            Check.Equal(BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(7)),IndependentCrc(raw.AsSpan(11)));
        }
        int start=Array.FindIndex(rows,r=>r.GetProperty("pcap_packets").EnumerateArray().Any(x=>x.GetInt32()==726));
        Check.True(start>=0 && start+3<rows.Length);
        int offset=rows[start].GetProperty("stream_offset").GetInt32();
        Check.Equal(19778,offset); // C2S/S2C streams have separate offsets.
        var replies=new[]{"C1407FB9B4C00B044949161EE20050B50D5517C63D306A04B4FEDAE36976C134","C3640AF0E89FCF7CD1B8EBA7AE3AA3A8B78E4B592516CFA146AA461E22D44B64","16CB6E44019BB751CC32DCD43FA8D33AD9107F360C36E54A3ABD14CC09CC3BBF"};
        int responseOffset=30902;
        for(int index=0;index<replies.Length;index++)
        {
            JsonElement row=rows[start+index+1];Check.Equal("S2C",row.GetProperty("direction").GetString()!);
            Check.Equal(responseOffset,row.GetProperty("stream_offset").GetInt32());
            byte[] response=Convert.FromHexString(row.GetProperty("frame").GetString()!);
            Check.Equal(replies[index],Convert.ToHexString(SHA256.HashData(response)));
            responseOffset+=response.Length;
        }
        return Task.CompletedTask;
    }

    private static void CheckFrame(byte[] raw,byte kind,ushort opcode,int length,ushort sequence,string sha)
    {
        Check.Equal(sha,Convert.ToHexString(SHA256.HashData(raw)));Check.Equal(length,raw.Length);Check.Equal(kind,raw[0]);
        Check.Equal(opcode,BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(1)));
        Check.Equal(length,BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(3)));Check.Equal(sequence,BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(11)));
        Check.Equal(BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(7)),IndependentCrc(raw.AsSpan(11)));
    }
    private static uint IndependentCrc(ReadOnlySpan<byte> bytes)
    {
        uint value=uint.MaxValue;
        foreach(byte current in bytes)
        {
            value^=current;
            for(int bit=0;bit<8;bit++)value=(value>>1)^((value&1)!=0?0x4DB89129u:0u);
        }
        return ~value;
    }
}
