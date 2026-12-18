using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;

namespace Serve100.Tests;

internal static class ArchitectureTests
{
    private static readonly Dictionary<string, string[]> Dependencies = new(StringComparer.Ordinal)
    {
        ["Serve100.Host"] = ["Serve100.Protocol", "Serve100.Game", "Serve100.Infrastructure"],
        ["Serve100.Protocol"] = [],
        ["Serve100.Game"] = [],
        ["Serve100.Infrastructure"] = ["Serve100.Game"],
        ["Serve100.Tests"] = ["Serve100.Host", "Serve100.Protocol", "Serve100.Game", "Serve100.Infrastructure"]
    };

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Architecture: five projects and actual compiled dependency boundaries", CurrentBoundaries);
        yield return ("Architecture: forbidden project, Socket and SQL references are rejected", RejectedDependencies);
    }

    private static string ProjectPath(string project) => Path.Combine(Program.Root,
        project == "Serve100.Tests" ? "tests" : "src", project, project + ".csproj");

    private static Task CurrentBoundaries()
    {
        var solution = XDocument.Load(Path.Combine(Program.Root, "Serve100.Next.slnx"));
        var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var projects = solution.Descendants("Project")
            .Select(node => Path.GetFullPath(node.Attribute("Path")!.Value, Program.Root)).ToArray();
        Check.Equal(Dependencies.Count, projects.Length);
        Check.True(projects.ToHashSet(comparison).SetEquals(Dependencies.Keys.Select(ProjectPath)),
            "The solution must retain the five declared projects");
        foreach (string project in Dependencies.Keys)
        {
            ValidateProject(project, XDocument.Load(ProjectPath(project)));
            using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, project + ".dll"));
            ValidateCompiled(project, stream);
        }
        return Task.CompletedTask;
    }

    private static void ValidateProject(string project, XDocument document)
    {
        if (project != "Serve100.Tests" && document.Descendants("PackageReference").Any(reference =>
            IsSqliteDependency(reference.Attribute("Include")?.Value ?? "")))
            throw new InvalidOperationException($"Architecture: {project} cannot use SQLite in the runtime dependency graph");
        foreach (var reference in document.Descendants().Where(node => node.Name.LocalName == "ProjectReference"))
        {
            string include = reference.Attribute("Include")?.Value
                ?? throw new InvalidOperationException("Architecture: ProjectReference must declare an explicit Include");
            string path = Path.GetFullPath(include.Replace('\\', Path.DirectorySeparatorChar),
                Path.GetDirectoryName(ProjectPath(project))!);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            string target = Dependencies.Keys.SingleOrDefault(name => string.Equals(ProjectPath(name), path, comparison))
                ?? throw new InvalidOperationException("Architecture: unknown project reference " + include);
            RequireDependency(project, target);
        }
    }

    private static void RequireDependency(string project, string target)
    {
        if (!Dependencies[project].Contains(target, StringComparer.Ordinal))
        {
            throw new InvalidOperationException($"Architecture: {project} cannot reference {target}");
        }
        Check.True(true);
    }

    private static void ValidateCompiled(string project, Stream stream)
    {
        // 编译后的引用已消除别名、限定名和静态调用的拼写差异，不依赖文本关键词搜索。
        using var image = new PEReader(stream);
        var metadata = image.GetMetadataReader();
        foreach (var handle in metadata.AssemblyReferences)
        {
            string name = metadata.GetString(metadata.GetAssemblyReference(handle).Name);
            if (project != "Serve100.Tests" && IsSqliteDependency(name))
                throw new InvalidOperationException($"Architecture: {project} cannot reference {name}");
            if (name.StartsWith("Serve100.", StringComparison.Ordinal))
            {
                RequireDependency(project, name);
            }
        }
        if (project is not "Serve100.Game" and not "Serve100.Protocol")
        {
            return;
        }
        foreach (var handle in metadata.TypeReferences)
        {
            string name = TypeName(metadata, handle);
            if (name.StartsWith("System.Net.Sockets.", StringComparison.Ordinal)
                || name.StartsWith("System.Data.", StringComparison.Ordinal)
                || name.StartsWith("Microsoft.Data.Sqlite.", StringComparison.Ordinal)
                || name.StartsWith("SQLitePCL.", StringComparison.Ordinal)
                || name.StartsWith("MySqlConnector.", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Architecture: {project} cannot directly use {name}");
            }
        }
        Check.True(true);
    }

    private static bool IsSqliteDependency(string name) =>
        name.StartsWith("Microsoft.Data.Sqlite", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("SQLitePCLRaw", StringComparison.OrdinalIgnoreCase);

    private static string TypeName(MetadataReader metadata, TypeReferenceHandle handle)
    {
        var type = metadata.GetTypeReference(handle);
        string name = metadata.GetString(type.Name);
        if (type.ResolutionScope.Kind == HandleKind.TypeReference)
        {
            return TypeName(metadata, (TypeReferenceHandle)type.ResolutionScope) + "." + name;
        }
        string space = metadata.GetString(type.Namespace);
        return space.Length == 0 ? name : space + "." + name;
    }

    private static Task RejectedDependencies()
    {
        var invalidProject = XDocument.Parse("""
            <Project><ItemGroup><ProjectReference Include="../Serve100.Protocol/Serve100.Protocol.csproj" /></ItemGroup></Project>
            """);
        Check.Throws<InvalidOperationException>(() => ValidateProject("Serve100.Game", invalidProject));
        Check.Throws<InvalidOperationException>(() => ValidateProject("Serve100.Infrastructure", invalidProject));
        var runtimeSqlite = XDocument.Parse("""
            <Project><ItemGroup><PackageReference Include="Microsoft.Data.Sqlite" /></ItemGroup></Project>
            """);
        Check.Throws<InvalidOperationException>(() => ValidateProject("Serve100.Infrastructure", runtimeSqlite));

        // 独立构造最小PE元数据，验证违规未能进入正式代码时，检查器自身也会拒绝它。
        foreach (var (assembly, space, type) in new[]
        {
            ("Serve100.Protocol", "Serve100.Protocol", "WirePacket"),
            ("System.Net.Sockets", "System.Net.Sockets", "Socket"),
            ("System.Data.Common", "System.Data.Common", "DbConnection"),
            ("Microsoft.Data.Sqlite", "Microsoft.Data.Sqlite", "SqliteConnection"),
            ("SQLitePCLRaw.core", "SQLitePCL", "raw"),
            ("MySqlConnector", "MySqlConnector", "MySqlConnection")
        })
        {
            using var fixture = ReferenceFixture(assembly, space, type);
            Check.Throws<InvalidOperationException>(() => ValidateCompiled("Serve100.Game", fixture));
        }
        using var runtimeImage = ReferenceFixture("Microsoft.Data.Sqlite", "Microsoft.Data.Sqlite", "SqliteConnection");
        Check.Throws<InvalidOperationException>(() => ValidateCompiled("Serve100.Host", runtimeImage));
        using var allowed = ReferenceFixture("System.Collections.Immutable", "System.Collections.Immutable", "ImmutableArray`1");
        ValidateCompiled("Serve100.Game", allowed);
        return Task.CompletedTask;
    }

    private static MemoryStream ReferenceFixture(string assembly, string space, string type)
    {
        var metadata = new System.Reflection.Metadata.Ecma335.MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString("architecture-fixture.dll"),
            metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
        metadata.AddAssembly(metadata.GetOrAddString("ArchitectureFixture"), new Version(1, 0, 0, 0),
            default, default, 0, AssemblyHashAlgorithm.None);
        var reference = metadata.AddAssemblyReference(metadata.GetOrAddString(assembly), new Version(1, 0, 0, 0),
            default, default, 0, default);
        metadata.AddTypeReference(reference, metadata.GetOrAddString(space), metadata.GetOrAddString(type));
        metadata.AddTypeDefinition(TypeAttributes.NotPublic, default, metadata.GetOrAddString("<Module>"), default,
            System.Reflection.Metadata.Ecma335.MetadataTokens.FieldDefinitionHandle(1),
            System.Reflection.Metadata.Ecma335.MetadataTokens.MethodDefinitionHandle(1));
        var image = new ManagedPEBuilder(new PEHeaderBuilder(imageCharacteristics: Characteristics.Dll),
            new System.Reflection.Metadata.Ecma335.MetadataRootBuilder(metadata), new BlobBuilder());
        var bytes = new BlobBuilder();
        image.Serialize(bytes);
        return new MemoryStream(bytes.ToArray(), writable: false);
    }
}
