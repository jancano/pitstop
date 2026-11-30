using Pitstop.ProjectSystem;

namespace Pitstop.App.Workspace;

internal interface INativeWorkspaceSession
{
    string ProviderName { get; }
    bool IsNative { get; }
    bool IsEvaluating { get; }
    INativeWorkspace? Snapshot { get; }
    string? Problem { get; }
    event EventHandler? Changed;
}
