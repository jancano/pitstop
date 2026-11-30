using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Pitstop.App.Agents;
using Pitstop.Core;

namespace Pitstop.App.ToolWindows;

internal sealed partial class AgentWorkspaceView
{
    private const string DefaultModel = "Default model";
    private const string DefaultEffort = "Default effort";
    private readonly ComboBox agentPicker = new() { Name = "AgentProviderPicker", ItemsSource = AgentProfile.All };
    private readonly ComboBox modelPicker = new() { Name = "AgentModelPicker", MaxWidth = 240 };
    private readonly ComboBox effortPicker = new() { Name = "AgentEffortPicker" };
    private readonly CancellationTokenSource pickerLifetime = new();
    private AgentProfile newProfile = AgentProfile.Codex;
    private AgentAvailability? codexModels;
    private string? catalogExecutable;
    private bool updatingPicker;
    private bool loadingModels;

    private AgentProfile CurrentProfile => Selected is { } task ? AgentProfile.Find(task.Provider) ?? AgentProfile.Codex : newProfile;

    private AgentTurnOptions CurrentOptions => Draft.Options ?? (Selected is { } task ? new(task.Model, task.Effort)
        : new(CurrentProfile == AgentProfile.Codex ? window.Settings.Agents.Model : null, null));

    private IReadOnlyList<Control> BuildAgentPicker()
    {
        agentPicker.Classes.Add("agentPicker");
        modelPicker.Classes.Add("agentPicker");
        effortPicker.Classes.Add("agentPicker");
        AutomationProperties.SetName(agentPicker, "Agent");
        AutomationProperties.SetName(modelPicker, "Model");
        AutomationProperties.SetName(effortPicker, "Reasoning effort");
        agentPicker.SelectionChanged += (_, _) =>
        {
            if (!updatingPicker && agentPicker.SelectedItem is AgentProfile next && next != CurrentProfile)
            {
                if (Selected is { } task)
                {
                    UpdateAgentPicker();
                    IdeErrors.Observe(RunAsync(() => SwitchAgentAsync(task, next)));
                }
                else
                {
                    PickNewAgent(next);
                }
            }
        };
        modelPicker.DropDownOpened += (_, _) => IdeErrors.Observe(LoadModelsAsync());
        modelPicker.SelectionChanged += (_, _) =>
        {
            if (!updatingPicker && modelPicker.SelectedItem is string name)
            {
                string? model = name == DefaultModel ? null : name;
                string? effort = CurrentOptions.Effort;
                Draft.Options = new(model, EffortsFor(model).Contains(effort, StringComparer.Ordinal) ? effort : null);
                UpdateAgentPicker();
                RenderButtons();
            }
        };
        effortPicker.SelectionChanged += (_, _) =>
        {
            if (!updatingPicker && effortPicker.SelectedItem is string effort)
            {
                Draft.Options = CurrentOptions with { Effort = effort == DefaultEffort ? null : effort };
            }
        };
        return [agentPicker, modelPicker, effortPicker];
    }

    private async Task SwitchAgentAsync(AgentTask task, AgentProfile next)
    {
        bool connected = store.Connected(task.Id);
        ConfirmDialog confirm = new($"Start a {next.Name} Session",
            connected ? $"Disconnect {task.Title} and start a new conversation? You can resume this session from the session list."
                : "Start a new conversation with the selected agent? This session stays in the session list.", "Start New Session");
        if (!await confirm.ShowDialog<bool>(window) || closed || Selected?.Id != task.Id)
        {
            return;
        }
        if (connected)
        {
            await store.StopAsync(task.Id, "Stopped");
        }
        PickNewAgent(next);
        NewSession();
    }

    private void PickNewAgent(AgentProfile profile)
    {
        newProfile = profile;
        newDraft.Options = null;
        status.Text = null;
        RenderSelection();
    }

