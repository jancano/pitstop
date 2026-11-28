using System.Buffers;
using System.Text.Json;
using Pitstop.Core;

namespace Pitstop.Modules.Performance;

/// <summary>Projects Clang's versioned JSON into source nodes and selected SDK declarations while streaming past headers.</summary>
internal sealed class ClangPerformanceTree
{
    private const int TokenBuffer = 128 * 1024;
    private const int MostOutput = 512 * 1024 * 1024;
    private const int MostNodes = 100_000;
    private const int MostDepth = 192;
    private readonly Frame[] frames = new Frame[MostDepth + 1];
    private readonly Dictionary<string, string?> paths = new(PathNames.Comparer);
    private readonly Dictionary<string, ClangDeclaration> declarations = new(StringComparer.Ordinal);
    private readonly string source;
    private readonly string directory;
    private readonly string sdk;
    private readonly IReadOnlySet<string>? modelFunctions;
    private string? lastFile;
    private ClangNode? unit;
    private int retained;

    internal ClangPerformanceTree(string source, string directory, string sdk, IReadOnlySet<string>? modelFunctions = null)
    {
        this.source = source;
        this.directory = directory;
        this.sdk = sdk;
        this.modelFunctions = modelFunctions;
        lastFile = source;
    }

    internal async Task<ClangPerformanceAst> ReadAsync(Stream stream, CancellationToken cancel)
    {
        byte[] bytes = ArrayPool<byte>.Shared.Rent(TokenBuffer);
        try
        {
            JsonReaderState state = new(new JsonReaderOptions { MaxDepth = MostDepth });
            int pending = 0;
            int total = 0;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                if (pending == TokenBuffer)
                {
                    throw new JsonException("Clang returned an oversized AST token.");
                }
                int count = await stream.ReadAsync(bytes.AsMemory(pending, TokenBuffer - pending), cancel).ConfigureAwait(false);
                total += count;
                if (total > MostOutput)
                {
                    throw new JsonException("Clang's AST exceeds the output limit.");
                }
                int consumed = Read(bytes.AsSpan(0, pending + count), count == 0, ref state);
                if (count == 0)
                {
                    return unit is { Kind: "TranslationUnitDecl" } result
                        ? new(result, declarations, total)
                        : throw new JsonException("Clang did not return a translation unit.");
                }
                pending += count - consumed;
                bytes.AsSpan(consumed, pending).CopyTo(bytes);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
        }
    }

