using System.Text.RegularExpressions;
using Pitstop.Languages;

namespace Pitstop.App.CSharp;

/// <summary>Matches simple parameter spellings and member qualifiers, without using clangd's overload order.</summary>
internal static partial class CppReferenceOverloads
{
    internal static string? Find(IReadOnlyList<CppReferenceIndex.Overload> variants, string member, string? receiver, string signature)
    {
        string? vectorElement = receiver is not null && Vector().Match(receiver) is { Success: true } vector
            && CppTemplateHover.Angles(receiver, vector.Length - 1) is ({ Count: > 0 } arguments, _) ? arguments[0].Trim() : null;
        if (vectorElement == "bool" || Read(signature, member, vectorElement, library: false) is not { Types: { } selected } call)
        {
            return null;
        }
        CppReferenceIndex.Overload? found = null;
        foreach (CppReferenceIndex.Overload variant in variants)
        {
            if (Read(variant.Declaration, member, vectorElement, library: true) is not { } declaration)
            {
                return null;
            }
            if (declaration.Count != call.Count)
            {
                continue;
            }
            if (declaration.Types is null)
            {
                return null;
            }
            if (!selected.SequenceEqual(declaration.Types) || call.Qualifiers is not null && call.Qualifiers != declaration.Qualifiers)
            {
                continue;
            }
            if (found is not null && found.Number != variant.Number)
            {
                return null;
            }
            found = variant;
        }
        return found?.Summary is { Length: > 0 } summary ? summary : null;
    }

    private static Call? Read(string signature, string member, string? vectorElement, bool library)
    {
        if (signature.Length > 4096)
        {
            return null;
        }
        string text = Regex.Match(signature, $@"\b{Regex.Escape(member)}\s*(\(.*)", RegexOptions.Singleline).Groups[1].Value;
        if (text.Length == 0)
        {
            return null;
        }
        text = member + text.ReplaceLineEndings(" ");
        IReadOnlyList<(int Start, int Length)> parameters = SignatureLines.Parameters(text);
        int end = parameters.Count == 0 ? member.Length + 1 : parameters[^1].Start + parameters[^1].Length;
        string tail = text[end..].TrimStart();
        if (!tail.StartsWith(')'))
        {
            return null;
        }
        tail = tail[1..].TrimStart();
        // Signature Help prints a return arrow and can omit trailing member qualifiers.
        string? qualifiers = tail.StartsWith("->", StringComparison.Ordinal) ? null : Spaces().Replace(Qualifiers().Match(tail).Value, "");
        string?[] types = [.. parameters.Select(parameter => Type(text.Substring(parameter.Start, parameter.Length), vectorElement, library))];
        return new Call(types.Length, types.All(type => type is not null) ? types : null, qualifiers);
    }

    private static string? Type(string parameter, string? vectorElement, bool library)
    {
        string text = Spaces().Replace(parameter.Trim(), " ");
        Match type = SimpleType().Match(text);
        if (!type.Success && ParameterName().Match(text) is { Success: true } name)
        {
            type = SimpleType().Match(text[..name.Index].TrimEnd());
        }
        if (!type.Success)
        {
            return null;
        }
        string @base = type.Groups["base"].Value;
        string suffix = type.Groups["indirection"].Value;
        bool constant = type.Groups["prefix"].Success || type.Groups["suffix"].Success;
        if (vectorElement is not null)
        {
            // The primary vector template defines these aliases in terms of its element type.
            if (!library && @base is "const_reference" or "reference" && suffix.Length == 0 && !constant)
            {
                return @base == "const_reference" ? "const $element&" : "$element&";
            }
            if (library ? @base == "T" : @base == "value_type" || @base == vectorElement)
            {
                @base = "$element";
            }
        }
        return (constant ? "const " : "") + @base + suffix;
    }

    private sealed record Call(int Count, string?[]? Types, string? Qualifiers);

    [GeneratedRegex(@"\A(?:std::)?vector<")]
    private static partial Regex Vector();

    [GeneratedRegex(@"\A(?:(?:const|volatile)\b\s*){0,2}(?:&&|&)?")]
    private static partial Regex Qualifiers();

    [GeneratedRegex(@"\A(?<prefix>const )?(?<base>(?:unsigned|signed)(?: (?:char|short(?: int)?|int|long(?: long)?(?: int)?))?|short int|long (?:long(?: int)?|int|double)|[a-zA-Z_]\w*(?:::[a-zA-Z_]\w*)*)(?<suffix> const)? *(?<indirection>&&|&|\*)?\z")]
    private static partial Regex SimpleType();

    [GeneratedRegex(@"(?<=[ *&])[a-zA-Z_]\w*\z")]
    private static partial Regex ParameterName();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
