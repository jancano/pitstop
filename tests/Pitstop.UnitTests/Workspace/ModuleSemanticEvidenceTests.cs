using System.Collections.Immutable;
using Pitstop.Modules;
using Xunit;

namespace Pitstop.UnitTests.Workspace;

public sealed class ModuleSemanticEvidenceTests
{
    [Fact]
    public async Task Libcxx_alias_AST_projects_resolved_shadows_without_claiming_optional_missing_symbols()
    {
        const string json = """
            {"kind":"NamespaceDecl","name":"other","inner":[]}
            {"kind":"NamespaceDecl","name":"probe","inner":[
              {"kind":"NamespaceDecl","name":"alias0","inner":[
                {"kind":"UsingDecl","name":"::puts"},
                {"kind":"UsingShadowDecl","target":{"name":"puts","kind":"FunctionDecl","type":{"qualType":"int (const char *)"}}}
              ]},
              {"kind":"NamespaceDecl","name":"alias1","inner":[
                {"kind":"UsingShadowDecl","target":{"kind":"UnresolvedUsingIfExistsDecl","name":"missing"}}
              ]},
              {"kind":"NamespaceDecl","name":"alias2","inner":[
                {"kind":"UsingShadowDecl","target":{"kind":"FunctionDecl","name":"overloaded","type":{"qualType":"int (int)"}}},
                {"kind":"UsingShadowDecl","target":{"kind":"FunctionDecl","name":"overloaded","type":{"qualType":"long (long)"}}}
              ]}
            ]}
            """;
        using MemoryStream bytes = new(System.Text.Encoding.UTF8.GetBytes(json));
        LibcxxAliasAst.AliasEvidence[] output = await new LibcxxAliasAst("probe", 3).ReadAsync(bytes, TestContext.Current.CancellationToken);
        Assert.Equal(new(true, "FunctionDecl", "int (const char *)"), output[0]);
        Assert.False(output[1].Resolved);
        Assert.Equal(new(true, "FunctionDecl", null), output[2]);
    }

    [Fact]
    public void Reads_only_source_spelled_active_imports_and_does_not_conflate_implementation_with_import()
    {
        const string source = """
            module;
            #include "legacy.hpp"
            export module phase.example;
            export import :first;
            #if 0
            export import :inactive;
            #endif
            import :detail;
            """;
        const string preprocessed = """
            # 1 "unit.cppm"
            __preprocessed_module;
            # 1 "legacy.hpp" 1
            int helper();
            # 3 "unit.cppm" 2
            export __preprocessed_module phase.example;
            export __preprocessed_import :first;
            # 8 "unit.cppm"
            __preprocessed_import :detail;
            """;
        string root = AppContext.BaseDirectory;
        (ImmutableArray<ModuleDirective> directives, bool complete) = ClangModuleDirectives.Read(preprocessed, source, Path.Combine(root, "unit.cppm"), root);
        Assert.True(complete);
        Assert.Equal(new[] { ModuleDirectiveKind.GlobalFragment, ModuleDirectiveKind.Declaration, ModuleDirectiveKind.Reexport, ModuleDirectiveKind.Import },
            directives.Select(item => item.Kind));
        ModuleDirective reexport = directives[2];
        Assert.Equal(":first", source[reexport.NameRange!.Value.Start..reexport.NameRange.Value.End]);
        Assert.Equal("phase.example:first", ModuleSemantics.ResolveName("phase.example", reexport.Name!));
    }

    [Fact]
    public void Rejects_rewritten_directives_with_no_exact_source_spelling()
    {
        string root = AppContext.BaseDirectory;
        (ImmutableArray<ModuleDirective> directives, bool complete) = ClangModuleDirectives.Read("# 1 \"unit.cppm\"\n__preprocessed_import kit;\n",
            "import CONFIGURED_MODULE;", Path.Combine(root, "unit.cppm"), root);
        Assert.False(complete);
        Assert.Empty(directives);
    }

    [Fact]
    public void Places_imports_after_the_safe_preamble_and_keeps_existing_imports()
    {
        const string file = "module;\r\n#include <vector>\r\n\r\nexport module sample;\r\nexport import :surface;\r\n\r\nint call() { return tak; }\r\n";
        ModuleImportPlacement placement = Assert.IsType<ModuleImportPlacement>(ModuleImportPlacement.Find(file, file.IndexOf("tak", StringComparison.Ordinal) + 3, "sample"));
        Assert.Equal(file.IndexOf("\r\n\r\nint call", StringComparison.Ordinal) + 2, placement.Offset);
        Assert.Equal("sample:surface", Assert.Single(placement.ExistingImports));
        const string ordinary = "#include \"legacy.hpp\"\n\nint call() { return tak; }";
        Assert.Equal(ordinary.IndexOf('\n') + 1, ModuleImportPlacement.Find(ordinary, ordinary.Length)!.Offset);
    }

    [Theory]
    [InlineData("#if USE_KIT\nimport kit;\n#endif\nint call() { return tak; }", null)]
    [InlineData("export\nmodule sample;\nint call() { return tak; }", "sample")]
    [InlineData("export module sample;\nmodule :private;\nint call() { return tak; }", "sample")]
    [InlineData("/* Module sample */ export module sample;\nint call() { return tak; }", "sample")]
    public void Refuses_ambiguous_or_unsupported_source_preambles(string source, string? owner) =>
        Assert.Null(ModuleImportPlacement.Find(source, source.Length, owner));

    [Theory]
    [InlineData("-fplugin=outside.dll")]
    [InlineData("-Xclang")]
    [InlineData("-Wp,-MD,output")]
    [InlineData("-fmodules-cache-path=project-cache")]
    [InlineData("@compile.rsp")]
    [InlineData("--config=local.cfg")]
    public void Rejects_commands_that_could_load_code_or_change_files(string flag)
    {
        string root = AppContext.BaseDirectory;
        ModuleSemanticAnalyzer.CompilerRow command = new(root, Path.Combine(root, "sample.cppm"), "unused", "clang++",
            ["clang++", "-std=c++23", "-c", flag, "-o", "unused", "sample.cppm"]);
        Assert.False(ModuleSemanticAnalyzer.TryArguments(command, out _));
    }
}
