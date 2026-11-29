using System.Text;
using System.Text.RegularExpressions;
using Pitstop.Core;

namespace Pitstop.App.CSharp;

/// <summary>Local documentation generated from cppreference's Doxygen index and offline HTML book.</summary>
internal static partial class CppReferenceDocumentation
{
    private static CppReferenceIndex? refreshed;

    internal static Task KeepCurrentAsync(string state, CancellationToken cancel) => BackgroundWork.Unheld(async () =>
    {
        using HttpClient http = OutboundHttp.Client(Timeout.InfiniteTimeSpan, CppReferenceIndex.MostIndex, followsRedirects: false);
        CppReferenceIndex index = new(Path.Combine(state, "cppreference"), http);
        Volatile.Write(ref refreshed, index);
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                bool checkedIndex = await index.RefreshAsync(cancel).ConfigureAwait(false);
                await Task.Delay(checkedIndex ? TimeSpan.FromDays(1) : TimeSpan.FromMinutes(15), cancel).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
    }, cancel);

    internal static (string Summary, string Reference)? Find(string header, string kind, string name, string signature)
    {
        if (!header.StartsWith('<') || !header.EndsWith('>') || Symbol(kind, name, signature) is not { } symbol)
        {
            return null;
        }
        return Find(Volatile.Read(ref refreshed)?.Current ?? CppReferenceIndex.Bundled, header, symbol);
    }

    /// <summary>Lookup from an already verified, fully qualified standard-library receiver type.</summary>
    internal static (string Header, string Summary, string Reference)? FindMember(string type, string member)
    {
        if (Normalize(type) is not { } owner || !owner.StartsWith("std::", StringComparison.Ordinal) || Normalize(member) != member
            || member.Contains(':'))
        {
            return null;
        }
        CppReferenceIndex.Snapshot index = Volatile.Read(ref refreshed)?.Current ?? CppReferenceIndex.Bundled;
        string symbol = $"{owner}::{member}";
        return index.UniqueHeader(symbol) is { } header && Find(index, header, symbol) is { } found
            ? (header, found.Summary, found.Reference) : null;
    }

    private static (string Summary, string Reference)? Find(CppReferenceIndex.Snapshot index, string header, string symbol)
    {
        if (!index.Articles.TryGetValue((header, symbol), out (string Path, string Summary) article))
        {
            return null;
        }
        string summary = MarkdownPunctuation().Replace(article.Summary, match => $"&#{(int)match.Value[0]};");
        return (summary, $"[cppreference · `{symbol}`](https://en.cppreference.com/{article.Path})");
    }

    private static string? Symbol(string kind, string name, string signature)
    {
        const string namespacePrefix = "// In namespace ";
        const string ownerPrefix = "// In ";
        int end = signature.IndexOf('\n');
        if (end < 0 || Normalize(name) is not { } label)
        {
            return null;
        }

        string context = signature[..end];
        if (kind == "function " && context.StartsWith(namespacePrefix, StringComparison.Ordinal))
        {
            string scope = context[namespacePrefix.Length..];
            return IsStandard(scope) && !label.Contains("::", StringComparison.Ordinal) ? $"{scope}::{label}" : null;
        }

        if (kind is not ("instance-method " or "static-method ") || !context.StartsWith(ownerPrefix, StringComparison.Ordinal)
            || Normalize(context[ownerPrefix.Length..]) is not { } owner)
        {
            return null;
        }

        int separator = label.LastIndexOf("::", StringComparison.Ordinal);
        if (separator >= 0 && label[..separator] is { } declaredOwner
            && declaredOwner.Contains("::", StringComparison.Ordinal) && !IsStandard(declaredOwner))
        {
            return null;
        }

        // Clangd often drops std from the member's owner. A bare owner still needs an exact standard header match.
        string? qualifiedOwner = IsStandard(owner) ? owner : owner.Contains("::", StringComparison.Ordinal) ? null : $"std::{owner}";
        return qualifiedOwner is null ? null : $"{qualifiedOwner}::{label[(separator < 0 ? 0 : separator + 2)..]}";
    }

    private static bool IsStandard(string name) => name == "std" || name.StartsWith("std::", StringComparison.Ordinal);

    private static string? Normalize(string text)
    {
        StringBuilder name = new(text.Length);
        int depth = 0;
        foreach (char character in text)
        {
            switch (character)
            {
                case '<':
                    depth++;
                    break;
                case '>':
                    if (--depth < 0)
                    {
                        return null;
                    }
                    break;
                case var _ when depth != 0:
                    break;
                case ':' or '_' or (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9'):
                    name.Append(character);
                    break;
                default:
                    return null;
            }
        }
        return depth == 0 && name.Length != 0 ? name.ToString() : null;
    }

    [GeneratedRegex("[\\\\`*_\\[\\]<!&~]")]
    private static partial Regex MarkdownPunctuation();
}
