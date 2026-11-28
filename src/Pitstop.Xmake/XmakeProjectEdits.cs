using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pitstop.Core;
using Pitstop.ProjectSystem;

namespace Pitstop.Xmake;

public static class XmakeProjectEdits
{
    public static XmakeScriptEdit AddTarget(XmakeWorkspace workspace, string name, string kind)
    {
        if (name.Length == 0 || !char.IsAsciiLetterOrDigit(name[0]) || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-'))
            || workspace.Targets.Any(target => string.Equals(target.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("Choose an unused target name made of ASCII letters, digits, underscores or hyphens, beginning with a letter or digit.");
        }
        if (kind is not ("binary" or "static" or "shared" or "headeronly"))
        {
            throw new ArgumentException("Choose a supported Xmake target kind.");
        }
        return Plan(workspace, Path.Combine(workspace.Root, XmakeService.ProjectFile), TargetBlock(name, "set_kind", kind));
    }

    public static XmakeScriptEdit AddFile(XmakeWorkspace workspace, XmakeTarget target, string source, bool header)
    {
        EnsureWithin(workspace.Root, source);
        string relative = Path.GetRelativePath(Path.GetDirectoryName(target.Script)!, source).Replace('\\', '/');
        if (relative.Any(c => c is '*' or '?' or '[' or ']' or '|' or '\r' or '\n'))
        {
            throw new ArgumentException("This file name uses characters interpreted by Xmake's file patterns. Edit the target's script to include it.");
        }
        return Plan(workspace, target.Script, TargetBlock(target.Name, header ? "add_headerfiles" : "add_files", relative));
    }

    public static XmakeScriptEdit AddDependency(XmakeWorkspace workspace, XmakeTarget target, XmakeTarget dependency)
    {
        HashSet<string> visited = new(StringComparer.Ordinal);
        Stack<string> pending = new([dependency.Name]);
        while (pending.TryPop(out string? candidate))
        {
            if (candidate == target.Name)
            {
                throw new ArgumentException("Choose a different dependency. This target would depend on itself.");
            }
            if (visited.Add(candidate))
            {
                foreach (string next in workspace.Graph.DependenciesOf(candidate))
                {
                    pending.Push(next);
                }
            }
        }
        if (workspace.Graph.DependenciesOf(target.Name).Contains(dependency.Name))
        {
            throw new ArgumentException($"{target.Name} already depends on {dependency.Name}.");
        }
        return Plan(workspace, target.Script, TargetBlock(target.Name, "add_deps", dependency.Name));
    }

    public static XmakeScriptEdit AddPackage(XmakeWorkspace workspace, NativeCatalogPackage package, string? constraint,
        IReadOnlyList<XmakeTarget> targets, IReadOnlyDictionary<string, JsonElement> configuration)
    {
        string script = Path.Combine(workspace.Root, XmakeService.ProjectFile);
        if (targets.Count == 0 || targets.Any(target => !workspace.Targets.Contains(target) || !PathNames.Same(target.Script, script)))
        {
            throw new ArgumentException("Select at least one target declared in the root xmake.lua. Edit included target scripts directly.");
        }
        if (workspace.DeclaredPackages.Any(existing => existing.Name == package.Name || existing.Alias == package.Name) ||
            workspace.Packages.Any(existing => existing.Name == package.Name) ||
            workspace.Targets.Any(target => target.Packages.Any(existing => existing.Name == package.Name)))
        {
            throw new ArgumentException($"The evaluated workspace already declares {package.Name}. Edit the existing declaration to change it.");
        }
        string requirement = XrepoService.Requirement(package, constraint);
        string values = string.Join(", ", configuration.OrderBy(option => option.Key, StringComparer.Ordinal)
            .Select(option => $"[ {LuaString(option.Key)} ] = {LuaValue(option.Value)}"));
        string settings = values.Length == 0 ? string.Empty : $", configs = {{{values}}}";
        string declaration = $"add_requires({LuaString(requirement)}, {{alias = {LuaString(package.Name)}{settings}}})";
        string additions = $"{PackageMarker(package, begin: true)}\n{DeclarationStamp(declaration)}\n{declaration}\n" +
            string.Concat(targets.DistinctBy(target => target.Name).Select(target => TargetBlock(target.Name, "add_packages", package.Name))) +
            $"{PackageMarker(package, begin: false)}\n";
        return Plan(workspace, script, additions);

        static string LuaValue(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.String when !value.GetString()!.Any(char.IsControl) => LuaString(value.GetString()!),
            JsonValueKind.Number when value.TryGetInt64(out _) => value.GetRawText(),
            _ => throw new ArgumentException("Enter a boolean, integer or string for this package option."),
        };
    }

    public static XmakeScriptEdit EditPackageRepository(XmakeWorkspace workspace, string name, string? location, string? branch)
    {
        XrepoService.ValidateGlobalSource(name, location, branch);
        WorkspaceTrust.Check(workspace.Root);
        string script = Path.Combine(workspace.Root, XmakeService.ProjectFile);
        EnsureWithin(workspace.Root, script);
        if (!workspace.ProjectFiles.Contains(script, PathNames.Comparer))
        {
            throw new ArgumentException("Xmake did not list the root script as an evaluated project input.");
        }
        string marker = $"-- Pitstop Xrepo repository {name}";
        byte[] original = File.ReadAllBytes(script);
        string source = new UTF8Encoding(false, true).GetString(original);
        string newline = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string start = marker + newline;
        int at = source.IndexOf(start, StringComparison.Ordinal);
        if (location is not null)
        {
            if (at >= 0)
            {
                throw new ArgumentException("The root script already contains this Pitstop repository declaration.");
            }
            bool local = Path.IsPathFullyQualified(location);
            string reference = local ? Path.GetRelativePath(workspace.Root, location).Replace('\\', '/') : location;
            if (reference.Any(char.IsWhiteSpace))
            {
                throw new ArgumentException("Xmake's project repository declaration requires a path or URL without spaces.");
            }
            string argument = string.IsNullOrEmpty(branch) ? $"{name} {reference}" : $"{name} {reference} {branch}";
            string root = local ? ", {rootdir = os.scriptdir()}" : "";
            string declaration = $"add_repositories({LuaString(argument)}{root})";
            return Plan(workspace, script, $"{marker}\n{DeclarationStamp(declaration)}\n{declaration}\n");
        }
        int stampAt = at + start.Length;
        int stampEnd = at < 0 ? -1 : source.IndexOf(newline, stampAt, StringComparison.Ordinal);
        int declarationAt = stampEnd + newline.Length;
        int declarationEnd = stampEnd < 0 ? -1 : source.IndexOf(newline, declarationAt, StringComparison.Ordinal);
        if (declarationEnd < 0 || at > 0 && source[at - 1] != '\n' ||
            source.IndexOf(start, stampAt, StringComparison.Ordinal) >= 0 ||
            !source[declarationAt..declarationEnd].StartsWith("add_repositories(", StringComparison.Ordinal) ||
            source[stampAt..stampEnd] != DeclarationStamp(source[declarationAt..declarationEnd]))
        {
            throw new ArgumentException("Review the repository declaration in xmake.lua. Removal requires a single unchanged Pitstop declaration.");
        }
        string removed = source[at..(declarationEnd + newline.Length)];
        return new XmakeScriptEdit(workspace.Root, script, original, "", removed, Encoding.UTF8.GetByteCount(source.AsSpan(0, at)));
    }

    public static XmakeScriptEdit EnablePackageLock(XmakeWorkspace workspace)
    {
        if (workspace.PackageLockEnabled)
        {
            throw new ArgumentException("Package locking is already enabled for the active Xmake configuration.");
        }
        return Plan(workspace, Path.Combine(workspace.Root, XmakeService.ProjectFile), "set_policy(\"package.requires_lock\", true)\n");
    }

    public static XmakeScriptEdit RemovePackageBindings(XmakeWorkspace workspace, NativeCatalogPackage package, IReadOnlyList<XmakeTarget> targets)
    {
        WorkspaceTrust.Check(workspace.Root);
        string script = Path.Combine(workspace.Root, XmakeService.ProjectFile);
        EnsureWithin(workspace.Root, script);
        if (!workspace.ProjectFiles.Contains(script, PathNames.Comparer) || targets.Count == 0 ||
            targets.Any(target => !workspace.Targets.Contains(target) || !PathNames.Same(target.Script, script)))
        {
            throw new ArgumentException("Select targets declared in the evaluated root xmake.lua.");
        }
        _ = XrepoService.Requirement(package, null);
        byte[] original = File.ReadAllBytes(script);
        string source = new UTF8Encoding(false, true).GetString(original);
        string lineEnd = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string begin = PackageMarker(package, begin: true) + lineEnd;
        string end = PackageMarker(package, begin: false) + lineEnd;
        int first = source.IndexOf(begin, StringComparison.Ordinal);
        int last = source.IndexOf(end, StringComparison.Ordinal);
        if (first < 0 || last < first || first > 0 && source[first - 1] != '\n' ||
            source.IndexOf(begin, first + begin.Length, StringComparison.Ordinal) >= 0 ||
            source.IndexOf(end, last + end.Length, StringComparison.Ordinal) >= 0)
        {
            throw new ArgumentException("No unique Pitstop package block was found. Edit this package's declarations in xmake.lua.");
        }
        string body = source[(first + begin.Length)..last];
        int stampEnd = body.IndexOf(lineEnd, StringComparison.Ordinal);
        int requiresStart = stampEnd + lineEnd.Length;
        int declarationEnd = stampEnd < 0 ? -1 : body.IndexOf(lineEnd, requiresStart, StringComparison.Ordinal);
        if (declarationEnd < 0 || !body[requiresStart..].StartsWith("add_requires(", StringComparison.Ordinal) ||
            body[..stampEnd] != DeclarationStamp(body[requiresStart..declarationEnd]))
        {
            throw new ArgumentException("The package block was edited. Review it in xmake.lua.");
        }
        string declaration = body[..(declarationEnd + lineEnd.Length)];
        string bindings = body[declaration.Length..];
        List<string> kept = [];
        HashSet<string> remove = targets.Select(target => target.Name).ToHashSet(StringComparer.Ordinal);
        XmakeTarget[] ordered = [.. workspace.Targets.Where(target => PathNames.Same(target.Script, script))];
        while (bindings.Length > 0)
        {
            XmakeTarget? target = ordered.FirstOrDefault(candidate =>
                bindings.StartsWith(TargetBlock(candidate.Name, "add_packages", package.Name).ReplaceLineEndings(lineEnd), StringComparison.Ordinal));
            if (target is null)
            {
                throw new ArgumentException("The package bindings were edited. Review them in xmake.lua.");
            }
            string binding = TargetBlock(target.Name, "add_packages", package.Name).ReplaceLineEndings(lineEnd);
            bindings = bindings[binding.Length..];
            if (!remove.Remove(target.Name))
            {
                kept.Add(binding);
            }
        }
        if (remove.Count != 0)
        {
            throw new ArgumentException("A selected target has no binding in this Pitstop package block.");
        }
        if (kept.Count == 0 && workspace.Targets.Any(target =>
            !targets.Contains(target) && target.Packages.Any(existing => existing.Name == package.Name)))
        {
            throw new ArgumentException("Other targets still use the package. Remove their bindings explicitly before removing the declaration.");
        }
        string replacement = kept.Count == 0 ? "" : begin + declaration + string.Concat(kept) + end;
        string removed = source[first..(last + end.Length)];
        return new XmakeScriptEdit(workspace.Root, script, original, replacement, removed, Encoding.UTF8.GetByteCount(source.AsSpan(0, first)));
    }

    public static XmakeScriptEdit ChangePackageConstraint(XmakeWorkspace workspace, NativeCatalogPackage package,
        string? constraint, XmakeTarget consumingTarget)
    {
        XmakeScriptEdit reviewed = RemovePackageBindings(workspace, package, [consumingTarget]);
        string block = reviewed.Removed!;
        string newline = block.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string[] lines = block.Split(newline);
        const string requires = "add_requires(";
        string previous = lines[2];
        int opening = previous.IndexOf('[', requires.Length + 1);
        if (!previous.StartsWith(requires + "[=", StringComparison.Ordinal) || opening <= requires.Length + 1 ||
            !previous[(requires.Length + 1)..opening].All(character => character == '='))
        {
            throw new ArgumentException("The block no longer contains the package requirement expected by Pitstop.");
        }
        string closing = $"]{previous[(requires.Length + 1)..opening]}]";
        int end = previous.IndexOf(closing, opening + 1, StringComparison.Ordinal);
        string qualified = XrepoService.Requirement(package, null);
        string oldRequirement = end < 0 ? "" : previous[(opening + 1)..end];
        if (oldRequirement != qualified && !oldRequirement.StartsWith(qualified + " ", StringComparison.Ordinal))
        {
            throw new ArgumentException("The block no longer contains the package requirement expected by Pitstop.");
        }
        string desired = XrepoService.Requirement(package, constraint);
        if (desired == oldRequirement)
        {
            throw new ArgumentException("Enter a different version constraint to preview an update.");
        }
        lines[2] = $"{requires}{LuaString(desired)}{previous[(end + closing.Length)..]}";
        lines[1] = DeclarationStamp(lines[2]);
        return reviewed.WithReplacement(string.Join(newline, lines));
    }

    private static string PackageMarker(NativeCatalogPackage package, bool begin) =>
        $"-- Pitstop Xrepo {(begin ? "begin" : "end")} {package.Source.Name}@{package.Name}";

    private static string DeclarationStamp(string declaration) =>
        $"-- Requirements SHA-256 {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(declaration)))}";

    public static string NewSourcePath(XmakeWorkspace workspace, string relative, string extension)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.IndexOf(':') >= 0)
        {
            throw new ArgumentException("Enter a source path relative to the workspace.");
        }
        if (Path.GetExtension(relative).Length == 0)
        {
            relative += extension;
        }
        string chosenExtension = Path.GetExtension(relative).ToLowerInvariant();
        if (chosenExtension != extension && !(extension == ".hpp" && chosenExtension is ".h" or ".hh" or ".hxx")
            && !(extension == ".cpp" && chosenExtension is ".cc" or ".cxx"))
        {
            throw new ArgumentException($"Use the {extension} file extension for this action.");
        }
        string full = Path.GetFullPath(relative, workspace.Root);
        EnsureWithin(workspace.Root, full);
        if (File.Exists(full) || Directory.Exists(full) || !Directory.Exists(Path.GetDirectoryName(full)))
        {
            throw new ArgumentException("Choose a file that does not exist inside an existing project directory.");
        }
        return full;
    }

