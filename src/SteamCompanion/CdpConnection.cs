using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace SteamCompanion;

internal sealed class CdpScriptException : Exception
{
    public CdpScriptException(string message) : base(message)
    {
    }
}

internal sealed class CdpProtocolException : Exception
{
    public CdpProtocolException(string message) : base(message)
    {
    }
}

/// <summary>A small Chrome DevTools Protocol client over a target's WebSocket.</summary>
internal sealed class CdpConnection : IAsyncDisposable
{
    private readonly ClientWebSocket _socket = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly CancellationTokenSource _receiveCts = new();
    private Task? _receiveTask;
    private int _nextId;
    private bool _disposed;

    public async Task ConnectAsync(Uri webSocketUri, CancellationToken cancellationToken)
    {
        _socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        await _socket.ConnectAsync(webSocketUri, cancellationToken).ConfigureAwait(false);
        _receiveTask = Task.Run(() => ReceiveLoopAsync(_receiveCts.Token));
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        Exception? failure = null;
        try
        {
            while (!cancellationToken.IsCancellationRequested && _socket.State == WebSocketState.Open)
            {
                var received = await _socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                message.Write(buffer, 0, received.Count);
                if (!received.EndOfMessage)
                {
                    continue;
                }

                var json = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                message.SetLength(0);
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                if (root.TryGetProperty("id", out var idElement) &&
                    idElement.TryGetInt32(out var id) &&
                    _pending.TryRemove(id, out var completion))
                {
                    completion.TrySetResult(root.Clone());
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            FailPending(failure ?? new IOException("Steam CDP WebSocket 已关闭。"));
        }
    }

    public async Task<JsonElement> EvaluateAsync(string expression, CancellationToken cancellationToken)
    {
        var result = await SendCommandAsync(
            "Runtime.evaluate",
            new Dictionary<string, object?>
            {
                ["expression"] = expression,
                ["returnByValue"] = true,
                ["awaitPromise"] = false,
            },
            cancellationToken).ConfigureAwait(false);

        if (result.TryGetProperty("exceptionDetails", out var exceptionDetails))
        {
            var message = "页面脚本执行失败";
            if (exceptionDetails.TryGetProperty("exception", out var exceptionObject) &&
                exceptionObject.TryGetProperty("description", out var description) &&
                description.ValueKind == JsonValueKind.String)
            {
                message = description.GetString() ?? message;
            }
            else if (exceptionDetails.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
            {
                message = text.GetString() ?? message;
            }

            throw new CdpScriptException(message);
        }

        if (result.TryGetProperty("result", out var remoteObject) &&
            remoteObject.TryGetProperty("value", out var value))
        {
            return value.Clone();
        }

        return default;
    }

    private async Task<JsonElement> SendCommandAsync(string method, object parameters, CancellationToken cancellationToken)
    {
        if (_socket.State != WebSocketState.Open)
        {
            throw new IOException("Steam CDP WebSocket 尚未连接。");
        }

        var id = Interlocked.Increment(ref _nextId);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _receiveCts.Token);
        using var registration = linked.Token.Register(() => completion.TrySetCanceled(linked.Token));
        try
        {
            var request = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["id"] = id,
                ["method"] = method,
                ["params"] = parameters,
            });
            var payload = Encoding.UTF8.GetBytes(request);
            await _sendGate.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                await _socket.SendAsync(payload, WebSocketMessageType.Text, true, linked.Token).ConfigureAwait(false);
            }
            finally
            {
                _sendGate.Release();
            }

            var response = await completion.Task.WaitAsync(linked.Token).ConfigureAwait(false);
            if (response.TryGetProperty("error", out var error))
            {
                throw new CdpProtocolException($"CDP {method}: {error}");
            }

            return response.GetProperty("result").Clone();
        }
        catch
        {
            _pending.TryRemove(id, out _);
            throw;
        }
    }

    private void FailPending(Exception exception)
    {
        foreach (var pair in _pending)
        {
            if (_pending.TryRemove(pair.Key, out var completion))
            {
                completion.TrySetException(exception);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _receiveCts.Cancel();
        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                using var closeTimeout = new CancellationTokenSource(500);
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", closeTimeout.Token).ConfigureAwait(false);
            }
        }
        catch
        {
            // The target can disappear at any time.
        }

        _socket.Dispose();
        _sendGate.Dispose();
        _receiveCts.Dispose();
        if (_receiveTask is not null)
        {
            try
            {
                await _receiveTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            catch
            {
                // Ignore shutdown races.
            }
        }
    }
}
