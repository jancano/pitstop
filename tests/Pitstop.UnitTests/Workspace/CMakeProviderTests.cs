using System.Collections.Immutable;
using System.Text.Json;
using Pitstop.CMake;
using Pitstop.Core;
using Pitstop.NativeDebug;
using Pitstop.ProjectSystem;
using Xunit;

namespace Pitstop.UnitTests.Workspace;

public sealed class CMakeProviderTests
{
    [Fact]
    public void Approves_only_the_named_evaluated_artifact_in_an_external_build_tree()
    {
        string parent = Path.Combine(PathNames.Canonical(Path.GetTempPath()), "pitstop-launch-" + Guid.NewGuid().ToString("N"));
        string root = Path.Combine(parent, "cmake-source");
        string build = Path.Combine(parent, "cmake-binary");
        string artifact = Path.Combine(build, "app.exe");
        CMakeTarget first = new("first", "app", "EXECUTABLE", root, build, [], [artifact], [], []);
        CMakeWorkspace workspace = new(root, new(build), new(new("cmake", "4.3.1"), new("ninja", "1.13.2")), "Ninja",
            new("Debug", "", "", null), [first], [], [], null, null);
        NativeLaunchPlan plan = new(workspace, "app", artifact, root, [], ImmutableDictionary<string, string>.Empty,
            [], NativeConsole.Internal, false, false, []);
        Assert.True(NativeDebugSession.IsApprovedBuildArtifact(plan));
        Assert.False(NativeDebugSession.IsApprovedBuildArtifact(plan with { Executable = Path.Combine(build, "other.exe") }));
        Assert.False(NativeDebugSession.IsApprovedBuildArtifact(plan with { Target = "another-target" }));
        string outside = Path.Combine(parent, "outside.exe");
        Assert.False(NativeDebugSession.IsApprovedBuildArtifact(plan with
        {
            Executable = outside,
            Workspace = workspace with { Targets = [first with { Artifacts = [outside] }] },
        }));
    }

