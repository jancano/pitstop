using System.Text.Json;
using System.Text.RegularExpressions;
using Pitstop.App.Workspace;
using Pitstop.Core;
using Pitstop.Editor;
using Pitstop.Lsp;
using Pitstop.Text;

namespace Pitstop.App.CSharp;

/// <summary>A language's own Parameter Info, asked before its server's.</summary>
internal interface IOwnSignatures
{
    /// <summary>The card of the call an offset of a file is in, added to <paramref name="card"/>: true where it is shown,
    /// false where there is no call to show, null where the language passes it to its server.</summary>
    Task<bool?> SignAsync(IHoverCard card, OpenDocument document, int offset, CancellationToken cancel);
}

/// <summary>Parameter Info: the card over the caret of the signature of the call it is in, its parameter there's
/// documentation (else the signature's), shown after an opening bracket or a comma, following the caret moved through the
/// call or out of a call closed inside it, and gone after the closing bracket or once the caret leaves it; a language's own (<see cref="Own"/>) first where
/// it has one. Where the server says which overloads the arguments so far still fit (C#'s), every overload shows, the
/// parameter the caret's argument fills strong in each that fits, the rest set back. A screen reader is told the
/// signature as it shows, then the parameter the caret is at as it moves to another.</summary>
internal sealed class ParameterInfo
{
    private readonly AssistContext context;
    private readonly PopupPlacement popups;
    private readonly InfoCard card;
    private CancellationTokenSource? signing;

    /// <summary>The signature and the parameter a screen reader was last told, until the card goes; a language's own card's
    /// words in place of the signature.</summary>
    private (string Signature, string? Parameter)? told;

    /// <summary>The card asked for again once the caret moved through the call rests a moment.</summary>
    private readonly Debounce following;

    /// <summary>The text's version the caret was last seen moving in, so a caret moved alone is told from one moved by typing.</summary>
    private int seen = -1;

    public ParameterInfo(AssistContext context, PopupPlacement popups)
    {
        this.context = context;
        this.popups = popups;
        card = new InfoCard("Parameter Info", context.Browse);
        popups.Add(card, () => Hide(cancel: false));
        following = new Debounce(TimeSpan.FromMilliseconds(100), () => card.IsVisible ? Show() : Task.CompletedTask);
    }

    /// <summary>The caret moved: moved alone while the card shows, the card follows it to the parameter it is at, or goes
    /// once it is out of the call; a move by typing is the typed character's (<see cref="AfterTyped"/>).</summary>
    public void CaretMoved()
    {
        int version = context.Editor.Document.Version;
        bool typing = version != seen;
        seen = version;
        if (card.IsVisible && !typing)
        {
            following.Restart();
        }
    }

    public bool IsVisible => card.IsVisible;

    /// <summary>The language that answers before the server, for the files it takes.</summary>
    public IOwnSignatures? Own { get; set; }

    /// <summary>What the card says, while it shows.</summary>
    public string? Text => card.IsVisible ? card.Text : null;

    /// <summary>The card while it shows.</summary>
    public Avalonia.Controls.Border? Card => card.IsVisible ? card : null;

    /// <summary>The card shown after a call's bracket or comma just typed, and gone after the statement's end; a closing
    /// bracket typed while it shows asks again, so it follows to the call the caret is still in, or goes where it is in none.</summary>
    public void AfterTyped(char last)
    {
        if (last is '(' or ',' || (last == ')' && card.IsVisible))
        {
            IdeErrors.Observe(Show());
        }
        else if (last is ')' or ';')
        {
            Hide();
        }
    }

    public void AfterCppAngle(char last)
    {
        if (last == '<' || card.IsVisible)
        {
            IdeErrors.Observe(Show(last == '<'));
        }
    }

    /// <summary>The card gone, and the signature still coming with it unless only the card is let go (Escape's).</summary>
    public void Hide(bool cancel = true)
    {
        if (cancel)
        {
            signing?.Cancel();
        }
        following.Stop();
        card.IsVisible = false;
        told = null;
        answer = null;
        cppDescription = null;
        chosen = -1;
        stepped = false;
    }

    public async Task Show(bool templateOnly = false)
    {
        using (BackgroundWork.Scope())
        {
            await ShowCore(templateOnly);
        }
    }

