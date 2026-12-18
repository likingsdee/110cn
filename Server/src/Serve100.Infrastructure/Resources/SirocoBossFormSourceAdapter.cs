using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record SirocoBossFormPreparedSource(SirocoBossFormSourceBindings Bindings,
    SirocoBossResourceEvidence DummySource,ImmutableArray<SirocoBossInitialBehavior> InitialBehaviors,
    string MotionAnimationRaw,string ProcTextUtf8Sha256,int ConsumedCharacters,string UnexecutedProcSuffix,string Identity);

/// <summary>Borrowed startup resource preparation. The existing provider owner
/// supplies its verified physical archive witness. No provider is created,
/// retained or disposed here; no gameplay operation or JSON receipt is read.</summary>
public static class SirocoBossFormSourceAdapter
{
    private const int Budget=1024*1024;
    public static SirocoBossFormPreparedSource Prepare(PvfResourceProvider shared,StageProgram ordinary,
        StageArchiveIdentity verifiedProviderArchive,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        var archive=ordinary.Source.Archive??throw new InvalidDataException("Siroco source requires its stage archive evidence.");
        if(ordinary.RaidType!=6||archive.Bytes<=0||verifiedProviderArchive.Bytes!=archive.Bytes
            ||!Digest(archive.Sha256)||!Digest(verifiedProviderArchive.Sha256)
            ||!archive.Sha256.Equals(verifiedProviderArchive.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Siroco stage and verified shared-provider archive differ.");
        void StageEntry(string path,string expected)
        {
            token.ThrowIfCancellationRequested();
            if(!shared.Probe(path).Sha256.Equals(expected,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Siroco stage rule/symbol differs from the supplied shared provider.");
        }
        StageEntry(ordinary.Source.RulePath,ordinary.Source.RuleEntrySha256);
        StageEntry(ordinary.Source.SymbolPath,ordinary.Source.SymbolEntrySha256);
        var index=shared.ReadIndex("monster",Budget).Entries;
        int dummyCode=ordinary.Mode switch {LocalRaidMode.Normal=>109011200,LocalRaidMode.Guide=>109012005,LocalRaidMode.Hard=>109011826,
            _=>throw new InvalidDataException("Siroco mode has no supported initial source controller.")};
        if(!index.TryGetValue(dummyCode,out string? dummyPath))throw new InvalidDataException($"Actual dummy{dummyCode} is absent from the monster index.");
        token.ThrowIfCancellationRequested();string dummyText=shared.ReadText(dummyPath,Budget);
        var dummy=new SirocoBossResourceEvidence(archive,dummyPath,shared.Probe(dummyPath).Sha256);
        string procPath=ResolveProcPath(dummyPath,ProcReference(dummyText));
        token.ThrowIfCancellationRequested();string procText=shared.ReadText(procPath,Budget);
        var proc=new SirocoBossResourceEvidence(archive,procPath,shared.Probe(procPath).Sha256);
        var parsed=SirocoBossInitialProcReader.Read(procText,ordinary.Mode);
        var slots=parsed.Slots.Select(s=>
        {
            string name=$"TRUECOFFIN{s.SymbolKey-220} TYPE";
            if(!ordinary.Symbols.TryGetValue(name,out var symbol)||symbol.Key!=s.SymbolKey)
                throw new InvalidDataException("Actual Proc key differs from its canonical ordinary stage symbol.");
            return new SirocoBossDungeonSourceBinding(new(s.Dungeon),symbol);
        }).ToImmutableArray();
        var forms=ImmutableArray.CreateBuilder<SirocoBossFormSourceBinding>(3);
        foreach(var form in parsed.Behaviors)
        {
            token.ThrowIfCancellationRequested();
            if(!index.TryGetValue(form.MonsterIndex,out string? path))throw new InvalidDataException("Initial Proc monster is absent from the same actual index.");
            // Probe reads and hashes the actual raw entry through this provider.
            var evidence=new SirocoBossResourceEvidence(archive,path,shared.Probe(path).Sha256);
            forms.Add(new(form.BehaviorIndex,form.MonsterIndex,form.PhaseShiftRaw,evidence));
        }
        SirocoBossFormSourceBindings bindings;
        try{bindings=SirocoBossFormSourceBindings.Freeze(ordinary,proc,slots,forms.ToImmutable());}
        catch(SirocoBossFormException error){throw new InvalidDataException("Actual initial Siroco form source binding is unsupported.",error);}
        string textHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(procText)));
        string identity=Hash(w=>
        {
            w.Write("siroco-initial-proc-source-adapter/v1");w.Write(bindings.Identity);
            w.Write(archive.Sha256);w.Write(archive.Bytes);w.Write(dummy.ResourcePath);w.Write(dummy.EntrySha256);
            w.Write(textHash);w.Write(parsed.ConsumedCharacters);
        });
        token.ThrowIfCancellationRequested();
        return new(bindings,dummy,parsed.Behaviors,parsed.MotionAnimationRaw,textHash,parsed.ConsumedCharacters,parsed.UnexecutedSuffix,identity);
    }
    private static bool Digest(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    private static string Hash(Action<BinaryWriter> append)
    {
        using var stream=new MemoryStream();using(var writer=new BinaryWriter(stream,new UTF8Encoding(false,true),true))append(writer);
        return Convert.ToHexString(SHA256.HashData(stream.GetBuffer().AsSpan(0,checked((int)stream.Length))));
    }
    internal static string ProcReference(string dummyText)
    {
        if(dummyText.Length>Budget)throw new InvalidDataException("Dummy text exceeds its source budget.");
        var tags=Regex.Matches(dummyText,@"^[\t ]*\[proc action\][\t ]*\r?$",RegexOptions.Multiline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(tags.Count!=1)throw new InvalidDataException("Actual dummy requires exactly one proc-action reference.");
        var suffix=dummyText[(tags[0].Index+tags[0].Length)..];
        var value=Regex.Match(suffix,@"\A\s*`([^`\r\n]+)`[\t ]*(?:\r?\n|\z)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(!value.Success||!string.IsNullOrWhiteSpace(suffix[value.Length..])&&!suffix[value.Length..].TrimStart().StartsWith("[",StringComparison.Ordinal))
            throw new InvalidDataException("Actual dummy proc action is not one complete quoted path.");
        return value.Groups[1].Value;
    }
    internal static string ResolveProcPath(string dummyPath,string reference)
    {
        string original=dummyPath.Replace('\\','/'),relative=reference.Replace('\\','/');
        if(original.StartsWith('/')||relative.StartsWith('/')||original.Contains(':')||relative.Contains(':')
            ||original.Any(char.IsControl)||relative.Any(char.IsControl)||!original.EndsWith(".mob",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Proc reference must remain an archive-relative monster path.");
        var basis=original.Split('/').ToList();
        if(basis.Count<2||!basis[0].Equals("monster",StringComparison.OrdinalIgnoreCase)||basis.Any(p=>p is "" or "." or ".."))
            throw new InvalidDataException("Indexed dummy path is not a canonical monster entry.");
        basis.RemoveAt(basis.Count-1);
        foreach(string segment in relative.Split('/'))
        {
            if(segment is "" or ".")continue;
            if(segment==".."){if(basis.Count<=1)throw new InvalidDataException("Proc reference escapes the monster archive root.");basis.RemoveAt(basis.Count-1);}
            else basis.Add(segment);
        }
        string resolved=string.Join('/',basis);
        if(!resolved.EndsWith(".act",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Dummy proc reference is not an action entry.");
        return resolved;
    }
}
