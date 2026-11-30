using Pitstop.App.CSharp;
using Pitstop.App.Editors;

namespace Pitstop.UnitTests.Lsp;

public sealed class CppLibraryDocumentationTests
{
    [Theory]
    [InlineData("void push_back(const_reference x)", "copy of value")]
    [InlineData("push_back(value_type &&x) -> void", "moved into the new element")]
    [InlineData("void push_back(int const & x)", "copy of value")]
    [InlineData("void push_back(int&& x)", "moved into the new element")]
    public void Numbered_vector_descriptions_follow_the_signature_even_when_clangd_uses_aliases(string signature, string expected)
    {
        CppReferenceDocumentation.Article article = Assert.IsType<CppReferenceDocumentation.Article>(
            CppReferenceDocumentation.MemberArticle("std::vector<int>", "push_back"));
        Assert.Contains(expected, article.ForOverload("push_back", "std::vector<int>", signature), StringComparison.Ordinal);
        Assert.Contains("end of the container", article.Summary, StringComparison.Ordinal);
        Assert.Null(article.ForOverload("push_back", "std::vector<int>", "void push_back(int x)"));
        Assert.Null(article.ForOverload("push_back", "std::vector<bool>", signature));
    }

    [Fact]
    public void A_signature_without_member_qualifiers_cannot_choose_between_const_and_mutable_overloads()
    {
        CppReferenceIndex.Overload[] both = [
            new(1, "T& at(size_type pos);", "Mutable element."),
            new(2, "const T& at(size_type pos) const;", "Constant element."),
        ];
        Assert.Null(CppReferenceOverloads.Find(both, "at", "std::vector<int>", "at(size_type index) -> reference"));
        Assert.Equal("Constant element.", CppReferenceOverloads.Find(both, "at", "std::vector<int>", "const T& at(size_type index) const"));
    }

    [Theory]
    [InlineData("push_back", "end of the container")]
    [InlineData("reserve", "capacity")]
    public void A_confirmed_standard_receiver_recovers_member_documentation_without_a_hover_header(string member, string summary)
    {
        (string header, string prose, string link) = Assert.IsType<(string, string, string)>(CppReferenceDocumentation.FindMember("std::vector<int>", member));
        Assert.Equal("<vector>", header);
        Assert.Contains(summary, prose, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"cpp/container/vector/{member}", link, StringComparison.Ordinal);
        Assert.Null(CppReferenceDocumentation.FindMember("project::vector<int>", member));
        Assert.Null(CppReferenceDocumentation.FindMember("vector<int>", member));
    }

    private const string Printf = """
        ### function `printf`

        provided by `<cstdio>`

        ---
        → `int`

        Parameters:

        - `const char *__restrict _Format`

        ---
        ```cpp
        int printf(const char *__restrict _Format, ...)
        ```
        """;

    private const string MakeUnique = """
        ### function `make_unique`

        provided by `<memory>`

        ---
        → `unique_ptr<int>`

        Parameters:

        - `int && __args`

        ---
        ```cpp
        // In namespace std
        template <>
        inline constexpr unique_ptr<int> make_unique<int, <int>, 0>(int &&__args)
        ```
        """;

    private const string VectorReserve = """
        ### instance-method `vector<int, std::allocator<int>>::reserve`

        provided by `<vector>`

        ---
        → `void`

        Parameters:

        - `size_type __n (aka unsigned long long)`

        ---
        ```cpp
        // In vector<int>
        public: constexpr void vector<int, std::allocator<int>>::reserve(size_type __n)
        ```
        """;

    private const string VectorPushBack = """
        ### instance-method `push_back`

        provided by `<vector>`

        ---
        → `void`

        Parameters:

        - `value_type && __x (aka int &&)`

        ---
        ```cpp
        // In vector<int>
        public: constexpr void push_back(value_type &&__x)
        ```
        """;

