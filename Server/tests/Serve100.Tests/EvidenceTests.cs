using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EvidenceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("External Fixture hashes and raw pcap correspondence",()=>Run(FixtureIdentity));
        yield return ("External 1018 captured application frames: headers CRC marker fields",()=>Run(Replay));
        yield return ("External Real streams replayed as split and combined TCP bytes",()=>Run(SplitMerge));
        yield return ("External Truncated streams, invalid lengths and buffer budgets",()=>Run(Boundaries));
        yield return ("External Wrong CRC and invalid marker rejected",()=>Run(CrcAndMarker));
        yield return ("External Captured zlib, truncation and expansion limit",()=>Run(Zlib));
        yield return ("External Captured channel AES ECB after zlib",()=>Run(Channel));
        yield return ("External 18 independent verification tails and corruption",()=>Run(Tails));
        yield return ("External Independent field and DTO values with bounds",()=>Run(Fields));
        yield return ("External Launcher wire replies and native dispatch view remain distinct",()=>Run(LauncherReplies));
    }
    private static Task Run(Action action){action();return Task.CompletedTask;}
    private static string EvidenceRoot => string.IsNullOrWhiteSpace(Program.ExternalFixtures)
        ? throw new InvalidOperationException("External evidence requires an explicit --evidence-root") : Program.ExternalFixtures;
    internal static string FixturePath(string root,string name)
    {
        if(string.IsNullOrWhiteSpace(name) || Path.IsPathRooted(name) || Path.GetFileName(name)!=name
            || name is "." or ".." || name.Contains(':') || name.Contains('/') || name.Contains('\\'))
            throw new ArgumentException("External fixture name must be a single relative filename",nameof(name));
        return Path.Combine(Path.GetFullPath(root),name);
    }
    internal static byte[] Sample(string name)=>File.ReadAllBytes(FixturePath(EvidenceRoot,name));
    internal static JsonDocument Json(string name)=>JsonDocument.Parse(Sample(name));
    private static void FixtureIdentity()
    {
        // Pin the independent manifest itself before trusting the hashes inside.
        // Changing external files and their manifest together must still fail.
        Check.Equal("3E4EAC61A2B99FF50DDD435C972A66EA0EE30EAE8619660617708CD285B0962D",
            Convert.ToHexString(SHA256.HashData(Sample("fixture-manifest.json"))));
        using var hashes=Json("fixture-manifest.json");
        Check.Equal(32,hashes.RootElement.GetArrayLength());
        foreach(var v in hashes.RootElement.EnumerateArray())
            Check.Equal(v.GetProperty("sha256").GetString(),Convert.ToHexString(SHA256.HashData(Sample(v.GetProperty("path").GetString()!))));
        using var index=Json("samples-index.json");
        var packets=PcapPayloads(Sample("retry-client-20261008.pcapng"));
        foreach(var sample in index.RootElement.GetProperty("retry").EnumerateArray())
        {
            byte[] bin=Sample(Path.GetFileName(sample.GetProperty("sample_file").GetString()!));
            var collected=sample.GetProperty("pcap_packets").EnumerateArray().SelectMany(n=>packets[n.GetInt32()]).ToArray();
            // Selected captures contain one application frame per contributing payload; verify against pcap, not encoder output.
            Check.True(collected.AsSpan().IndexOf(bin)>=0,"Sample not found in raw pcap payload");
            Check.Bytes(Convert.FromHexString(sample.GetProperty("frame").GetString()!),bin);
        }
        PublicProvenance(packets);
    }

    private static void PublicProvenance(Dictionary<int,byte[]> packets)
    {
        using var published=ProtocolTests.PublicJson();
        var root=published.RootElement;
        foreach(var capture in root.GetProperty("Captures").EnumerateArray())
            Check.Equal(capture.GetProperty("Sha256").GetString(),Convert.ToHexString(SHA256.HashData(Sample(capture.GetProperty("FileName").GetString()!))));
        using var decoded=Json("retry-decoded-frames.json");
        foreach(var item in root.GetProperty("Samples").EnumerateArray())
        {
            string origin=item.GetProperty("Origin").GetString()!;
            var provenance=item.GetProperty("Provenance");
            if(origin=="RealMinimal")
            {
                byte[] raw=Convert.FromHexString(item.GetProperty("FrameHex").GetString()!);
                var packetNumbers=provenance.GetProperty("PacketNumbers").EnumerateArray().Select(x=>x.GetInt32()).ToArray();
                var collected=packetNumbers.SelectMany(n=>packets[n]).ToArray();
                Check.True(collected.AsSpan().IndexOf(raw)>=0,"Public minimal frame must occur in the anchored original pcap");
                Check.Equal(provenance.GetProperty("SourceFrameSha256").GetString(),Convert.ToHexString(SHA256.HashData(raw)));
                Check.True(decoded.RootElement.EnumerateArray().Any(x=>x.GetProperty("direction").GetString()==item.GetProperty("Direction").GetString()
                    && x.GetProperty("stream_offset").GetInt32()==provenance.GetProperty("StreamOffset").GetInt32()
                    && x.GetProperty("pcap_packets").EnumerateArray().Select(n=>n.GetInt32()).SequenceEqual(packetNumbers)
                    && x.GetProperty("frame").GetString()!.Equals(item.GetProperty("FrameHex").GetString(),StringComparison.OrdinalIgnoreCase)),
                    "Public minimal frame locator must match independently decoded capture metadata");
            }
            else if(origin=="DerivedSanitized")
            {
                byte[] raw=Sample(provenance.GetProperty("SourceSampleName").GetString()!);
                Check.Equal(provenance.GetProperty("SourceFrameSha256").GetString(),Convert.ToHexString(SHA256.HashData(raw)));
                Check.Equal(item.GetProperty("Class").GetByte(),raw[0]);
                Check.Equal(item.GetProperty("Opcode").GetUInt16(),BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(1)));
                Check.True(provenance.GetProperty("NoOriginalBusinessValues").GetBoolean());
            }
        }
    }

    private static Dictionary<int,byte[]> PcapPayloads(byte[] pcap)
    {
        var payloads=new Dictionary<int,byte[]>();int packet=0;
        for(int offset=0;offset<pcap.Length;)
        {
            uint type=BinaryPrimitives.ReadUInt32LittleEndian(pcap.AsSpan(offset));
            int length=BinaryPrimitives.ReadInt32LittleEndian(pcap.AsSpan(offset+4));
            Check.True(length>=12 && offset+length<=pcap.Length,"pcapng block invalid");
            Check.Equal(length,BinaryPrimitives.ReadInt32LittleEndian(pcap.AsSpan(offset+length-4)));
            if(type==6)
            {
                packet++;int captured=BinaryPrimitives.ReadInt32LittleEndian(pcap.AsSpan(offset+20));
                var data=pcap.AsSpan(offset+28,captured);int ip=4; // Npcap loopback LINKTYPE_NULL, verified capture interface.
                Check.True(data.Length>=ip+20 && data[ip]>>4==4,"Expected IPv4 loopback pcap");
                int tcp=ip+(data[ip]&15)*4;
                Check.Equal((byte)6,data[ip+9]);
                int start=tcp+(data[tcp+12]>>4)*4;
                int end=ip+BinaryPrimitives.ReadUInt16BigEndian(data[(ip+2)..]);
                Check.True(start<=end && end<=data.Length);payloads[packet]=data[start..end].ToArray();
            }
            offset+=length;
        }
        return payloads;
    }
    private static void Replay()
    {
        int total=0,ordinary=0,compressed=0,channel=0;
        foreach(string name in new[]{"first-decoded-frames.json","retry-decoded-frames.json"})
        {
            using var rows=Json(name);
            foreach(var row in rows.RootElement.EnumerateArray())
            {
                var direction=row.GetProperty("direction").GetString()=="C2S"?PacketDirection.ClientToServer:PacketDirection.ServerToClient;
                var kind=row.GetProperty("port").GetInt32()==7001?TransportKind.Channel:TransportKind.Game;
                byte[] raw=Convert.FromHexString(row.GetProperty("frame").GetString()!);
                var p=PacketCodec.Decode(raw,kind,direction);total++;
                Check.Equal(row.GetProperty("opcode").GetUInt16(),p.Opcode);
                Check.Equal(row.GetProperty("total_length").GetInt32(),p.Raw.Length);
                Check.Bytes(Convert.FromHexString(row.GetProperty("body").GetString()!),p.Body);
                if(kind==TransportKind.Channel) {channel++;continue;}
                Check.Equal(row.GetProperty("class").GetByte(),p.Class);Check.Equal(row.GetProperty("sequence").GetUInt16(),p.Sequence);
                if(p.Compressed){compressed++;Check.Bytes(Convert.FromHexString(row.GetProperty("decompressed_body").GetString()!),Compression.Expand(p.Body));}
                else{ordinary++;Check.True(row.GetProperty("crc_valid").GetBoolean());}
            }
        }
        Check.Equal(1018,total);Check.Equal(1005,ordinary);Check.Equal(7,compressed);Check.Equal(6,channel);
    }
    private static void SplitMerge()
    {
        using var doc=Json("retry-decoded-frames.json");
        foreach(var group in doc.RootElement.EnumerateArray().GroupBy(x=>(x.GetProperty("port").GetInt32(),x.GetProperty("direction").GetString())))
        {
            var expected=group.OrderBy(x=>x.GetProperty("stream_offset").GetInt32()).Select(x=>Convert.FromHexString(x.GetProperty("frame").GetString()!)).ToArray();
            var all=expected.SelectMany(x=>x).ToArray();
            foreach(int size in new[]{1,7,13,8192})
            {
                var acc=new FrameAccumulator(group.Key.Item1==7001?TransportKind.Channel:TransportKind.Game,
                    group.Key.Item2=="C2S"?PacketDirection.ClientToServer:PacketDirection.ServerToClient);
                var actual=new List<byte[]>();
                for(int i=0;i<all.Length;i+=size)actual.AddRange(acc.Push(all.AsSpan(i,Math.Min(size,all.Length-i))));
                acc.Complete();Check.Equal(expected.Length,actual.Count);
                for(int i=0;i<expected.Length;i++)Check.Bytes(expected[i],actual[i]);
            }
        }
    }
    private static void Boundaries()
    {
        byte[] raw=Sample("retry_pcap0152_C2S_op4.bin");
        var partial=new FrameAccumulator(TransportKind.Game,PacketDirection.ClientToServer);partial.Push(raw.AsSpan(0,raw.Length-1));Check.Throws<ProtocolException>(partial.Complete);
        foreach(int length in new[]{-1,0,12,1048577,int.MaxValue})
        {var bad=(byte[])raw.Clone();BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(3),length);var acc=new FrameAccumulator(TransportKind.Game,PacketDirection.ClientToServer);Check.Throws<ProtocolException>(()=>acc.Push(bad));}
        Check.Throws<ProtocolException>(()=>PacketCodec.Decode(raw.AsSpan(0,12),TransportKind.Game,PacketDirection.ClientToServer));
        var budget=new FrameAccumulator(TransportKind.Game,PacketDirection.ClientToServer,64,16);
        Check.Equal(80,budget.Capacity);Check.Throws<ProtocolException>(()=>budget.Push(new byte[17]));
        var ch=new byte[11];ch[10]=1;BinaryPrimitives.WriteInt32LittleEndian(ch.AsSpan(2),4097);
        Check.Throws<ProtocolException>(()=>PacketCodec.Decode(ch,TransportKind.Channel,PacketDirection.ClientToServer));
    }
    private static void CrcAndMarker()
    {
        var raw=Sample("retry_pcap0692_C2S_op19.bin");raw[^1]^=1;
        Check.Throws<ProtocolException>(()=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer));
        raw=Sample("retry_pcap0224_S2C_op356.bin");raw[7]=2;
        Check.Throws<ProtocolException>(()=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
        Check.Throws<ProtocolException>(()=>PacketCodec.EncodeGame(PacketDirection.ClientToServer,0,1,0,[],true));
    }
    private static void Zlib()
    {
        var p=PacketCodec.Decode(Sample("retry_pcap0224_S2C_op356.bin"),TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal(30004,Compression.Expand(p.Body).Length);Check.Throws<ProtocolException>(()=>Compression.Expand(p.Body,100));
        Check.Throws<ProtocolException>(()=>Compression.Expand(p.Body.AsSpan(0,p.Body.Length-1)));
        Check.Throws<ProtocolException>(()=>Compression.Expand(p.Body.Concat(p.Body[^4..]).ToArray()));
        var q=PacketCodec.Decode(Sample("retry_pcap0244_S2C_op108.bin"),TransportKind.Game,PacketDirection.ServerToClient);Check.Equal(3,Compression.Expand(q.Body).Length);
    }
    private static void Channel()
    {
        using var expected=Json("channel_capture_validation.json");
        var keyFrame=PacketCodec.Decode(Sample("retry_pcap0012_S2C_op12.bin"),TransportKind.Channel,PacketDirection.ServerToClient);
        string key=Encoding.ASCII.GetString(keyFrame.Body.AsSpan(4,32)).TrimEnd('\0');
        Check.True(string.Equals(expected.RootElement.GetProperty("key_ascii").GetString(),key,StringComparison.Ordinal),"Captured channel key differs from anchored private validation");
        var frame=PacketCodec.Decode(Sample("retry_pcap0016_S2C_op18.bin"),TransportKind.Channel,PacketDirection.ServerToClient);
        byte[] plain=ChannelProtection.Unprotect(frame.Body,key);
        Check.Bytes(Convert.FromHexString(expected.RootElement.GetProperty("replies")[1].GetProperty("plaintext_hex").GetString()!),plain);
        var r=new PacketReader(plain);Check.Equal(1u,r.U32());Check.Equal(0u,r.U32());Check.Equal(1u,r.U32());
        Check.Equal("#ch.19",Encoding.ASCII.GetString(r.Raw(20)).TrimEnd('\0'));Check.Equal(500u,r.U32());Check.Equal(0u,r.U32());
        Check.Equal("127.0.0.1",Encoding.ASCII.GetString(r.Raw(16)).TrimEnd('\0'));Check.Equal(10019u,r.U32());Check.Bytes(new byte[4],r.Raw(4).ToArray());r.End();
        var script=PacketCodec.Decode(Sample("retry_pcap0014_S2C_op10.bin"),TransportKind.Channel,PacketDirection.ServerToClient);
        byte[] text=ChannelProtection.Unprotect(script.Body,key);
        Check.Equal(expected.RootElement.GetProperty("replies")[0].GetProperty("plaintext_sha256").GetString(),Convert.ToHexString(SHA256.HashData(text)).ToLowerInvariant());
    }
    private static void Tails()
    {
        using var doc=Json("historical_frame_validation.json");int count=0;
        foreach(var row in doc.RootElement.GetProperty("frames_detail").EnumerateArray())
        {
            var p=PacketCodec.Decode(Convert.FromHexString(row.GetProperty("frame").GetString()!),TransportKind.Game,PacketDirection.ClientToServer);
            if(!row.TryGetProperty("verification_tail",out var tail))continue;
            int business=tail.GetProperty("business_body").GetString()!.Length/2;VerificationTail.Validate(p.Class,p.Opcode,p.Body,business);count++;
            var bad=(byte[])p.Body.Clone();bad[^1]^=1;Check.Throws<ProtocolException>(()=>VerificationTail.Validate(p.Class,p.Opcode,bad,business));
        }
        Check.Equal(18,count);Check.Throws<ProtocolException>(()=>VerificationTail.Compute([]));Check.Throws<ProtocolException>(()=>VerificationTail.Compute(new byte[401]));
    }
    private static void Fields()
    {
        var r=new PacketReader(Convert.FromHexString("7F341278563412EFCDAB896745230103000000414243"));
        Check.Equal((byte)0x7f,r.U8());Check.Equal((ushort)0x1234,r.U16());Check.Equal(0x12345678u,r.U32());Check.Equal(0x0123456789ABCDEFul,r.U64());Check.Bytes(Encoding.ASCII.GetBytes("ABC"),r.Block(3).ToArray());r.End();
        Check.Throws<ProtocolException>(()=> {var x=new PacketReader([1]);_ = x.U16();});
        Check.Throws<ProtocolException>(()=> {var x=new PacketReader([255,255,255,255]);_ = x.Block(30);});
        Check.Throws<ProtocolException>(()=> {var x=new PacketReader([2,0,0,0,65]);_ = x.Block(30);});
        var w=new PacketWriter(4);Check.Bytes([0x78,0x56,0x34,0x12],w.U32(0x12345678).Bytes());Check.Throws<ProtocolException>(()=>w.U8(0));
        var select=RequestParser.Select(Sample("retry_pcap0152_C2S_op4.bin").AsSpan(13));Check.Equal((ushort)0,select.Slot);
        var move=RequestParser.Move(Sample("retry_pcap0692_C2S_op19.bin").AsSpan(13));Check.Equal((ushort)21,move.SourceSlot);Check.Equal((ushort)18,move.DestinationSlot);Check.Equal(uint.MaxValue,move.ActorIndex);Check.Equal(1u,move.Count);
        var enter=RequestParser.Enter(Sample("retry_pcap0792_C2S_op16.bin").AsSpan(13));Check.Equal(1000u,enter.Dungeon);Check.Equal(3151u,enter.QuestHint);Check.Equal((ushort)65535,enter.Field9);Check.True(enter.NativeExtension==null);
        Check.Throws<ProtocolException>(()=>RequestParser.Move(new byte[27]));
        var result=RequestParser.NativeResult([0,0x34,0x12]);Check.Equal((ushort?)0x1234,result.Error);Check.Throws<ProtocolException>(()=>RequestParser.NativeResult([0,1]));
    }
    private static void LauncherReplies()
    {
        using var doc=Json("retry-decoded-frames.json");
        var row=doc.RootElement.EnumerateArray().First(x=>x.GetProperty("direction").GetString()=="S2C" && x.GetProperty("opcode").GetInt32()==120 && x.GetProperty("class").GetByte()==1);
        var p=PacketCodec.Decode(Convert.FromHexString(row.GetProperty("frame").GetString()!),TransportKind.Game,PacketDirection.ServerToClient);
        Check.Bytes([0,0],p.Body);var view=LauncherCompatibility.ReceiveView(p);Check.Bytes([1,0],view.Body);Check.Equal((byte)1,LauncherCompatibility.WireResult(p).Result);Check.Bytes([0,0],p.Body);
        p=PacketCodec.Decode(Sample("retry_pcap0224_S2C_op356.bin"),TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal((ushort)342,LauncherCompatibility.ReceiveView(p).NativeOpcode);Check.Equal((ushort)356,p.Opcode);
        p=PacketCodec.Decode(Sample("retry_pcap0778_S2C_op27.bin"),TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal(0,LauncherCompatibility.ReceiveView(p).Adaptations.Count);Check.Equal(47,p.Body.Length);
        // Only these absent branches use synthetic source-signature fixtures; they are not called pcap evidence.
        p=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,4,0,[0,7]),TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal((ushort?)7,LauncherCompatibility.WireResult(p).Error);Check.Bytes([0,7],p.Body);
        p=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,27,0,new byte[37]),TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal(47,LauncherCompatibility.ReceiveView(p).Body.Length);Check.Equal(37,p.Body.Length);
    }
}
