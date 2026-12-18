// Shared by the launcher and the resource tool's pure contract tests.
internal static class ResourcePathOwnership
{
    internal const bool DefaultExternallyManaged = false;
    internal const string ExternalArgument = "--resource-paths-external";

    internal static bool TryConsumeArgument(string argument, ref bool externallyManaged)
    {
        if (!string.Equals(argument, ExternalArgument, StringComparison.Ordinal)) return false;
        externallyManaged = true;
        return true;
    }

    // This predicate covers only the launcher's resource stage. In external
    // mode the resource tool still verifies all three installations before
    // reporting RESOURCE_STARTUP_READY or continuing to plugin loading.
    internal static bool IsReady(bool externallyManaged, bool npkInstalled, bool musicInstalled) =>
        externallyManaged || (npkInstalled && musicInstalled);

    internal static void TryInstall<T>(bool externallyManaged, T target,
        Action<T> installNpk, Action<T> installMusic)
    {
        if (externallyManaged) return;
        installNpk(target);
        installMusic(target);
    }
}
