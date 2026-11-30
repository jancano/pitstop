using Pitstop.CMake;
using Pitstop.Core;
using Pitstop.ProjectSystem;
using Pitstop.Xmake;

namespace Pitstop.App.Workspace;

internal sealed class NativeWorkspaceSelection : INativeWorkspaceSession
{
    private readonly string root;
    private readonly XmakeWorkspaceSession xmake;
    private readonly CMakeWorkspaceSession cmake;

    public NativeWorkspaceSelection(string root, XmakeWorkspaceSession xmake, CMakeWorkspaceSession cmake)
    {
        this.root = root;
        this.xmake = xmake;
        this.cmake = cmake;
        Provider = HasBoth ? cmake.PreferredProvider : cmake.Recognized ? CMakeWorkspace.Id : "xmake";
        xmake.Enabled = IsXmake;
        xmake.Changed += WhenChanged;
        cmake.Changed += WhenChanged;
    }

    public string? Provider { get; private set; }
    public bool HasBoth => cmake.Recognized && XmakeService.IsWorkspace(root);
    public bool IsCMake => Provider == CMakeWorkspace.Id && cmake.Recognized;
    public bool IsXmake => Provider == "xmake";
    public string ProviderName => IsCMake ? "CMake" : IsXmake ? "Xmake" : "Native project";
    public bool IsNative => IsCMake || xmake.IsXmake || HasBoth;
    public bool IsEvaluating => IsCMake ? cmake.IsConfiguring : IsXmake && xmake.IsEvaluating;
    public INativeWorkspace? Snapshot => IsCMake ? cmake.Snapshot : IsXmake ? xmake.Snapshot : null;
    public string? Problem => IsCMake
        ? !WorkspaceTrust.Trusts(root) ? "Trust this folder before configuring CMake." : cmake.Problem
        : IsXmake ? xmake.Problem : HasBoth ? "Choose CMake or Xmake for this workspace." : null;
    public event EventHandler? Changed;

    public void Select(string provider)
    {
        if (Provider == provider)
        {
            return;
        }
        cmake.Keep(provider);
        Provider = provider;
        if (!IsCMake)
        {
            cmake.Invalidate();
        }
        xmake.Enabled = IsXmake;
        xmake.Refresh();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void WhenChanged(object? sender, EventArgs args) => Changed?.Invoke(this, EventArgs.Empty);
}
