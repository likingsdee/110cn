using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>A startup snapshot of the native Sizki Arcade modes; handlers only query frozen sets.</summary>
public sealed class LocalArcadeCatalog : ILocalArcadeCatalog
{
    private const string Root="etc/pvparcade/";
    private const string Info=Root+"arcadeinfo.etc",Jobs=Root+"arcadeapcinfolist.etc";
    private const int Budget=1024*1024;
    private readonly PvfResourceProvider? _resources;
    private readonly IReadOnlyDictionary<string,string>? _synthetic;
    private readonly IReadOnlyDictionary<long,string>? _syntheticAics;
    private readonly object _gate=new();
    private ImmutableDictionary<(byte Job,byte Grow,byte Difficulty),LocalArcadeDefinition>? _definitions;
    private ImmutableDictionary<(byte Job,byte Grow,byte Index),LocalArcadeDefinition>? _training;

    public LocalArcadeCatalog(PvfResourceProvider resources)=>_resources=resources??throw new ArgumentNullException(nameof(resources));
    internal LocalArcadeCatalog(IReadOnlyDictionary<string,string> texts,IReadOnlyDictionary<long,string> aics)
    {_synthetic=texts;_syntheticAics=aics;}

    public int Prepare()
    {
        lock(_gate)
        {
            if(_definitions is not null)return _definitions.Count;
            var source=new Source(_resources,_synthetic,_syntheticAics);
            var modes=ParseModes(source.Text(Info));
            var specific=new Dictionary<(byte Job,byte Grow,byte Difficulty),Specific>();
            foreach(var (job,path) in JobPaths(source.Text(Jobs)))
            {
                string text=source.Text(Root+"arcadeapclist/"+path);
                if(string.IsNullOrWhiteSpace(text))continue;
                var grows=new HashSet<byte>();
                foreach(string block in Blocks(text,"Arcade ApcInfo"))
                {
                    int rawGrow=Scalar(block,"growType",0,int.MaxValue);
                    // This server's character contract uses base grow0..5.
                    // The actual female-sword resource declares key45; it
                    // must not be relabelled as grow5 or block all startup.
                    if(rawGrow>5)continue;
                    byte grow=(byte)rawGrow;
                    Require(grows.Add(grow),"Duplicate Arcade grow type");
                    var indices=new HashSet<int>();
                    var rows=Regex.Matches(block,@"(?ims)^\[Arcade index\]\s*(\d+)\s*(.*?)(?=^\[Arcade index\]|\z)");
                    Require(rows.Count==TagCount(block,"Arcade index"),"Malformed Arcade index");
                    foreach(Match row in rows)
                    {
                        int index=checked((int)Integer(row.Groups[1].Value));
                        Require(indices.Add(index),"Duplicate Arcade index for a grow type");
                        if(index is not (0 or 1 or 2 or 80 or 81 or 82) || !modes.ContainsKey((byte)index))continue;
                        string body=row.Groups[2].Value;
                        long[] values=Integers(OneBlock(body,"APC Index"));
                        Require(values.Length%2==0,"Arcade APC Index must contain round and template pairs");
                        var fixedRounds=ImmutableDictionary.CreateBuilder<int,uint>();
                        for(int at=0;at<values.Length;at+=2)
                        {
                            int round=checked((int)values[at]);
                            Require(round>0&&round<=modes[(byte)index].Rounds,"Arcade fixed round exceeds its mode");
                            uint apc=Id(values[at+1]);
                            // The native loader keeps the first pair when a round is repeated.
                            fixedRounds.TryAdd(round,apc);
                        }
                        string[] randomBlocks=Blocks(body,"Random APC Index",required:false);
                        Require(randomBlocks.Length<=1,"Duplicate Arcade random pool");
                        var random=randomBlocks.Length==0?ImmutableHashSet<uint>.Empty:Ids(randomBlocks[0]);
                        Require(specific.TryAdd((job,grow,(byte)index),new(fixedRounds.ToImmutable(),random)),"Duplicate Arcade job rule");
                    }
                }
            }
            var definitions=ImmutableDictionary.CreateBuilder<(byte,byte,byte),LocalArcadeDefinition>();
            var training=ImmutableDictionary.CreateBuilder<(byte,byte,byte),LocalArcadeDefinition>();
            foreach(byte job in Enumerable.Range(0,17).Select(value=>(byte)value))
            foreach(byte grow in Enumerable.Range(0,6).Select(value=>(byte)value))
            foreach(var (index,mode) in modes)
            {
                specific.TryGetValue((job,grow,index),out var own);
                // Native checks capacity against the default pool before choosing a specific pool.
                if(mode.RandomCount+(own?.Fixed.Count??0)<mode.Rounds)continue;
                var random=own is not null&&!own.Random.IsEmpty?own.Random:mode.Random;
                var allowed=random.Union(own?.Fixed.Values??Enumerable.Empty<uint>()).ToImmutableHashSet();
                var definition=new LocalArcadeDefinition(mode.Difficulty,mode.Rounds,mode.Revives,allowed,"")
                {Index=index,FixedOpponents=own?.Fixed??ImmutableDictionary<int,uint>.Empty,RandomOpponents=random};
                (index<=2?definitions:training).Add((job,grow,index),definition);
            }
            foreach(uint id in definitions.Values.Concat(training.Values).SelectMany(value=>value.Opponents).Distinct())source.RequireAic(id);
            string hash=source.Hash();
            _definitions=definitions.ToImmutableDictionary(row=>row.Key,row=>row.Value with {SourceHash=hash});
            _training=training.ToImmutableDictionary(row=>row.Key,row=>row.Value with {SourceHash=hash});
            return _definitions.Count;
        }
    }

