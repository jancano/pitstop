using System.Collections.Immutable;
using Pitstop.Core;

namespace Pitstop.Modules;

public sealed record ExportObservation(string Owner, string QualifiedName, string Kind, string? Signature, string? LinkageIdentity);

public sealed record ModuleApiChanges(DateTimeOffset Before, DateTimeOffset After, ImmutableArray<ExportObservation> Added,
    ImmutableArray<ExportObservation> Removed, ImmutableArray<string> AddedReexports, ImmutableArray<string> RemovedReexports)
{
    private const int MostObservations = 4_000;

    public bool HasChanges => !Added.IsEmpty || !Removed.IsEmpty || !AddedReexports.IsEmpty || !RemovedReexports.IsEmpty;

    public static ModuleApiChanges? Compare(ModuleSemantics? prior, ModuleSemantics current, ModuleProvider selected)
    {
        if (prior is null || !ReferenceEquals(prior.Dependencies.Workspace, current.Dependencies.Workspace))
        {
            return null;
        }
        ModuleProvider[] matching = [.. prior.Dependencies.Named(selected.Name).Where(provider => provider.Identity == selected.Identity).Take(2)];
        if (matching is not [ModuleProvider before] || !Usable(prior, before) || !Usable(current, selected))
        {
            return null;
        }
        ExportObservation[] initial = [.. Exports(prior, before).Take(MostObservations + 1)];
        ExportObservation[] latest = [.. Exports(current, selected).Take(MostObservations + 1)];
        if (initial.Length > MostObservations || latest.Length > MostObservations)
        {
            return null;
        }
        string[] oldReexports = [.. prior.Reexports(before.Unit).Select(edge => edge.Name)];
        string[] newReexports = [.. current.Reexports(selected.Unit).Select(edge => edge.Name)];
        return new(prior.CreatedAt, current.CreatedAt,
            [.. latest.Except(initial)], [.. initial.Except(latest)],
            [.. newReexports.Except(oldReexports, StringComparer.Ordinal)], [.. oldReexports.Except(newReexports, StringComparer.Ordinal)]);
    }

    private static bool Usable(ModuleSemantics snapshot, ModuleProvider provider) =>
        snapshot.ReexportedProviders(provider).Prepend(provider).All(candidate =>
            snapshot.For(candidate.Unit) is { Problem: null, DirectivesComplete: true } source && source.ModuleName == candidate.Name
            && snapshot.Reexports(candidate.Unit).All(edge => edge.Provider is not null));

    private static IEnumerable<ExportObservation> Exports(ModuleSemantics snapshot, ModuleProvider provider) =>
        snapshot.Api(provider).Where(entry => entry.Symbol.Visibility == ModuleSymbolVisibility.Exported)
            .Select(entry => new ExportObservation(entry.Owner.Name, entry.Symbol.QualifiedName, entry.Symbol.Kind, entry.Symbol.Signature,
                entry.Symbol.LinkageIdentity));
}
