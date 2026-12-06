using Avalonia.Platform.Storage;
using System.Text;
using Pitstop.App.CSharp;
using Pitstop.App.Editors;
using Pitstop.App.ToolWindows;
using Pitstop.App.Workspace;
using Pitstop.CMake;
using Pitstop.Core;
using Pitstop.Text;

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
        actions.Add(new IdeAction(AppActions.CMakeSourceMembership, "Add Existing File to CMake Target…", "Explorer",
            context => IdeErrors.Observe(AddCMakeSourceAsync((CMakeTarget)RowOf(context)!.NativeTarget!)))
        {
            WhyNot = context => context.ByAgent ? Refusals.AsksThePerson : Untrusted()
                ?? (RowOf(context)?.NativeTarget is CMakeTarget && session.CMake?.WhyNotBuild is null
                    ? null : "Choose a configured CMake target."),
        });
        actions.Add(new IdeAction(AppActions.CMakeProjectChanges, "Edit CMake Project…", "Explorer",
            context => IdeErrors.Observe(ShowCMakeProjectChangesAsync(RowOf(context)?.NativeTarget as CMakeTarget,
                RowOf(context)?.NativeTarget is CMakeTarget ? CMakeEditOperation.CppSource : CMakeEditOperation.Target)))
        {
            WhyNot = context => context.ByAgent ? Refusals.AsksThePerson : CMakeChangeRefusal(),
            Menus = [new MenuPlace("Build", 2, 11)],
        });
    }

    private string? CMakeChangeRefusal() => Untrusted() ?? (session.Native is { IsCMake: true } && session.CMake is { WhyNotBuild: null }
        ? null : "Configure a CMake workspace before planning changes.");

    private async Task ShowCMakeProjectChangesAsync(CMakeTarget? target, CMakeEditOperation operation)
    {
        ProjectSession owner = session;
        if (CMakeChangeRefusal() is not null || owner.NativeWorkspace is not CMakeWorkspace snapshot || owner.CMake is not { } cmake)
        {
            return;
        }
        CMakeProjectEditDialog dialog = new(snapshot, owner.Modules?.Snapshot, target, operation, path => Editors.Find(path)?.Text.Version);
        if (await dialog.ShowDialog<CMakeReviewedChange?>(this) is not { Plan: { } edit } reviewed || session != owner || owner.IsEnded
            || !ReferenceEquals(owner.NativeWorkspace, snapshot) || CMakeChangeRefusal() is not null)
        {
            return;
        }
        if (HasUnsavedScriptChanges(edit.Script) || ReadOnlyFiles.Holds(edit.Script) || Editors.Find(edit.Script)?.Text.Version != reviewed.ScriptVersion)
        {
            status.Text = "Save the CMake script and review the change again.";
            return;
        }
        try
        {
            using (CommandHistory.Recording changes = Editors.Commands.RecordWrites("Edit CMake Project"))
            {
                edit.CheckNewFile();
                if (edit.NewFile is { } path)
                {
                    if (ReadOnlyFiles.Holds(path) || Editors.Find(path) is not null)
                    {
                        throw new IOException("The proposed file is open or read-only.");
                    }
                    using FileStream created = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                    changes.Made(path);
                    try
                    {
                        string content = edit.Content ?? "";
                        created.Write(Encoding.UTF8.GetBytes(content));
                        changes.Wrote(path, TextSnapshot.From(""), TextSnapshot.From(content));
                    }
                    catch (IOException)
                    {
                        created.Close();
                        throw new WorkspaceEditFailed(await changes.TakenBackAsync("The new source file could not be written."));
                    }
                }
                changes.Change(edit.Script, edit.ApplyTo);
                await WorkspaceEdits.WrittenAsync(changes, await changes.WriteAsync());
            }
            if (session != owner || owner.IsEnded || !owner.Trusted)
            {
                return;
            }
            Dock.Show(ToolWindowIds.Build);
            Bottom.Build.Append("Configuring updated CMake project…\n");
            await cmake.ConfigureAfterEditAsync(snapshot.Profile, edit, output => UiThread.Post(() =>
            {
                if (session == owner && !owner.IsEnded)
                {
                    Bottom.Build.Append(output);
                }
            }));
            if (session == owner && !owner.IsEnded)
            {
                status.Text = cmake.Problem ?? "CMake project updated.";
                Bottom.Build.Append(cmake.Problem is { } issue ? $"\n{issue}\n" : "\nCMake configuration finished.\n", error: cmake.Problem is not null);
                if (edit.NewFile is { } source)
                {
                    OpenFile(source);
                }
            }
        }
        catch (Exception issue) when (issue is CMakeException or IOException or ArgumentException or UnauthorizedAccessException or UntrustedFolderException or WorkspaceEditFailed)
        {
            status.Text = issue.Message;
        }
    }

    private async Task AddCMakeSourceAsync(CMakeTarget target)
    {
        ProjectSession owner = session;
        if (owner.NativeWorkspace is not CMakeWorkspace snapshot || !owner.Trusted)
        {
            return;
        }
        IStorageFile? picked = (await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = $"Add File to {target.Name}",
        })).FirstOrDefault();
        if (picked?.TryGetLocalPath() is not { } source || session != owner || owner.IsEnded)
        {
            return;
        }
        try
        {
            CMakeMembershipEdit edit = await BackgroundWork.Run(() => CMakeProjectEdits.AddExistingSource(snapshot, target, source));
            if (!Current())
            {
                return;
            }
            ChoiceDialog preview = new("Review CMake Membership",
                $"Add this line to {Path.GetRelativePath(snapshot.Root, edit.Script)}\n\n{edit.Line}", ["Apply Change"], null);
            if (await preview.ShowDialog<string?>(this) != "Apply Change" || !Current())
            {
                return;
            }
            if (HasUnsavedScriptChanges(edit.Script) || ReadOnlyFiles.Holds(edit.Script))
            {
                status.Text = "The CMake script has unsaved edits or is read-only. Review it in the editor.";
                return;
            }
            using CommandHistory.Recording changes = Editors.Commands.RecordWrites("Add CMake Source Membership");
            changes.Change(edit.Script, edit.ApplyTo);
            await WorkspaceEdits.WrittenAsync(changes, await changes.WriteAsync());
            if (Current())
            {
                status.Text = $"Added {Path.GetFileName(source)} to {target.Name}. Configure CMake to refresh the target.";
            }
        }
        catch (Exception issue) when (issue is CMakeException or IOException or ArgumentException or UnauthorizedAccessException or UntrustedFolderException or WorkspaceEditFailed)
        {
            status.Text = issue.Message;
        }

        bool Current() => session == owner && !owner.IsEnded && owner.Trusted
            && ReferenceEquals(owner.NativeWorkspace, snapshot) && owner.NativeProjectProblem is null;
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
        else if (cmake.Snapshot is { CompilationDatabaseProblem: { } problem } snapshot
            && !(snapshot.AwaitingModuleMapsOnly && session.Modules?.Snapshot is { IsComplete: true, Providers.IsEmpty: true, Dependencies.IsEmpty: true } graph
                && ReferenceEquals(graph.Workspace, snapshot)))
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