    public LocalArcadeDefinition? Get(LocalCharacter character,byte difficulty)
    {
        ArgumentNullException.ThrowIfNull(character);
        lock(_gate)
        {
            if(_definitions is null)throw new InvalidOperationException("Arcade catalog must be prepared before use");
            byte grow=character.Gameplay.Progression.GrowType;
            return character.Job>16||grow>0x3f||(grow&15)>5||difficulty>2?null:
                _definitions.GetValueOrDefault((character.Job,(byte)(grow&15),difficulty));
        }
    }

    public LocalArcadeDefinition? GetTraining(LocalCharacter character,ushort questId)
    {
        ArgumentNullException.ThrowIfNull(character);
        lock(_gate)
        {
            if(_training is null)throw new InvalidOperationException("Arcade catalog must be prepared before use");
            byte grow=character.Gameplay.Progression.GrowType;
            byte index=questId switch {2672=>80,2673=>81,2674=>82,_=>byte.MaxValue};
            return character.Job>16||grow>0x3f||(grow&15)>5||index==byte.MaxValue?null:
                _training.GetValueOrDefault((character.Job,(byte)(grow&15),index));
        }
    }

    private sealed record Mode(byte Difficulty,int Rounds,int Revives,ImmutableHashSet<uint> Random,int RandomCount);
    private sealed record Specific(ImmutableDictionary<int,uint> Fixed,ImmutableHashSet<uint> Random);
    private static Dictionary<byte,Mode> ParseModes(string text)
    {
        var modes=new Dictionary<byte,Mode>();var indices=new HashSet<int>();
        foreach(string block in Blocks(text,"Arcade Info"))
        {
            int index=Scalar(block,"index",0,int.MaxValue);
            Require(indices.Add(index),"Duplicate Arcade mode index");
            if(index is not (0 or 1 or 2 or 80 or 81 or 82))continue;
            int difficulty=Scalar(block,"difficulty",0,2);
            Require(index>2||index==difficulty,"Arcade index and difficulty do not agree");
            int rounds=Scalar(block,"max round",1,byte.MaxValue);
            int revives=Scalar(block,"max UsebleCoin",0,byte.MaxValue);
            var pool=Integers(OneBlock(block,"Random APC Index")).Select(Id).ToArray();
            Require(pool.Length>0,"Arcade default random pool is empty");
            modes.Add((byte)index,new((byte)difficulty,rounds,revives,pool.ToImmutableHashSet(),pool.Length));
        }
        Require(new byte[]{0,1,2}.All(modes.ContainsKey),"Arcade requires native difficulty indices zero through two");
        return modes;
    }
    private static IEnumerable<(byte Job,string Path)> JobPaths(string text)
    {
        var jobs=new HashSet<byte>();int at=0;
        while(at<text.Length)
        {
            if(string.IsNullOrWhiteSpace(text[at..]))break;
            var row=Regex.Match(text[at..],@"\A\s*(\d+)\s+`([A-Za-z0-9_]+\.etc)`",RegexOptions.IgnoreCase);
            Require(row.Success,"Malformed Arcade job index");
            long value=Integer(row.Groups[1].Value);Require(value is >=0 and <=15,"Arcade job is out of range");
            byte job=(byte)value;Require(jobs.Add(job),"Duplicate Arcade job index");
            yield return(job,row.Groups[2].Value.ToLowerInvariant());at+=row.Length;
        }
        Require(jobs.Count>0,"Arcade job index is empty");
    }
    private static string[] Blocks(string text,string name,bool required=true)
    {
        string escaped=Regex.Escape(name);
        var matches=Regex.Matches(text,@"(?ims)^\["+escaped+@"\]\s*(.*?)^\[/"+escaped+@"\]");
        Require(matches.Count==TagCount(text,name)&&matches.Count==TagCount(text,"/"+name)
            &&(!required||matches.Count>0),"Missing or malformed Arcade block: "+name);
        return matches.Select(match=>match.Groups[1].Value).ToArray();
    }
    private static string OneBlock(string text,string name)
    {var blocks=Blocks(text,name);Require(blocks.Length==1,"Duplicate Arcade block: "+name);return blocks[0];}
    private static int TagCount(string text,string name)=>Regex.Matches(text,@"(?im)^\["+Regex.Escape(name)+@"\][ \t]*\r?$").Count;
    private static int Scalar(string text,string name,int minimum,int maximum)
    {
        var matches=Regex.Matches(text,@"(?ims)^\["+Regex.Escape(name)+@"\]\s*([^\[]*)");
        Require(matches.Count==1,"Missing or duplicate Arcade scalar: "+name);
        var values=Integers(matches[0].Groups[1].Value);
        Require(values.Length==1&&values[0]>=minimum&&values[0]<=maximum,"Invalid Arcade scalar: "+name);
        return (int)values[0];
    }
    private static long Integer(string text)
    {Require(long.TryParse(text,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long value),"Invalid Arcade integer");return value;}
    private static long[] Integers(string text)=>text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(Integer).ToArray();
    private static uint Id(long value)
    {Require(value>0&&value<=uint.MaxValue,"Invalid Arcade APC template");return(uint)value;}
    private static ImmutableHashSet<uint> Ids(string text)=>Integers(text).Select(Id).ToImmutableHashSet();
    private static void Require(bool condition,string message)
    {if(!condition)throw new InvalidDataException(message);}

