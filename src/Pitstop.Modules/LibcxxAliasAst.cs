using System.Buffers;
using System.Globalization;
using System.Text.Json;

namespace Pitstop.Modules;

/// <summary>Reads the batch namespace and its using shadows without retaining the deserialized libc++ AST.</summary>
internal sealed class LibcxxAliasAst(string namespaceName, int aliasCount)
{
    private const int BufferSize = 256 * 1024;
    private const int OutputLimit = 112 * 1024 * 1024;
    private readonly AliasEvidence[] aliases = new AliasEvidence[aliasCount];
    private bool batch;
    private int alias = -1;
    private bool shadow;
    private bool inTarget;
    private string? kind;
    private string? signature;
    private Property property;

    internal async Task<AliasEvidence[]> ReadAsync(Stream stream, CancellationToken cancel)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            JsonReaderState state = new(new JsonReaderOptions { MaxDepth = 256, AllowMultipleValues = true });
            int unread = 0;
            int total = 0;
            while (true)
            {
                if (unread == BufferSize)
                {
                    throw new JsonException("Clang returned an oversized token while verifying libc++ exports.");
                }
                int read = await stream.ReadAsync(buffer.AsMemory(unread, BufferSize - unread), cancel).ConfigureAwait(false);
                total += read;
                if (total > OutputLimit)
                {
                    throw new JsonException("The Clang export AST exceeded the bounded read limit.");
                }
                int used = Read(buffer.AsSpan(0, unread + read), read == 0, ref state);
                if (read == 0)
                {
                    return aliases;
                }
                unread += read - used;
                buffer.AsSpan(used, unread).CopyTo(buffer);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private int Read(ReadOnlySpan<byte> bytes, bool final, ref JsonReaderState state)
    {
        Utf8JsonReader json = new(bytes, final, state);
        while (json.Read())
        {
            int depth = json.CurrentDepth;
            switch (json.TokenType)
            {
                case JsonTokenType.StartObject when depth == 0:
                    batch = false;
                    break;
                case JsonTokenType.StartObject when depth == 2:
                    alias = -1;
                    break;
                case JsonTokenType.StartObject when depth == 4:
                    shadow = false;
                    break;
                case JsonTokenType.StartObject when depth == 5:
                    inTarget = batch && shadow && alias >= 0 && property == Property.Target;
                    kind = signature = null;
                    break;
                case JsonTokenType.PropertyName when depth is 1 or 3 or 5 or 6 or 7:
                    property = json.ValueTextEquals("name"u8) ? Property.Name : json.ValueTextEquals("kind"u8) ? Property.Kind
                        : json.ValueTextEquals("target"u8) ? Property.Target : json.ValueTextEquals("qualType"u8) ? Property.Type : Property.Other;
                    break;
                case JsonTokenType.String when depth == 1 && property == Property.Name:
                    batch = json.ValueTextEquals(namespaceName);
                    break;
                case JsonTokenType.String when depth == 3 && batch && property == Property.Name:
                    string? name = json.GetString();
                    alias = name?.StartsWith("alias", StringComparison.Ordinal) == true
                        && int.TryParse(name.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out int index)
                        && index >= 0 && index < aliases.Length ? index : -1;
                    break;
                case JsonTokenType.String when depth == 5 && property == Property.Kind:
                    shadow = json.ValueTextEquals("UsingShadowDecl"u8);
                    break;
                case JsonTokenType.String when depth == 6 && inTarget && property == Property.Kind:
                    kind = json.GetString();
                    break;
                case JsonTokenType.String when depth == 7 && inTarget && property == Property.Type && json.ValueSpan.Length < 4096:
                    signature = json.GetString();
                    break;
                case JsonTokenType.EndObject when depth == 5 && inTarget:
                    inTarget = false;
                    if (kind is not null and not "UnresolvedUsingIfExistsDecl")
                    {
                        AliasEvidence other = aliases[alias];
                        aliases[alias] = other.Resolved ? new(true, other.Kind == kind ? kind : "UsingDecl", null) : new(true, kind, signature);
                    }
                    break;
            }
        }
        state = json.CurrentState;
        return checked((int)json.BytesConsumed);
    }

    internal readonly record struct AliasEvidence(bool Resolved, string? Kind, string? Signature);
    private enum Property { Other, Name, Kind, Target, Type }
}
