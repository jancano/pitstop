using Pitstop.App.CSharp;
using Pitstop.App.Editors;

namespace Pitstop.UnitTests.Lsp;

public sealed class CppCommentDocumentationTests
{
    [Fact]
    public void Doxygen_commands_in_clangd_prose_become_sections_but_examples_stay_code()
    {
        IReadOnlyList<Markdown.Block> sections = CppCommentDocumentation.Parse("""
            Appends a message.
            \\param[in] text The text to append,
              including line breaks.
            \\param flush
              Whether to flush the output.
            \\param undocumented
            \\throws example::Error If the output is closed.
            \\return The number of bytes written.

            ~~~cpp
            // \param literal
            ~~~
            """);

        Assert.Collection(sections,
            block => Assert.Equal(new Markdown.Paragraph("Appends a message."), block),
            block => Assert.Equal(new Markdown.Heading(4, "Parameters"), block),
            block => Assert.Equal(new Markdown.Paragraph("**text** — The text to append, including line breaks."), block),
            block => Assert.Equal(new Markdown.Paragraph("**flush** — Whether to flush the output."), block),
            block => Assert.Equal(new Markdown.Heading(4, "Exceptions"), block),
            block => Assert.Equal(new Markdown.Paragraph("**example::Error** — If the output is closed."), block),
            block => Assert.Equal(new Markdown.Heading(4, "Returns"), block),
            block => Assert.Equal(new Markdown.Paragraph("The number of bytes written."), block),
            block => Assert.Equal(new Markdown.Code(@"// \param literal", "cpp"), block));
    }
}
