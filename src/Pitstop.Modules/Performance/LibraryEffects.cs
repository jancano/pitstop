using System.Collections.Immutable;
using System.Text.Json;
using Pitstop.Core;

namespace Pitstop.Modules.Performance;

/// <summary>Effects for declarations resolved against the reference libc++ and MinGW C library.</summary>
internal static class LibraryEffects
{
    internal const int Version = 1;
    private static readonly HashSet<string> Growth = new(StringComparer.Ordinal)
    {
        "push_back", "emplace_back", "insert", "insert_range", "append_range", "emplace", "resize", "reserve", "assign", "assign_range", "shrink_to_fit",
        "append", "replace", "operator+=", "rehash", "try_emplace", "insert_or_assign", "operator[]",
    };
    private static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "malloc", "calloc", "realloc", "aligned_alloc", "_aligned_malloc", "_aligned_realloc", "_aligned_free", "free", "operator new", "operator new[]",
        "move", "forward", "make_unique", "make_unique_for_overwrite", "make_shared", "make_shared_for_overwrite", "allocate_shared", "allocate_shared_for_overwrite",
        "format", "vformat", "allocate", "deallocate", "reset", "release", "lock", "operator+", "operator=", "vector", "basic_string", "string", "wstring",
        "u8string", "u16string", "u32string", "function", "move_only_function", "unique_ptr", "shared_ptr", "weak_ptr", "list", "deque", "basic_stringbuf",
        "unordered_set", "unordered_map", "unordered_multiset", "unordered_multimap", "polymorphic_allocator", "allocator", "memory_resource",
        "monotonic_buffer_resource", "unsynchronized_pool_resource", "synchronized_pool_resource",
    };

    internal static bool Interesting(string name) => Names.Contains(name) || Growth.Contains(name);

    internal static string Normalize(string? name) => (name ?? "").Replace("std::__1::", "std::", StringComparison.Ordinal);

    internal static bool IsMove(ClangDeclaration? declaration) => declaration is { InSdk: true } && Normalize(declaration.QualifiedName) == "std::move";

    internal static LibraryEffect? Call(ClangDeclaration declaration)
    {
        if (!declaration.InSdk)
        {
            return null;
        }
        string name = Normalize(declaration.QualifiedName);
        string owner = Normalize(declaration.Owner);
        int separator = name.LastIndexOf("::", StringComparison.Ordinal);
        string member = separator < 0 ? name : name[(separator + 2)..];
        return name switch
        {
            "malloc" or "calloc" or "aligned_alloc" or "_aligned_malloc" or "std::malloc" or "std::calloc" or "std::aligned_alloc" =>
                new("c.allocate", PerformanceCategory.Allocation, "C library allocation request", "The resolved function requests dynamic storage. It can fail and the allocator may reuse storage.", PerformanceEffect.ConfirmedOperation),
            "realloc" or "_aligned_realloc" or "std::realloc" =>
                new("c.reallocate", PerformanceCategory.Reallocation, "C library reallocation request", "The resolved function can resize storage in place, replace it, or fail. A successful replacement invalidates pointers to the old object.", PerformanceEffect.Conditional),
            "free" or "_aligned_free" or "std::free" =>
                new("c.free", PerformanceCategory.Lifetime, "Release dynamic storage", "The resolved function releases compatible allocator-managed storage when its argument is non-null.", PerformanceEffect.Conditional, false),
            "std::make_unique" or "std::make_unique_for_overwrite" =>
                new("std.unique.factory", PerformanceCategory.Allocation, "Allocate an owned object", "The factory creates the object or array through a new-expression and returns sole ownership. This is a source-level effect.", PerformanceEffect.ConfirmedOperation),
            "std::make_shared" or "std::make_shared_for_overwrite" or "std::allocate_shared" or "std::allocate_shared_for_overwrite" =>
                new("std.shared.factory", PerformanceCategory.Allocation, "Allocate a shared object", "The factory obtains storage for the object and shared ownership state. The selected allocator and implementation decide how storage is obtained and combined.", PerformanceEffect.ConfirmedOperation),
            "std::format" or "std::vformat" or "std::operator+" when name != "std::operator+" || declaration.Type?.Contains("basic_string", StringComparison.Ordinal) == true =>
                new("std.string.result", PerformanceCategory.Allocation, "Potential string allocation", "The result may require dynamically managed storage depending on its length, allocator and the library implementation.", PerformanceEffect.Potential),
            _ => Member(owner, member, declaration.Type),
        };
    }

    private static LibraryEffect? Member(string owner, string member, string? signature)
    {
        if (Growth.Contains(member) && owner is "std::vector" or "std::basic_string" && member != "operator[]")
        {
            return new("std.contiguous.growth", PerformanceCategory.Reallocation, "Potential storage reallocation",
                member == "shrink_to_fit" ? "This is a non-binding request to reduce capacity. If storage changes, existing pointers, references and iterators can be invalidated."
                    : "Storage can change when the operation exceeds existing capacity or needs replacement storage. Reallocation can invalidate pointers, references and iterators and relocate existing elements. The allocator controls where it obtains storage.",
                PerformanceEffect.Conditional);
        }
        if (Growth.Contains(member) && owner is "std::unordered_map" or "std::unordered_multimap" or "std::unordered_set" or "std::unordered_multiset")
        {
            return new("std.hash.growth", PerformanceCategory.Reallocation, "Potential bucket growth",
                "Insertion or a change to the bucket count can rehash the container. Growth and iterator invalidation depend on the resulting bucket count and load factor.", PerformanceEffect.Conditional);
        }
        if (member == "allocate" && owner is "std::allocator" or "std::pmr::polymorphic_allocator" or "std::pmr::memory_resource")
        {
            return new("std.allocator.request", PerformanceCategory.Allocation, "Allocator storage request",
                "The resolved allocator requests storage. A memory resource may serve the request from a pool, supplied buffer or upstream resource.", PerformanceEffect.ConfirmedOperation);
        }
        if (member == "release" && owner == "std::unique_ptr")
        {
            return new("std.unique.release", PerformanceCategory.Ownership, "Release sole ownership", "The old pointer is returned to the caller. Release itself does not run the object's deleter.", PerformanceEffect.ConfirmedOperation);
        }
        if (member == "reset" && owner is "std::unique_ptr" or "std::shared_ptr" or "std::weak_ptr")
        {
            return new("std.ownership.reset", PerformanceCategory.Ownership, "Reset ownership", "The operation removes the current association. Managed resources can be released according to the previous ownership state and deleter.", PerformanceEffect.Conditional);
        }
        if (member == "lock" && owner == "std::weak_ptr" && signature is not null)
        {
            return new("std.weak.lock", PerformanceCategory.Ownership, "Try to acquire shared ownership", "A live owner can be acquired if the observed object has not expired. An expired observer produces an empty result.", PerformanceEffect.Conditional);
        }
        return null;
    }

    internal static string StandardType(string? type)
    {
        string unqualified = Normalize(type);
        int args = unqualified.IndexOf('<');
        return args < 0 ? unqualified : unqualified[..args];
    }

    internal static LibraryEffect? Construct(string type, string[] parameters, bool copy, bool move)
    {
        if (type is "std::unique_ptr" or "std::shared_ptr" or "std::weak_ptr" && (copy || move))
        {
            return new("std.owner.construct", PerformanceCategory.Ownership, move ? "Move ownership state" : "Copy shared ownership state",
                move ? "The selected smart-pointer move transfers its state to the destination. The source may have been empty. The object's storage does not move with the pointer."
                    : "Copying the selected shared or weak owner shares ownership bookkeeping when a control block exists. The operation does not copy the managed object. Machine-level synchronization is implementation-specific.",
                move ? PerformanceEffect.ConfirmedOperation : PerformanceEffect.Conditional);
        }
        bool emptyConstruction = parameters.Length == 0 || parameters is [var only] && (only.Contains("allocator_type", StringComparison.Ordinal)
            || only.Contains("std::allocator<", StringComparison.Ordinal) || only.Contains("nullptr_t", StringComparison.Ordinal));
        if (!move && !emptyConstruction && type is "std::vector" or "std::basic_string" or "std::string" or "std::wstring" or "std::u8string" or "std::u16string" or "std::u32string"
            or "std::function" or "std::move_only_function" or "std::list" or "std::deque")
        {
            return new("std.storage.construct", PerformanceCategory.Allocation, "Potential owned storage allocation",
                "Construction may acquire storage for elements, characters or a callable. Existing state, input size, the allocator and this library implementation affect the result. Object storage and owned storage are separate.",
                PerformanceEffect.Potential);
        }
        return null;
    }

    internal static ImmutableArray<DeclaredLibraryEffect> ReadDeclared(string json)
    {
        if (json.Length > 32_768)
        {
            throw new JsonException("Performance models exceed their size limit.");
        }
        using JsonDocument document = JsonDocument.Parse(json, new() { MaxDepth = 8 });
        if (JsonMembers.Number(document.RootElement, "schemaVersion") != Version || JsonMembers.Value(document.RootElement, "models") is not { ValueKind: JsonValueKind.Array } models || models.GetArrayLength() > 64)
        {
            throw new JsonException("Expected up to 64 performance models using schema version 1.");
        }
        ImmutableArray<DeclaredLibraryEffect>.Builder effects = ImmutableArray.CreateBuilder<DeclaredLibraryEffect>();
        HashSet<(string, string)> pairs = [];
        foreach (JsonElement model in models.EnumerateArray())
        {
            if (JsonMembers.Text(model, "function") is not { Length: > 0 and <= 200 } function || !function.Contains("::", StringComparison.Ordinal)
                || JsonMembers.Text(model, "signature") is not { Length: > 0 and <= 400 } signature
                || JsonMembers.Text(model, "description") is not { Length: > 0 and <= 300 } description
                || !pairs.Add((function, signature)))
            {
                throw new JsonException("Each performance model must describe an exact, unique resolved function and signature.");
            }
            PerformanceCategory category = JsonMembers.Text(model, "effect") switch
            {
                "allocation" => PerformanceCategory.Allocation,
                "reallocation" => PerformanceCategory.Reallocation,
                "ownership" => PerformanceCategory.Ownership,
                _ => throw new JsonException("A performance model must specify an effect."),
            };
            effects.Add(new(function, signature, new("declared.effect", category, "Declared library effect", description, PerformanceEffect.Potential)));
        }
        return effects.ToImmutable();
    }
}

internal sealed record LibraryEffect(string Id, PerformanceCategory Category, string Title, string Explanation,
    PerformanceEffect Effect, bool Visible = true);

internal sealed record DeclaredLibraryEffect(string Function, string Signature, LibraryEffect Effect);