    private static XmakeScriptEdit Plan(XmakeWorkspace workspace, string script, string append)
    {
        WorkspaceTrust.Check(workspace.Root);
        EnsureWithin(workspace.Root, script);
        if (!workspace.ProjectFiles.Contains(script, PathNames.Comparer))
        {
            throw new ArgumentException("Open the evaluated target's script and edit it directly. Xmake did not list it as a project input.");
        }
        byte[] original = File.ReadAllBytes(script);
        // Preserve the exact bytes of the existing UTF-8 script, including its BOM and line endings.
        string source = new UTF8Encoding(false, true).GetString(original);
        string ending = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        return new(workspace.Root, script, original, ("\n\n" + append).ReplaceLineEndings(ending));
    }

    private static string TargetBlock(string target, string command, string value) =>
        $"target({LuaString(target)})\n    {command}({LuaString(value)})\ntarget_end()\n";

    private static string LuaString(string value)
    {
        string delimiter = "=";
        while (value.Contains($"]{delimiter}]", StringComparison.Ordinal))
        {
            delimiter += "=";
        }
        return $"[{delimiter}[{value}]{delimiter}]";
    }

    internal static void EnsureWithin(string root, string path)
    {
        if (!PathNames.IsUnder(path, root) || !PathNames.Same(PathNames.Canonical(path), path))
        {
            throw new ArgumentException("Choose a project path inside the workspace that does not resolve through a link.");
        }
    }
}

