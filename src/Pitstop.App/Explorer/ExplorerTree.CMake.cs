using Pitstop.App.Workspace;
using Pitstop.CMake;
using Pitstop.Core;

namespace Pitstop.App.Explorer;

public sealed partial class ExplorerTree
{
    internal void LoadCMake(string root, NativeWorkspaceSelection native)
    {
        xmakeView = true;
        moduleView = false;
        IsSolutionView = false;
        solution = null;
        programs = [];
        Take([]);
        CMakeWorkspace? model = native.Snapshot as CMakeWorkspace;
        Show(new(NodeKind.XmakeWorkspace, Path.GetFileName(root), root, 0, false, _ => CMakeChildren(native, model), native.ProviderName)
        {
            Tip = root,
            ViewKey = "cmake:root",
        });
    }

    private static List<ExplorerNode> CMakeChildren(NativeWorkspaceSelection native, CMakeWorkspace? model)
    {
        List<ExplorerNode> rows = [];
        if (native.IsEvaluating || model is null)
        {
            rows.Add(XmakeStatus(native.IsEvaluating ? "Configuring CMake…" : native.Problem ?? "Configure the project to discover targets.", null));
        }
        if (model is not null)
        {
            rows.Add(new(NodeKind.XmakeConfiguration, $"{model.Configuration.Mode} · {model.Generator}", null, 1, false, null, model.Configuration.Toolchain)
            {
                Tip = model.Profile.BuildDirectory,
                ViewKey = "cmake:configuration",
            });
            rows.AddRange(model.Targets.Where(target => !target.IsCTestDashboardTarget).Select(target => TargetRow(target, 1)));
            CMakeTarget[] dashboards = [.. model.Targets.Where(target => target.IsCTestDashboardTarget)];
            if (dashboards.Length > 0)
            {
                rows.Add(new(NodeKind.Folder, "CTest dashboard", null, 1, false, row =>
                    [.. dashboards.Select(target => TargetRow(target, row.Depth + 1))]) { ViewKey = "cmake:ctest-dashboard" });
            }

            ExplorerNode TargetRow(CMakeTarget target, int depth) => new(NodeKind.XmakeTarget, target.Name, null, depth, false,
                row => CMakeTargetChildren(model, target, row.Depth + 1), CMakeKind(target.Kind))
            {
                NativeTarget = target,
                ViewKey = $"cmake:target:{target.Id}",
                Tip = target.Output,
            };
        }
        return rows;
    }

    private static List<ExplorerNode> CMakeTargetChildren(CMakeWorkspace workspace, CMakeTarget target, int depth)
    {
        List<ExplorerNode> rows = [];
        string[] dependencies = [.. workspace.DependenciesOf(target.Name)];
        if (dependencies.Length != 0)
        {
            rows.Add(new(NodeKind.Dependencies, "Dependencies", null, depth, false, row =>
                [.. dependencies.Select(name => new ExplorerNode(NodeKind.XmakeDependency, name, null, row.Depth + 1, false, null, "target"))])
            {
                ViewKey = $"cmake:dependencies:{target.Id}",
            });
        }
        rows.AddRange(target.Sources.Where(source => PathNames.Within(source.Path, workspace.Root)
                || source.Generated && PathNames.Within(source.Path, workspace.Profile.BuildDirectory))
            .DistinctBy(source => source.Path, PathNames.Comparer).OrderBy(source => source.Path, PathNames.Comparer)
            .Select(source => new ExplorerNode(NodeKind.File, Path.GetFileName(source.Path), source.Path, depth, false, null,
                source.Generated ? "generated" : source.FileSet == "CXX_MODULES" ? "module" : null)
            {
                Tip = source.Path,
                ViewKey = $"cmake:file:{target.Id}:{source.Path}",
            }));
        return rows;
    }

    private static string CMakeKind(string kind) => kind switch
    {
        "EXECUTABLE" => "executable",
        "STATIC_LIBRARY" => "static library",
        "SHARED_LIBRARY" => "shared library",
        "INTERFACE_LIBRARY" => "interface library",
        "OBJECT_LIBRARY" => "object library",
        "MODULE_LIBRARY" => "module library",
        _ => "target",
    };
}
