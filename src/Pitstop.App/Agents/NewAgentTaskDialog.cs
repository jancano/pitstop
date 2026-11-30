using Avalonia;
using Avalonia.Controls;
using Pitstop.App.ToolWindows;
using Pitstop.App.Vcs;
using Pitstop.Vcs;

namespace Pitstop.App.Agents;

internal enum AgentEnvironment { Current, NewWorktree, ExistingWorktree }
internal sealed record AgentTaskRequest(Guid Id, string Title, string Instructions, AgentEnvironment Environment, string? Model,
    string Revision, string? WorktreePath, string? Branch, AgentPermission Permission, bool UseMcp)
{
    internal AgentProfile Provider { get; init; } = AgentProfile.Codex;
    internal string? Effort { get; init; }
}

internal sealed class NewAgentTaskDialog : IdeWindow
{
    internal NewAgentTaskDialog(string workspace, GitWorktreeSet? git, string state, AgentPreferences options, string? draft,
        AgentProfile profile, AgentTurnOptions turn)
    {
        Guid id = Guid.NewGuid();
        Title = "New Agent Task";
        Width = DialogWidths.Form;
        Height = 620;
        FormRows.Scope(this);
        TextBox title = new() { Name = "AgentTaskTitle", PlaceholderText = "Task title",
            Text = string.IsNullOrWhiteSpace(draft) ? null : AgentWorkspaceView.DraftTitle(draft) };
        List<string> environments = ["Current workspace"];
        if (git is not null)
        {
            environments.Add("New Git worktree");
            environments.Add("Existing worktree");
        }
        ComboBox environment = new FormDropDown { Name = "AgentTaskEnvironment", ItemsSource = environments,
            SelectedIndex = environments.Count > 1 && options.WorktreeByDefault ? 1 : 0 };
        StackPanel selection = new() { Spacing = Gaps.Small };
        TextBox revision = new() { Name = "AgentTaskRevision", Text = "HEAD" };
        TextBox destination = new() { Text = git is null ? "" : WorktreeDialog.SuggestPath(state, git.CommonDirectory, id, options.WorktreeStorage) };
        TextBox branch = new() { Text = $"agent/task-{id.ToString("N")[..8]}" };
        ComboBox existing = new FormDropDown { ItemsSource = git?.Worktrees.Where(tree => tree.Exists && !tree.Bare).Select(tree => tree.Path).ToArray() ?? [], SelectedIndex = 0 };
        Control revisionRow = FormRows.Of("Starting revision", revision);
        Control destinationRow = FormRows.Of("Destination", destination);
        Control branchRow = FormRows.Of("New branch", branch);
        Control existingRow = FormRows.Of("Worktree", existing);
        selection.Children.Add(revisionRow);
        selection.Children.Add(destinationRow);
        selection.Children.Add(branchRow);
        selection.Children.Add(existingRow);
        TextBox instructions = new() { Name = "AgentTaskInstructions", Text = draft, AcceptsReturn = true, MinHeight = 120,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap, PlaceholderText = "Describe what the task should do" };
        TextBox model = new() { Text = turn.Model, PlaceholderText = "Use provider default" };
        ComboBox permission = new FormDropDown { Name = "AgentTaskPermission", ItemsSource = new[] { "Read-only", "Workspace editing" },
            SelectedIndex = options.ReadOnlyByDefault ? 0 : 1 };
        CheckBox mcp = new() { Content = "Connect this task to Pitstop MCP", IsChecked = true };
        TextBlock hint = FormRows.Note("");
        TextBlock status = FormRows.Note("");
        StackPanel fields = new() { Margin = new Thickness(Gaps.Normal), Spacing = FormRows.Between, Children =
        {
            FormRows.Of("Task", title), FormRows.Note(profile.Name), FormRows.Of("Environment", environment),
            selection, hint, FormRows.Of("Model", model), FormRows.Of("Permission", permission), mcp, instructions, status,
        } };
        if (!profile.WorkspaceTools)
        {
            permission.SelectedIndex = 0;
            permission.IsEnabled = false;
            mcp.IsChecked = false;
            mcp.IsVisible = false;
        }
        Button create = DialogFooter.Default("Create Task");
        Content = DialogFooter.Page(new ScrollViewer { Content = fields }, DialogFooter.OkCancel(create, Close));
        environment.SelectionChanged += (_, _) => VisibleFields();
        create.Click += (_, _) =>
        {
            AgentEnvironment mode = (AgentEnvironment)environment.SelectedIndex;
            if (title.Text?.Trim() is not { Length: > 0 and <= 100 } name || instructions.Text is { Length: > 60_000 })
            {
                status.Text = "Use a task title up to 100 characters and instructions up to 60,000 characters.";
                return;
            }
            string? path = mode == AgentEnvironment.ExistingWorktree ? existing.SelectedItem as string
                : mode == AgentEnvironment.NewWorktree ? destination.Text : workspace;
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            {
                status.Text = "Select an absolute worktree path.";
                return;
            }
            string? modelName = Optional(model.Text);
            if (!AgentOptions.ValidModel(modelName))
            {
                status.Text = "Enter a valid model name or leave it empty.";
                return;
            }
            Close(new AgentTaskRequest(id, name, instructions.Text ?? "", mode, modelName, revision.Text?.Trim() ?? "HEAD", path,
                Optional(branch.Text), permission.SelectedIndex == 1 ? AgentPermission.WorkspaceWrite : AgentPermission.ReadOnly, mcp.IsChecked == true)
                { Provider = profile, Effort = modelName == turn.Model ? turn.Effort : null });
        };
        VisibleFields();

        void VisibleFields()
        {
            AgentEnvironment mode = (AgentEnvironment)environment.SelectedIndex;
            revisionRow.IsVisible = destinationRow.IsVisible = branchRow.IsVisible = mode == AgentEnvironment.NewWorktree;
            existingRow.IsVisible = mode == AgentEnvironment.ExistingWorktree;
            switch (mode)
            {
                case AgentEnvironment.NewWorktree:
                    hint.Text = "The new worktree starts with committed files at the selected revision.";
                    break;
                case AgentEnvironment.ExistingWorktree:
                    hint.Text = "The task uses the selected worktree's existing files.";
                    break;
                default:
                    hint.Text = workspace;
                    break;
            }
        }

        static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
