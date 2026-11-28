using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Pitstop.Core;

namespace Pitstop.Modules;

internal static class ClangModuleSymbols
{
    private const int MostSymbols = 2_000;

    internal static ImmutableArray<ModuleSymbol> Read(string json, string source, string sourcePath, string directory,
        ModuleDirective declaration, int afterModule, CancellationToken cancel)
    {
        using JsonDocument ast = JsonDocument.Parse(json, new() { MaxDepth = 192 });
        if (JsonMembers.Text(ast.RootElement, "kind") != "TranslationUnitDecl")
        {
            throw new JsonException("Clang did not return a translation unit.");
        }
        int[] offsets = ByteOffsets(source);
        ImmutableArray<ModuleSymbol>.Builder symbols = ImmutableArray.CreateBuilder<ModuleSymbol>();
        foreach (JsonElement node in Children(ast.RootElement))
        {
            Visit(node, "", false);
        }
        return symbols.ToImmutable();

        void Visit(JsonElement node, string scope, bool exported)
        {
            cancel.ThrowIfCancellationRequested();
            if (JsonMembers.Text(node, "kind") is not { } kind || Flag(node, "isImplicit"))
            {
                return;
            }
            if (kind == "ExportDecl")
            {
                if (Location(node, "export") is not null)
                {
                    foreach (JsonElement child in Children(node))
                    {
                        Visit(child, scope, true);
                    }
                }
                return;
            }
            if (JsonMembers.Text(node, "name") is not { Length: > 0 } name || Location(node, name) is not { } location)
            {
                return;
            }
            string qualified = scope + name;
            if (kind == "NamespaceDecl")
            {
                foreach (JsonElement child in Children(node))
                {
                    Visit(child, qualified + "::", exported);
                }
            }
            if (kind is not ("NamespaceDecl" or "FunctionDecl" or "FunctionTemplateDecl" or "CXXRecordDecl" or "ClassTemplateDecl"
                or "EnumDecl" or "ConceptDecl" or "VarDecl" or "TypeAliasDecl" or "TypeAliasTemplateDecl" or "NamespaceAliasDecl"))
            {
                return;
            }
            if (symbols.Count == MostSymbols)
            {
                throw new JsonException("Clang returned more declarations than Pitstop can inspect in one unit.");
            }
            JsonElement declared = kind switch
            {
                "FunctionTemplateDecl" => Children(node).FirstOrDefault(child => JsonMembers.Text(child, "kind") == "FunctionDecl"),
                "ClassTemplateDecl" => Children(node).FirstOrDefault(child => JsonMembers.Text(child, "kind") == "CXXRecordDecl"),
                "TypeAliasTemplateDecl" => Children(node).FirstOrDefault(child => JsonMembers.Text(child, "kind") == "TypeAliasDecl"),
                _ => node,
            };
            string? signature = JsonMembers.Text(JsonMembers.Object(declared, "type"), "qualType");
            string? linkage = JsonMembers.Text(declared, "mangledName");
            ModuleSymbolVisibility visibility = exported ? ModuleSymbolVisibility.Exported
                : kind != "NamespaceDecl" && JsonMembers.Text(node, "previousDecl") is not null ? ModuleSymbolVisibility.Unknown : ModuleSymbolVisibility.Internal;
            bool definition = kind == "NamespaceDecl" || JsonMembers.Bool(declared, "completeDefinition") == true || Children(declared).Any(child =>
                JsonMembers.Text(child, "kind") is "CompoundStmt" or "CXXTryStmt" or "EnumConstantDecl");
            symbols.Add(new(name, qualified, kind, signature, linkage, visibility, location, definition ? location : null));
        }

        ModuleSourceRange? Location(JsonElement node, string name)
        {
            if (JsonMembers.Object(node, "loc") is not { } loc
                || JsonMembers.Value(loc, "includedFrom") is not null || JsonMembers.Value(loc, "spellingLoc") is not null || JsonMembers.Value(loc, "expansionLoc") is not null
                || JsonMembers.Number(loc, "offset") is not int bytes || JsonMembers.Number(loc, "tokLen") is not int tokenBytes
                || tokenBytes < 1 || bytes < 0 || bytes >= offsets.Length || tokenBytes >= offsets.Length - bytes
                || (JsonMembers.Text(loc, "file") is { } file && !PathNames.Same(Path.GetFullPath(file, directory), sourcePath)))
            {
                return null;
            }
            int start = offsets[bytes];
            int end = offsets[bytes + tokenBytes];
            return start >= declaration.Range.End && start < afterModule && end >= start && end - start == name.Length
                && source.AsSpan(start, end - start).SequenceEqual(name) ? new(start, end - start) : null;
        }
    }

    internal static int[] ByteOffsets(string text)
    {
        int[] offsets = new int[Encoding.UTF8.GetByteCount(text) + 1];
        Array.Fill(offsets, -1);
        int at = 0;
        int utf16 = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            offsets[at] = utf16;
            at += rune.Utf8SequenceLength;
            utf16 += rune.Utf16SequenceLength;
        }
        offsets[at] = utf16;
        return offsets;
    }

    private static bool Flag(JsonElement node, string name) => JsonMembers.Bool(node, name) == true;

    private static IReadOnlyList<JsonElement> Children(JsonElement node) => JsonMembers.Items(node, "inner");
}
