using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Pitstop.Core;

namespace Pitstop.App.Agents;

internal sealed class CodexTransport : IAsyncDisposable
{
    private const int MaxLine = 4 * 1024 * 1024;
    private readonly Process process;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim writer = new(1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> pending = new();
    private readonly Task reader;
    private readonly Task errors;
    private int closed;
    private long nextRequest;

    private CodexTransport(Process process, Action<string, JsonElement, JsonElement?> receive)
    {
        this.process = process;
        // These readers last for the life of the provider. Only individual requests hold IDE work.
        reader = BackgroundWork.Unheld(() => ReadAsync(receive));
        errors = BackgroundWork.Unheld(DrainErrorsAsync);
    }

    public static async Task<CodexTransport> OpenAsync(string program, string cwd, IReadOnlyList<string> configuration,
        Action<string, JsonElement, JsonElement?> receive, CancellationToken cancel, IReadOnlyDictionary<string, string>? environment = null)
    {
        cancel.ThrowIfCancellationRequested();
        ProcessStartInfo start = ChildProcesses.WithoutLoggedArguments(ChildProcesses.Command(program,
            ["app-server", "--listen", "stdio://", .. configuration], cwd), "Codex App Server");
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        ChildProcesses.WithVariables(start, environment);
        Process process = await ChildProcesses.StartAsync(start).ConfigureAwait(false);
        CodexTransport connection = new(process, receive);
        try
        {
            JsonElement initialized = await connection.RequestAsync("initialize",
                new { clientInfo = new { name = "pitstop", title = "Pitstop", version = "1.0" } }, cancel).ConfigureAwait(false);
            if (JsonMembers.Text(initialized, "userAgent") is null)
            {
                throw new IOException("The executable does not expose a compatible Codex App Server protocol.");
            }
            await connection.SendAsync(new { method = "initialized" }, cancel).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<JsonElement> RequestAsync(string method, object parameters, CancellationToken cancel)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(45));
        long id = Interlocked.Increment(ref nextRequest);
        TaskCompletionSource<JsonElement> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (pending.Count >= 32 || !pending.TryAdd(id, answer))
        {
            throw new IOException("Too many Codex requests are pending.");
        }
        try
        {
            await SendAsync(new { id, method, @params = parameters }, limit.Token).ConfigureAwait(false);
            return await answer.Task.WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new IOException(lifetime.IsCancellationRequested ? "Codex App Server disconnected." : "Codex did not answer the request in time.");
        }
        finally
        {
            pending.TryRemove(id, out _);
        }
    }

    public Task RespondAsync(JsonElement id, object result, CancellationToken cancel) => SendAsync(new { id, result }, cancel);

    public Task UnsupportedAsync(JsonElement id, CancellationToken cancel) =>
        SendAsync(new { id, error = new { code = -32601, message = "This request is not supported by Pitstop." } }, cancel);

    private async Task SendAsync(object data, CancellationToken cancel)
    {
        string line = JsonSerializer.Serialize(data);
        if (line.Length > MaxLine)
        {
            throw new IOException("The Codex request exceeds the transport limit.");
        }
        await writer.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            StreamWriter input = ChildProcesses.Input(process);
            await input.WriteLineAsync(line.AsMemory(), cancel).ConfigureAwait(false);
            await input.FlushAsync(cancel).ConfigureAwait(false);
        }
        finally
        {
            writer.Release();
        }
    }

    private async Task ReadAsync(Action<string, JsonElement, JsonElement?> receive)
    {
        string disposition = "Codex App Server disconnected.";
        try
        {
            TextReader output = ChildProcesses.Output(process);
            char[] buffer = new char[4096];
            StringBuilder line = new();
            while (await output.ReadAsync(buffer.AsMemory(), lifetime.Token).ConfigureAwait(false) is > 0 and int length)
            {
                int start = 0;
                while (start < length)
                {
                    int end = Array.IndexOf(buffer, '\n', start, length - start);
                    int count = (end < 0 ? length : end) - start;
                    if (line.Length + count > MaxLine)
                    {
                        throw new IOException("A Codex protocol message exceeded its size limit.");
                    }
                    line.Append(buffer, start, count);
                    if (end < 0)
                    {
                        break;
                    }
                    if (line.Length > 0)
                    {
                        Dispatch(line.ToString(), receive);
                        line.Clear();
                    }
                    start = end + 1;
                }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (JsonException)
        {
            disposition = "Codex sent malformed JSON on its protocol stream.";
        }
        catch (IOException issue)
        {
            disposition = issue.Message;
        }
        finally
        {
            bool expected = Volatile.Read(ref closed) != 0;
            foreach (TaskCompletionSource<JsonElement> request in pending.Values)
            {
                request.TrySetException(new IOException(disposition));
            }
            if (!expected)
            {
                lifetime.Cancel();
                receive("pitstop/disconnected", JsonSerializer.SerializeToElement(new { message = disposition }), null);
                ChildProcesses.Kill(process);
            }
        }
    }

    private void Dispatch(string line, Action<string, JsonElement, JsonElement?> receive)
    {
        using JsonDocument json = JsonDocument.Parse(line);
        JsonElement message = json.RootElement;
        JsonElement? id = JsonMembers.Value(message, "id");
        if (JsonMembers.Text(message, "method") is { } method)
        {
            receive(method, JsonMembers.Value(message, "params")?.Clone() ?? default, id?.Clone());
        }
        else if (id is { ValueKind: JsonValueKind.Number } number && number.TryGetInt64(out long key) && pending.TryGetValue(key, out TaskCompletionSource<JsonElement>? answer))
        {
            if (JsonMembers.Object(message, "error") is { } error)
            {
                string code = JsonMembers.Number(error, "code")?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown";
                answer.TrySetException(new IOException($"Codex declined the protocol request ({code})."));
            }
            else if (JsonMembers.Value(message, "result") is { } value)
            {
                answer.TrySetResult(value.Clone());
            }
            else
            {
                answer.TrySetException(new IOException("Codex did not return a protocol result."));
            }
        }
    }

    private async Task DrainErrorsAsync()
    {
        // Raw stderr may include shell or account data. Drain it without recording it in IDE logs.
        try
        {
            TextReader stderr = ChildProcesses.Errors(process);
            char[] buffer = new char[4096];
            while (await stderr.ReadAsync(buffer.AsMemory(), lifetime.Token).ConfigureAwait(false) > 0) { }
        }
        catch (Exception error) when (error is IOException or OperationCanceledException) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref closed, 1) != 0)
        {
            return;
        }
        lifetime.Cancel();
        ChildProcesses.Kill(process);
        await Task.WhenAll(reader, errors, process.WaitForExitAsync()).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        process.Dispose();
    }
}
