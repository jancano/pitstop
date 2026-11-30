using Pitstop.App.Editors;

namespace Pitstop.App.CSharp;

/// <summary>Short, portable descriptions of standard library functions for undocumented clangd hovers.</summary>
internal static class CppLibraryDocumentation
{
    private const string PrintfReference = "[OpenBSD manual · `printf(3)`](https://man.openbsd.org/printf.3)";
    private const string MallocReference = "[OpenBSD manual · `malloc(3)`](https://man.openbsd.org/malloc.3)";
    private const string UniqueReference = "[C++ standard draft · Unique pointer creation](https://eel.is/c++draft/unique.ptr.create)";
    private const string SharedReference = "[C++ standard draft · Shared pointer creation](https://eel.is/c++draft/util.smartptr.shared.create)";

    internal static IReadOnlyList<Markdown.Block> AddMissingSummary(IReadOnlyList<Markdown.Block> blocks)
    {
        if (blocks is not [Markdown.Heading function, Markdown.Paragraph providedBy, Markdown.Rule, .., Markdown.Code signature]
            || Markdown.Inlines(function.Text) is not [Markdown.Words { Text: var kind }, Markdown.CodeSpan { Text: var name }]
            || Markdown.Inlines(providedBy.Text) is not [Markdown.Words { Text: "provided by " }, Markdown.CodeSpan { Text: var header }]
            || !blocks.Skip(3).SkipLast(1).All(IsSignatureDetail))
        {
            return blocks;
        }

        bool inStd = signature.Text.StartsWith("// In namespace std\n", StringComparison.Ordinal);
        (string Summary, string Reference)? documentation = kind == "function " ? DescribeFunction(header, name, inStd) : null;
        if ((documentation ?? CppReferenceDocumentation.Find(header, kind, name, signature.Text)) is not { } entry)
        {
            return blocks;
        }

        return entry.Summary.Length != 0
            ? [.. blocks.Take(2), new Markdown.Paragraph(entry.Summary), new Markdown.Paragraph(entry.Reference), .. blocks.Skip(2)]
            : [.. blocks.Take(2), new Markdown.Paragraph(entry.Reference), .. blocks.Skip(2)];
    }

    internal static (string Summary, string Reference)? DescribeFunction(string header, string name, bool inStd) =>
        (header, name) switch
        {
            ("<cstdio>" or "<stdio.h>", "printf") => ("Writes formatted text to `stdout`. Conversions such as `%d` use the arguments after the format string. Returns the character count, or a negative value if output fails.", PrintfReference),
            ("<cstdio>" or "<stdio.h>", "fprintf") => ("Writes formatted text to the supplied stream. Returns the character count, or a negative value if output fails.", PrintfReference),
            ("<cstdio>" or "<stdio.h>", "snprintf") => ("Formats text into a size-limited buffer. On success the return value gives the full length the output would need, excluding the terminating null character.", PrintfReference),
            ("<cstdlib>" or "<stdlib.h>", "malloc") => ("Reserves the requested number of bytes without initializing them. Returns a pointer to the storage, or a null pointer if the request fails.", MallocReference),
            ("<cstdlib>" or "<stdlib.h>", "calloc") => ("Reserves storage for an array of the given element count and size, and fills the storage with zero bytes. Returns a null pointer if the request fails.", MallocReference),
            ("<cstdlib>" or "<stdlib.h>", "realloc") => ("Changes an existing allocation to the requested size. For a nonzero size, a failed request leaves the original allocation valid.", MallocReference),
            ("<cstdlib>" or "<stdlib.h>", "free") => ("Releases a block allocated by `malloc`, `calloc` or `realloc`. A null pointer has no effect.", MallocReference),
            ("<memory>", "make_unique") when inStd => ("Constructs an object from the supplied arguments and returns a `std::unique_ptr` that owns it. The array overload value-initializes the requested number of elements.", UniqueReference),
            ("<memory>", "make_unique_for_overwrite") when inStd => ("Returns a `std::unique_ptr` to a default-initialized object or array. Write a value before reading any scalar that default initialization leaves uninitialized.", UniqueReference),
            ("<memory>", "make_shared") when inStd => ("Constructs an object or array and returns a `std::shared_ptr` that shares ownership when copied. The managed object is destroyed when the last owning pointer releases it.", SharedReference),
            ("<memory>", "make_shared_for_overwrite") when inStd => ("Returns a `std::shared_ptr` to a default-initialized object or array. Write a value before reading any scalar that default initialization leaves uninitialized.", SharedReference),
            _ => null,
        };

    private static bool IsSignatureDetail(Markdown.Block block) => block switch
    {
        Markdown.Rule or Markdown.Paragraph { Text: "Parameters:" } => true,
        Markdown.Paragraph paragraph => CppCommentDocumentation.IsStandardSection(paragraph.Text)
            || Markdown.Inlines(paragraph.Text) is [Markdown.Words { Text: "→ " }, Markdown.CodeSpan],
        Markdown.Listing { Ordered: false } list => list.Items.All(item => item is [Markdown.Paragraph parameter]
            && Markdown.Inlines(parameter.Text) is [Markdown.CodeSpan]),
        _ => false,
    };
}
