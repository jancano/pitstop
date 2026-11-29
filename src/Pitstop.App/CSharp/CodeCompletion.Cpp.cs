using Pitstop.Core;
using Pitstop.Editor;
using Pitstop.Lsp;
using Pitstop.Text;

namespace Pitstop.App.CSharp;

internal sealed partial class CodeCompletion
{
    private CompletionItem? cppVariant;
    private (LspDocument Document, TextSnapshot Text, int Receiver, string? Type)? cppOwner;
    private bool cppDocumentation = true;

    private bool CppDocumentation
    {
        get => cppDocumentation;
        set
        {
            cppDocumentation = value;
            completion.Documentation.Content = value ? "Hide documentation" : "Show documentation";
        }
    }

    private CompletionItem SelectedItem(CompletionRow row) => row.Variants?.FirstOrDefault(item => CompletionItem.Same(item, cppVariant)) ?? row.Item;

    internal bool StepsOverloads => completion.IsVisible && completion.Selected?.Variants is { Count: > 1 };

    internal void StepOverload(int by)
    {
        if (!StepsOverloads || completion.Selected is not { Variants: { } variants } row)
        {
            return;
        }
        int current = Array.IndexOf(variants.ToArray(), SelectedItem(row));
        SelectVariant(variants[(current + by + variants.Count) % variants.Count]);
    }

    private void SelectVariant(CompletionItem item)
    {
        cppVariant = item;
        CppDocumentation = true;
        IdeErrors.Observe(DescribeSelected());
        Editor.Focus();
        popups.Tell(CppCompletionPresentation.Signature(item), Urgency.Assertive, itemCard);
    }

    private async Task DescribeCppAsync(CompletionRow row)
    {
        if (!CppDocumentation || open is not { } list)
        {
            itemCard.IsVisible = false;
            return;
        }
        if (row.Variants is null || !row.Variants.Any(item => CompletionItem.Same(item, cppVariant)))
        {
            cppVariant = null;
        }
        using CancellationTokenSource cancel = new();
        describing = cancel;
        using IDisposable held = BackgroundWork.Scope();
        LspDocument? lsp = context.Current?.Lsp;
        TextSnapshot snapshot = Editor.Document.Snapshot;
        CompletionItem selected = SelectedItem(row);
        string? owner = null;
        try
        {
            bool member = row.Item.Kind == CompletionItemKind.Method && lsp is { LanguageId: LanguageIds.Cpp } && list.CppReceiver is not null;
            int receiver = list.CppReceiver ?? -1;
            if (member && cppOwner is { } cached && cached.Document == lsp && cached.Text == snapshot && cached.Receiver == receiver)
            {
                owner = cached.Type;
                member = false;
            }
            DrawCpp(row, selected, owner);
            if (member || selected.Data is not null && lsp is not null && selected.Documentation is null)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(120), cancel.Token);
                if (member)
                {
                    owner = await CppCompletionPresentation.VerifiedReceiverAsync(lsp!, receiver, context.Editors.Root(), cancel.Token);
                    if (Current())
                    {
                        cppOwner = (lsp!, snapshot, receiver, owner);
                    }
                }
                CompletionItem resolved = selected.Data is not null && lsp is not null && selected.Documentation is null
                    ? await lsp.ResolveAsync(selected, cancel.Token) ?? selected : selected;
                if (!Current())
                {
                    return;
                }
                DrawCpp(row, resolved, owner);
            }
            Described(row.Item);
        }
        catch (OperationCanceledException)
        {
        }
        catch (LanguageServerFailed)
        {
            if (Current())
            {
                Described(row.Item);
            }
        }
        finally
        {
            if (ReferenceEquals(describing, cancel))
            {
                describing = null;
            }
        }

        bool Current() => !cancel.IsCancellationRequested && completion.IsVisible && CppDocumentation
            && ReferenceEquals(open, list) && Editor.Document.Snapshot == snapshot && context.Current?.Lsp == lsp
            && CompletionItem.Same(completion.Selected?.Item, row.Item);
    }

    private void DrawCpp(CompletionRow row, CompletionItem item, string? owner)
    {
        itemCard.Clear();
        itemCard.CompletionPreview = true;
        itemCard.Classes.Add(StyleClasses.DocumentationCard);
        Languages.Language language = context.Editors.Active?.Language ?? Languages.Language.Cpp;
        if (row.Variants is { Count: > 1 } variants)
        {
            itemCard.AddCppCompletionSignature(CppCompletionPresentation.Name(item), language);
        }
        else
        {
            itemCard.AddCppCompletionSignature(CppCompletionPresentation.Signature(item), language);
        }

        if (CppCompletionPresentation.Import(item) is { } import)
        {
            itemCard.AddCompletionSection("Adds to this file");
            itemCard.AddCode(import, language);
        }
        string documentation = Shapes.Text(item.Documentation);
        (string Header, string Summary, string Reference)? reference = owner is null ? null : CppReferenceDocumentation.FindMember(owner, CppCompletionPresentation.Name(item));
        if (reference is { } article)
        {
            itemCard.AddText($"{owner} · {article.Header}");
        }
        else if (item.LabelDetails?.Description is { Length: > 0 } origin)
        {
            itemCard.AddText(origin);
        }

        if (CppCompletionPresentation.HasProse(documentation))
        {
            if (item.Documentation is { } markup && HoverMarkdown.IsPlain(markup))
            {
                itemCard.AddText(documentation);
            }
            else
            {
                itemCard.AddCompletionMarkdown(documentation);
            }
        }
        else if (reference is { } indexed)
        {
            itemCard.AddCompletionReference(indexed.Summary, indexed.Reference, () => popups.PlaceBeside(itemCard, completion));
        }

        if (row.Variants is { Count: > 1 } overloads)
        {
            int chosen = Array.IndexOf(overloads.ToArray(), SelectedItem(row));
            int top = Math.Clamp(chosen - (InfoCard.MostOverloads / 2), 0, Math.Max(0, overloads.Count - InfoCard.MostOverloads));
            itemCard.AddCompletionSection($"{overloads.Count} overloads");
            foreach (CompletionItem variant in overloads.Skip(top).Take(InfoCard.MostOverloads))
            {
                itemCard.AddOverload(CppCompletionPresentation.Signature(variant), null, language, fits: true, parameter: -1,
                    chosen: CompletionItem.Same(variant, SelectedItem(row)), select: () => SelectVariant(variant));
            }
        }
        itemCard.IsVisible = true;
        popups.PlaceBeside(itemCard, completion);
    }
}