    private int Read(ReadOnlySpan<byte> bytes, bool final, ref JsonReaderState state)
    {
        Utf8JsonReader reader = new(bytes, final, state);
        while (reader.Read())
        {
            int depth = reader.CurrentDepth;
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    Open(depth, array: false);
                    break;
                case JsonTokenType.StartArray:
                    Open(depth, array: true);
                    break;
                case JsonTokenType.EndObject:
                case JsonTokenType.EndArray:
                    Close(depth);
                    break;
                case JsonTokenType.PropertyName when depth > 0 && frames[depth - 1].Role != Role.Other:
                    frames[depth - 1].Property = PropertyOf(ref reader);
                    break;
                default:
                    if (depth > 0 && frames[depth - 1].Property != Property.None)
                    {
                        Scalar(ref frames[depth - 1], ref reader);
                    }
                    break;
            }
        }
        state = reader.CurrentState;
        return checked((int)reader.BytesConsumed);
    }

    private void Open(int depth, bool array)
    {
        if (depth == 0)
        {
            frames[0] = new() { Role = Role.Node };
            return;
        }
        ref Frame parent = ref frames[depth - 1];
        Role role = array ? (parent.Role, parent.Property) switch
        {
            (Role.Node, Property.Inner) => Role.Children,
            _ => Role.Other,
        } : (parent.Role, parent.Property) switch
        {
            (Role.Children, _) => Role.Node,
            (Role.Node, Property.Type) or (Role.Reference, Property.Type) => Role.Type,
            (Role.Node, Property.Constructor) => Role.Constructor,
            (Role.Node, Property.Range) => Role.Range,
            (Role.Node, Property.Location) => Role.Location,
            (Role.Range, Property.Begin or Property.End) => Role.Location,
            (Role.Node, Property.Referenced or Property.Found or Property.OperatorNew or Property.OperatorDelete or Property.Extending or Property.Conversion) => Role.Reference,
            (Role.Node, Property.Definition) => Role.Definition,
            (Role.Definition, Property.CopyCtor or Property.MoveCtor or Property.CopyAssign or Property.MoveAssign or Property.Destructor) => Role.SpecialMember,
            _ => Role.Other,
        };
        if (parent.Role == Role.Location)
        {
            parent.Included |= parent.Property == Property.Included;
            parent.Expanded |= parent.Property is Property.Spelling or Property.Expansion or Property.Presumed;
        }
        frames[depth] = new()
        {
            Role = role,
            Scope = role == Role.Children ? ScopeOf(parent) : role == Role.Node ? parent.Scope : null,
            Flags = role == Role.Children && parent.Kind == "FunctionTemplateDecl" || role == Role.Node && parent.Flags == ClangFlags.FunctionTemplate
                ? ClangFlags.FunctionTemplate : ClangFlags.None,
        };
    }

    private void Close(int depth)
    {
        ref Frame frame = ref frames[depth];
        if (depth == 0)
        {
            unit = frame.Kind == "TranslationUnitDecl" ? ToNode(frame) : null;
            frame = default;
            return;
        }
        ref Frame parent = ref frames[depth - 1];
        switch (frame.Role)
        {
            case Role.Node:
                Remember(frame);
                if (IsSource(frame.Location) || IsSource(frame.Begin) || frame.Children is { Count: > 0 }
                    || depth > 1 && (IsSource(frames[depth - 2].Location) || IsSource(frames[depth - 2].Begin))
                        && frame.Kind is "CXXDefaultArgExpr" or "CXXDefaultInitExpr" or "TemplateArgument")
                {
                    if (++retained > MostNodes)
                    {
                        throw new JsonException("Clang returned too many source nodes in this translation unit.");
                    }
                    (parent.Children ??= []).Add(ToNode(frame));
                }
                break;
            case Role.Children:
                parent.Children = frame.Children;
                break;
            case Role.Type:
                parent.Type = frame.Type;
                parent.Canonical = frame.Canonical;
                break;
            case Role.Constructor:
                parent.Constructor = frame.Canonical ?? frame.Type;
                break;
            case Role.Location:
                ClangPoint location = new(frame.File ?? lastFile, frame.Offset, frame.TokenBytes, frame.Included || frame.Expanded);
                if (parent.Role == Role.Node)
                {
                    parent.Location = location;
                }
                else if (parent.Property == Property.Begin)
                {
                    parent.Begin = location;
                }
                else
                {
                    parent.End = location;
                }
                break;
            case Role.Range:
                parent.Begin = frame.Begin;
                parent.End = frame.End;
                break;
            case Role.Reference:
                ClangReference reference = new(frame.Id, frame.Kind, frame.Name, frame.Canonical ?? frame.Type);
                if (parent.Property == Property.Found)
                {
                    parent.Found = reference.Id;
                }
                else if (parent.Property == Property.OperatorNew)
                {
                    parent.Operator = reference;
                }
                else if (parent.Property == Property.OperatorDelete)
                {
                    parent.Operator ??= reference;
                }
                else
                {
                    parent.Reference = reference;
                }
                break;
            case Role.SpecialMember when frame.Trivial:
                parent.Flags |= parent.Property switch
                {
                    Property.CopyCtor => ClangFlags.TrivialCopy,
                    Property.MoveCtor => ClangFlags.TrivialMove,
                    Property.CopyAssign => ClangFlags.TrivialCopyAssignment,
                    Property.MoveAssign => ClangFlags.TrivialMoveAssignment,
                    _ => ClangFlags.TrivialDestruction,
                };
                break;
            case Role.Definition:
                parent.Flags |= frame.Flags;
                break;
        }
        frame = default;
    }

    private bool IsSource(ClangPoint point) => point.Valid && !point.Indirect && PathNames.Same(point.File!, source);

    private void Remember(Frame frame)
    {
        if (frame.Id is not { } id || frame.Name is not { Length: > 0 } name || frame.Kind is not { } kind
            || (!kind.EndsWith("Decl", StringComparison.Ordinal) && kind != "ClassTemplateSpecializationDecl"))
        {
            return;
        }
        ClangPoint point = frame.Location.Valid ? frame.Location : frame.Begin;
        bool local = IsSource(point);
        bool standard = point.Valid && point.File is { } from && PathNames.Within(from, sdk);
        string? qualified = frame.Scope is { } scope ? scope + "::" + name : name;
        if (!local && (!standard || !LibraryEffects.Interesting(name)) && modelFunctions?.Contains(qualified) != true || declarations.Count >= MostNodes)
        {
            return;
        }
        declarations[id] = new(qualified, kind, frame.Canonical ?? frame.Type,
            frame.Scope, point, standard, frame.Flags, frame.Children?.Where(c => c.Kind == "ParmVarDecl").Select(c => c.Canonical ?? c.Type).ToArray() ?? []);
    }

    private static ClangNode ToNode(Frame frame) => new(frame.Kind ?? "", frame.Id, frame.Name, frame.Scope, frame.Type, frame.Canonical,
        frame.Constructor, frame.Value, frame.Cast, frame.Storage, frame.Materialization, frame.Linkage, frame.Reference, frame.Found,
        frame.Operator, frame.Flags, frame.Location, frame.Begin, frame.End, frame.Children ?? []);

    private static string? ScopeOf(Frame frame)
    {
        if (frame.Name is not { Length: > 0 } name || frame.Kind is not ("NamespaceDecl" or "CXXRecordDecl" or "RecordDecl"
            or "ClassTemplateDecl" or "ClassTemplateSpecializationDecl" or "ClassTemplatePartialSpecializationDecl"))
        {
            return frame.Scope;
        }
        return frame.Scope is { } parent && !parent.EndsWith("::" + name, StringComparison.Ordinal) && parent != name ? parent + "::" + name : frame.Scope ?? name;
    }

    private void Scalar(ref Frame frame, ref Utf8JsonReader reader)
    {
        Property property = frame.Property;
        frame.Property = Property.None;
        if (reader.TokenType == JsonTokenType.String)
        {
            switch (property)
            {
                case Property.Id: frame.Id = reader.GetString(); break;
                case Property.Kind: frame.Kind = reader.GetString(); break;
                case Property.Name: frame.Name = reader.GetString(); break;
                case Property.QualType: frame.Type = reader.GetString(); break;
                case Property.Canonical: frame.Canonical = reader.GetString(); break;
                case Property.Member: frame.Reference = new(reader.GetString(), "CXXMethodDecl", frame.Name, frame.Type); break;
                case Property.File when frame.Role == Role.Location: frame.File = lastFile = MapFile(reader.GetString()!); break;
                case Property.Value: frame.Value = reader.GetString(); break;
                case Property.Cast: frame.Cast = reader.GetString(); break;
                case Property.Storage: frame.Storage = reader.GetString(); break;
                case Property.Materialization: frame.Materialization = reader.GetString(); break;
                case Property.Linkage: frame.Linkage = reader.GetString(); break;
                case Property.Thread: frame.Flags |= ClangFlags.Thread; break;
            }
        }
        else if (reader.TokenType == JsonTokenType.Number)
        {
            if (property == Property.Offset && reader.TryGetInt32(out int offset))
            {
                frame.Offset = offset;
            }
            if (property == Property.Token && reader.TryGetInt32(out int length))
            {
                frame.TokenBytes = length;
            }
        }
        else if (reader.TokenType == JsonTokenType.True)
        {
            frame.Trivial |= property == Property.Trivial;
            frame.Flags |= property switch
            {
                Property.Nrvo => ClangFlags.Nrvo,
                Property.Placement => ClangFlags.Placement,
                Property.Array => ClangFlags.Array,
                Property.Implicit => ClangFlags.Implicit,
                Property.Virtual => ClangFlags.Virtual,
                Property.Complete => ClangFlags.Definition,
                _ => ClangFlags.None,
            };
        }
    }

    private string? MapFile(string path)
    {
        if (paths.TryGetValue(path, out string? found))
        {
            return found;
        }
        string? normalized = path.StartsWith('<') ? null : Path.GetFullPath(path, directory);
        if (paths.Count < 2048)
        {
            paths[path] = normalized;
        }
        return normalized;
    }

    private static Property PropertyOf(ref Utf8JsonReader reader) => reader.GetString() switch
    {
        "inner" => Property.Inner, "id" => Property.Id, "kind" => Property.Kind, "name" => Property.Name,
        "type" => Property.Type, "qualType" => Property.QualType, "desugaredQualType" => Property.Canonical,
        "loc" => Property.Location, "range" => Property.Range, "begin" => Property.Begin, "end" => Property.End,
        "file" => Property.File, "offset" => Property.Offset, "tokLen" => Property.Token, "includedFrom" => Property.Included,
        "spellingLoc" => Property.Spelling, "expansionLoc" => Property.Expansion, "presumedLoc" => Property.Presumed,
        "ctorType" => Property.Constructor, "referencedDecl" => Property.Referenced, "foundReferencedDecl" => Property.Found,
        "referencedMemberDecl" => Property.Member, "operatorNewDecl" => Property.OperatorNew, "operatorDeleteDecl" => Property.OperatorDelete,
        "valueCategory" => Property.Value, "castKind" => Property.Cast, "storageClass" => Property.Storage, "tls" => Property.Thread,
        "storageDuration" => Property.Materialization, "extendingDecl" => Property.Extending, "mangledName" => Property.Linkage,
        "nrvo" => Property.Nrvo, "isPlacement" => Property.Placement, "isArray" => Property.Array, "isArrayAsWritten" => Property.Array,
        "conversionFunc" => Property.Conversion, "isImplicit" => Property.Implicit, "virtual" => Property.Virtual,
        "completeDefinition" => Property.Complete, "definitionData" => Property.Definition, "trivial" => Property.Trivial,
        "copyCtor" => Property.CopyCtor, "moveCtor" => Property.MoveCtor, "copyAssign" => Property.CopyAssign,
        "moveAssign" => Property.MoveAssign, "dtor" => Property.Destructor, _ => Property.None,
    };

    private enum Role { Other, Node, Children, Type, Constructor, Range, Location, Reference, Definition, SpecialMember }

    private enum Property
    {
        None, Inner, Id, Kind, Name, Type, QualType, Canonical, Location, Range, Begin, End, File, Offset, Token, Included,
        Spelling, Expansion, Presumed, Constructor, Referenced, Found, Member, OperatorNew, OperatorDelete, Value, Cast, Storage,
        Thread, Materialization, Extending, Linkage, Nrvo, Placement, Array, Conversion, Implicit, Virtual, Complete, Definition,
        Trivial, CopyCtor, MoveCtor, CopyAssign, MoveAssign, Destructor,
    }

    private struct Frame
    {
        internal Role Role;
        internal Property Property;
        internal string? Id, Kind, Name, Type, Canonical, Constructor, Scope, File, Found, Value, Cast, Storage, Materialization, Linkage;
        internal int Offset, TokenBytes;
        internal bool Included, Expanded, Trivial;
        internal ClangPoint Location, Begin, End;
        internal ClangReference? Reference, Operator;
        internal ClangFlags Flags;
        internal List<ClangNode>? Children;
    }
}