    [Theory]
    [InlineData("[vector.modifiers], modifiers")]
    [InlineData(@"\[vector.modifiers\], modifiers")]
    public void A_standard_section_marker_allows_the_overload_documentation_in_hover(string marker)
    {
        string hover = VectorPushBack.Replace("value_type && __x (aka int &&)", "const_reference __x (aka const int &)", StringComparison.Ordinal)
            .Replace("push_back(value_type &&__x)", "push_back(const_reference __x)", StringComparison.Ordinal)
            .Replace("\n---\n```cpp", $"\n{marker}\n\n---\n```cpp", StringComparison.Ordinal);
        IReadOnlyList<Markdown.Block> blocks = CppLibraryDocumentation.AddMissingSummary(Markdown.Parse(hover));
        Assert.Contains(blocks.OfType<Markdown.Paragraph>(), block => block.Text.Contains("copy of value", StringComparison.Ordinal));
        Assert.DoesNotContain(blocks.OfType<Markdown.Paragraph>(), block => block.Text.Contains("moved into the new element", StringComparison.Ordinal));
    }

    private const string UtilityMove = """
        ### function `move`

        provided by `<utility>`

        ---
        → `__libcpp_remove_reference_t<std::vector<int, std::allocator<int>> &> && (aka std::vector<int> &&)`

        Parameters:

        - `std::vector<int> & __t`

        ---
        ```cpp
        // In namespace std
        template <>
        inline constexpr __libcpp_remove_reference_t<
            std::vector<int, std::allocator<int>> &> &&
        move<std::vector<int> &>(std::vector<int> &__t) noexcept
        ```
        """;

    private const string AlgorithmMove = """
        ### function `move`

        provided by `<algorithm>`

        ---
        ```cpp
        // In namespace std
        Output move(Input first, Input last, Output destination)
        ```
        """;

    [Theory]
    [InlineData("<cstdio>")]
    [InlineData("<stdio.h>")]
    public void Standard_printf_gains_a_summary_and_a_manual_link(string header)
    {
        IReadOnlyList<Markdown.Block> blocks = Markdown.Parse(Printf.Replace("<cstdio>", header, StringComparison.Ordinal));
        IReadOnlyList<Markdown.Block> enriched = CppLibraryDocumentation.AddMissingSummary(blocks);

        Assert.StartsWith("Writes formatted text to `stdout`.", Assert.IsType<Markdown.Paragraph>(enriched[2]).Text);
        Markdown.Inline reference = Assert.Single(Markdown.Inlines(Assert.IsType<Markdown.Paragraph>(enriched[3]).Text));
        Assert.Equal("https://man.openbsd.org/printf.3", Assert.IsType<Markdown.Link>(reference).Target);
        Assert.Equal(blocks, enriched.Take(2).Concat(enriched.Skip(4)));
    }

    [Theory]
    [InlineData("make_unique", "unique_ptr", "std::unique_ptr", "unique.ptr.create")]
    [InlineData("make_unique_for_overwrite", "unique_ptr", "default-initialized", "unique.ptr.create")]
    [InlineData("make_shared", "shared_ptr", "std::shared_ptr", "util.smartptr.shared.create")]
    [InlineData("make_shared_for_overwrite", "shared_ptr", "default-initialized", "util.smartptr.shared.create")]
    public void Standard_smart_pointer_factories_gain_a_summary_and_standard_reference(string function, string pointer, string text, string section)
    {
        IReadOnlyList<Markdown.Block> blocks = Markdown.Parse(MakeUnique.Replace("make_unique", function, StringComparison.Ordinal)
            .Replace("unique_ptr", pointer, StringComparison.Ordinal));
        IReadOnlyList<Markdown.Block> enriched = CppLibraryDocumentation.AddMissingSummary(blocks);

        Assert.Contains(text, Assert.IsType<Markdown.Paragraph>(enriched[2]).Text, StringComparison.Ordinal);
        Markdown.Inline reference = Assert.Single(Markdown.Inlines(Assert.IsType<Markdown.Paragraph>(enriched[3]).Text));
        Assert.Equal($"https://eel.is/c++draft/{section}", Assert.IsType<Markdown.Link>(reference).Target);
        Assert.Equal(blocks, enriched.Take(2).Concat(enriched.Skip(4)));
    }