    [Fact]
    public void Reviews_only_supported_source_membership_and_rejects_changes_after_preview()
    {
        string root = PathNames.Canonical(Directory.CreateTempSubdirectory("pitstop-cmake-membership-").FullName);
        string build = Path.Combine(root, "out");
        string script = Path.Combine(root, CMakeService.ProjectFile);
        string source = Path.Combine(root, "more.cpp");
        const string before = "add_executable(app main.cpp)\r\n\r\n# Pitstop target membership\r\n";
        using IDisposable ask = WorkspaceTrust.Ask(root);
        try
        {
            File.WriteAllText(script, before);
            File.WriteAllText(source, "int helper() { return 42; }\n");
            CMakeTarget target = new("opaque-target-id", "app", "EXECUTABLE", root, build, [], [], [], ["23"]);
            CMakeWorkspace workspace = new(root, new(build), new(new("cmake", "4.3.1"), new("ninja", "1.13.2")), "Ninja", new("Debug", "", "", null),
                [target], [new("CXX", "clang++.exe", "Clang", "23.1.6", null)], [script], null, null);
            Assert.Throws<UntrustedFolderException>(() => CMakeProjectEdits.AddExistingSource(workspace, target, source));
            WorkspaceTrust.Trust(root);
            CMakeMembershipEdit edit = CMakeProjectEdits.AddExistingSource(workspace, target, source);
            Assert.Equal(before, File.ReadAllText(script));
            Assert.Equal("add_executable(app main.cpp)\r\n\r\ntarget_sources(app PRIVATE \"more.cpp\")\r\n# Pitstop target membership\r\n", edit.ApplyTo(before));
            Assert.Throws<IOException>(() => edit.ApplyTo(before + "# a newer edit\n"));
            File.WriteAllText(script, "add_executable(app main.cpp)\n");
            Assert.Throws<CMakeException>(() => CMakeProjectEdits.AddExistingSource(workspace, target, source));
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Serializes_operations_for_one_build_tree_and_allows_an_independent_tree()
    {
        string path = Path.Combine(Path.GetTempPath(), "pitstop-cmake-gate", Guid.NewGuid().ToString("N"));
        using IDisposable first = await CMakeBuildTrees.EnterAsync(path, CancellationToken.None);
        using IDisposable other = await CMakeBuildTrees.EnterAsync(path + "-independent", CancellationToken.None);
        using CancellationTokenSource stop = new();
        Task<IDisposable> waiting = CMakeBuildTrees.EnterAsync(path, stop.Token);
        Assert.False(waiting.IsCompleted);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        first.Dispose();
        using IDisposable next = await CMakeBuildTrees.EnterAsync(path, CancellationToken.None);
    }

    [Fact]
    public void Uses_native_argument_quoting_without_shell_expansion()
    {
        Assert.Equal(
            [@"C:\SDK with spaces\clang++.exe", "-DNAME=quoted value", @"C:\tree\source.cpp", "", @"@obj\source.cpp.obj.modmap"],
            CMakeCompilation.Split(""" "C:\SDK with spaces\clang++.exe" "-DNAME=quoted value" C:\tree\source.cpp "" @obj\source.cpp.obj.modmap """));
        Assert.Empty(CMakeCompilation.Split(""" "unfinished """));
    }

    [Fact]
    public void Replays_Windows_Clang_codegen_flags_and_rejects_other_frontend_forwarding()
    {
        string parent = PathNames.Canonical(Directory.CreateTempSubdirectory("pitstop-cmake-replay-").FullName);
        string root = Path.Combine(parent, "source");
        string build = Path.Combine(root, "build");
        string sdk = Path.Combine(parent, "LLVM with spaces", "bin");
        string compiler = Path.Combine(sdk, "clang++.exe");
        string input = Path.Combine(root, "main.cpp");
        string database = Path.Combine(build, "compile_commands.json");
        string output = Path.Combine(build, "main.cpp.obj");
        try
        {
            Directory.CreateDirectory(sdk);
            Directory.CreateDirectory(build);
            File.WriteAllText(compiler, "");
            File.WriteAllText(input, "int main() { return 0; }");
            string common = $"""
                "{compiler}" -std=gnu++20 -g -O3 -fno-omit-frame-pointer -fno-optimize-sibling-calls -ffunction-sections -fdata-sections -D_DLL
                """;
            string flags = "-Xclang --dependent-lib=msvcrtd -Xclang -gcodeview";
            string crossFlags = "--target=x86_64-unknown-none-elf -ffreestanding -fno-builtin -fno-stack-protector "
                + "-mno-red-zone -mno-sse -mno-sse2 -mno-mmx -mgeneral-regs-only -mcmodel=kernel -mretpoline";
            File.WriteAllText(database, JsonSerializer.Serialize(new[]
            {
                new { directory = build, file = input, output, command = $"""
                    {common} {flags} -c "{input}" -o "{output}"
                    """ },
                new { directory = build, file = input, output, command = $"""
                    {common} {crossFlags} -c "{input}" -o "{output}"
                    """ },
                new { directory = build, file = input, output, command = $"""
                    {common} -Xclang -load -c "{input}" -o "{output}"
                    """ },
            }));
            CMakeTarget target = new("id", "app", "EXECUTABLE", root, build, [new(input, null, null, false, NativeLanguage.Cpp, null)], [], [], ["20"]);
            CMakeWorkspace workspace = new(root, new(build), new(new("cmake", "4.3.1"), new("ninja", "1.13.2")), "Ninja", new("Debug", "", "", null),
                [target], [new("CXX", compiler, "Clang", "22.1.8", null)], [], null, null);
            string original = File.ReadAllText(database);
            CMakeWorkspace prepared = CMakeCompilation.Prepare(workspace, Path.Combine(parent, "state"), "generation", CancellationToken.None);
            Assert.StartsWith("1 CMake compilation command", prepared.CompilationDatabaseProblem, StringComparison.Ordinal);
            Assert.NotNull(prepared.CompilationDatabases);
            using JsonDocument json = JsonDocument.Parse(File.ReadAllText(prepared.CompilationDatabases.Semantic));
            JsonElement[] commands = [.. json.RootElement.EnumerateArray()];
            Assert.Equal(2, commands.Length);
            IReadOnlyList<string> arguments = JsonMembers.Texts(commands[0], "arguments");
            Assert.Equal(compiler, arguments[0]);
            Assert.DoesNotContain("-fno-omit-frame-pointer", arguments);
            Assert.DoesNotContain("-fno-optimize-sibling-calls", arguments);
            Assert.DoesNotContain("-ffunction-sections", arguments);
            Assert.DoesNotContain("-fdata-sections", arguments);
            Assert.Contains("-D_DLL", arguments);
            Assert.DoesNotContain("-Xclang", arguments);
            Assert.All(crossFlags.Split(' '), flag => Assert.Contains(flag, JsonMembers.Texts(commands[1], "arguments")));
            Assert.Equal(original, File.ReadAllText(database));
        }
        finally
        {
            Assert.StartsWith("pitstop-cmake-replay-", Path.GetFileName(parent), StringComparison.Ordinal);
            Assert.True(PathNames.IsUnder(parent, PathNames.Canonical(Path.GetTempPath())));
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public void Preserves_other_file_api_clients_and_rejects_unrelated_or_escaped_replies()
    {
        string root = PathNames.Canonical(Directory.CreateTempSubdirectory("pitstop-cmake-api-").FullName);
        string build = Path.Combine(root, "build");
        string other = Path.Combine(build, ".cmake", "api", "v1", "query", "client-other");
        string reply = Path.Combine(build, ".cmake", "api", "v1", "reply");
        try
        {
            Directory.CreateDirectory(other);
            Directory.CreateDirectory(reply);
            string kept = Path.Combine(other, "codemodel-v2");
            File.WriteAllText(kept, "another client");
            string operation = CMakeFileApi.WriteQuery(build);
            Assert.Equal("another client", File.ReadAllText(kept));
            CMakeProfile profile = new(build);
            CMakeInstallation installation = new(new("cmake", "4.3.1"), new("ninja", "1.13.2"));
            string index = Path.Combine(reply, "index-new.json");
            WriteIndex("older-configure");
            Assert.Contains("this configure operation", Assert.Throws<CMakeException>(() =>
                CMakeFileApi.Read(root, profile, installation, operation, CancellationToken.None)).Message, StringComparison.Ordinal);
            WriteIndex(operation);
            Assert.Contains("invalid filename", Assert.Throws<CMakeException>(() =>
                CMakeFileApi.Read(root, profile, installation, operation, CancellationToken.None)).Message, StringComparison.Ordinal);

            void WriteIndex(string id) => File.WriteAllText(index, JsonSerializer.Serialize(new
            {
                cmake = new { generator = new { name = "Ninja", multiConfig = false } },
                reply = new Dictionary<string, object>
                {
                    ["client-pitstop"] = new Dictionary<string, object>
                    {
                        ["query.json"] = new
                        {
                            client = new { operation = id },
                            responses = new[] { new { kind = "codemodel", version = new { major = 2 }, jsonFile = "../outside.json" } },
                        },
                    },
                },
            }));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Refuses_untrusted_configuration_and_leaves_an_incompatible_cache_intact()
    {
        string root = PathNames.Canonical(Directory.CreateTempSubdirectory("pitstop-cmake-trust-").FullName);
        string build = Path.Combine(root, "build");
        string cache = Path.Combine(build, "CMakeCache.txt");
        const string original = "CMAKE_GENERATOR:INTERNAL=Other Generator\n";
        using IDisposable ask = WorkspaceTrust.Ask(root);
        try
        {
            Directory.CreateDirectory(build);
            File.WriteAllText(Path.Combine(root, "CMakeLists.txt"), "message(FATAL_ERROR \"must not run\")\n");
            File.WriteAllText(cache, original);
            CMakeService service = new();
            await Assert.ThrowsAsync<UntrustedFolderException>(() => service.ConfigureAsync(root, new(build), Path.Combine(root, "state"), CancellationToken.None));
            WorkspaceTrust.Trust(root);
            CMakeException refusal = await Assert.ThrowsAsync<CMakeException>(() =>
                service.ConfigureAsync(root, new(build), Path.Combine(root, "state"), CancellationToken.None));
            Assert.Contains("different CMAKE_GENERATOR", refusal.Message, StringComparison.Ordinal);
            Assert.Equal(original, File.ReadAllText(cache));
            Assert.False(Directory.Exists(Path.Combine(build, ".cmake")));
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
            Directory.Delete(root, recursive: true);
        }
    }
}
