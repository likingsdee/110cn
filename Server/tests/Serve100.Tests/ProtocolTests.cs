using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Protocol;

namespace Serve100.Tests;

// Basic tests always use the public static fixture. Private evidence is read only
// by EvidenceTests when Main explicitly enables --evidence-root.
internal static class ProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Public fixture hashes and declared provenance",()=>Run(FixtureIdentity));
        yield return ("Public independent synthetic frames: headers CRC marker fields",()=>Run(Replay));
        yield return ("Public frames replayed as split and combined TCP bytes",()=>Run(SplitMerge));
        yield return ("Public truncated streams, invalid lengths and buffer budgets",()=>Run(Boundaries));
        yield return ("TCP receive accumulator grows from actual input and reassembles a maximum frame",()=>Run(AccumulatorGrowth));
        yield return ("Public wrong CRC and invalid marker rejected",()=>Run(CrcAndMarker));
        yield return ("Public zlib, truncation and expansion limit",()=>Run(Zlib));
        yield return ("Public synthetic channel AES ECB after zlib",()=>Run(Channel));
        yield return ("Public independent verification tails and corruption",()=>Run(Tails));
        yield return ("Public independent field and DTO values with bounds",()=>Run(Fields));
        yield return ("Public launcher wire replies and native dispatch view remain distinct",()=>Run(LauncherReplies));
    }
    private static Task Run(Action action){action();return Task.CompletedTask;}
    internal static JsonDocument PublicJson()=>JsonDocument.Parse(File.ReadAllText(Path.Combine(Program.Fixtures,"PublicSamples.json")));
    private static JsonElement Metadata(string name)
    {
        using var doc=PublicJson();
        return doc.RootElement.GetProperty("Samples").EnumerateArray().Single(x=>x.GetProperty("Name").GetString()==name).Clone();
    }
    // Old test call sites retain their fixed filenames as selector IDs. Origin is
    // explicit metadata: a historical filename does not claim unmodified bytes.
    internal static byte[] Sample(string name)=>Convert.FromHexString(Metadata(name).GetProperty("FrameHex").GetString()!);
    private static PacketDirection Direction(JsonElement row)=>row.GetProperty("Direction").GetString()=="C2S"?PacketDirection.ClientToServer:PacketDirection.ServerToClient;
    private static TransportKind Kind(JsonElement row)=>row.GetProperty("Transport").GetString()=="Channel"?TransportKind.Channel:TransportKind.Game;
    private static void FixtureIdentity()
    {
        using var doc=PublicJson();var root=doc.RootElement;var samples=root.GetProperty("Samples").EnumerateArray().ToArray();
        Check.Equal(2,root.GetProperty("SchemaVersion").GetInt32());
        Check.Equal("859688EE721746F6ED0DD4DE7F535225B07E03ADD653F5037C7A395239B44E4D",Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(Program.Fixtures,"PublicSamples.json")))));
        Check.Equal(samples.Length,samples.Select(x=>x.GetProperty("Name").GetString()).Distinct(StringComparer.Ordinal).Count());
        foreach(var item in samples)
        {
            string name=item.GetProperty("Name").GetString()!;
            Check.True(Path.GetFileName(name)==name && name.EndsWith(".bin",StringComparison.Ordinal),"Fixture selector must be a filename");
            byte[] raw=Convert.FromHexString(item.GetProperty("FrameHex").GetString()!);
            Check.Equal(item.GetProperty("RawSha256").GetString(),Convert.ToHexString(SHA256.HashData(raw)));
            Check.Equal("Synthetic",item.GetProperty("Origin").GetString());
            Check.True(item.GetProperty("Provenance").GetProperty("Specification").GetString()!.Contains("Synthetic",StringComparison.Ordinal));
        }
        var counts=root.GetProperty("ExpectedCounts");
        Check.Equal(0,counts.GetProperty("RealMinimal").GetInt32());Check.Equal(0,counts.GetProperty("DerivedSanitized").GetInt32());
        Check.Equal(samples.Length,counts.GetProperty("Synthetic").GetInt32());
        Check.Equal(55,samples.Length);Check.Equal(0,root.GetProperty("Captures").GetArrayLength());
        Check.Equal(1,Directory.GetFiles(Program.Fixtures,"*Samples.json").Length);
        Check.Equal(0,Directory.GetFiles(Program.Fixtures,"*.pcapng").Length);
        foreach(string name in new[]{"../outside.bin","..\\outside.bin",Path.Combine(Program.Work,"absolute.bin"),".","..","stream.bin:extra"})
            Check.Throws<ArgumentException>(()=>EvidenceTests.FixturePath(Program.Work,name));
        Check.Equal(Path.Combine(Path.GetFullPath(Program.Work),"fixture.bin"),EvidenceTests.FixturePath(Program.Work,"fixture.bin"));
    }
    private static void Replay()
    {
        using var doc=PublicJson();int total=0,compressed=0,channel=0;
        foreach(var row in doc.RootElement.GetProperty("Samples").EnumerateArray())
        {
            byte[] raw=Convert.FromHexString(row.GetProperty("FrameHex").GetString()!);
            var p=PacketCodec.Decode(raw,Kind(row),Direction(row));total++;
            Check.Equal(row.GetProperty("Opcode").GetUInt16(),p.Opcode);Check.Equal(row.GetProperty("Class").GetByte(),p.Class);
            Check.Equal(row.GetProperty("TotalBytes").GetInt32(),p.Raw.Length);
            Check.Equal(row.GetProperty("HeaderBytes").GetInt32(),WireRules.HeaderSize(Kind(row),Direction(row)));
            Check.Bytes(raw,p.Raw);Check.Bytes(Convert.FromHexString(row.GetProperty("BodyHex").GetString()!),p.Body);
            if(p.Transport==TransportKind.Channel){channel++;Check.True(!p.Compressed);continue;}
            Check.Equal(row.GetProperty("Sequence").GetUInt16(),p.Sequence);Check.Equal(row.GetProperty("Compressed").GetBoolean(),p.Compressed);
            if(p.Compressed){compressed++;Check.Bytes(Convert.FromHexString(row.GetProperty("ExpandedBodyHex").GetString()!),Compression.Expand(p.Body));}
            else Check.Equal(BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(7)),PacketCodec.Checksum(raw.AsSpan(11)));
        }
        var counts=doc.RootElement.GetProperty("ExpectedCounts");
        Check.Equal(counts.GetProperty("Total").GetInt32(),total);Check.Equal(2,compressed);Check.Equal(4,channel);
    }
    private static void SplitMerge()
    {
        using var doc=PublicJson();
        foreach(var group in doc.RootElement.GetProperty("Samples").EnumerateArray().GroupBy(x=>(Kind(x),Direction(x))))
        {
            var expected=group.Select(x=>Convert.FromHexString(x.GetProperty("FrameHex").GetString()!)).ToArray();
            var all=expected.SelectMany(x=>x).ToArray();
            foreach(int size in new[]{1,7,13,8192})
            {
                var acc=new FrameAccumulator(group.Key.Item1,group.Key.Item2);var actual=new List<byte[]>();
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
        ch=Sample("public_channel_C2S_op9.bin");ch[0]=0x7C;
        Check.Throws<ProtocolException>(()=>PacketCodec.Decode(ch,TransportKind.Channel,PacketDirection.ClientToServer));
        raw=Sample("retry_pcap0856_S2C_op37.bin");BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(3),15);
        Check.Throws<ProtocolException>(()=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
    }
    private static void AccumulatorGrowth()
    {
        const int chunk = 8192;
        var direction = PacketDirection.ClientToServer;
        byte[] first = PacketCodec.EncodeGame(direction, 1, 12, 1, [1, 2, 3]);
        var header = (byte[])first.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(3), WireRules.MaximumFrameBytes);
        long start = GC.GetAllocatedBytesForCurrentThread();
        var accumulator = new FrameAccumulator(TransportKind.Game, direction);
        var smallFrames = accumulator.Push(first);
        accumulator.Push(header);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Console.WriteLine($"TCP accumulator creation, small frame and partial header allocated {allocated} bytes");
        Check.True(allocated < 4 * chunk, "A new connection or partial frame reserved the maximum receive budget");
        Check.Bytes(first, smallFrames.Single());
        Check.Bytes(header, accumulator.PendingBytes);

        // Complete the maximum frame with a second frame in the same final read.
        var large = new byte[WireRules.MaximumFrameBytes];
        header.CopyTo(large, 0);
        for (int i = header.Length; i < large.Length; i++) large[i] = (byte)(i % 251);
        int offset = header.Length;
        while (large.Length - offset > chunk)
        {
            Check.Equal(0, accumulator.Push(large.AsSpan(offset, chunk)).Count);
            offset += chunk;
        }
        byte[] last = [..large.AsSpan(offset), ..first];
        var complete = accumulator.Push(last);
        Check.Equal(2, complete.Count);
        Check.Bytes(large, complete[0]);
        Check.Bytes(first, complete[1]);
        accumulator.Complete();
    }

    private static void CrcAndMarker()
    {
        var raw=Sample("retry_pcap0692_C2S_op19.bin");raw[^1]^=1;
        Check.Throws<ProtocolException>(()=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer));
        foreach(int offset in new[]{0,7,11,14,15})
        {
            raw=Sample("retry_pcap0224_S2C_op356.bin");raw[offset]^=1;
            Check.Throws<ProtocolException>(()=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
        }
        Check.Throws<ProtocolException>(()=>PacketCodec.EncodeGame(PacketDirection.ClientToServer,0,1,0,[],true));
        Check.Throws<ProtocolException>(()=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1,0,[],true));
    }
    private static void Zlib()
    {
        var p=PacketCodec.Decode(Sample("retry_pcap0224_S2C_op356.bin"),TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal(30004,Compression.Expand(p.Body).Length);Check.Throws<ProtocolException>(()=>Compression.Expand(p.Body,100));
        Check.Throws<ProtocolException>(()=>Compression.Expand(p.Body.AsSpan(0,p.Body.Length-1)));
        Check.Throws<ProtocolException>(()=>Compression.Expand(p.Body.Concat(p.Body[^4..]).ToArray()));
        var q=PacketCodec.Decode(Sample("retry_pcap0244_S2C_op108.bin"),TransportKind.Game,PacketDirection.ServerToClient);Check.Equal(3,Compression.Expand(q.Body).Length);
        Check.Bytes(new byte[3],Compression.Expand(q.Body));
        Check.Throws<ProtocolException>(()=>Compression.Expand(q.Body,2));
    }
    private static void Channel()
    {
        using var doc=PublicJson();string expectedKey=doc.RootElement.GetProperty("SyntheticChannelKey").GetString()!;
        var keyFrame=PacketCodec.Decode(Sample("public_channel_S2C_op12.bin"),TransportKind.Channel,PacketDirection.ServerToClient);
        string key=Encoding.ASCII.GetString(keyFrame.Body.AsSpan(4,32)).TrimEnd('\0');Check.Equal(expectedKey,key);
        var frame=PacketCodec.Decode(Sample("public_channel_S2C_op18.bin"),TransportKind.Channel,PacketDirection.ServerToClient);
        byte[] plain=ChannelProtection.Unprotect(frame.Body,key);var expected=Metadata("public_channel_S2C_op18.bin");
        Check.Bytes(Convert.FromHexString(expected.GetProperty("ProtectedPlaintextHex").GetString()!),plain);
        var r=new PacketReader(plain);Check.Equal(1u,r.U32());Check.Equal(0u,r.U32());Check.Equal(1u,r.U32());
        Check.Equal("PUBLIC-CHANNEL",Encoding.ASCII.GetString(r.Raw(20)).TrimEnd('\0'));Check.Equal(500u,r.U32());Check.Equal(0u,r.U32());
        Check.Equal("LOCAL-ONLY",Encoding.ASCII.GetString(r.Raw(16)).TrimEnd('\0'));Check.Equal(0u,r.U32());Check.Bytes(new byte[4],r.Raw(4).ToArray());r.End();
        var script=PacketCodec.Decode(Sample("public_channel_S2C_op10.bin"),TransportKind.Channel,PacketDirection.ServerToClient);
        byte[] text=ChannelProtection.Unprotect(script.Body,key);expected=Metadata("public_channel_S2C_op10.bin");
        Check.Equal(expected.GetProperty("ProtectedPlaintextSha256").GetString(),Convert.ToHexString(SHA256.HashData(text)));
        Check.Bytes(Convert.FromHexString(expected.GetProperty("ProtectedPlaintextHex").GetString()!),text);
        Check.Throws<ProtocolException>(()=>ChannelProtection.Unprotect(frame.Body,"12345678901234567"));
        Check.Throws<ProtocolException>(()=>ChannelProtection.Unprotect(frame.Body,"非ASCII"));
        byte[] encrypted=Compression.Expand(frame.Body);Check.Equal(0,encrypted.Length%16);
        // Expansion returns ciphertext. It must not equal the independently fixed
        // plaintext, and padding remains observable after actual AES decryption.
        Check.True(!encrypted.AsSpan().SequenceEqual(plain));Check.Equal(64,plain.Length);
    }
    private static void Tails()
    {
        using var doc=PublicJson();int count=0;
        foreach(var name in doc.RootElement.GetProperty("VerificationSamples").EnumerateArray())
        {
            var row=Metadata(name.GetString()!);var p=PacketCodec.Decode(Sample(name.GetString()!),TransportKind.Game,PacketDirection.ClientToServer);
            int business=row.GetProperty("VerificationBusinessBytes").GetInt32();
            Check.Bytes(Convert.FromHexString(row.GetProperty("VerificationTailHex").GetString()!),p.Body[business..]);
            VerificationTail.Validate(p.Class,p.Opcode,p.Body,business);count++;
            var bad=(byte[])p.Body.Clone();bad[^1]^=1;Check.Throws<ProtocolException>(()=>VerificationTail.Validate(p.Class,p.Opcode,bad,business));
            Check.Throws<ProtocolException>(()=>VerificationTail.Validate(0,p.Opcode,p.Body,business));
            Check.Throws<ProtocolException>(()=>VerificationTail.Validate(p.Class,p.Opcode,p.Body,business-1));
        }
        Check.Equal(18,count);Check.Throws<ProtocolException>(()=>VerificationTail.Compute([]));Check.Throws<ProtocolException>(()=>VerificationTail.Compute(new byte[401]));
        Check.True(!VerificationTail.IsKnownGated(1,19));Check.True(!VerificationTail.IsKnownGated(0,29));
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
        var move=RequestParser.Move(Sample("retry_pcap0692_C2S_op19.bin").AsSpan(13));
        Check.Equal((byte)0,move.SourceList);Check.Equal((ushort)21,move.SourceSlot);Check.Equal(0u,move.SourceInstance);Check.Equal(1u,move.Count);
        Check.Equal((byte)3,move.DestinationList);Check.Equal((ushort)18,move.DestinationSlot);Check.Equal(0u,move.DestinationInstance);Check.Equal(0u,move.DestinationStack);
        Check.Equal(uint.MaxValue,move.ActorIndex);Check.Equal((byte)1,move.State0);Check.Equal((byte)2,move.State1);
        var enter=RequestParser.Enter(Sample("retry_pcap0792_C2S_op16.bin").AsSpan(13));
        Check.Equal(42u,enter.Dungeon);Check.Equal((byte)2,enter.Difficulty);Check.Equal((ushort)0x1234,enter.Field5);
        Check.Equal((byte)0x12,enter.Field7);Check.Equal((byte)0x34,enter.Field8);Check.Equal((ushort)65535,enter.Field9);
        Check.Equal(0x55667788u,enter.Field11);Check.Equal((byte)0xAB,enter.Field15);Check.Equal(84u,enter.QuestHint);Check.Equal((byte)1,enter.Flag);Check.True(enter.NativeExtension==null);
        var native=RequestParser.Enter(Sample("public_C2S_enter25.bin").AsSpan(13));Check.Equal((uint?)0xA1B2C3D4,native.NativeExtension);
        Check.Throws<ProtocolException>(()=>RequestParser.Move(new byte[27]));Check.Throws<ProtocolException>(()=>RequestParser.Enter(new byte[22]));
        Check.Throws<ProtocolException>(()=>RequestParser.Select(new byte[3]));
        var result=RequestParser.NativeResult([0,0x34,0x12]);Check.Equal((ushort?)0x1234,result.Error);Check.Throws<ProtocolException>(()=>RequestParser.NativeResult([0,1]));
    }
    private static void LauncherReplies()
    {
        var p=PacketCodec.Decode(Sample("public_S2C_op120_zero.bin"),TransportKind.Game,PacketDirection.ServerToClient);
        Check.Bytes([0,0],p.Body);var view=LauncherCompatibility.ReceiveView(p);Check.Bytes([1,0],view.Body);Check.Equal((byte)1,LauncherCompatibility.WireResult(p).Result);Check.Bytes([0,0],p.Body);
        p=PacketCodec.Decode(Sample("retry_pcap0224_S2C_op356.bin"),TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal((ushort)342,LauncherCompatibility.ReceiveView(p).NativeOpcode);Check.Equal((ushort)356,p.Opcode);
        foreach(var map in new[]{(1,692,684),(0,359,345),(0,1378,1370)})
        {
            p=PacketCodec.Decode(Sample($"public_S2C_class{map.Item1}_op{map.Item2}.bin"),TransportKind.Game,PacketDirection.ServerToClient);
            Check.Equal((ushort)map.Item3,LauncherCompatibility.ReceiveView(p).NativeOpcode);Check.Equal((ushort)map.Item2,p.Opcode);
        }
        var linked=LocalChatPackets.Megaphone(61,19,5,"Player","\u007f\u007f[Item]\u007f",[1,..new byte[206]]);
        p=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,358,1,linked),TransportKind.Game,PacketDirection.ServerToClient);
        view=LauncherCompatibility.ReceiveView(p);
        Check.Equal((ushort)358,view.NativeOpcode);Check.Bytes(linked,view.Body);Check.Equal(0,view.Adaptations.Count);
        // The old mapping-only fixture has no three-byte scene-index body.
        // Native376 is a different notification and must retain its opcode.
        p=PacketCodec.Decode(Sample("public_S2C_class0_op376.bin"),TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal((ushort)376,LauncherCompatibility.ReceiveView(p).NativeOpcode);
        p=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,376,1,[0,0,0]),TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal((ushort)362,LauncherCompatibility.ReceiveView(p).NativeOpcode);
        Check.Bytes([0,0,0],LauncherCompatibility.ReceiveView(p).Body);
        p=PacketCodec.Decode(Sample("public_S2C_class1_op356.bin"),TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal((ushort)356,LauncherCompatibility.ReceiveView(p).NativeOpcode);
        p=PacketCodec.Decode(Sample("retry_pcap0778_S2C_op27.bin"),TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal(0,LauncherCompatibility.ReceiveView(p).Adaptations.Count);Check.Equal(47,p.Body.Length);
        // Absent launcher branches use explicit independent synthetic bytes.
        p=PacketCodec.Decode(Sample("public_S2C_failure_u8.bin"),TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal((ushort?)7,LauncherCompatibility.WireResult(p).Error);Check.Bytes([0,7],p.Body);Check.Bytes([0,7,0],LauncherCompatibility.ReceiveView(p).Body);
        p=PacketCodec.Decode(Sample("public_S2C_selector37.bin"),TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal(47,LauncherCompatibility.ReceiveView(p).Body.Length);Check.Equal(37,p.Body.Length);
        p=PacketCodec.Decode(Sample("retry_pcap0152_C2S_op4.bin"),TransportKind.Game,PacketDirection.ClientToServer);
        Check.Throws<ProtocolException>(()=>LauncherCompatibility.ReceiveView(p));
    }
}
