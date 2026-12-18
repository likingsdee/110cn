using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Resources.NativePvf100;

namespace Serve100.Tests;

internal static partial class ResourceCacheTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private const string First = "synthetic/a.txt", Second = "synthetic/b.txt";

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("PVF adapter bounded text and chunk LRU retain immutable results and enforce every read budget", Bounds);
        yield return ("PVF adapter same text flight shares one decode while another resource completes", SharedText);
        yield return ("PVF adapter same chunk flight shares one read while another chunk completes", SharedChunk);
        yield return ("PVF adapter text admission close rejects queued readers and drains active decoding", CloseText);
        yield return ("PVF adapter chunk admission close rejects queued readers and drains active IO", CloseChunk);
        yield return ("PVF adapter closing waits for shared archive opening before releasing its handle", CloseOpening);
        yield return ("PVF adapter failures retry without cache poison and fixed archive identity rejects source changes", Failures);
        yield return ("PVF startup commerce exact paths retain bounded larger resources without weakening public budgets", CommerceBounds);
        yield return ("PVF stable source lease denies mutation and validates preflight identity", StableSource);
        yield return ("Resource field parsers preserve whitespace duplicate culture and nested field boundaries", Fields);
        yield return ("PVF path prefixes match literal separators and preserve ignorable member characters across cultures", LiteralPrefixes);
        yield return ("PVF preparation batch bounds workers and merges unique records in input order", PreparationBatch);
        yield return ("PVF preparation batch joins failure and cancellation before returning without failed-chunk merge", PreparationBatchFailure);
        yield return ("PVF batched mail metadata rejects failed chunks without publishing partial weights or attachment permissions", PreparationMailPublication);
    }

    private static Task StableSource()
    {
        string file=Two("stable-source");
        string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));
        using(var reader=new PvfResourceProvider(file,sourceSha256:hash,stableSource:true))
        {
            Check.Equal("aaaaaaaa",reader.ReadText(First,16));
            if(OperatingSystem.IsWindows())
            {
                Check.Throws<IOException>(()=>{using var writer=File.Open(file,FileMode.Open,FileAccess.Write,FileShare.ReadWrite);});
                Check.Throws<IOException>(()=>File.Move(file,file+".moved"));
            }
            Check.Equal("aaaaaaaa",reader.ReadText(First,16));
        }
        using(var writer=File.Open(file,FileMode.Open,FileAccess.Write,FileShare.ReadWrite)){ }
        using(var stale=new PvfResourceProvider(file,sourceSha256:new string('0',64),stableSource:true))
            Check.Throws<IOException>(()=>stale.ReadText(First,16));
        return Task.CompletedTask;
    }
    private static Task Fields()
    {
        Check.Equal("x",new GiftResourceScript("[attach type]\nx\n[attach type]\nx").Section("attach type"));
        Check.Equal("",new GiftResourceScript("[attach type]\n[attach type]\n").Section("attach type"));
        Check.Throws<InvalidDataException>(()=>new GiftResourceScript("[attach type]\nx\n[attach type]\ny").Section("attach type"));
        Check.Throws<InvalidDataException>(()=>new GiftResourceScript("[name]\nx\n[name]\nx").Section("name"));
        foreach(var row in new (string Text,string Tag,string Value)[]{
            ("[tag]\n one \n[next]\ntwo","tag","one"),
            ("[TAG]\n[inner]\n 7\n[/inner]\n[/TAG]","tag","[inner]\n 7\n[/inner]"),
            ("[tag] [inline]\n7","tag",""),
            ("[tag]\n1\n[/tag]\n[tag]\n2","missing","")})
            Check.Equal(row.Value,LocalGameplayResourceText.Section(row.Text,row.Tag));
        Check.Throws<InvalidDataException>(()=>LocalGameplayResourceText.Section("[tag]\n1\n[tag]\n2","tag"));
        Check.Equal(" 1\n",CommerceResourceTexts.Section("[Tag] \t\n 1\n [next]\n2","tag"));
        Check.Equal("",CommerceResourceTexts.Section(" [tag]\n1","tag"));
        Check.Throws<InvalidDataException>(()=>CommerceResourceTexts.Section("[tag]\n1\n[TAG] \t\n2","tag"));
        var culture=System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture=System.Globalization.CultureInfo.GetCultureInfo("en-US");
            Check.Equal("one",LocalGameplayResourceText.Section("[FILE]\none","file"));
            System.Globalization.CultureInfo.CurrentCulture=System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
            Check.Equal("",LocalGameplayResourceText.Section("[FILE]\none","file"));
            Check.Equal("one",LocalGameplayResourceText.Section("[FİLE]\none","file"));
        }
        finally{System.Globalization.CultureInfo.CurrentCulture=culture;}
        return Task.CompletedTask;
    }

    private static Task<T> Start<T>(Func<T> action) => Task.Factory.StartNew(action, CancellationToken.None,
        TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static Task LiteralPrefixes()
    {
        var original=System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            foreach(string culture in new[]{"en-US","tr-TR","zh-CN"})
            {
                System.Globalization.CultureInfo.CurrentCulture=System.Globalization.CultureInfo.GetCultureInfo(culture);
                foreach(var row in new (string Input,string Expected)[]{
                    (@"./Npc\Test.NPC","Npc/Test.NPC"),
                    ("///./npc//a/../test.npc","npc/test.npc"),
                    ("\u00AD/npc/test.npc","\u00AD/npc/test.npc"),
                    ("\u00AD./npc/test.npc","\u00AD./npc/test.npc"),
                    ("npc/\u00AD/test.npc","npc/\u00AD/test.npc")})
                    Check.Equal(row.Expected,PvfArchive.NormalizePath(row.Input));
            }
        }
        finally{System.Globalization.CultureInfo.CurrentCulture=original;}
        return Task.CompletedTask;
    }

    private static void Pause(ManualResetEventSlim entered, ManualResetEventSlim release)
    {
        entered.Set();
        if (!release.Wait(Timeout)) throw new TimeoutException("Synthetic resource load was not released");
    }

    private static string Two(string label) => Write(label, (First, Encoding.ASCII.GetBytes("aaaaaaaa"), 0),
        (Second, Encoding.ASCII.GetBytes("bbbbbbbb"), 0));

    private static Task CommerceBounds()
    {
        const int ordinary=1024*1024;
        string cash=new('c',ordinary+64),index="1 `equipment/one.equ`\n"+new string(' ',ordinary);
        string path=Write("commerce-startup-budget",("etc/(r)cerashop.etc",Encoding.ASCII.GetBytes(cash),0),
            ("list/equipment.lst",Encoding.ASCII.GetBytes(index),0),("synthetic/unlisted.txt",Encoding.ASCII.GetBytes(cash),0));
        using(var reader=new PvfResourceProvider(path))
        {
            var resources=new CommerceResourceTexts(reader);
            Check.Throws<InvalidDataException>(()=>reader.ReadText("etc/(r)cerashop.etc",ordinary));
            Check.Throws<InvalidDataException>(()=>reader.ReadIndex("equipment",ordinary));
            Check.Equal(cash,resources.Text("etc/(r)cerashop.etc"));Check.Equal(cash,resources.Text("etc/(r)cerashop.etc"));
            Check.Equal("equipment/one.equ",resources.Index("equipment")[1]);
            var shared=new CommerceResourceTexts(reader).Index("equipment");
            Check.True(ReferenceEquals(shared,resources.Index("equipment")));
            Check.True(reader.IndexCacheInfo is {Loads:1,Hits:1,Entries:1});
            Check.True(resources.TextCacheInfo is {Loads:1,Hits:1,Entries:1,Size:<=8*ordinary});
            Check.True(reader.CommerceTextCacheInfo is {Loads:1,Entries:1,Size:<=2*ordinary});
            Check.Throws<InvalidDataException>(()=>reader.ReadText("etc/(r)cerashop.etc",ordinary));
            Check.Throws<InvalidDataException>(()=>reader.ReadIndex("equipment",ordinary));
            Check.Throws<ArgumentOutOfRangeException>(()=>reader.ReadText("etc/(r)cerashop.etc",ordinary+1));
            Check.Throws<ArgumentOutOfRangeException>(()=>reader.ReadIndex("equipment",ordinary+1));
            try{resources.Text("synthetic/unlisted.txt");throw new Exception("Unlisted resource exceeded ordinary budget");}
            catch(IOException ex){Check.True(ex.InnerException is InvalidDataException);}
        }
        string oversized=Write("commerce-startup-oversized",("etc/(r)cerashop.etc",new byte[2*ordinary+1],0),
            ("list/equipment.lst",new byte[4*ordinary+1],0));
        using(var reader=new PvfResourceProvider(oversized))
        {
            Check.Throws<InvalidDataException>(()=>reader.ReadCommerceText("etc/(r)cerashop.etc"));
            Check.Throws<InvalidDataException>(()=>reader.ReadCommerceIndex("equipment"));
            Check.True(reader.CommerceTextCacheInfo is {Loads:0,Entries:0});
        }
        byte[] tokens=[6,0,0,0,0,6,0,0,0,0];
        Check.Equal("`abc` `abc` ",PvfArchive.DecodeScriptBounded(tokens,_=>"abc",12));
        Check.Throws<InvalidDataException>(()=>PvfArchive.DecodeScriptBounded(tokens,_=>"abc",11));
        return Task.CompletedTask;
    }

    private static Task Bounds()
    {
        string file = Write("cache-bounds", (First, Encoding.ASCII.GetBytes("aaaaaaaa"), 0),
            (Second, Encoding.ASCII.GetBytes("bbbbbbbb"), 0), ("synthetic/c.txt", Encoding.ASCII.GetBytes("cccccccc"), 0),
            ("synthetic/large.txt", Encoding.ASCII.GetBytes(new string('L', 24)), 0));
        var settings = new ResourceCacheSettings(TextCharacters: 16, TextEntries: 2, MaximumTextCharacters: 8,
            ChunkBytes: 16, ChunkEntries: 2);
        using (var reader = new PvfResourceProvider(file, null, settings))
        {
            string first = reader.ReadText(First, 8);
            Check.True(ReferenceEquals(first, reader.ReadText("SYNTHETIC\\A.TXT", 8)));
            Check.Equal(1L, reader.CacheInfo.Text.Loads);
            Check.Throws<InvalidDataException>(() => reader.ReadText(First, 7));
            Check.Throws<ArgumentOutOfRangeException>(() => reader.ReadText(First, -1));
            Check.Throws<ArgumentOutOfRangeException>(() => reader.Read(First, 1024 * 1024 + 1));
            byte[] mutable = reader.Read(First, 8); mutable[0] = 0;
            Check.Bytes(Encoding.ASCII.GetBytes("aaaaaaaa"), reader.Read(First, 8));
            reader.ReadText(Second, 8); reader.ReadText(First, 8); reader.ReadText("synthetic/c.txt", 8);
            long loads = reader.CacheInfo.Text.Loads;
            Check.Equal("bbbbbbbb", reader.ReadText(Second, 8));
            Check.Equal(loads + 1, reader.CacheInfo.Text.Loads);
            var before = reader.CacheInfo;
            Check.Equal(new string('L', 24), reader.ReadText("synthetic/large.txt", 24));
            Check.Equal(new string('L', 24), reader.ReadText("synthetic/large.txt", 24));
            var after = reader.CacheInfo;
            Check.Equal(before.Text.Loads + 2, after.Text.Loads);
            Check.Equal(before.Chunk.Loads + 2, after.Chunk.Loads);
            Check.True(after.Text is { Entries: <= 2, Size: <= 16, Loading: 0 }
                && after.Chunk is { Entries: <= 2, Size: <= 16, Loading: 0 });
            File.SetLastWriteTimeUtc(file, File.GetLastWriteTimeUtc(file).AddSeconds(5));
            Check.Throws<IOException>(() => reader.ReadText(Second, 8));
            Check.Throws<IOException>(() => reader.Read(Second, 8));
            Check.Throws<IOException>(() => reader.Probe(Second));
        }
        using (var restarted = new PvfResourceProvider(file)) Check.Equal("bbbbbbbb", restarted.ReadText(Second, 8));
        using var exclusive = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        return Task.CompletedTask;
    }

    private static async Task SharedText()
    {
        string file = Two("cache-shared-text");
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        using var reader = new PvfResourceProvider(file, null, new ResourceCacheSettings(TextLoads: 2),
            new ResourceLoadObserver(Text: index => { if (index == 0) Pause(entered, release); }));
        Task<string> first = Start(() => reader.ReadText(First, 8));
        Task<string>? same = null, other = null;
        try
        {
            Check.True(entered.Wait(Timeout));
            same = Start(() => reader.ReadText("SYNTHETIC\\A.TXT", 8));
            await Check.Eventually(() => reader.CacheInfo.Text.Hits == 1);
            other = Start(() => reader.ReadText(Second, 8));
            Check.Equal("bbbbbbbb", await other.WaitAsync(Timeout));
            Check.Equal(2L, reader.CacheInfo.Text.Loads);
            Check.True(!first.IsCompleted && !same.IsCompleted);
        }
        finally
        {
            release.Set();
            await first.WaitAsync(Timeout);
            if (same is not null) await same.WaitAsync(Timeout);
            if (other is not null) await other.WaitAsync(Timeout);
        }
        Check.True(ReferenceEquals(await first, await same!));
        Check.Equal(2L, reader.CacheInfo.Text.Loads);
    }

    private static async Task SharedChunk()
    {
        string file = Two("cache-shared-chunk");
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        using var reader = new PvfResourceProvider(file, null, new ResourceCacheSettings(ChunkLoads: 2),
            new ResourceLoadObserver(Chunk: index => { if (index == 0) Pause(entered, release); }));
        Task<byte[]> first = Start(() => reader.Read(First, 8));
        Task<byte[]>? same = null, other = null;
        try
        {
            Check.True(entered.Wait(Timeout));
            same = Start(() => reader.Read("SYNTHETIC\\A.TXT", 8));
            await Check.Eventually(() => reader.CacheInfo.Chunk.Hits == 1);
            other = Start(() => reader.Read(Second, 8));
            Check.Bytes(Encoding.ASCII.GetBytes("bbbbbbbb"), await other.WaitAsync(Timeout));
            Check.Equal(2L, reader.CacheInfo.Chunk.Loads);
            Check.True(!first.IsCompleted && !same.IsCompleted);
        }
        finally
        {
            release.Set();
            await first.WaitAsync(Timeout);
            if (same is not null) await same.WaitAsync(Timeout);
            if (other is not null) await other.WaitAsync(Timeout);
        }
        Check.Bytes(await first, await same!);
        Check.True(!ReferenceEquals(await first, await same!));
        Check.Equal(2L, reader.CacheInfo.Chunk.Loads);
    }

    private static Task CloseText() => Close(text: true);
    private static Task CloseChunk() => Close(text: false);

    private static async Task CloseOpening()
    {
        string file = Two("cache-close-opening");
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        int opens = 0;
        using var reader = new PvfResourceProvider(file, null, ResourceCacheSettings.Default,
            new(Opening: () => { Interlocked.Increment(ref opens); Pause(entered, release); }));
        Task<byte[]> first = Start(() => reader.Read(First, 8));
        Task<byte[]>? second = null; Task<bool>? closing = null;
        try
        {
            Check.True(entered.Wait(Timeout));
            second = Start(() => reader.Read(Second, 8));
            await Check.Eventually(() => reader.CacheInfo.Readers == 2);
            Check.Equal(1, opens);
            closing = Start(() => { reader.Dispose(); return true; });
            await Check.Eventually(() => reader.CacheInfo.Closing);
            Check.Throws<ObjectDisposedException>(() => reader.Read(First, 8));
            Check.True(!closing.IsCompleted && !reader.CacheInfo.Closed);
        }
        finally
        {
            release.Set();
            await first.WaitAsync(Timeout);
            if (second is not null) await second.WaitAsync(Timeout);
            if (closing is not null) await closing.WaitAsync(Timeout);
        }
        Check.Bytes(Encoding.ASCII.GetBytes("aaaaaaaa"), await first);
        Check.Bytes(Encoding.ASCII.GetBytes("bbbbbbbb"), await second!);
        Check.True(reader.CacheInfo is { Closed: true, Readers: 0, Chunk: { Closed: true, Entries: 0 } });
        using var released = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    private static async Task Close(bool text)
    {
        string file = Two(text ? "cache-close-text" : "cache-close-chunk");
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        Action<int> pause = index => { if (index == 0) Pause(entered, release); };
        using var reader = new PvfResourceProvider(file, null, new ResourceCacheSettings(TextLoads: 1, ChunkLoads: 1),
            text ? new ResourceLoadObserver(Text: pause) : new ResourceLoadObserver(Chunk: pause));
        Task<byte[]> first = Start(() => text ? Encoding.ASCII.GetBytes(reader.ReadText(First, 8)) : reader.Read(First, 8));
        Task<bool>? waiting = null, closing = null, repeatedClose = null;
        try
        {
            Check.True(entered.Wait(Timeout));
            waiting = Start(() =>
            {
                try { if (text) reader.ReadText(Second, 8); else reader.Read(Second, 8); return false; }
                catch (ObjectDisposedException) { return true; }
            });
            await Check.Eventually(() => (text ? reader.CacheInfo.Text : reader.CacheInfo.Chunk).Waiting == 1);
            Check.Equal(1, (text ? reader.CacheInfo.Text : reader.CacheInfo.Chunk).Loading);
            closing = Start(() => { reader.Dispose(); return true; });
            await Check.Eventually(() => reader.CacheInfo.Closing);
            repeatedClose = Start(() => { reader.Dispose(); return true; });
            Check.True(await waiting.WaitAsync(Timeout));
            Check.Throws<ObjectDisposedException>(() => reader.Read(First, 8));
            Check.Throws<ObjectDisposedException>(() => reader.ReadText(First, 8));
            Check.Throws<ObjectDisposedException>(() => reader.Probe(First));
            Check.True(!closing.IsCompleted && !reader.CacheInfo.Closed);
            if (OperatingSystem.IsWindows())
                Check.Throws<IOException>(() => { using var exclusive = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None); });
        }
        finally
        {
            release.Set();
            await first.WaitAsync(Timeout);
            if (waiting is not null) await waiting.WaitAsync(Timeout);
            if (closing is not null) await closing.WaitAsync(Timeout);
            if (repeatedClose is not null) await repeatedClose.WaitAsync(Timeout);
        }
        Check.Bytes(Encoding.ASCII.GetBytes("aaaaaaaa"), await first);
        Check.True(reader.CacheInfo is { Readers: 0, Closed: true, Text: { Entries: 0, Size: 0, Loading: 0, Closed: true },
            Chunk: { Entries: 0, Size: 0, Loading: 0, Closed: true } });
        using var released = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    private static Task Failures()
    {
        string file = Two("cache-retry");
        int textCalls = 0, chunkCalls = 0;
        using (var reader = new PvfResourceProvider(file, null, ResourceCacheSettings.Default,
            new ResourceLoadObserver(Text: _ => { if (Interlocked.Increment(ref textCalls) == 1) throw new InvalidDataException("Synthetic text failure"); },
                Chunk: _ => { if (Interlocked.Increment(ref chunkCalls) == 1) throw new InvalidDataException("Synthetic chunk failure"); })))
        {
            Check.Throws<InvalidDataException>(() => reader.ReadText(First, 8));
            Check.True(reader.CacheInfo.Text is { Entries: 0, Loading: 0 });
            Check.Throws<InvalidDataException>(() => reader.ReadText(First, 8));
            Check.True(reader.CacheInfo.Chunk is { Entries: 0, Loading: 0 });
            Check.Equal("aaaaaaaa", reader.ReadText(First, 8));
            Check.Equal(3L, reader.CacheInfo.Text.Loads); Check.Equal(2L, reader.CacheInfo.Chunk.Loads);
            Check.Throws<FileNotFoundException>(() => reader.ReadText("synthetic/missing.txt", 100));
            Check.Throws<ArgumentException>(() => reader.ReadIndex("../synthetic", 100));
            Check.Equal("aaaaaaaa", reader.ReadText(First, 8));
        }
        string missing = Path.Combine(Program.Work, "cache-created-after-failure.pvf");
        if (File.Exists(missing)) File.Delete(missing);
        using (var reader = new PvfResourceProvider(missing))
        {
            Check.Throws<FileNotFoundException>(() => reader.Read(First, 8));
            File.Copy(file, missing);
            Check.Bytes(Encoding.ASCII.GetBytes("aaaaaaaa"), reader.Read(First, 8));
        }
        using (var archive = new PvfArchive())
        {
            archive.Load(file);
            Check.Throws<InvalidOperationException>(() => archive.Load(missing));
            Check.Bytes(Encoding.ASCII.GetBytes("aaaaaaaa"), archive.ReadRaw(archive.Find(First)));
        }
        string list = "1 `synthetic/a.txt` 1 `synthetic/b.txt`";
        string indexFile = Write("cache-index-budget", ("list/item.lst", Encoding.ASCII.GetBytes(list), 0));
        using (var reader = new PvfResourceProvider(indexFile))
        {
            Check.Equal(First, reader.ReadIndex("item", list.Length).Entries[1]);
            Check.Equal(First, reader.ReadIndex("item", list.Length).Entries[1]);
            Check.Equal(1L, reader.CacheInfo.Text.Loads);
            Check.Throws<InvalidDataException>(() => reader.ReadIndex("item", list.Length - 1));
            File.SetLastWriteTimeUtc(indexFile, File.GetLastWriteTimeUtc(indexFile).AddSeconds(5));
            Check.Throws<IOException>(() => reader.ReadIndex("item", list.Length));
        }
        byte[] bad = Archive((First, Encoding.ASCII.GetBytes("aaaaaaaa"), 0));
        BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(48 + 16), 9);
        string broken = Path.Combine(Program.Work, "cache-invalid-entry.pvf"); File.WriteAllBytes(broken, bad);
        using (var reader = new PvfResourceProvider(broken))
        {
            Check.Throws<InvalidDataException>(() => reader.ReadText(First, 100));
            Check.Throws<InvalidDataException>(() => reader.ReadText(First, 100));
            Check.True(reader.CacheInfo.Text is { Entries: 0, Loading: 0 });
        }
        using var released = File.Open(broken, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        return Task.CompletedTask;
    }

    internal static string Write(string label, params (string Path, byte[] Body, int Type)[] entries)
    {
        string file = Path.Combine(Program.Work, label + ".pvf");
        File.WriteAllBytes(file, Archive(entries));
        return file;
    }

    // Independent asset-free NKPI writer, following the existing synthetic index
    // fixture and Tool/Generate-SyntheticPvf.py; no production parser/crypto emits
    // the expected plaintext or chunk bytes. Each entry occupies a distinct chunk.
    private static byte[] Archive(params (string Path, byte[] Body, int Type)[] entries)
    {
        var pool = new List<byte>();
        int String(string value) { int at = pool.Count; pool.AddRange(Encoding.ASCII.GetBytes(value)); pool.Add(0); return at * 2; }
        var table = new byte[entries.Length * 24]; var groups = new byte[entries.Length * 8];
        var chunks = new List<byte>();
        for (int i = 0; i < entries.Length; i++)
        {
            var entry = entries[i]; int slash = entry.Path.LastIndexOf('/');
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(i * 24), String(entry.Path[(slash + 1)..]));
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(i * 24 + 4), String(entry.Path[..slash]));
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(i * 24 + 8), i);
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(i * 24 + 16), entry.Body.Length);
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(i * 24 + 20), entry.Type);
            chunks.AddRange(Crypt("mAIn", Compress(entry.Body), 0x269EC3));
            BinaryPrimitives.WriteInt32LittleEndian(groups.AsSpan(i * 8), chunks.Count);
        }
        byte[] Pool(string key, uint mask, byte[] bytes)
        {
            byte[] encoded = Crypt(key, Compress(bytes), 0x269EC9), prefix = new byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(prefix, checked((uint)encoded.Length) ^ mask);
            return prefix.Concat(encoded).ToArray();
        }
        byte[] names = new byte[8].Concat(Pool("stAs", 0xE7ADF7EA, pool.ToArray())).Concat(Pool("stWs", 0xB8DEA7AC, [0, 0])).ToArray();
        byte[] header = new byte[48]; BinaryPrimitives.WriteUInt32LittleEndian(header, 0x69706B6E);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), entries.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(32), chunks.Count);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(36), entries.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(44), names.Length);
        return Crypt("iNfO", header, 0x269EC3).Concat(table).Concat(names).Concat(Crypt("Gidx", groups, 0x269EC3)).Concat(chunks).ToArray();
    }

    private static byte[] Compress(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, true)) zlib.Write(bytes);
        return output.ToArray();
    }

    private static byte[] Crypt(string key, byte[] raw, uint magic)
    {
        uint seed = unchecked(0x339E9711U * key[0] + 0x393U * (key[3] + 0x393U * (key[2] + 0x393U * key[1])));
        byte[] result = (byte[])raw.Clone();
        for (int at = 0; at < result.Length; at += 4)
        {
            uint first = unchecked(0x343FDU * seed + magic); seed = unchecked(0x343FDU * first + magic);
            uint mask = (first & 0xFFFF0000U) + (seed >> 16);
            for (int offset = 0; offset < 4 && at + offset < result.Length; offset++) result[at + offset] ^= (byte)(mask >> (offset * 8));
        }
        return result;
    }
}
