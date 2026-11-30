using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Pitstop.Core;

namespace Pitstop.Modules;

/// <summary>Private files that are owned by a single analysis and removed when its child processes have ended.</summary>
internal sealed class ClangAnalysisScratch : IDisposable
{
    private readonly List<string> written = [];

    internal ClangAnalysisScratch(string stateRoot)
    {
        string root = UserTemporary.Own(UserTemporary.Of(stateRoot, "clang-analysis"));
        DirectoryPath = Path.Combine(UserTemporary.OfThisProcess(root), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DirectoryPath);
    }

    internal string DirectoryPath { get; }

    internal string FilePath(string name)
    {
        string path = Path.Combine(DirectoryPath, name);
        written.Add(path);
        return path;
    }

    internal string Overlay(string source, string text)
    {
        string contents = FilePath("source.cpp");
        AtomicFile.Write(contents, Encoding.UTF8.GetBytes(text));
        string path = FilePath("overlay.json");
        AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["version"] = 0,
            ["case-sensitive"] = !OperatingSystem.IsWindows(),
            ["use-external-names"] = false,
            ["roots"] = new[] { new Dictionary<string, string> { ["type"] = "file", ["name"] = source, ["external-contents"] = contents } },
        }));
        return path;
    }

    internal static ProcessStartInfo Command(string executable, IReadOnlyList<string> arguments, string directory, string label)
    {
        ProcessStartInfo start = ChildProcesses.Command(executable, arguments, directory);
        start.Environment.Remove("CCC_OVERRIDE_OPTIONS");
        start.Environment.Remove("CL");
        start.Environment.Remove("_CL_");
        return ChildProcesses.WithoutLoggedArguments(start, label);
    }

    public void Dispose()
    {
        foreach (string path in written)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        try
        {
            Directory.Delete(DirectoryPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
