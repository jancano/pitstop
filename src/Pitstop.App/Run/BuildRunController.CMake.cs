using System.Collections.Immutable;
using System.Diagnostics;
using Pitstop.App.Debugging;
using Pitstop.App.ToolWindows;
using Pitstop.CMake;
using Pitstop.Core;
using Pitstop.NativeDebug;
using Pitstop.ProjectSystem;
using Pitstop.Xmake;

namespace Pitstop.App.Run;

public sealed partial class BuildRunController
{
    private (BuildKind Kind, IReadOnlyList<string> Targets)? lastCMakeBuild;
    private Working? cmakeBuildWork;
    private bool PrefersCMake => session.Native is { IsCMake: true } && parts.PreferXmake?.Invoke() == true;

    internal string? WhyNotBuildCMake(BuildKind kind, IReadOnlyList<string> targets) => IsBuilding ? Refusals.Building
        : session.Native is not { IsCMake: true } ? "Select a CMake workspace."
        : kind == BuildKind.Clean && targets.Count != 0 ? "Clean the complete CMake build tree."
        : session.CMake?.WhyNotBuild;

    internal void BuildCMake(BuildKind kind, IReadOnlyList<string> targets, Action<BuildOutcome>? then = null, BuildCause cause = BuildCause.Explicit)
    {
        IdeErrors.Observe(RunBuildAsync());

        async Task RunBuildAsync()
        {
            BuildOutcome outcome = await BuildCMakeAsync(kind, targets, cause, CancellationToken.None);
            then?.Invoke(outcome);
        }
    }

    private async Task<BuildOutcome> BuildCMakeAsync(BuildKind kind, IReadOnlyList<string> targets, BuildCause cause, CancellationToken cancel)
    {
        if (session.IsEnded || WhyNotBuildCMake(kind, targets) is not null || session.CMake is not { } cmake)
        {
            return new(BuildStatus.Refused, Said(session.IsEnded ? Refusals.SolutionClosed : WhyNotBuildCMake(kind, targets) ?? "Configure CMake first."));
        }
        string verb = kind.ToString();
        string subject = targets.Count == 0 ? "CMake workspace" : string.Join(", ", targets);
        if (parts.Work.Begin(AppActions.Build, $"{verb} {subject}…") is not { } work)
        {
            return new(BuildStatus.Refused, Said(Refusals.Building));
        }
        using (work)
        using (CancellationTokenSource stopping = CancellationTokenSource.CreateLinkedTokenSource(cancel, work.Stopping))
        {
            TaskCompletionSource done = building = new(TaskCreationOptions.RunContinuationsAsynchronously);
            cmakeBuildWork = work;
            BackgroundWork.Track(done.Task);
            parts.Views.Build.Clear();
            parts.Views.Build.SetRunning(true);
            if (OpensBuildWindow(cause))
            {
                parts.Dock.Show(ToolWindowIds.Build);
            }
            CMakeWorkspace? built = null;
            BuildOutcome outcome;
            try
            {
                if (await parts.Editors.SaveAllLandedAsync(work, stopping.Token) is { } problem)
                {
                    outcome = new(BuildStatus.NotStarted, problem);
                }
                else
                {
                    stopping.Token.ThrowIfCancellationRequested();
                    outcome = await cmake.BuildAsync(ExecuteAsync, stopping.Token)
                        ?? new(BuildStatus.Refused, cmake.WhyNotBuild ?? "The CMake project is unavailable.");
                }
            }
            catch (OperationCanceledException)
            {
                outcome = new(BuildStatus.Stopped, $"{verb} stopped");
            }
            catch (Exception error) when (error is CMakeException or IOException or UnauthorizedAccessException or UntrustedFolderException or ArgumentException)
            {
                outcome = new(BuildStatus.NotStarted, error.Message);
            }
            finally
            {
                xmakeOutput = null;
                cmakeBuildWork = null;
                building = null;
                done.TrySetResult();
            }
            if (!session.IsEnded)
            {
                parts.Views.Build.SetRunning(false);
                parts.Views.Build.Append($"\n{outcome.Message}\n", error: outcome.Status is BuildStatus.Failed or BuildStatus.NotStarted);
                string message = built is null ? outcome.Message : ShowNativeBuildFailure(outcome, subject, built) ?? outcome.Message;
                work.Tell(outcome.Succeeded, message);
                parts.Say(message, Place(outcome));
                if (ShowsBuildResults(outcome))
                {
                    parts.Dock.Show(ToolWindowIds.Build);
                }
                BuildFinished?.Invoke(this, outcome);
            }
            return outcome;

            async Task<BuildOutcome> ExecuteAsync(CMakeWorkspace snapshot, CancellationToken stop)
            {
                CMakeBuildKind operation = kind switch
                {
                    BuildKind.Build => CMakeBuildKind.Build,
                    BuildKind.Rebuild => CMakeBuildKind.Rebuild,
                    BuildKind.Clean => CMakeBuildKind.Clean,
                    _ => throw new CMakeException("Choose Build, Rebuild, or Clean for this CMake project."),
                };
                ProcessStartInfo start = CMakeService.Build(snapshot, operation, targets);
                built = snapshot;
                lastCMakeBuild = (kind, [.. targets]);
                lastXmakeBuild = null;
                builtLines.Clear();
                XmakeBuildOutput output = xmakeOutput = new(snapshot.Root);
                parts.Views.Build.Links.NativeBuildRoot = snapshot.Root;
                parts.Views.Build.Append($"{verb} {subject} ({snapshot.Configuration.Mode}, {snapshot.Generator})\n");
                using CancellationTokenRegistration stopped = stop.Register(() => UiThread.Post(() =>
                {
                    if (xmakeOutput == output)
                    {
                        session.Builder.Stop();
                    }
                }));
                if (await session.Builder.StartAsync(start) is { } notStarted)
                {
                    stop.ThrowIfCancellationRequested();
                    return new(BuildStatus.NotStarted, notStarted);
                }
                int exit = await session.Builder.Ended;
                if (stop.IsCancellationRequested || session.Builder.WasStopped)
                {
                    return new(BuildStatus.Stopped, $"{verb} stopped") { Output = [.. builtLines] };
                }
                IReadOnlyList<XmakeDiagnostic> diagnostics = output.Complete();
                List<Problem> problems = NativeProblems(diagnostics, subject);
                for (int i = 0; i < diagnostics.Count; i++)
                {
                    parts.Views.Build.AssociateProblem(problems[i], output.OriginalHeader(diagnostics[i]));
                }
                if (exit != 0 && !problems.Any(problem => problem.Severity == ProblemSeverity.Error))
                {
                    problems.Add(new(ProblemSeverity.Error, $"CMake ended with {ExitCodes.Said(exit)}. See Build output.", null, null, default, subject));
                }
                session.Problems.Clear();
                session.Problems.AddRange(problems);
                ShowProblems();
                return new(exit == 0 ? BuildStatus.Succeeded : BuildStatus.Failed, exit == 0 ? $"{verb} succeeded" : $"{verb} failed")
                {
                    Output = [.. builtLines],
                    Problems = [.. problems],
                };
            }
        }
    }