    private async Task LoadModelsAsync()
    {
        string? executable = window.Settings.Agents.CodexExecutable;
        if (CurrentProfile != AgentProfile.Codex || loadingModels || codexModels is not null && catalogExecutable == executable)
        {
            return;
        }
        loadingModels = true;
        status.Text = "Reading available Codex models…";
        try
        {
            AgentAvailability available = await BackgroundWork.Run(() => new CodexProvider().DiscoverAsync(executable, pickerLifetime.Token), pickerLifetime.Token);
            if (!closed && CurrentProfile == AgentProfile.Codex && window.Settings.Agents.CodexExecutable == executable)
            {
                codexModels = available.CanConnect && available.Models.Count > 0 ? available : null;
                catalogExecutable = executable;
                status.Text = available.Problem ?? (available.Models.Count == 0 ? "Codex returned no models. Check AI Agents settings." : null);
                UpdateAgentPicker();
                RenderButtons();
            }
        }
        catch (OperationCanceledException) when (pickerLifetime.IsCancellationRequested) { }
        finally
        {
            loadingModels = false;
        }
    }

    private IReadOnlyList<string> EffortsFor(string? model) => CurrentProfile == AgentProfile.Claude
        ? model is "sonnet" or "opus" ? AgentOptions.ClaudeEfforts : []
        : (model ?? codexModels?.DefaultModel) is { } selected && codexModels?.Efforts.TryGetValue(selected, out string[]? known) == true ? known : [];

    private AgentTurnOptions ResolveTurn(AgentTask task, AgentTurnOptions selected)
    {
        if (task.Provider != AgentProfile.Codex.Id || codexModels is not { } catalog || catalogExecutable != window.Settings.Agents.CodexExecutable)
        {
            return selected;
        }
        string? explicitModel = selected.Model ?? (task.Model is not null ? catalog.DefaultModel : null);
        string? model = explicitModel ?? catalog.DefaultModel;
        string? defaultEffort = model is not null && (task.Effort is not null || explicitModel != task.Model)
            ? catalog.DefaultEfforts.GetValueOrDefault(model) : null;
        return new(explicitModel, selected.Effort ?? defaultEffort);
    }

    private void UpdateAgentPicker()
    {
        updatingPicker = true;
        try
        {
            AgentTurnOptions turn = CurrentOptions;
            agentPicker.SelectedItem = CurrentProfile;
            IReadOnlyList<string> suggested = CurrentProfile == AgentProfile.Claude ? AgentOptions.ClaudeModels : codexModels?.Models ?? [];
            SetChoices(modelPicker, DefaultModel, turn.Model, suggested);
            SetChoices(effortPicker, DefaultEffort, turn.Effort, EffortsFor(turn.Model));
        }
        finally
        {
            updatingPicker = false;
        }
    }

    private void UpdatePickerAvailability(bool active)
    {
        agentPicker.IsEnabled = active && !busy && !turnRunning && bound.Trusted;
        modelPicker.IsEnabled = active && !busy && !turnRunning;
        effortPicker.IsVisible = effortPicker.ItemCount > 1;
        effortPicker.IsEnabled = modelPicker.IsEnabled && effortPicker.ItemCount > 1;
        ToolTip.SetTip(effortPicker, effortPicker.ItemCount > 1 ? "Reasoning effort for the next message" : "Choose a model with configurable effort");
    }

    private static void SetChoices(ComboBox picker, string fallback, string? selected, IReadOnlyList<string> suggested)
    {
        List<string> choices = [fallback, .. suggested];
        if (selected is not null && !choices.Contains(selected, StringComparer.Ordinal))
        {
            choices.Insert(1, selected);
        }
        if (picker.ItemsSource is not IReadOnlyList<string> previous || !previous.SequenceEqual(choices, StringComparer.Ordinal))
        {
            picker.ItemsSource = choices;
        }
        picker.SelectedItem = selected ?? fallback;
    }
}
