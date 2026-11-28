using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Pitstop.Core;
using Pitstop.Editor;
using Pitstop.Modules.Performance;
using Pitstop.Text;

namespace Pitstop.UnitTests.Workspace;

public sealed class PerformanceFindingTests
{
    [Fact]
    public async Task Maps_compiler_byte_ranges_without_substituting_identifiers_or_macro_coordinates()
    {
        string source = Path.GetFullPath("capture.cpp");
        const string text = "// é\nnew int;\nMACRO;\n";
        string file = JsonSerializer.Serialize(source);
        string json = $$$$"""
            {"id":"0x1","kind":"TranslationUnitDecl","inner":[
              {"id":"0x2","kind":"CXXNewExpr","range":{"begin":{"offset":6,"file":{{{{file}}}},"tokLen":3},
                 "end":{"offset":10,"tokLen":3}},"type":{"qualType":"int *"},
               "operatorNewDecl":{"id":"0x3","kind":"FunctionDecl","name":"operator new","type":{"qualType":"void *(size_t)"}}},
              {"id":"0x4","kind":"CXXNewExpr","range":{"begin":{"spellingLoc":{"offset":6,"tokLen":3},
                 "expansionLoc":{"offset":15,"tokLen":5}},"end":{"offset":15,"tokLen":5}},"type":{"qualType":"int *"}}
            ]}
            """;
        using MemoryStream stream = new(Encoding.UTF8.GetBytes(json));
        CancellationToken cancel = TestContext.Current.CancellationToken;
        ClangPerformanceAst ast = await new ClangPerformanceTree(source, Path.GetDirectoryName(source)!, Path.GetTempPath()).ReadAsync(stream, cancel);
        PerformanceFinding actual = Assert.Single(new ClangPerformanceAnalysis(ast, source, text, []).Analyze(cancel).Findings);
        Assert.Equal("new int", text.Substring(actual.Range.Start, actual.Range.Length));
        Assert.Equal(PerformanceCategory.Allocation, actual.Category);
        Assert.Equal(PerformanceEvidence.ClangSemantic, actual.Evidence);
        Assert.Equal(PerformanceEffect.ConfirmedOperation, actual.Effect);
    }