    private async Task<string?> RunCMakeAsync(RunConfiguration chosen, string? arguments, Working work)
    {
        try
        {
            if (await PrepareCMakeLaunchAsync(chosen, work, work.Stopping) is { } refusal)
            {
                return Said(refusal);
            }
            CMakeWorkspace snapshot = (CMakeWorkspace)session.Native!.Snapshot!;
            NativeLaunchPlan plan = MakeCMakeLaunch(snapshot, chosen, arguments);
            ProcessStartInfo start = ChildProcesses.Command(plan.Executable, plan.Arguments, plan.WorkingDirectory);
            ran = chosen.Name;
            RunProject = snapshot.Root;
            session.RunPlan = null;
            parts.Views.Run.Fold = null;
            UnfollowWatched();
            string running = $"Running {plan.Target} ({snapshot.Configuration.Mode})";
            if (plan.Console == NativeConsole.IntegratedTerminal)
            {
                return await RunInTerminalAsync(chosen.Name, start, plan.Environment, running, work);
            }
            parts.Views.Run.Clear();
            ShowInRun(null);
            session.InTerminal = null;
            parts.Views.Run.SetRunning(true);
            parts.Dock.Show(ToolWindowIds.Run);
            Running(work, running);
            return Started(await session.Runner.StartAsync(start, plan.Environment));
        }
        catch (Exception error) when (error is CMakeException or IOException or UnauthorizedAccessException or UntrustedFolderException or ArgumentException)
        {
            return Said(error.Message);
        }
    }