    private sealed class Source(PvfResourceProvider? resources,IReadOnlyDictionary<string,string>? texts,IReadOnlyDictionary<long,string>? aics)
    {
        private readonly Dictionary<string,string> _hashes=new(StringComparer.OrdinalIgnoreCase);
        private IReadOnlyDictionary<long,string>? _aics;
        public string Text(string path)
        {
            if(resources is not null)
            {string value=resources.ReadText(path,Budget);_hashes[path]=resources.Probe(path).Sha256;return value;}
            if(texts is null||!texts.TryGetValue(path,out string? synthetic))throw new FileNotFoundException("Arcade resource is missing",path);
            _hashes[path]=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(synthetic)));return synthetic;
        }
        public void RequireAic(uint id)
        {
            if(_aics is null)
            {
                if(resources is not null)
                {var index=resources.ReadIndex("aicharacter",Budget);_aics=index.Entries;_hashes[index.SourcePath]=resources.Probe(index.SourcePath).Sha256;}
                else
                {
                    _aics=aics??throw new InvalidDataException("Arcade APC index is missing");
                    string rows=string.Join("\n",_aics.OrderBy(row=>row.Key).Select(row=>row.Key+":"+row.Value));
                    _hashes["list/aicharacter.lst"]=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rows)));
                }
            }
            Require(_aics.TryGetValue(id,out string? path),"Arcade references an unknown APC template: "+id);
            Require(!string.IsNullOrWhiteSpace(Text(path!)),"Arcade APC definition is empty");
        }
        public string Hash()
        {
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            digest.AppendData(Encoding.UTF8.GetBytes("LocalArcadeCatalog:v2:native012-training808182:fixed-rounds:specific-random-override:default-capacity\n"));
            foreach(var (path,hash) in _hashes.OrderBy(row=>row.Key,StringComparer.OrdinalIgnoreCase))
                digest.AppendData(Encoding.UTF8.GetBytes(path.ToLowerInvariant()+"\n"+hash+"\n"));
            return Convert.ToHexString(digest.GetHashAndReset());
        }
    }
}