internal sealed record ClangPerformanceAst(ClangNode Unit, Dictionary<string, ClangDeclaration> Declarations, int Bytes);

internal readonly record struct ClangPoint(string? File, int Offset, int Bytes, bool Indirect)
{
    internal bool Valid => File is not null && Offset >= 0 && Bytes > 0;
}

[Flags]
internal enum ClangFlags
{
    None = 0, Nrvo = 1, Placement = 2, Array = 4, Thread = 8, Implicit = 16, Virtual = 32, Definition = 64,
    TrivialCopy = 128, TrivialMove = 256, TrivialCopyAssignment = 512, TrivialMoveAssignment = 1024, TrivialDestruction = 2048,
    FunctionTemplate = 4096,
}

internal sealed record ClangReference(string? Id, string? Kind, string? Name, string? Type);

internal sealed record ClangDeclaration(string QualifiedName, string Kind, string? Type, string? Owner, ClangPoint Location,
    bool InSdk, ClangFlags Flags, IReadOnlyList<string?> Parameters);

internal sealed record ClangNode(string Kind, string? Id, string? Name, string? Scope, string? Type, string? Canonical,
    string? Constructor, string? ValueCategory, string? Cast, string? Storage, string? Materialization, string? Linkage,
    ClangReference? Reference, string? Found, ClangReference? Operator, ClangFlags Flags, ClangPoint Location, ClangPoint Begin,
    ClangPoint End, IReadOnlyList<ClangNode> Children)
{
    internal string? ObjectType => Canonical ?? Type;
    internal bool Has(ClangFlags flag) => (Flags & flag) != 0;
}
