using System.Text;
using Pitstop.App.ToolWindows;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Lsp;
using Pitstop.Modules;
using Pitstop.Modules.Performance;
using Pitstop.Text;

namespace Pitstop.App;

public partial class MainWindow
{
    private PerformanceExplorer? performanceExplorer;

    private void AddPerformanceInsights()
    {
        Dock.Add(new Docking.ToolWindow(ToolWindowIds.PerformanceExplorer, "Performance Insights", IconKeys.Search, () =>
        {
            PerformanceExplorer explorer = new() { GoToSource = NavigatePerformanceFinding, GoToDeclaration = NavigatePerformanceDeclaration };
            performanceExplorer = explorer;
            explorer.Bind(session.Performance);
            return explorer;
        }, Docking.ToolAnchor.BottomLeft)
        {
            Serves = ToolWindowServes.XmakeProjects,
            Action = AppActions.PerformanceExplorer,
            Activate = () => ShowPerformanceExplorer(),
            ActionRefusal = NeedsModuleWorkspace,
            Menus = [new MenuPlace("View", 1, 5)],
        });
        actions!.Add(new IdeAction(AppActions.TogglePerformanceOverlay, "Toggle C++ Performance Overlay", "C++", context =>
        {
            if (context.File is { } document)
            {
                session.Performance?.ToggleOverlay(document);
            }
        })
        {
            WhyNot = context => NeedsModuleWorkspace() ?? (context.File is not { HoldsText: true, Language.Id: LanguageIds.Cpp } ? "Open a C++ source file." : null),
            Menus = [new MenuPlace("View", 1, 6)],
        });
        actions.Add(new IdeAction(AppActions.ModulePerformance, "Inspect Module Performance", "C++ Modules", context => ShowPerformanceExplorer(ProviderOf(context)))
        {
            WhyNot = context => NeedsModuleWorkspace() ?? (ProviderOf(context) is null ? "Select an evaluated named module." : null),
        });
    }

    private void ShowPerformanceExplorer(ModuleProvider? provider = null)
    {
        if (NeedsModuleWorkspace() is null)
        {
            Dock.Show(ToolWindowIds.PerformanceExplorer);
            if (provider is not null)
            {
                performanceExplorer?.SelectModule(provider.Name, provider.Unit.Context.Target);
            }
        }
    }

    private void NavigatePerformanceFinding(PerformanceSnapshot snapshot, PerformanceFinding finding)
    {
        if (session.Performance?.IsCurrent(snapshot) != true || ReadPerformanceSource(snapshot.Context.File) is not { } source
            || ModuleSemanticAnalyzer.Digest(source.ToString()) != snapshot.SourceDigest || finding.Range.Start >= source.Length)
        {
            return;
        }
        NavigateTo(snapshot.Context.File, source.GetPosition(finding.Range.Start));
    }

    private void NavigatePerformanceDeclaration(PerformanceLocation location)
    {
        if (ReadPerformanceSource(location.File) is not { } source || location.ByteOffset < 0)
        {
            return;
        }
        byte[] utf8 = Encoding.UTF8.GetBytes(source.ToString());
        if (location.ByteOffset < utf8.Length && location.ByteLength <= utf8.Length - location.ByteOffset
            && (utf8[location.ByteOffset] & 0xc0) != 0x80)
        {
            NavigateTo(location.File, source.GetPosition(Encoding.UTF8.GetCharCount(utf8.AsSpan(0, location.ByteOffset))));
        }
    }

    private TextSnapshot? ReadPerformanceSource(string path)
    {
        if (Editors.Find(path) is { HoldsText: true } opened)
        {
            return opened.Text.Snapshot;
        }
        try
        {
            return new FileInfo(path).Length <= 512 * 1024 && FileText.Load(path) is { IsBinary: false, HasBom: false } content
                ? TextSnapshot.From(content.Text) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
