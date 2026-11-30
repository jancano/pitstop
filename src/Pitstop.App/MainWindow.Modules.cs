using System.Collections.Immutable;
using Avalonia.Controls;
using Pitstop.App.CSharp;
using Pitstop.App.Explorer;
using Pitstop.App.Settings;
using Pitstop.App.ToolWindows;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Text;
using Pitstop.Modules;

namespace Pitstop.App;

public partial class MainWindow
{
    private ModuleGraphView? moduleGraph;

    private void AddModules()
    {
        AddCMakeActions();
        Dock.Add(new Docking.ToolWindow(ToolWindowIds.ModuleGraph, "Module Dependencies", IconKeys.Reference, () =>
        {
            ModuleGraphView graph = new();
            graph.GoTo += (_, path) => NavigateTo(path, default(TextPosition));
            moduleGraph = graph;
            FollowModuleGraph();
            return graph;
        }, Docking.ToolAnchor.BottomLeft)
        {
            Serves = ToolWindowServes.XmakeProjects,
            Action = AppActions.ModuleGraph,
            Activate = () => ShowModuleGraph(),
            ActionRefusal = NeedsModuleWorkspace,
            Menus = [new MenuPlace("View", 1, 4)],
        });
        actions!.Add(new IdeAction(AppActions.ShowModules, "Show Modules in Explorer", "Explorer", _ => ShowModules())
        {
            WhyNot = _ => NeedsModuleWorkspace(), Menus = [new MenuPlace("View", 1, 3)],
        });
        actions.Add(new IdeAction(AppActions.CppAnalysisContext, "Select C++ Analysis Context", "C++ Modules", c => ShowCppContexts(c.File!))
        {
            WhyNot = c => c.File is not { } file ? Refusals.NoFile
                : !session.Trusted ? Refusals.Untrusted
                : session.Cpp?.AnalysisContextsFor(file.Path).Any() != true ? "No evaluated analysis context for this file." : null,
        });
        actions.Add(new IdeAction(AppActions.InspectModuleApi, "Inspect Module API", "C++ Modules", context => ShowModuleApi(ProviderOf(context)))
        {
            WhyNot = context => NeedsModuleWorkspace() ?? (ProviderOf(context) is null ? "Select a module provider." : null)
                ?? (session.Modules?.Semantics is null ? "Waiting for module source analysis." : null),
            Menus = [new MenuPlace("Navigate", 2, 10)],
        });
        actions.Add(new IdeAction(AppActions.ModuleReexporters, "Find Module Re-exporters", "C++ Modules", context =>
        {
            ShowModuleGraph(ProviderOf(context));
            if (moduleGraph is { } graph)
            {
                graph.ReexportsOnly = true;
            }
        })
        {
            WhyNot = context => NeedsModuleWorkspace() ?? (ProviderOf(context) is null || session.Modules?.Semantics is null
                ? "Select a module with current source analysis." : null),
        });
        actions.Add(new IdeAction(AppActions.ModulePackage, "Reveal in Xrepo Package Manager", "C++ Modules", context =>
        {
            if (ProviderOf(context)?.Package is { } package)
            {
                ShowNativePackageInstallation(package);
            }
        })
        {
            WhyNot = context => NativeEditRefusal(context, needsTarget: false)
                ?? (ProviderOf(context)?.Package is null ? "Select a module with a confirmed package owner." : null),
        });
        actions.Add(new IdeAction(AppActions.RenameModule, "Rename Module…", "C++ Modules", context => ShowModuleRename(ProviderOf(context), partition: false))
        {
            WhyNot = context => context.ByAgent ? Refusals.AsksThePerson : ModuleRenameRefusal(ProviderOf(context), partition: false),
        });
        actions.Add(new IdeAction(AppActions.RenamePartition, "Rename Partition…", "C++ Modules", context => ShowModuleRename(ProviderOf(context), partition: true))
        {
            WhyNot = context => context.ByAgent ? Refusals.AsksThePerson : ModuleRenameRefusal(ProviderOf(context), partition: true),
        });
        actions.Add(new IdeAction(AppActions.OrganizeModuleImports, "Review Duplicate Module Imports…", "C++ Modules",
            context => IdeErrors.Observe(OrganizeModuleImportsAsync(context.File!)))
        {
            WhyNot = context => context.ByAgent ? Refusals.AsksThePerson : NeedsModuleWorkspace()
                ?? (context.File is not { HoldsText: true, IsReadOnly: false, Language.Id: Pitstop.Lsp.LanguageIds.Cpp }
                    ? "Open a writable C++ file." : session.Modules?.Semantics is null ? "Wait for module source analysis." : null),
        });
        actions.Add(new IdeAction(AppActions.GoToModule, "Go to Module", "C++ Modules", _ =>
        {
            if (ModuleAtCaret() is { } provider)
            {
                if (session.Modules?.Semantics?.For(provider.Unit) is not { } source
                    || source.Directives.FirstOrDefault(directive => directive.Kind == ModuleDirectiveKind.Declaration)?.NameRange is not { } name
                    || !NavigateModuleEvidence(source, name))
                {
                    NavigateTo(provider.Unit.Source, default(TextPosition));
                }
            }
        }) { WhyNot = _ => NeedsModuleWorkspace() ?? MissingProvider(), Menus = [new MenuPlace("Navigate", 2, 8)] });
        actions.Add(new IdeAction(AppActions.RevealModule, "Reveal Module in Explorer", "C++ Modules", _ => ShowModules(ModuleAtCaret()?.Unit.Source))
        { WhyNot = _ => NeedsModuleWorkspace() ?? MissingProvider() });
        actions.Add(new IdeAction(AppActions.ModuleConsumers, "Find Module Consumers", "C++ Modules", _ => ShowModuleGraph(ModuleAtCaret()))
        { WhyNot = _ => NeedsModuleWorkspace() ?? MissingProvider(), Menus = [new MenuPlace("Navigate", 2, 9)] });
        actions.Add(new IdeAction(AppActions.NewModule, "Add C++ Module…", "C++ Modules", c =>
        {
            if (session.Native is { IsCMake: true })
            {
                IdeErrors.Observe(ShowCMakeProjectChangesAsync(RowOf(c)?.NativeTarget as Pitstop.CMake.CMakeTarget, CMakeEditOperation.Module));
            }
            else
            {
                ShowNativeModule(ModuleUnitKind.PrimaryInterface, RowOf(c)?.NativeTarget as Pitstop.Xmake.XmakeTarget);
            }
        })
        {
            WhyNot = c => c.ByAgent ? Refusals.AsksThePerson : session.Native is { IsCMake: true } ? CMakeChangeRefusal()
                : NativeEditRefusal(c, needsTarget: true),
            Menus = [new MenuPlace("File", 0, 5)],
        });

        string? MissingProvider() => ModuleAtCaret() is null ? "Place the caret on a module with a confirmed provider." : null;
    }

