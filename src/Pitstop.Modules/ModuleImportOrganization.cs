using System.Collections.Immutable;

namespace Pitstop.Modules;

public static class ModuleImportOrganization
{
    public static ImmutableArray<ModuleSourceRange> DuplicateImports(ModuleSemantics semantics, TranslationUnit unit, string text)
    {
        if (semantics.For(unit) is not { DirectivesComplete: true } source || source.SourceDigest != ModuleSemanticAnalyzer.Digest(text))
        {
            return [];
        }
        HashSet<string> seen = new(StringComparer.Ordinal);
        ImmutableArray<ModuleSourceRange>.Builder removals = ImmutableArray.CreateBuilder<ModuleSourceRange>();
        int previousEnd = -1;
        foreach (ModuleDirective directive in source.Directives)
        {
            if (directive is not { Kind: ModuleDirectiveKind.Import, Name: { } name } || name.StartsWith(':')
                || semantics.Dependencies.Imports(unit).Count(edge => edge.Name == name && edge.Provider is not null) != 1)
            {
                seen.Clear();
                previousEnd = -1;
                continue;
            }
            int line = directive.Range.Start == 0 ? 0 : text.LastIndexOf('\n', directive.Range.Start - 1) + 1;
            int lf = text.IndexOf('\n', directive.Range.End);
            int next = lf < 0 ? text.Length : lf + 1;
            if (!text.AsSpan(directive.Range.End, next - directive.Range.End).Trim().IsEmpty)
            {
                seen.Clear();
                previousEnd = -1;
                continue;
            }
            if (previousEnd < 0 || line < previousEnd || !text.AsSpan(previousEnd, line - previousEnd).Trim().IsEmpty)
            {
                seen.Clear();
            }
            if (!seen.Add(name))
            {
                removals.Add(new(line, next - line));
            }
            previousEnd = next;
        }
        return removals.ToImmutable();
    }
}