    [Theory]
    [InlineData("provided by `<cstdio>`", "provided by `\"logging.h\"`")]
    [InlineData("### function `printf`", "### function `private_printf`")]
    [InlineData("→ `int`", "→ `int`\n\nWrites to the project's custom log stream.")]
    [InlineData("- `const char *__restrict _Format`", "- `const char *__restrict _Format` is the project's format string.")]
    public void Local_declarations_and_existing_documentation_are_preserved(string original, string replacement)
    {
        IReadOnlyList<Markdown.Block> blocks = Markdown.Parse(Printf.Replace(original, replacement, StringComparison.Ordinal));

        Assert.Same(blocks, CppLibraryDocumentation.AddMissingSummary(blocks));
    }

    [Theory]
    [InlineData("// In namespace std", "// In namespace project")]
    [InlineData("provided by `<memory>`", "provided by `\"factory.hpp\"`")]
    [InlineData("→ `unique_ptr<int>`", "→ `unique_ptr<int>`\n\nConstructs an item for this project's registry.")]
    public void A_smart_pointer_factory_requires_standard_library_evidence_and_missing_documentation(string original, string replacement)
    {
        IReadOnlyList<Markdown.Block> blocks = Markdown.Parse(MakeUnique.Replace(original, replacement, StringComparison.Ordinal));

        Assert.Same(blocks, CppLibraryDocumentation.AddMissingSummary(blocks));
    }

    [Theory]
    [InlineData(VectorReserve, "reserve", "does not change the size", "cpp/container/vector")]
    [InlineData(VectorPushBack, "push_back", "end of the container", "cpp/container/vector")]
    [InlineData(UtilityMove, "move", "xvalue expression", "cpp/utility")]
    [InlineData(AlgorithmMove, "move", "Moves the elements", "cpp/algorithm")]
    [InlineData("### function `sort`\n\nprovided by `<algorithm>`\n\n---\n```cpp\n// In namespace std\nvoid sort(Iterator first, Iterator last)\n```", "sort", "non-descending order", "cpp/algorithm")]
    public void An_undocumented_standard_symbol_gains_the_indexed_article(string hover, string name, string summary, string article)
    {
        IReadOnlyList<Markdown.Block> blocks = Markdown.Parse(hover);
        IReadOnlyList<Markdown.Block> enriched = CppLibraryDocumentation.AddMissingSummary(blocks);

        Assert.Contains(summary, Assert.IsType<Markdown.Paragraph>(enriched[2]).Text, StringComparison.Ordinal);
        Markdown.Inline reference = Assert.Single(Markdown.Inlines(Assert.IsType<Markdown.Paragraph>(enriched[3]).Text));
        Assert.Equal($"https://en.cppreference.com/{article}/{name}", Assert.IsType<Markdown.Link>(reference).Target);
        Assert.Equal(blocks, enriched.Take(2).Concat(enriched.Skip(4)));
    }

    [Fact]
    public void Members_with_the_same_name_are_resolved_by_owning_type_and_header()
    {
        string deque = VectorPushBack.Replace("vector", "deque", StringComparison.Ordinal);
        IReadOnlyList<Markdown.Block> enriched = CppLibraryDocumentation.AddMissingSummary(Markdown.Parse(deque));

        Assert.Contains("No references are invalidated", Assert.IsType<Markdown.Paragraph>(enriched[2]).Text, StringComparison.Ordinal);
        Markdown.Inline reference = Assert.Single(Markdown.Inlines(Assert.IsType<Markdown.Paragraph>(enriched[3]).Text));
        Assert.Equal("https://en.cppreference.com/cpp/container/deque/push_back", Assert.IsType<Markdown.Link>(reference).Target);
    }

    [Theory]
    [InlineData("provided by `<vector>`", "provided by `<deque>`")]
    [InlineData("provided by `<vector>`", "provided by `\"vector.hpp\"`")]
    [InlineData("// In vector<int>", "// In mine::vector<int>")]
    [InlineData("instance-method `push_back`", "instance-method `mine::vector<int>::push_back`")]
    [InlineData("→ `void`", "→ `void`\n\nWrites a value to the custom buffer.")]
    public void A_member_lookup_requires_matching_evidence_and_no_existing_documentation(string oldText, string newText)
    {
        IReadOnlyList<Markdown.Block> blocks = Markdown.Parse(VectorPushBack.Replace(oldText, newText, StringComparison.Ordinal));

        Assert.Same(blocks, CppLibraryDocumentation.AddMissingSummary(blocks));
    }
}