    internal string? WhyNotDebugCMake(RunConfiguration? chosen) => session.IsEnded ? Refusals.SolutionClosed
        : !session.Trusted ? Refusals.Untrusted
        : chosen is not { IsCMake: true } ? "Choose an executable CMake target."
        : session.Debug.Tabs.Any(tab => tab.IsLive && tab.Session?.Engine == DebugEngine.Native) ? "Stop the active native debug session first."
        : parts.Work.Of(AppActions.Debug) is not null || IsBuilding ? "Wait for the active build or debug launch."
        : session.Configurations.WhyNotHere(chosen) ?? session.CMake?.WhyNotBuild;

    private async Task<string?> DebugCMakeAsync(RunConfiguration chosen, string? arguments, CancellationToken cancellation)
    {
        if (WhyNotDebugCMake(chosen) is { } refusal)
        {
            return Said(refusal);
        }
        using Working work = parts.Work.Begin(AppActions.Debug, $"Preparing {chosen.Name} for native debugging…")!;
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation, work.Stopping);
        try
        {
            if (await PrepareCMakeLaunchAsync(chosen, work, stop.Token) is { } blocked)
            {
                return Said(blocked);
            }
            CMakeWorkspace snapshot = (CMakeWorkspace)session.Native!.Snapshot!;
            NativeLaunchPlan plan = MakeCMakeLaunch(snapshot, chosen, arguments);
            LldbInstallation installation = await FindLldbAsync(snapshot.Root, stop.Token);
            if (!ReferenceEquals(snapshot, session.Native.Snapshot) || session.CMake?.WhyNotBuild is not null || session.IsEnded)
            {
                return Said("The CMake configuration changed. Start debugging again.");
            }
            stop.Token.ThrowIfCancellationRequested();
            parts.Dock.Show(ToolWindowIds.Debug);
            string? problem = await session.Debug.OpenNativeAsync(chosen.Name, installation, snapshot, session.Modules?.Snapshot,
                SafeDebuggerDirectory(), plan, null, stop.Token, $"LLDB {installation.LldbVersion} · {snapshot.Configuration.Mode} · {plan.Target}");
            if (problem is null)
            {
                lastNativeDebug = (chosen, arguments);
            }
            work.Tell(problem is null, problem ?? $"Debugging {chosen.Name} with LLDB");
            return problem;
        }
        catch (OperationCanceledException)
        {
            return Said($"Debugging {chosen.Name} was canceled.");
        }
        catch (Exception error) when (error is CMakeException or NativeDebugException or IOException or UnauthorizedAccessException or UntrustedFolderException or ArgumentException)
        {
            return Said(error.Message);
        }
    }

    private async Task<string?> PrepareCMakeLaunchAsync(RunConfiguration chosen, Working work, CancellationToken stop)
    {
        if (session.Configurations.WhyNotHere(chosen) is { } initial)
        {
            return initial;
        }
        if (await parts.Editors.SaveAllLandedAsync(work, stop) is { } unsaved)
        {
            return unsaved;
        }
        if (chosen.BuildBeforeLaunch && await BuildCMakeAsync(BuildKind.Build, [chosen.CMakeTarget], BuildCause.BeforeLaunch, stop) is { Succeeded: false } failed)
        {
            return failed.Message;
        }
        stop.ThrowIfCancellationRequested();
        return session.IsEnded ? Refusals.SolutionClosed : session.Configurations.WhyNotHere(chosen) ?? session.CMake?.WhyNotBuild;
    }

    private static NativeLaunchPlan MakeCMakeLaunch(CMakeWorkspace snapshot, RunConfiguration chosen, string? arguments)
    {
        NativeLaunchOptions options = new([.. CommandLine.Split(arguments ?? chosen.Arguments)], chosen.WorkingDirectory,
            chosen.Environment.ToImmutableDictionary(StringComparer.OrdinalIgnoreCase),
            chosen.Console == ConsoleKind.Terminal ? NativeConsole.IntegratedTerminal : NativeConsole.Internal,
            BuildBeforeDebug: false, StopOnEntry: chosen.NativeStopOnEntry, SourceMaps: NativeSourceMaps(chosen.NativeSourceMapText, snapshot.Root));
        NativeLaunchPlan plan = CMakeService.Launch(snapshot, chosen.CMakeTarget, options);
        return File.Exists(plan.Executable) ? plan : throw new CMakeException("Build the CMake target before launching it.");
    }
}