public sealed class XmakeScriptEdit
{
    private readonly string root;
    private readonly byte[] original;
    private readonly int? replaceAt;

    internal XmakeScriptEdit(string root, string path, byte[] original, string addition, string? removed = null, int? replaceAt = null)
    {
        this.root = root;
        this.original = original;
        this.replaceAt = replaceAt;
        Path = path;
        Addition = addition;
        Removed = removed;
    }

    public string Path { get; }
    public string Addition { get; }
    public string? Removed { get; }

    internal XmakeScriptEdit WithReplacement(string replacement) => new(root, Path, original, replacement, Removed, replaceAt);

    public void Apply(string addition)
    {
        WorkspaceTrust.Check(root);
        XmakeProjectEdits.EnsureWithin(root, Path);
        using FileStream file = new(Path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        using MemoryStream current = new();
        file.CopyTo(current);
        if (!current.GetBuffer().AsSpan(0, (int)current.Length).SequenceEqual(original))
        {
            throw new IOException("The Xmake script changed since the preview. Reopen the operation to review the current script.");
        }
        byte[] bytes = Encoding.UTF8.GetBytes(addition);
        if (replaceAt is int start && Removed is { } removed)
        {
            file.Position = start;
            try
            {
                file.Write(bytes);
                file.Write(original.AsSpan(start + Encoding.UTF8.GetByteCount(removed)));
                file.SetLength(file.Position);
            }
            catch (IOException)
            {
                file.Position = 0;
                file.Write(original);
                file.SetLength(original.Length);
                throw;
            }
            return;
        }
        try
        {
            file.Write(bytes);
        }
        catch (IOException)
        {
            file.SetLength(original.Length);
            throw;
        }
    }
}
