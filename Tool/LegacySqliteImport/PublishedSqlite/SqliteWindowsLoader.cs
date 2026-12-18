using System.Reflection;
using System.Runtime.InteropServices;

namespace Serve100.Infrastructure.Storage;

/// <summary>Windows extended paths for the bundled SQLite library and long database files.</summary>
internal static class SqliteWindowsLoader
{
    private static readonly Lazy<bool> Registration = new(RegisterProvider, LazyThreadSafetyMode.ExecutionAndPublication);
    // DllImport entry points can retain this handle. It belongs to the process,
    // not a store/connection; never unload it while those entry points exist.
    private static readonly Lazy<nint> Library = new(LoadLibrary, LazyThreadSafetyMode.ExecutionAndPublication);

    internal static void Register()
    {
        if (OperatingSystem.IsWindows()) _ = Registration.Value;
    }

    // SQLite appends journal/WAL names to the main filename. A main path below
    // MAX_PATH can therefore still exceed it during a transaction. Normalize
    // every Windows path rather than guessing each possible sidecar suffix.
    internal static string DatabasePath(string absolutePath) =>
        OperatingSystem.IsWindows() ? ExtendedPath(absolutePath) : absolutePath;

    private static bool RegisterProvider()
    {
        NativeLibrary.SetDllImportResolver(typeof(SQLitePCL.SQLite3Provider_e_sqlite3).Assembly, Resolve);
        return true;
    }

    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath) =>
        name == "e_sqlite3" && assembly == typeof(SQLitePCL.SQLite3Provider_e_sqlite3).Assembly ? Library.Value : nint.Zero;

    private static nint LoadLibrary()
    {
        Assembly provider = typeof(SQLitePCL.SQLite3Provider_e_sqlite3).Assembly;
        string directory = Path.GetDirectoryName(provider.Location)
            ?? throw new DllNotFoundException("The bundled SQLite provider must have a local assembly location.");
        string rid = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "win-x64",
            Architecture.X86 => "win-x86",
            Architecture.Arm64 => "win-arm64",
            _ => throw new PlatformNotSupportedException("The bundled SQLite package does not support this Windows process architecture.")
        };
        // These are the package's framework-dependent and RID-specific layouts.
        // Both are relative to the fixed provider assembly, never CWD or PATH.
        string runtime = Path.Combine(directory, "runtimes", rid, "native", "e_sqlite3.dll");
        string flat = Path.Combine(directory, "e_sqlite3.dll");
        string nativePath = File.Exists(runtime) ? runtime : File.Exists(flat) ? flat
            : throw new DllNotFoundException($"Bundled SQLite native library missing: {runtime}; {flat}");
        return NativeLibrary.Load(ExtendedPath(nativePath), provider,
            DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32);
    }

    private static string ExtendedPath(string absolutePath)
    {
        if (absolutePath.StartsWith(@"\\?\", StringComparison.Ordinal)) return absolutePath;
        return absolutePath.StartsWith(@"\\", StringComparison.Ordinal)
            ? @"\\?\UNC\" + absolutePath[2..] : @"\\?\" + absolutePath;
    }
}