    private void ShowModuleRename(ModuleProvider? subject, bool partition)
    {
        if (ModuleRenameRefusal(subject, partition) is not null || subject is null || session.Modules is not { Semantics: { } semantics } modules)
        {
            return;
        }
        ProjectSession owner = session;
        ModuleRenameDialog dialog = new(modules, semantics, subject, Editors, () => session == owner && !owner.IsEnded && owner.Trusted) { Diffs = Diffs };
        IdeErrors.Observe(dialog.ShowDialog(this));
    }

    private string? ModuleRenameRefusal(ModuleProvider? subject, bool partition) => NeedsModuleWorkspace()
        ?? (session.Modules?.Semantics is null ? "Wait for module source analysis."
            : subject is not { Origin: ModuleOrigin.Workspace, Package: null } provider ? "Select a writable workspace module."
            : partition && provider.Kind is not (ModuleUnitKind.InterfacePartition or ModuleUnitKind.InternalPartition) ? "Select an interface or internal partition."
            : !partition && provider.Kind != ModuleUnitKind.PrimaryInterface ? "Select the primary module interface." : null);

    private void ShowModuleApi(ModuleProvider? provider)
    {
        if (provider is null || session.Modules is not { Semantics: { } semantics } modules || !session.Trusted)
        {
            return;
        }
        ProjectSession owner = session;
        ModuleApiDialog dialog = new(modules, provider, semantics, NavigateModuleEvidence,
            source => owner != session || Editors.Find(source.Unit.Source) is { HoldsText: true } file
                && ModuleSemanticAnalyzer.Digest(file.Text.Snapshot.ToString()) != source.SourceDigest)
        {
            NavigateExportAlias = entry => owner == session && ReferenceEquals(modules.Semantics, semantics) && NavigateStandardLibraryExport(entry),
        };
        dialog.PerformanceRequested += (_, _) => ShowPerformanceExplorer(provider);
        IdeErrors.Observe(dialog.ShowDialog(this));
    }

