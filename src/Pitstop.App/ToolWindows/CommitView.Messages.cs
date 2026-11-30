using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Pitstop.App.Agents;
using Pitstop.App.Vcs;
using Pitstop.Core;
using Pitstop.Vcs;

namespace Pitstop.App.ToolWindows;

public sealed partial class CommitView
{
    private CancellationTokenSource? generatingMessage;
    private int messageRevision;
    private string? previousGeneratedMessage;
    private readonly TextBlock generationStatus = new() { TextWrapping = TextWrapping.Wrap, Classes = { StyleClasses.Muted, StyleClasses.Caption } };
    private readonly Button stopGeneration = new() { Content = "Cancel generation", IsVisible = false };
    private readonly Button restoreMessage = new() { Content = "Restore Previous", IsVisible = false };
    internal Func<(AgentPreferences Agent, CommitMessagePreferences Message)> MessagePreferences { get; set; } = () => (new(), new());

    private (Control Header, Control Feedback) MessageTools()
    {
        Button generate = ToolButtons.Give(new Button { Name = "GenerateCommitMessage" }, IconKeys.Wand, "Generate commit message with AI", keys: true);
        generate.Click += (_, _) => IdeErrors.Observe(GenerateMessageAsync(random: false));
        Button random = ToolButtons.Give(new Button { Name = "RandomCommitMessage" }, IconKeys.Shuffle, "Random commit message", keys: true);
        random.Click += (_, _) => IdeErrors.Observe(GenerateMessageAsync(random: true));
        StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Hair, Children = { generate, random } };
        TextBlock title = new() { Text = "Commit message", Classes = { StyleClasses.Strong }, VerticalAlignment = VerticalAlignment.Center };
        DockPanel header = new() { Margin = new Thickness(ListRow.TextStart, Gaps.Small, ListRow.TextStart, 0), Children = { actions, title } };
        DockPanel.SetDock(actions, Dock.Right);
        stopGeneration.Click += (_, _) =>
        {
            StopMessageGeneration();
            generationStatus.Text = "Generation canceled.";
        };
        restoreMessage.Click += (_, _) =>
        {
            if (previousGeneratedMessage is { } previous)
            {
                StopMessageGeneration();
                Message = previous;
                previousGeneratedMessage = null;
                restoreMessage.IsVisible = false;
                generationStatus.Text = null;
            }
        };
        DetachedFromVisualTree += (_, _) => StopMessageGeneration();
        generationStatus.IsVisible = false;
        generationStatus.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBlock.TextProperty)
            {
                generationStatus.IsVisible = !string.IsNullOrEmpty(generationStatus.Text);
            }
        };
        StackPanel feedback = new()
        {
            Margin = new Thickness(ListRow.TextStart, 0, ListRow.TextStart, Gaps.Small),
            Spacing = Gaps.Tight,
            Children = { generationStatus, new ToolFlow { Spacing = Gaps.Small, Children = { stopGeneration, restoreMessage } } },
        };
        void ShowFeedback() => feedback.IsVisible = generationStatus.IsVisible || stopGeneration.IsVisible || restoreMessage.IsVisible;
        foreach (Control part in new Control[] { generationStatus, stopGeneration, restoreMessage })
        {
            part.PropertyChanged += (_, change) =>
            {
                if (change.Property == IsVisibleProperty)
                {
                    ShowFeedback();
                }
            };
        }
        ShowFeedback();
        return (header, feedback);
    }

    private void StopMessageGeneration()
    {
        CancellationTokenSource? canceled = generatingMessage;
        generatingMessage = null;
        canceled?.Cancel();
        stopGeneration.IsVisible = false;
    }

    private async Task GenerateMessageAsync(bool random)
    {
        StopMessageGeneration();
        if (vcs.Repository is not { } repository)
        {
            generationStatus.Text = "Open a Git worktree to edit a commit message.";
            return;
        }
        using CancellationTokenSource request = new();
        generatingMessage = request;
        CancellationToken cancel = request.Token;
        VcsController owner = vcs;
        int revision = messageRevision;
        string previous = Message;
        stopGeneration.IsVisible = true;
        generationStatus.Text = random ? "Requesting a random message…" : "Reading the pending commit selection…";
        try
        {
            string value;
            if (random)
            {
                value = await BackgroundWork.Run(() => CommitMessages.RandomAsync(cancel), cancel);
            }
            else
            {
                WorkspaceTrust.Check(repository.Root);
                (AgentPreferences agent, CommitMessagePreferences options) = MessagePreferences();
                AgentProfile profile = AgentProfile.Find(agent.DefaultProvider) ?? AgentProfile.Codex;
                if (profile.Create() is not ICommitMessageGenerator generator)
                {
                    generationStatus.Text = $"{profile.Name} does not support commit message generation.";
                    return;
                }
                FileChange[] selected = [.. (staging ? owner.Changes.Where(change => change.HoldsStaged) : Chosen)];
                Dictionary<string, PartialCommit> hunks = Partial();
                bool takenFromIndex = staging;
                bool amendAtStart = Amend;
                bool movingFirst = OffersMovesFirst && MovesFirst;
                if (selected.Length == 0 && !amendAtStart)
                {
                    generationStatus.Text = "Select changes for the pending commit first.";
                    return;
                }
                CommitProjection preview = await CaptureAsync();
                if (!Current() || !SelectionStillMatches())
                {
                    ChangedWhileWaiting();
                    return;
                }
                if (preview.Context.Length == 0)
                {
                    generationStatus.Text = preview.Excluded > 0
                        ? "The pending commit has no shareable context. Review sensitive-file exclusions in settings."
                        : "The pending commit has no file changes to describe.";
                    return;
                }
                string prompt = await BackgroundWork.Run(() => CommitMessages.PromptAsync(repository, preview, options, cancel), cancel);
                if (!Current() || !SelectionStillMatches() || TopLevel.GetTopLevel(this) is not Window parent)
                {
                    ChangedWhileWaiting();
                    return;
                }
                TextBox evidence = new() { IsReadOnly = true, AcceptsReturn = true, Height = 230, TextWrapping = TextWrapping.Wrap, Text = prompt, Classes = { StyleClasses.Code } };
                string scope = amendAtStart ? "This context describes the amended commit against its first parent (or the empty tree for an initial commit). " : "";
                ConfirmDialog approve = new($"Generate Commit Message with {profile.Name}",
                    scope + $"{profile.Name} will receive the context shown below. {preview.Excluded} files were excluded."
                    + (preview.Truncated ? " Some changes were summarized or omitted." : ""), "Send Context", detail: evidence);
                if (!await approve.ShowDialog<bool>(parent) || !Current() || !SelectionStillMatches())
                {
                    ChangedWhileWaiting("Generation was canceled or the selection changed.");
                    return;
                }
                if ((await CaptureAsync()).Digest != preview.Digest || !Current() || !SelectionStillMatches())
                {
                    ChangedWhileWaiting();
                    return;
                }
                WorkspaceTrust.Check(repository.Root);
                generationStatus.Text = $"Waiting for {profile.Name}…";
                string? model = options.Model ?? (profile == AgentProfile.Codex ? agent.Model : null);
                value = await BackgroundWork.Run(() => generator.GenerateCommitMessageAsync(profile.Executable(agent), model, prompt, cancel), cancel);
                if (!Current() || !SelectionStillMatches() || (await CaptureAsync()).Digest != preview.Digest)
                {
                    ChangedWhileWaiting();
                    return;
                }
                if (!Current() || !SelectionStillMatches())
                {
                    ChangedWhileWaiting();
                    return;
                }

                Task<CommitProjection> CaptureAsync() => BackgroundWork.Run(() => amendAtStart
                    ? repository.ProjectAmendAsync(selected, takenFromIndex, hunks, path => CommitMessages.Excludes(path, options), options.ContextLimit, cancel)
                    : repository.ProjectCommitAsync(selected, takenFromIndex, hunks, path => CommitMessages.Excludes(path, options), options.ContextLimit, cancel), cancel);

                bool SelectionStillMatches() => staging == takenFromIndex && Amend == amendAtStart && (OffersMovesFirst && MovesFirst) == movingFirst
                    && selected.SequenceEqual(staging ? owner.Changes.Where(change => change.HoldsStaged) : Chosen)
                    && SamePartial(hunks, Partial()) && MessagePreferences() == (agent, options);
            }
            if (!Current())
            {
                ChangedWhileWaiting();
                return;
            }
            previousGeneratedMessage = previous;
            restoreMessage.IsVisible = true;
            Message = value;
            generationStatus.Text = random ? "Random message ready to edit." : "Generated message ready to edit.";
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception issue) when (issue is IOException or ArgumentException or UnauthorizedAccessException or Win32Exception or HttpRequestException or UntrustedFolderException)
        {
            if (ReferenceEquals(generatingMessage, request))
            {
                generationStatus.Text = issue.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(generatingMessage, request))
            {
                generatingMessage = null;
                stopGeneration.IsVisible = false;
            }
        }

        bool Current() => ReferenceEquals(generatingMessage, request) && ReferenceEquals(vcs, owner)
            && ReferenceEquals(vcs.Repository, repository) && messageRevision == revision;

        void ChangedWhileWaiting(string message = "The workspace, selection or message changed. Generate again for the current commit.")
        {
            if (ReferenceEquals(generatingMessage, request))
            {
                generationStatus.Text = message;
            }
        }
    }

    private static bool SamePartial(IReadOnlyDictionary<string, PartialCommit> first, IReadOnlyDictionary<string, PartialCommit> second) =>
        first.Count == second.Count && first.All(item => second.TryGetValue(item.Key, out PartialCommit? partial) && ReferenceEquals(item.Value, partial));
}
