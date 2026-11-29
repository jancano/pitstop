namespace Pitstop.App.Settings;

public sealed record NativeToolchainProfile(string Id, string Name, NativeToolPaths Tools)
{
    internal const string ManagedId = ManagedNativeToolchain.ReferenceId;
}
