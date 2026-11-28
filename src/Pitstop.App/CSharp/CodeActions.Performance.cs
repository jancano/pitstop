using Pitstop.App.Editors;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Modules.Performance;
using Pitstop.Text;

namespace Pitstop.App.CSharp;

internal sealed partial class CodeActions
{
    private IEnumerable<EditorFix> PerformanceFixes(OpenDocument file, int offset)
    {
        if (file.IsReadOnly || context.Performance?.Invoke() is not { } workspace || workspace.For(file) is not { } snapshot)
        {
            yield break;
        }
        PerformanceRewrite? rewrite = snapshot.Findings.Select(item => item.Rewrite)
            .FirstOrDefault(item => item is not null && item.Range.Start <= offset && offset < item.Range.End);
        if (rewrite is null)
        {
            yield break;
        }
        TextSnapshot text = file.Text.Snapshot;
        TextRange range = new(rewrite.Range.Start, rewrite.Range.Length);
        string original = text.GetText(range);
        const string title = "Review removal of ineffective move";
        const string category = "C++ performance";
        bool Current() => file == context.Editors.Active && file.Text.Snapshot == text && !file.IsReadOnly && workspace.IsCurrent(snapshot);
        yield return new(title, category, range, original)
        {
            Again = again => again == text && Current() ? new(title, category, range, original)
            {
                Confirms = new(async () => await workspace.VerifyRewriteAsync(file, snapshot, rewrite) && Current()
                    ? $"Replace {original} with {rewrite.Replacement}. Clang selected the same copy constructor in the active context." : null,
                    "Remove Move", _ =>
                    {
                        if (!Current())
                        {
                            return Task.FromResult(RefactorOutcome.Refused("The source or compilation context changed. Request the quick fix again."));
                        }
                        WorkspaceEdits.ApplyTo(context.Editors, file, [new(range.Start, range.Length, rewrite.Replacement)]);
                        return Task.FromResult(new RefactorOutcome("Removed ineffective std::move", null,
                            [new(file.Path, RefactoredChange.Changed, [text.GetPosition(range.Start).Line + 1])], []));
                    }),
            } : null,
        };
    }
}
