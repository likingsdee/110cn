using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

public sealed record PreyDungeonTypeBinding(byte StageIndex, StageDungeonId Dungeon,
    string? DeclaredTypeRaw, int NativeTypeRaw, StageSourceSpan Source)
{
    public bool HasDeclaration => DeclaredTypeRaw is not null;
}

/// <summary>Frozen metadata from a prepared ordinary program. Exact native enum
/// values are verified in Docs/Protocols/Raids.md. AREA writes are local policy.
/// This contract neither reads PVF nor authenticates caller-supplied source data.</summary>
public sealed class PreyDungeonTypeBindings
{
    public const string NativeEnumPolicyIdentity =
        "prey-dungeon-type/native-enum-v1; native enum verified; AREA write is local policy";

    private PreyDungeonTypeBindings(string sourceIdentity, string identity,
        ImmutableArray<PreyDungeonTypeBinding> entries)
    { SourceIdentity = sourceIdentity; Identity = identity; Entries = entries; }

    public string SourceIdentity { get; }
    public string Identity { get; }
    public string PolicyIdentity => NativeEnumPolicyIdentity;
    public ImmutableArray<PreyDungeonTypeBinding> Entries { get; }

    public static PreyDungeonTypeBindings Freeze(StageProgram program)
    {
        if (program is null || program.Source is null || program.Common is null
            || program.RaidType != 3 || !LocalRaidModeRules.Supported(program.RaidType,program.Mode)
            || program.Common.PhaseMax != 2 || program.Stages.IsDefault
            || program.Stages.Length != 2 || program.Stages.Any(s => s is null)
            || !program.Stages.Select(s => s.WireIndex).Order().SequenceEqual(new byte[] { 0, 1 }))
            throw Invalid("An ordinary Prey program with exactly phases 0 and 1 is required.");

        var source = program.Source;
        if (string.IsNullOrWhiteSpace(source.RulePath) || string.IsNullOrWhiteSpace(source.SymbolPath)
            || !Digest(source.RuleEntrySha256) || !Digest(source.RuleTextUtf8Sha256)
            || !Digest(source.SymbolEntrySha256) || !Digest(source.SymbolTextUtf8Sha256)
            || source.Archive is not { } archive || !Digest(archive.Sha256) || archive.Bytes <= 0)
            throw Invalid("A complete same-program rule, symbol and archive identity is required.");

        var stages = program.Stages.OrderBy(s => s.WireIndex).ToImmutableArray();
        var builder = ImmutableArray.CreateBuilder<PreyDungeonTypeBinding>();
        foreach (var stage in stages)
        {
            if (!ValidSpan(stage.Source, source.RulePath) || stage.Dungeons.IsDefaultOrEmpty
                || stage.Dungeons.Any(d => d is null)
                || stage.Dungeons.Select(d => d.Id).Distinct().Count() != stage.Dungeons.Length)
                throw Invalid("Each phase requires a complete source span and unique dungeon IDs.");
            foreach (var dungeon in stage.Dungeons.OrderBy(d => d.Id.Value))
            {
                if (dungeon.Id.Value <= 0 || !ValidSpan(dungeon.Source, source.RulePath)
                    || dungeon.Source.StartLine < stage.Source.StartLine
                    || dungeon.Source.EndLine > stage.Source.EndLine)
                    throw Invalid("A positive dungeon ID and a source span inside its phase are required.");
                builder.Add(new(stage.WireIndex, dungeon.Id, dungeon.TypeRaw,
                    NativeType(dungeon.TypeRaw), dungeon.Source));
            }
        }

        // SourceIdentity remains the kernel contract. Identity also binds the
        // typed fields and their spans, which SourceIdentity alone does not hash.
        var entries = builder.ToImmutable();
        string sourceIdentity = StageRuntimeKernel.SourceIdentity(program);
        string identity;
        try
        {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, new UTF8Encoding(false, true), leaveOpen: true))
            {
                writer.Write(NativeEnumPolicyIdentity);
                writer.Write(sourceIdentity);
                writer.Write(program.RaidType);
                writer.Write(program.Common.PhaseMax);
                writer.Write(source.RulePath);
                writer.Write(source.RuleEntrySha256);
                writer.Write(source.RuleTextUtf8Sha256);
                writer.Write(source.SymbolPath);
                writer.Write(source.SymbolEntrySha256);
                writer.Write(source.SymbolTextUtf8Sha256);
                writer.Write(archive.Sha256);
                writer.Write(archive.Bytes);
                writer.Write(stages.Length);
                foreach (var stage in stages)
                { writer.Write(stage.WireIndex); WriteSpan(writer, stage.Source); }
                writer.Write(entries.Length);
                foreach (var entry in entries)
                {
                    writer.Write(entry.StageIndex);
                    writer.Write(entry.Dungeon.Value);
                    writer.Write(entry.HasDeclaration);
                    if (entry.DeclaredTypeRaw is { } declaration) writer.Write(declaration);
                    writer.Write(entry.NativeTypeRaw);
                    WriteSpan(writer, entry.Source);
                }
            }
            identity = Convert.ToHexString(SHA256.HashData(
                stream.GetBuffer().AsSpan(0, checked((int)stream.Length))));
        }
        catch (EncoderFallbackException ex)
        { throw new InvalidDataException("Prey source strings must be valid UTF-16 for strict UTF-8 identity encoding.", ex); }
        return new(sourceIdentity, identity, entries);
    }

    private static int NativeType(string? declaration) => declaration switch
    {
        null => 0,
        "normal" => 0,
        "magic tower" => 1,
        "garden" => 2,
        "big garden" => 3,
        "sanctuary" => 4,
        "slenikon defence" => 5,
        "boss" => 6,
        _ => throw Invalid("Unknown Prey TYPE declaration; no implicit default or normalization is allowed.")
    };

    private static bool Digest(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    private static bool ValidSpan(StageSourceSpan? span, string rulePath) => span is not null
        && string.Equals(span.ResourcePath, rulePath, StringComparison.Ordinal)
        && span.StartLine > 0 && span.EndLine >= span.StartLine && Digest(span.NormalizedLfUtf8Sha256);
    private static void WriteSpan(BinaryWriter writer, StageSourceSpan span)
    {
        writer.Write(span.ResourcePath); writer.Write(span.StartLine); writer.Write(span.EndLine);
        writer.Write(span.NormalizedLfUtf8Sha256);
    }
    private static InvalidDataException Invalid(string message) => new(message);
}
