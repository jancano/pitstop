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

    private CompletionItem SelectedItem(CompletionRow row) => row.HeaderReference is { } alternative && CompletionItem.Same(alternative.Item, cppVariant)
        ? alternative.Item : row.Variants?.FirstOrDefault(item => CompletionItem.Same(item, cppVariant)) ?? row.Item;

    private void InsertNameOnly(CompletionRow row)
    {
        if (completion.IsVisible && completion.Selected is { HeaderReference: { } header } current && CompletionItem.Same(current.Item, row.Item))
        {
            cppVariant = header.Item;
            Editor.Focus();
            IdeErrors.Observe(Commit());
        }
    }

    internal bool StepsOverloads => completion.IsVisible && completion.Selected?.Variants is { Count: > 1 };

    internal void StepOverload(int by)
    {
        if (!StepsOverloads || completion.Selected is not { Variants: { } variants } row)
        {
            return;
        }
        int current = VariantIndex(variants);
        SelectVariant(variants[(current + by + variants.Count) % variants.Count]);
    }

    private int VariantIndex(IReadOnlyList<CompletionItem> variants) =>
        Enumerable.Range(0, variants.Count).FirstOrDefault(index => CompletionItem.Same(variants[index], cppVariant));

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
        if (!CompletionItem.Same(row.HeaderReference?.Item, cppVariant) && row.Variants?.Any(item => CompletionItem.Same(item, cppVariant)) != true)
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
            int chosen = VariantIndex(variants);
            itemCard.AddCompletionSection($"{CppCompletionPresentation.Name(item)} · {variants.Count} overloads");
            itemCard.AddCppOverloads(chosen, variants.Count, index =>
            {
                CompletionItem variant = variants[index];
                itemCard.AddOverload(CppCompletionPresentation.OverloadLabel(variant), null, language, fits: true, parameter: -1,
                    chosen: index == chosen, select: () => SelectVariant(variant), compact: true);
            }, StepOverload);
            itemCard.AddSectionDivider();
        }
        itemCard.AddCppCompletionSignature(CppCompletionPresentation.Signature(item), language);

        if (CppCompletionPresentation.Import(item) is { } import)
        {
            itemCard.AddCompletionSection("Adds to this file");
            itemCard.AddCode(import, language);
        }
        string documentation = Shapes.Text(item.Documentation);
        string name = CppCompletionPresentation.Name(item);
        CppReferenceDocumentation.Article? article = owner is null ? null : CppReferenceDocumentation.MemberArticle(owner, name);
        (string Summary, string Reference)? manual = null;
        if (row.HeaderReference is { Header: { } header })
        {
            itemCard.AddText($"Provided by {header}");
            manual = CppLibraryDocumentation.DescribeFunction(header, name, inStd: true);
            article = CppReferenceDocumentation.StandardArticle(header, name);
        }
        else if (article is not null)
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
                itemCard.AddCppSymbolDocumentation(documentation, () => popups.PlaceBeside(itemCard, completion));
            }
        }
        else if (manual is { } indexed)
        {
            itemCard.AddCompletionReference(indexed.Summary, indexed.Reference, Relayout);
        }
        else if (article is not null)
        {
            string? detail = article.ForOverload(name, owner, CppCompletionPresentation.Signature(item));
            itemCard.AddCppReference(article, detail, row.Variants is { Count: > 1 }, Relayout);
        }

        if (row.HeaderReference is { Item.TextEdit: { } plain } && row.Item.TextEdit?.NewText != plain.NewText)
        {
            itemCard.AddCompletionAction("Insert name only", () => InsertNameOnly(row));
        }
        itemCard.IsVisible = true;
        Relayout();

        void Relayout() => popups.PlaceBeside(itemCard, completion);
    }
}