    [Fact]
    public async Task Rejects_incomplete_and_cancelled_compiler_output()
    {
        string source = Path.GetFullPath("broken.cpp");
        ClangPerformanceTree projector = new(source, Path.GetDirectoryName(source)!, Path.GetTempPath());
        using MemoryStream broken = new("{\"kind\":\"TranslationUnitDecl\""u8.ToArray());
        await Assert.ThrowsAnyAsync<JsonException>(() => projector.ReadAsync(broken, TestContext.Current.CancellationToken));
        using CancellationTokenSource cancel = new();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => projector.ReadAsync(broken, cancel.Token));
    }

    [Fact]
    public void Declared_models_are_versioned_bounded_and_bound_to_exact_signature()
    {
        const string model = """
            {"schemaVersion":1,"models":[{"function":"app::buffer","signature":"void *(int)","effect":"allocation","description":"The library may request storage."}]}
            """;
        DeclaredLibraryEffect item = Assert.Single(LibraryEffects.ReadDeclared(model));
        Assert.Equal("app::buffer", item.Function);
        Assert.Equal("void *(int)", item.Signature);
        Assert.Equal(PerformanceEffect.Potential, item.Effect.Effect);
        Assert.Throws<JsonException>(() => LibraryEffects.ReadDeclared(model.Replace("\"schemaVersion\":1", "\"schemaVersion\":2", StringComparison.Ordinal)));
        Assert.Throws<JsonException>(() => LibraryEffects.ReadDeclared(model.Replace("app::buffer", "buffer", StringComparison.Ordinal)));
        Assert.Throws<JsonException>(() => LibraryEffects.ReadDeclared(model.Replace("allocation", "pointer-rewrite", StringComparison.Ordinal)));
    }

    [Fact]
    public void Clang_callable_signatures_preserve_nested_parameter_types()
    {
        Assert.Equal(new[] { "const vector<pair<int, long>> &", "int (*)(int, int)", "allocator_type" },
            ClangPerformanceAnalysis.Parameters("void (const vector<pair<int, long>> &, int (*)(int, int), allocator_type) noexcept"));
        Assert.Empty(ClangPerformanceAnalysis.Parameters("void ()"));
        Assert.Empty(ClangPerformanceAnalysis.Parameters("not a callable type"));
    }

    [Fact]
    public void Performance_decoration_is_separate_from_diagnostics_and_expires_on_edits()
    {
        TextDocument text = new("int* p = new int;\n");
        DocumentDecorations decorations = new(text);
        decorations.SetMarkers([new(new(0, 3), MarkerKind.Warning, "diagnostic")]);
        decorations.SetInlayHints([new(4, "type")]);
        decorations.SetPerformance([new(new(9, 7), MarkerKind.Info, "allocation")], [new(16, "request", Kind: InlayHintKind.Value)]);
        Assert.Equal((0, 1), decorations.Problems);
        Assert.Equal(2, decorations.InlayHints.Count);
        SelectionSet caret = SelectionSet.Single(0);
        text.Edit([new(0, 0, "// ")], caret, caret);
        Assert.Empty(decorations.PerformanceMarkers);
        Assert.Equal("type", Assert.Single(decorations.InlayHints).Label);
        Assert.Single(decorations.Markers);
    }

    [Fact]
    public void Private_analysis_logs_label_the_process_without_its_inputs()
    {
        ProcessStartInfo start = ChildProcesses.WithoutLoggedArguments(ChildProcesses.Command("clang", ["-DPRIVATE=secret", "project.cpp"], Path.GetTempPath()),
            "Clang performance analysis");
        ChildStart began = new(123, ChildProcesses.Display(start), start.WorkingDirectory) { Start = start };
        ChildEnd ended = new(123, ChildProcesses.Display(start), 1, TimeSpan.FromSeconds(1)) { Start = start };
        foreach (string entry in new[] { began.ToString(), ended.ToString() })
        {
            Assert.Contains("Clang performance analysis", entry, StringComparison.Ordinal);
            Assert.DoesNotContain("project.cpp", entry, StringComparison.Ordinal);
            Assert.DoesNotContain("secret", entry, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("semantic.cpp")]
    [InlineData("library.cpp")]
    public async Task Reads_reference_Clang_captures_with_labelled_static_effects(string file)
    {
        string? root = Environment.GetEnvironmentVariable("PITSTOP_TEST_PERFORMANCE_AST");
        string? sdk = Environment.GetEnvironmentVariable("PITSTOP_TEST_LLVM_MINGW");
        Assert.SkipWhen(root is null || sdk is null, "Set PITSTOP_TEST_PERFORMANCE_AST to a performance-semantic-probe.py --keep-ast output and PITSTOP_TEST_LLVM_MINGW to its LLVM installation.");
        string source = Path.GetFullPath(Path.Combine(root!, "fixture", file));
        string text = await File.ReadAllTextAsync(source, TestContext.Current.CancellationToken);
        string capture = Assert.Single(Directory.EnumerateFiles(root!, $"*-{file}.ast.json"));
        Stopwatch stopwatch = Stopwatch.StartNew();
        await using FileStream input = File.OpenRead(capture);
        ClangPerformanceAst ast = await new ClangPerformanceTree(source, Path.GetDirectoryName(source)!, Path.GetFullPath(sdk!)).ReadAsync(input, TestContext.Current.CancellationToken);
        (ImmutableArray<PerformanceFinding> findings, bool limited) = new ClangPerformanceAnalysis(ast, source, text, []).Analyze(TestContext.Current.CancellationToken);
        TestContext.Current.SendDiagnosticMessage($"{file}: {ast.Bytes} bytes, {findings.Length} findings in {stopwatch.Elapsed.TotalSeconds:F3}s. {string.Join(", ", findings.GroupBy(finding => finding.Id).Select(group => $"{group.Key}={group.Count()}"))}");
        Assert.False(limited);
        if (file == "semantic.cpp")
        {
            foreach (string required in new[] { "clang.copy.construct", "clang.move.construct", "clang.copy.assign", "clang.move.assign", "clang.reference",
                "clang.move.copy", "clang.prvalue", "clang.nrvo", "clang.move.return", "clang.materialize", "clang.new", "clang.new.placement", "clang.new.custom" })
            {
                Assert.Contains(findings, finding => finding.Id == required);
            }
            Assert.Contains(findings, item => item is { Id: "clang.storage", Title: "Thread storage duration" });
            Assert.Contains(findings, item => item is { Id: "clang.storage", Title: "Static storage duration" });
            Assert.Contains(findings, item => item is { Id: "clang.storage", Title: "Automatic storage duration" });
        }
        else
        {
            foreach (string required in new[] { "c.allocate", "c.reallocate", "std.unique.factory", "std.shared.factory", "std.owner.construct",
                "std.storage.construct", "std.contiguous.growth", "std.ownership.reset" })
            {
                Assert.Contains(findings, finding => finding.Id == required);
            }
            Assert.DoesNotContain(findings, finding => finding.Category is PerformanceCategory.Allocation or PerformanceCategory.Reallocation
                && text.AsSpan(finding.Range.Start, finding.Range.Length).Contains("unrelated::malloc", StringComparison.Ordinal));
            Assert.All(findings.Where(finding => finding.Id == "std.contiguous.growth"), finding => Assert.Equal(PerformanceEffect.Conditional, finding.Effect));
        }
    }
}
