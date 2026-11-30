using System.Globalization;
using Avalonia.Controls;
using Pitstop.App.Agents;
using Pitstop.Core;

namespace Pitstop.App.Settings;

public sealed partial class SettingsDialog
{
    private void AddAgentSettings()
    {
        AgentPreferences agent = Working.Agents;
        TextBox executable = Field(agent.CodexExecutable, "Find on PATH", value => Change(all => all with { Agents = all.Agents with { CodexExecutable = Optional(value) } }));
        TextBox storage = Field(agent.WorktreeStorage, "Pitstop data directory", value => Change(all => all with { Agents = all.Agents with { WorktreeStorage = Optional(value) } }));
        TextBox model = Field(agent.Model, "Codex default", value => Change(all => all with { Agents = all.Agents with { Model = Optional(value) } }));
        TextBox count = Number(agent.Concurrency, 1, 8, value => Change(all => all with { Agents = all.Agents with { Concurrency = value } }));
        TextBlock discovery = FormRows.Note("Check the installation to see its version, account status and models.");
        Button detect = new() { Content = "Check Codex" };
        CancellationTokenSource lifetime = new();
        Closed += (_, _) => lifetime.Cancel();
        ComboBox models = new FormDropDown { IsEnabled = false };
        detect.Click += (_, _) => IdeErrors.Observe(DetectAsync());
        models.SelectionChanged += (_, _) =>
        {
            if (models.SelectedItem is string name)
            {
                model.Text = name;
            }
        };
        StackPanel provider = new() { Spacing = Gaps.Small, Children =
        {
            FormRows.Note("Codex · Local App Server"), FormRows.Of("Executable", executable), detect, discovery,
            FormRows.Of("Available models", models), FormRows.Of("Default model", model), FormRows.Of("Worktree storage", storage),
            FormRows.Of("Concurrent tasks", count),
            FormRows.Of("Use new worktrees by default", Check(agent.WorktreeByDefault, value => Change(all => all with { Agents = all.Agents with { WorktreeByDefault = value } }))),
            FormRows.Of("Read-only tasks by default", Check(agent.ReadOnlyByDefault, value => Change(all => all with { Agents = all.Agents with { ReadOnlyByDefault = value } }))),
            FormRows.Note("Sign in using the installed provider's codex login command. Claude Code and ACP providers are planned."),
        } };
        FormRows.Scope(provider);
        AddPage(AiAgentsPage, provider, "codex app server account login worktree sandbox approval");

        CommitMessagePreferences message = Working.CommitMessages;
        ComboBox style = new FormDropDown { ItemsSource = new[] { "Descriptive", "Conventional Commits", "Short and concise", "Match repository history" },
            SelectedIndex = (int)message.Style };
        style.SelectionChanged += (_, _) =>
        {
            if (style.SelectedIndex >= 0)
            {
                Change(all => all with { CommitMessages = all.CommitMessages with { Style = (CommitMessageStyle)style.SelectedIndex } });
            }
        };
        TextBox instructions = Field(message.Instructions, "Optional", value => Change(all => all with { CommitMessages = all.CommitMessages with { Instructions = Optional(value) } }));
        instructions.AcceptsReturn = true;
        TextBox exclusions = Field(message.Exclusions, "One glob per line", value => Change(all => all with { CommitMessages = all.CommitMessages with { Exclusions = Optional(value) } }));
        exclusions.AcceptsReturn = true;
        StackPanel generation = new() { Spacing = Gaps.Small, Children =
        {
            FormRows.Note("The Commit panel previews selected context before sending it to Codex. The resulting message is editable."),
            FormRows.Of("Style", style),
            FormRows.Of("Language", Field(message.Language, "English", value => Change(all => all with { CommitMessages = all.CommitMessages with { Language = Optional(value) ?? "English" } }))),
            FormRows.Of("Model override", Field(message.Model, "Use the agent default", value => Change(all => all with { CommitMessages = all.CommitMessages with { Model = Optional(value) } }))),
            FormRows.Of("Preferred subject length", Number(message.SubjectLength, 30, 120, value => Change(all => all with { CommitMessages = all.CommitMessages with { SubjectLength = value } }))),
            FormRows.Of("Include a detailed body", Check(message.Body, value => Change(all => all with { CommitMessages = all.CommitMessages with { Body = value } }))),
            FormRows.Of("Recent subjects for history matching", Number(message.HistoryCount, 1, 15, value => Change(all => all with { CommitMessages = all.CommitMessages with { HistoryCount = value } }))),
            FormRows.Of("Selected context limit in characters", Number(message.ContextLimit, 1000, 48_000, value => Change(all => all with { CommitMessages = all.CommitMessages with { ContextLimit = value } }))),
            FormRows.Of("Additional instructions", instructions), FormRows.Of("Sensitive file exclusions", exclusions),
            FormRows.Note("Random messages are retrieved from What The Commit with a plain HTTPS request."),
        } };
        FormRows.Scope(generation);
        AddPage(CommitMessagesPage, generation, "version control git commit AI random what the commit language preferences");

        async Task DetectAsync()
        {
            detect.IsEnabled = false;
            discovery.Text = "Connecting to Codex App Server…";
            string? configured = Optional(executable.Text);
            try
            {
                AgentAvailability available = await BackgroundWork.Run(() => new CodexProvider().DiscoverAsync(configured, lifetime.Token), lifetime.Token);
                if (!lifetime.IsCancellationRequested && configured == Optional(executable.Text))
                {
                    discovery.Text = available.Problem ?? $"{available.Version} · {available.Authentication}\n{available.Executable}";
                    models.ItemsSource = available.Models;
                    models.IsEnabled = available.Models.Count > 0;
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            finally
            {
                detect.IsEnabled = true;
            }
        }

        static TextBox Field(string? value, string placeholder, Action<string?> update)
        {
            TextBox box = new() { Text = value, PlaceholderText = placeholder };
            box.TextChanged += (_, _) => update(box.Text);
            return box;
        }

        static TextBox Number(int value, int minimum, int maximum, Action<int> update) => Field(value.ToString(CultureInfo.InvariantCulture),
            $"{minimum}–{maximum}", text =>
            {
                if (int.TryParse(text, CultureInfo.InvariantCulture, out int number) && number >= minimum && number <= maximum)
                {
                    update(number);
                }
            });

        static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
