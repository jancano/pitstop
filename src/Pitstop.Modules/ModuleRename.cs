using System.Collections.Immutable;
using Pitstop.Core;

namespace Pitstop.Modules;

public sealed record ModuleRenameEdit(ModuleSourceRange Range, string Before, string After);
public sealed record ModuleRenameFile(string Path, string SourceDigest, ImmutableArray<ModuleRenameEdit> Edits);

public sealed record ModuleRenamePlan(Guid Generation, string OldName, string NewName, string Configuration,
    ImmutableArray<string> Targets, ImmutableArray<ModuleRenameFile> Files);

public static class ModuleRename
{
    public static ModuleRenamePlan Prepare(ModuleSemantics semantics, ModuleProvider subject, string newName,
        Func<string, string?> textOf, Func<string, bool> mayEdit, CancellationToken stop)
    {
        ModuleWorkspace graph = semantics.Dependencies;
        WorkspaceTrust.Check(graph.Workspace.Root);
        bool partition = subject.Kind is ModuleUnitKind.InternalPartition or ModuleUnitKind.InterfacePartition;
        string primary = subject.PrimaryName;
        string replacement = partition ? $"{primary}:{newName}" : newName;
        if (subject.Origin != ModuleOrigin.Workspace || subject.Package is not null || subject.Unit.Context.Target is not { } target
            || !partition && subject.Kind != ModuleUnitKind.PrimaryInterface || !graph.Named(subject.Name).Contains(subject))
        {
            throw new ArgumentException("Select a writable workspace module or partition with a confirmed owning target.");
        }
        if (!ModuleCreation.IsName(newName) || ReservedName(newName) || replacement == subject.Name)
        {
            throw new ArgumentException("Choose a different, valid C++ module or partition name.");
        }
        if (graph.Problem is not null || !graph.Missing.IsEmpty)
        {
            throw new ArgumentException("The module scan is incomplete. Resolve missing compilation evidence before renaming.");
        }
        if (graph.Named(primary).Take(2).Count() != 1 || graph.Named(subject.Name).Take(2).Count() != 1)
        {
            throw new ArgumentException("There is more than one provider for this module identity.");
        }
        bool Renamed(string name) => partition ? name == subject.Name : name == primary || name.StartsWith(primary + ":", StringComparison.Ordinal);
        bool Collides(string name) => partition ? name == replacement : name == replacement || name.StartsWith(replacement + ":", StringComparison.Ordinal);

        if (graph.Providers.Any(provider => Collides(provider.Name)))
        {
            throw new ArgumentException("The new name already has a provider in the evaluated configuration.");
        }
        ModuleProvider[] affected = [.. graph.Providers.Where(provider => Renamed(provider.Name))];
        if (affected.Any(provider => provider.Unit.Context.Target != target || provider.Origin != ModuleOrigin.Workspace || provider.Package is not null)
            || affected.DistinctBy(provider => provider.Name, StringComparer.Ordinal).Count() != affected.Length)
        {
            throw new ArgumentException("The current configuration has ambiguous ownership of a module or partition.");
        }
        ModuleDependency[] references = [.. graph.Dependencies.Where(edge => Renamed(edge.Name))];
        if (references.Any(edge => edge.Provider is null || !affected.Contains(edge.Provider)))
        {
            throw new ArgumentException("One or more references to the module have an unresolved or ambiguous provider.");
        }
        TranslationUnit[] units = [.. affected.Select(provider => provider.Unit).Concat(references.Select(edge => edge.Consumer)).DistinctBy(unit => unit.Id)];
        if (units.Length > 500)
        {
            throw new ArgumentException("This rename exceeds the 500-unit preview limit.");
        }
        List<ModuleRenameFile> files = [];
        foreach (IGrouping<string, TranslationUnit> group in units.GroupBy(unit => unit.Source, PathNames.Comparer))
        {
            stop.ThrowIfCancellationRequested();
            string path = group.Key;
            string? source = textOf(path);
            if (source is null || source.Length > 512 * 1024)
            {
                throw new ArgumentException($"{Path.GetFileName(path)} could not be read for the preview.");
            }
            string digest = ModuleSemanticAnalyzer.Digest(source);
            ImmutableArray<ModuleRenameEdit>? agreed = null;
            foreach (TranslationUnit context in graph.UnitsFor(path))
            {
                if (semantics.For(context) is not { DirectivesComplete: true } analyzed || analyzed.SourceDigest != digest)
                {
                    throw new ArgumentException($"{Path.GetFileName(path)} has incomplete or outdated source evidence. Save changes and refresh the module analysis.");
                }
                ImmutableArray<ModuleRenameEdit>.Builder edits = ImmutableArray.CreateBuilder<ModuleRenameEdit>();
                foreach (ModuleDirective directive in analyzed.Directives)
                {
                    if (Change(directive, analyzed.ModuleName) is not { } changed)
                    {
                        continue;
                    }
                    string name = ModuleSemantics.ResolveName(analyzed.ModuleName, directive.Name!)!;
                    bool confirmed = directive.Kind == ModuleDirectiveKind.Declaration
                        ? affected.Any(provider => provider.Unit == context && provider.Name == name)
                            || analyzed.Kind == ModuleUnitKind.Implementation && references.Any(edge => edge.Consumer == context && edge.Name == name)
                        : references.Any(edge => edge.Consumer == context && edge.Name == name);
                    if (!confirmed)
                    {
                        throw new ArgumentException($"{Path.GetFileName(path)} contains a module directive without an unambiguous compiler binding.");
                    }
                    edits.Add(changed);
                }
                ImmutableArray<ModuleRenameEdit> expected = edits.ToImmutable().Sort(Comparer<ModuleRenameEdit>.Create((left, right) => left.Range.Start.CompareTo(right.Range.Start)));
                if (agreed is { } prior && !prior.SequenceEqual(expected))
                {
                    throw new ArgumentException($"{Path.GetFileName(path)} has different module references across its analysis targets.");
                }
                if (ClangModuleDirectives.SpelledDirectives(source).Any(directive => Change(directive, analyzed.ModuleName) is { } edit && !expected.Contains(edit)))
                {
                    throw new ArgumentException($"{Path.GetFileName(path)} contains an inactive or unverified reference in this configuration.");
                }
                agreed = expected;
            }
            if (agreed is { Length: > 0 } changes)
            {
                if (!PathNames.Within(path, graph.Workspace.Root) || !mayEdit(path))
                {
                    throw new ArgumentException($"{Path.GetFileName(path)} is external, generated, or read-only.");
                }
                files.Add(new(path, digest, changes));
            }

            ModuleRenameEdit? Change(ModuleDirective directive, string? owner)
            {
                if (directive.Kind is not (ModuleDirectiveKind.Declaration or ModuleDirectiveKind.Import or ModuleDirectiveKind.Reexport)
                    || directive.Name is not { } spelled || directive.NameRange is not { } range
                    || ModuleSemantics.ResolveName(owner, spelled) is not { } logical || !Renamed(logical))
                {
                    return null;
                }
                if (partition)
                {
                    int suffix = spelled.StartsWith(':') ? 1 : source.IndexOf(':', range.Start, range.Length) - range.Start + 1;
                    while (suffix < range.Length && source[range.Start + suffix] is ' ' or '\t')
                    {
                        suffix++;
                    }
                    return new(new(range.Start + suffix, range.Length - suffix), subject.Name[(primary.Length + 1)..], newName);
                }
                return spelled.StartsWith(':') ? null : new(new(range.Start, primary.Length), primary, newName);
            }
        }

        if (!files.Any(file => PathNames.Same(file.Path, subject.Unit.Source)))
        {
            throw new ArgumentException("The module declaration has no verified editable source range.");
        }
        return new(semantics.Generation, subject.Name, replacement, graph.Workspace.Configuration.Mode,
            [.. units.Select(unit => unit.Context.Target).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            [.. files.OrderBy(file => file.Path, PathNames.Comparer)]);
    }

    private static bool ReservedName(string value)
    {
        string root = value.Split('.', 2)[0];
        return root == "std" || root.StartsWith("std", StringComparison.Ordinal) && root.AsSpan(3).IndexOfAnyExceptInRange('0', '9') == -1;
    }
}
