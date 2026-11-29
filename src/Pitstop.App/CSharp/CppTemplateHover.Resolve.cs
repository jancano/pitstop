using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Lsp;
using Pitstop.Text;

namespace Pitstop.App.CSharp;

internal sealed partial record CppTemplateHover
{
    private const int MaxHeaderBytes = 2 * 1024 * 1024;

    internal static async Task<CppTemplateHover?> ResolveAsync(AssistContext context, OpenDocument document, LspDocument lsp,
        Hover hover, int offset, CancellationToken cancel)
    {
        if (HoverMarkdown.IsPlain(hover.Contents) || ReadInstance(Shapes.Text(hover.Contents)) is not { } instance || !lsp.Supports("definitionProvider"))
        {
            return null;
        }

        TextSnapshot source = document.Text.Snapshot;
        IReadOnlyList<LspLocation> locations = await lsp.DefinitionAsync(offset, cancel);
        if (locations is not [{ } target] || !Uri.TryCreate(target.Uri, UriKind.Absolute, out Uri? uri) || !uri.IsFile || uri.IsUnc)
        {
            return null;
        }

        string path = DocumentUris.ToPath(target.Uri);
        OpenDocument? open = context.Editors.Documents.FirstOrDefault(file => PathNames.Same(file.Path, path));
        TextSnapshot? definition = open?.Text.Snapshot ?? await BackgroundWork.Run(() => ReadHeader(path), cancel);
        cancel.ThrowIfCancellationRequested();
        if (definition is null || document.Text.Snapshot != source || context.ServerOf(document)?.Lsp != lsp
            || (open is not null && open.Text.Snapshot != definition))
        {
            return null;
        }

        int name = ServerLines.Of(definition).OffsetOf(target.Range.Start);
        if (name < 0 || name + instance.Name.Length > definition.Length)
        {
            return null;
        }
        int start = Math.Max(0, name - DeclarationLookback);
        int end = Math.Min(definition.Length, name + instance.Name.Length + 64);
        int useEnd = hover.Range is { } range ? ServerLines.Of(source).OffsetOf(range.End) : -1;
        string afterUse = useEnd >= 0 && useEnd <= source.Length ? source.GetText(useEnd, Math.Min(source.Length - useEnd, DeclarationLookback)) : string.Empty;
        return Match(instance, definition.GetText(start, end - start), name - start, afterUse, definition.GetPosition(name), path);
    }

    private static TextSnapshot? ReadHeader(string path)
    {
        try
        {
            return new FileInfo(path).Length <= MaxHeaderBytes ? ServerPlaces.Read(path) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