    private ModuleProvider? ProviderOf(ActionContext context) => RowOf(context)?.ModuleProvider is { } selected
        && session.Modules?.Snapshot?.Named(selected.Name).Contains(selected) == true ? selected : ModuleAtCaret();

    private async Task OrganizeModuleImportsAsync(OpenDocument file)
    {
        if (session.Modules?.Semantics is not { } semantics || !session.Trusted || file.IsReadOnly)
        {
            return;
        }
        string? target = session.Cpp?.TargetFor(file.Path);
        TranslationUnit[] units = [.. semantics.Dependencies.UnitsFor(file.Path).Where(unit => target is null || unit.Context.Target == target).Take(2)];
        TextSnapshot text = file.Text.Snapshot;
        int version = file.Text.Version;
        ImmutableArray<ModuleSourceRange> edits = units is [TranslationUnit unit]
            ? ModuleImportOrganization.DuplicateImports(semantics, unit, text.ToString()) : [];
        if (edits.IsEmpty)
        {
            status.Text = "No duplicate module imports with current compiler evidence.";
            return;
        }
        string lines = string.Join("\n", edits.Select(range =>
        {
            int line = text.GetPosition(range.Start).Line;
            return $"Line {line + 1}   {text.GetLineText(line).Trim()}";
        }));
        if (!await ConfirmAsync("Review Duplicate Module Imports", $"Remove these duplicate import declarations from {file.Name}.\n\n{lines}", "Remove Imports", null))
        {
            return;
        }
        if (!session.Trusted || !ReferenceEquals(session.Modules?.Semantics, semantics) || Editors.Active != file || file.Text.Version != version
            || file.IsReadOnly || session.Cpp?.TargetFor(file.Path) != target)
        {
            status.Text = "The source or analysis context changed after the preview.";
            return;
        }
        WorkspaceEdits.ApplyTo(Editors, file, [.. edits.Select(range => new TextEdit(range.Start, range.Length, ""))]);
    }

    private bool NavigateModuleEvidence(ModuleUnitSemantics source, ModuleSourceRange range)
    {
        if (!session.Trusted || session.Modules?.Semantics?.For(source.Unit) != source || Editors.TextOf(source.Unit.Source) is not { } text
            || range.End > text.Length || ModuleSemanticAnalyzer.Digest(text.ToString()) != source.SourceDigest)
        {
            return false;
        }
        NavigateTo(source.Unit.Source, text.GetPosition(range.Start));
        return true;
    }

    private bool NavigateStandardLibraryExport(ModuleApiSymbol entry)
    {
        if (!session.Trusted || entry.Owner.Origin != ModuleOrigin.StandardLibrary
            || entry.Symbol.ExternalDeclaration is not { } declaration || !ReadOnlyFiles.Holds(declaration.File)
            || Editors.TextOf(declaration.File) is not { } text || entry.Symbol.Declaration.End > text.Length
            || ModuleSemanticAnalyzer.Digest(text.ToString()) != declaration.Digest)
        {
            return false;
        }
        NavigateTo(declaration.File, text.GetPosition(entry.Symbol.Declaration.Start));
        return true;
    }

    private void ShowCppContexts(OpenDocument file)
    {
        if (session.Cpp is not { } service)
        {
            return;
        }
        CppAnalysisContextDialog.Entry[] choices = [.. service.AnalysisContextsFor(file.Path).OrderBy(context => context.Target, StringComparer.Ordinal)
            .Select(context =>
            {
                string providers = string.Join(", ", session.Modules?.Snapshot?.Providers.Where(provider => provider.Unit.Context.Target == context.Target
                    && PathNames.Same(provider.Unit.Source, file.Path)).Select(provider => provider.Name).Distinct(StringComparer.Ordinal) ?? []);
                return new CppAnalysisContextDialog.Entry(context, providers);
            })];
        if (choices.Length > 0)
        {
            CppAnalysisContextDialog dialog = new(file.Name, choices, service.TargetFor(file.Path), context => session.Cpp == service
                && service.AnalysisContextsFor(file.Path).Contains(context) && service.SelectAnalysisTarget(file, context.Target))
            { LaunchTarget = Configuration?.Name };
            IdeErrors.Observe(dialog.ShowDialog(this));
        }
    }

    private string? NeedsModuleWorkspace() => session.Native is not { IsNative: true } ? "Open a native C++ workspace."
        : !session.Trusted ? Refusals.Untrusted : null;

