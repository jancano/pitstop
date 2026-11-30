using Pitstop.App.ToolWindows;
using Pitstop.App.Workspace;
using Pitstop.CMake;
using Pitstop.Core;

namespace Pitstop.App;

public partial class MainWindow
{
    private void AddCMakeActions()
    {
        actions!.Add(new IdeAction(AppActions.SelectNativeProvider, "Select Native Project System…", "Build",
            _ => IdeErrors.Observe(SelectNativeProviderAsync()))
        {
            WhyNot = context => context.ByAgent ? Refusals.AsksThePerson
                : session.Native is { HasBoth: true } ? null : "This workspace has only one native project system.",
            Menus = [new MenuPlace("Build", 2, 9)],
        });
        actions.Add(new IdeAction(AppActions.ConfigureCMake, "Configure CMake Project…", "Build",
            _ => IdeErrors.Observe(ConfigureCMakeAsync()))
        {
            WhyNot = context => context.ByAgent ? Refusals.AsksThePerson : Untrusted()
                ?? (session.Native is { IsCMake: true } && session.CMake is { IsConfiguring: false, IsBuilding: false }
                    ? null : "Select CMake and wait for any active operation."),
            Menus = [new MenuPlace("Build", 2, 10)],
        });
        actions.Add(new IdeAction(AppActions.CancelCMakeConfigure, "Cancel CMake Configuration", "Build", _ => session.CMake?.Cancel())
        {
            WhyNot = _ => session.Native is { IsCMake: true } && session.CMake is { IsConfiguring: true } ? null
                : "No CMake configuration is active.",
        });
    }

    private async Task SelectNativeProviderAsync()
    {
        ProjectSession current = session;
        if (current.Native is not { HasBoth: true } native)
        {
            return;
        }
        ChoiceDialog dialog = new("Native Project System",
            "This folder contains CMakeLists.txt and xmake.lua. Choose the project system Pitstop should use.", ["CMake", "Xmake"], null);
        string? answer = await dialog.ShowDialog<string?>(this);
        if (session == current && !current.IsEnded && answer is not null)
        {
            native.Select(answer == "CMake" ? CMakeWorkspace.Id : "xmake");
        }
    }

    private async Task ConfigureCMakeAsync()
    {
        ProjectSession current = session;
        if (current.Native is not { IsCMake: true } || current.CMake is not { IsBuilding: false, IsConfiguring: false } cmake
            || !current.Trusted || current.Folder is not { } root)
        {
            return;
        }
        CMakeConfigureDialog dialog = new(cmake, root, Settings.EffectiveNativeTools);
        if (await dialog.ShowDialog<CMakeProfile?>(this) is not { } profile || session != current || current.IsEnded || !current.Trusted)
        {
            return;
        }
        Dock.Show(ToolWindowIds.Build);
        Bottom.Build.Append("Configuring CMake project…\n");
        await cmake.ConfigureAsync(profile, words => UiThread.Post(() =>
        {
            if (session == current && !current.IsEnded)
            {
                Bottom.Build.Append(words);
            }
        }));
        if (session == current && !current.IsEnded)
        {
            Bottom.Build.Append(cmake.Problem is { } problem ? $"\n{problem}\n" : "\nCMake configuration finished.\n", error: cmake.Problem is not null);
            UpdateNativeReadiness();
        }
    }

    private bool ShowCMakeReadiness()
    {
        if (session.Native is { HasBoth: true, Provider: null })
        {
            Explorer.ShowNativeReadiness("Choose the project system for this workspace.", "Select Project System",
                () => IdeErrors.Observe(SelectNativeProviderAsync()));
            return true;
        }
        if (session.Native is not { IsCMake: true } || session.CMake is not { } cmake)
        {
            return false;
        }
        if (!session.Trusted)
        {
            Explorer.ShowNativeReadiness("Trust this folder before configuring CMake.", "Trust Folder", () => Request(AppActions.TrustFolder));
        }
        else if (cmake.IsConfiguring)
        {
            Explorer.ShowNativeReadiness("Configuring CMake targets…", "Cancel", cmake.Cancel);
        }
        else if (cmake.Snapshot is null || cmake.Problem is not null)
        {
            Explorer.ShowNativeReadiness(cmake.Problem is null ? "Configure CMake to discover targets." : "CMake needs configuration.",
                "Configure", () => IdeErrors.Observe(ConfigureCMakeAsync()), details: cmake.Problem);
        }
        else if (cmake.Snapshot.CompilationDatabaseProblem is { } problem)
        {
            Explorer.ShowNativeReadiness("C++ analysis is limited for this configuration.", details: problem);
        }
        else
        {
            Explorer.ShowNativeReadiness(null);
        }
        return true;
    }
}