    private async Task ShowCore(bool templateOnly)
    {
        int caret = context.Caret;
        TextDocument document = context.Editor.Document;
        int version = document.Version;
        if (Own is { } own && context.Editors.Active is { } shown)
        {
            signing?.Cancel();
            CancellationTokenSource asked = new();
            signing = asked;
            Gathered parts = new();
            bool? signed;
            try
            {
                signed = await own.SignAsync(parts, shown, caret, asked.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (asked.IsCancellationRequested || context.Editor.Document != document)
            {
                return;
            }
            if (signed is { } answered)
            {
                answer = null;
                card.IsVisible = answered && parts.Count > 0;
                if (card.IsVisible)
                {
                    card.Clear();
                    parts.Into(card);
                    popups.Place(card, caret, above: true);
                    Tell(card.Text, null, null);
                }
                else
                {
                    told = null;
                }
                return;
            }
        }
        if (context.Current?.Lsp is not { } lsp)
        {
            return;
        }
        signing?.Cancel();
        CancellationTokenSource cancel = new();
        signing = cancel;
        try
        {
            SignatureHelp? help = await lsp.SignatureHelpAsync(caret, cancel.Token);
            // A late answer is for a call the caret has left, or a file no longer shown.
            if (cancel.IsCancellationRequested || context.Editor.Document != document || document.Version != version
                || context.Caret != caret || context.Current?.Lsp != lsp)
            {
                return;
            }
            if (templateOnly && (help?.Signatures is not { Count: > 0 } signatures || !signatures.Any(IsCppTemplateSignature)))
            {
                return;
            }
            if (help is null || help.Signatures.Count == 0)
            {
                card.IsVisible = false;
                told = null;
                answer = null;
                return;
            }
            // The overload stepped to stays chosen while the call's overloads are the same.
            stepped &= answer is { } before && before.Signatures.Select(s => s.Label).SequenceEqual(help.Signatures.Select(s => s.Label));
            int overload = stepped ? chosen : Math.Clamp(help.ActiveSignature ?? 0, 0, help.Signatures.Count - 1);
            Languages.Language? language = context.Editors.Active is { } file && file.Text == document ? file.Language : null;
            cppDescription = null;
            answer = help;
            Draw(overload, language);
            popups.Place(card, caret, above: true);
            if (language == Languages.Language.Cpp && lsp.LanguageId == LanguageIds.Cpp
                && CppCompletionPresentation.CalledMember(document.Snapshot, caret, help.Signatures[overload].Label) is { } call)
            {
                string? type = await CppCompletionPresentation.VerifiedReceiverAsync(lsp, call.Receiver, context.Editors.Root(), cancel.Token);
                if (!card.IsVisible || answer != help || cancel.IsCancellationRequested || document.Version != version
                    || context.Current?.Lsp != lsp || context.Caret != caret)
                {
                    return;
                }
                if (type is not null && CppReferenceDocumentation.MemberArticle(type, call.Member) is { } article)
                {
                    cppDescription = (call.Member, type, article);
                    Draw(chosen, language);
                    popups.Place(card, caret, above: true);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The caret left the call, or asked again.
        }
        catch (LanguageServerFailed)
        {
            // No signature shown; the next bracket or comma asks again.
        }
    }

    /// <summary>The server's last answer shown, and the overload chosen in it: the server's, or the one stepped to.</summary>
    private SignatureHelp? answer;
    private int chosen = -1;

    /// <summary>Whether the person stepped to the overload chosen, which then stays chosen as the server answers again.</summary>
    private bool stepped;
    private Languages.Language? shownIn;
    private (string Member, string Receiver, CppReferenceDocumentation.Article Article)? cppDescription;

    /// <summary>Whether the card shows a call of several overloads, which the keys step through.</summary>
    public bool Steps => card.IsVisible && answer is { Signatures.Count: > 1 } help
        && (shownIn == Languages.Language.Cpp || help.Signatures.Any(s => s.Fits is not null));

    /// <summary>Chooses the next (or, for a negative step, previous) overload, going round past either end, its documentation
    /// under the list; the server is not asked again.</summary>
    public void Step(int by)
    {
        if (!Steps || answer is not { } help)
        {
            return;
        }
        stepped = true;
        Draw((chosen + by + help.Signatures.Count) % help.Signatures.Count, shownIn);
        popups.Place(card, context.Caret, above: true);
    }

    /// <summary>The card of an answer, <paramref name="overload"/> chosen: of a call of several overloads, every one as a
    /// row, those the arguments so far still fit with the parameter the caret's fills, at most <see cref="InfoCard.MostOverloads"/>
    /// round the chosen one and how many there are; else the signature alone; then the chosen one's documentation.</summary>
    private void Draw(int overload, Languages.Language? language)
    {
        SignatureHelp help = answer!;
        chosen = overload;
        shownIn = language;
        SignatureInformation signature = help.Signatures[overload];
        int active = signature.ActiveParameter ?? help.ActiveParameter ?? -1;
        card.Clear();
        int count = help.Signatures.Count;
        bool cpp = language == Languages.Language.Cpp;
        List<string> names = [.. ParameterNames(signature)];
        if (cpp)
        {
            DrawCpp(help, signature, overload, active, names);
        }
        else
        {
            if (count > 1 && help.Signatures.Any(s => s.Fits is not null))
            {
                int top = Math.Clamp(overload - (InfoCard.MostOverloads / 2), 0, Math.Max(0, count - InfoCard.MostOverloads));
                for (int i = top; i < Math.Min(count, top + InfoCard.MostOverloads); i++)
                {
                    SignatureInformation each = help.Signatures[i];
                    bool fits = each.Fits != false;
                    int parameter = fits ? each.ActiveParameter ?? help.ActiveParameter ?? -1 : -1;
                    card.AddOverload(each.Label, each.Code, language, fits, parameter, chosen: i == overload);
                }
                card.AddText($"Overload {overload + 1} of {Numbers.Said(count)}");
            }
            else
            {
                card.AddServed(signature.Label, signature.Code, language);
            }
            JsonElement? parameterDoc = ParameterDocumentation(signature, active);
            JsonElement? documentation = Shapes.Text(parameterDoc).Length > 0 ? parameterDoc : signature.Documentation;
            if (Shapes.Text(documentation) is { Length: > 0 } about)
            {
                string text = SentencesApart(about, names);
                if (language == Languages.Language.CSharp && documentation is { ValueKind: JsonValueKind.Object } markup && !HoverMarkdown.IsPlain(markup))
                {
                    card.AddMarkdown(text, rich: true);
                }
                else
                {
                    card.AddText(text);
                }
            }
        }
        card.IsVisible = true;
        Tell(signature.Label, count > 1 ? $"overload {overload + 1} of {Numbers.Said(count)}" : null, ParameterLabel(signature, active));
    }

    private void DrawCpp(SignatureHelp help, SignatureInformation signature, int overload, int active, IReadOnlyList<string> names)
    {
        card.Classes.Add(StyleClasses.DocumentationCard);
        Languages.Language language = Languages.Language.Cpp;
        if (help.Signatures.Count > 1)
        {
            card.AddCppOverloads(overload, help.Signatures.Count, index =>
            {
                SignatureInformation each = help.Signatures[index];
                bool fits = each.Fits != false;
                int parameter = fits ? each.ActiveParameter ?? help.ActiveParameter ?? -1 : -1;
                card.AddOverload(each.Label, each.Code, language, fits, parameter, chosen: index == overload,
                    span: CppTemplateParameter(each, parameter), select: () => Step(index - chosen), compact: true);
            }, Step);
        }
        else
        {
            card.AddOverload(signature.Label, signature.Code, language, fits: true, active, span: CppTemplateParameter(signature, active), compact: true);
        }
        string summary = Shapes.Text(signature.Documentation);
        if (CppCompletionPresentation.HasProse(summary))
        {
            card.AddSectionDivider();
            Describe(signature.Documentation, summary);
        }
        else if (cppDescription is { } reference)
        {
            string? overloadSummary = reference.Article.ForOverload(reference.Member, reference.Receiver, signature.Label);
            card.AddCppReference(reference.Article, overloadSummary, help.Signatures.Count > 1, Relayout);
        }

        JsonElement? parameterDoc = ParameterDocumentation(signature, active);
        if (Shapes.Text(parameterDoc) is { Length: > 0 } detail && detail != summary)
        {
            card.AddCompletionSection(ParameterLabel(signature, active) is { } label ? $"Parameter · {label}" : "Active parameter");
            Describe(parameterDoc, detail);
        }

        void Describe(JsonElement? documentation, string text)
        {
            text = SentencesApart(text, names);
            if (documentation is { ValueKind: JsonValueKind.Object } markup && !HoverMarkdown.IsPlain(markup))
            {
                card.AddCppSymbolDocumentation(text, Relayout);
            }
            else
            {
                card.AddText(text);
            }
        }

        void Relayout() => popups.Place(card, context.Caret, above: true);
    }

    private static JsonElement? ParameterDocumentation(SignatureInformation signature, int active) =>
        signature.Parameters is { } parameters && active >= 0 && active < parameters.Count ? parameters[active].Documentation : null;

    private static bool IsCppTemplateSignature(SignatureInformation signature) => CppTemplateParameter(signature, 0) is not null;

    private static (int Start, int Length)? CppTemplateParameter(SignatureInformation signature, int active)
    {
        int open = signature.Label.IndexOf('<');
        if (open <= 0 || signature.Label.AsSpan(0, open).ContainsAny(" ([")
            || CppTemplateHover.Angles(signature.Label, open) is not ({ } arguments, int close)
            || !signature.Label.AsSpan(close + 1).StartsWith("() ->", StringComparison.Ordinal)
                && !signature.Label.AsSpan(close + 1).StartsWith(" ->", StringComparison.Ordinal)
            || signature.Parameters?.Count != arguments.Count || active < 0 || active >= arguments.Count)
        {
            return null;
        }

        // The LSP labels must agree with the printed template list. A different count or spelling can describe a call.
        int start = open + 1;
        for (int i = 0; i <= active; i++)
        {
            if (!string.Equals(ParameterLabel(signature, i), arguments[i], StringComparison.Ordinal))
            {
                return null;
            }
            start = signature.Label.IndexOf(arguments[i], start, StringComparison.Ordinal) + arguments[i].Length;
        }
        return (start - arguments[active].Length, arguments[active].Length);
    }

    /// <summary>Tells a screen reader the card shown: the whole signature (with which of its overloads, and the parameter
    /// the caret is at) where another shows than it was told, else the parameter alone where the caret is at another.</summary>
    private void Tell(string signature, string? overload, string? parameter)
    {
        string? said = told is not { } before || before.Signature != signature
            ? string.Join(", ", new[] { "Parameter Info", signature, overload, parameter is null ? null : $"parameter {parameter}" }.OfType<string>())
            : parameter is not null && parameter != before.Parameter ? $"parameter {parameter}" : null;
        told = (signature, parameter);
        if (said is not null)
        {
            popups.Tell(said, Urgency.Polite, card);
        }
    }

    /// <summary>A signature's parameter as its label shows it ("int value"), whether the server gives its words or where
    /// they stand in the signature's label; null where none is at that place.</summary>
    private static string? ParameterLabel(SignatureInformation signature, int at)
    {
        if (signature.Parameters is not { } parameters || at < 0 || at >= parameters.Count)
        {
            return null;
        }
        JsonElement label = parameters[at].Label;
        string? text = label.ValueKind switch
        {
            JsonValueKind.String => label.GetString(),
            JsonValueKind.Array when label.GetArrayLength() == 2 && label[0].TryGetInt32(out int start) && label[1].TryGetInt32(out int end)
                && 0 <= start && start <= end && end <= signature.Label.Length => signature.Label[start..end],
            _ => null,
        };
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    /// <summary>A card's parts as a language gives them, kept until the answer is known to be the one to show.</summary>
    private sealed class Gathered : IHoverCard
    {
        private readonly List<Action<InfoCard>> parts = [];

        public int Count => parts.Count;

        public void AddCode(string code, Languages.Language? language = null) => parts.Add(card => card.AddCode(code, language));

        public void AddText(string text) => parts.Add(card => card.AddText(text));

        public void AddHover(Hover hover, bool csharp = false) => parts.Add(card => card.AddHover(hover, csharp));

        public void Into(InfoCard card)
        {
            foreach (Action<InfoCard> part in parts)
            {
                part(card);
            }
        }
    }

    /// <summary>Documentation with the space back where its XML put a reference to one of the signature's parameters
    /// straight after a sentence's full stop, which the server's plain text runs into the word before: .NET's
    /// String.Join(String, IEnumerable) says "a separator.&lt;paramref name="separator"/&gt; is included", which read
    /// "a separator.separator is included".</summary>
    private static string SentencesApart(string text, IEnumerable<string> parameters) =>
        parameters.Distinct(StringComparer.Ordinal).Aggregate(text, (said, name) => Regex.Replace(
            said, $@"(?<=\p{{Ll}}(?:\\)?\.){Regex.Escape(name)}\b", " " + name, RegexOptions.CultureInvariant));

    /// <summary>A signature's parameters' names, whether the server labels each by its name (Roslyn), as "name: type"
    /// (TypeScript) or by where it is in the signature's label.</summary>
    private static IEnumerable<string> ParameterNames(SignatureInformation signature)
    {
        for (int at = 0; at < (signature.Parameters?.Count ?? 0); at++)
        {
            string text = ParameterLabel(signature, at) ?? string.Empty;
            int colon = text.IndexOf(':', StringComparison.Ordinal);
            // TypeScript's "name?: type" names it before the colon, C#'s "type name" last.
            Match name = Regex.Match(colon >= 0 ? text[..colon] : text, @"[\p{L}_][\p{L}\p{Nd}_]*", RegexOptions.RightToLeft);
            if (name.Success)
            {
                yield return name.Value;
            }
        }
    }
}