    private void OpenNativeToolchains() => ShowSettings().Page = SettingsDialog.NativeToolchainsPage;

    private void UpdateNativeReadiness()
    {
        if (ShowCMakeReadiness())
        {
            return;
        }
        if (session.Xmake is not { IsXmake: true } native)
        {
            Explorer.ShowNativeReadiness(null);
        }
        else if (!session.Trusted)
        {
            Explorer.ShowNativeReadiness(XmakeWorkspaceSession.TrustRequired, "Trust Folder", () => Request(AppActions.TrustFolder));
        }
        else if (native.IsEvaluating)
        {
            Explorer.ShowNativeReadiness("Evaluating Xmake targets…");
        }
        else if (native.Problem is { } problem)
        {
            string message = problem.StartsWith("Xmake was not found", StringComparison.Ordinal)
                ? "Xmake was not found. Check the active toolchain."
                : "Xmake could not evaluate this project.";
            Explorer.ShowNativeReadiness(message, "Toolchains", OpenNativeToolchains, native.Refresh, problem);
        }
        else if (native.Snapshot?.CompilationDatabaseProblem is { } database)
        {
            Explorer.ShowNativeReadiness("C++ analysis needs a compilation database.", "Toolchains", OpenNativeToolchains, native.Refresh, database);
        }
        else if (session.Cpp?.State is { } state && (state.StartsWith("clangd could not start", StringComparison.Ordinal)
                  || state.StartsWith("clangd stopped", StringComparison.Ordinal)))
        {
            Explorer.ShowNativeReadiness("C++ analysis is unavailable. Check clangd in Toolchains.", "Toolchains", OpenNativeToolchains, native.Refresh, state);
        }
        else
        {
            Explorer.ShowNativeReadiness(null);
        }
    }

    public void ShowModules(string? source = null)
    {
        if (NeedsModuleWorkspace() is null)
        {
            Explorer.ShowView(ExplorerViewKind.Modules);
            explorerView = ExplorerViewKind.Modules;
            KeepWorkspace();
            Dock.Show(ToolWindowIds.Explorer);
            if ((source ?? Editors.Active?.Path) is { } path)
            {
                Explorer.Reveal(path);
            }
        }
    }

    public void ShowModuleGraph(ModuleProvider? focus = null)
    {
        if (NeedsModuleWorkspace() is null)
        {
            Dock.Show(ToolWindowIds.ModuleGraph);
            FollowModuleGraph(focus);
        }
    }

    private void FollowModuleGraph(ModuleProvider? focus = null)
    {
        if (moduleGraph is null)
        {
            return;
        }
        ModuleWorkspace? index = session.Modules?.Snapshot;
        TranslationUnit? document = null;
        if (focus is null && index is not null && Editors.Active is { } active)
        {
            string? target = session.Cpp?.TargetFor(active.Path);
            document = index.UnitsFor(active.Path).Where(unit => target is null || unit.Context.Target == target)
                .OrderBy(unit => unit.Context.Target, StringComparer.Ordinal).FirstOrDefault();
        }
        moduleGraph.Semantics = session.Modules?.Semantics;
        moduleGraph.Show(index, session.Modules?.Status ?? "Open a trusted Xmake workspace to scan modules.", focus, document);
    }

    public NewModuleDialog? ShowNewModule() => ShowNativeModule(ModuleUnitKind.PrimaryInterface, null);

    private NewModuleDialog? ShowNativeModule(ModuleUnitKind kind, Pitstop.Xmake.XmakeTarget? target)
    {
        if (NeedsModuleWorkspace() is not null || session.Xmake is not { WhyNotOperate: null, Snapshot: { } workspace } native || session.Modules is not { } modules)
        {
            return null;
        }
        ProjectSession current = session;
        NewModuleDialog dialog = new(native, modules, workspace, path =>
        {
            if (session == current && !current.IsEnded)
            {
                OpenFile(path);
            }
        }) { HasUnsavedScriptChanges = HasUnsavedScriptChanges };
        dialog.SelectUnit(kind, target?.Name);
        IdeErrors.Observe(dialog.ShowDialog(this));
        return dialog;
    }

    private ModuleProvider? ModuleAtCaret() => session.Modules?.Snapshot is { } snapshot && Editors.Active is { } active
        ? ModuleEditor.ProviderAt(snapshot, active.Path, session.Cpp?.TargetFor(active.Path), active.Text.Snapshot, Editors.CodeEditor.Selections.Primary.Caret)
        : null;
}
