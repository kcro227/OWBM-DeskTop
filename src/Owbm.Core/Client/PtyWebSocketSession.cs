using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Owbm.Core.Terminal;
using Owbm.Protocol;

namespace Owbm.Core.Client;

public sealed class PtyWebSocketSession : IAsyncDisposable
{
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private ClientWebSocket? _ws;
    private CancellationTokenSource? _cts;
    private Task? _recvTask;

    public string PtyId { get; }
    public string WorkingDirectory { get; }
    public Vt100Emulator Emulator { get; }
    public bool IsOpen => _ws?.State == WebSocketState.Open;

    public event Action<int?>? Exited;
    public event Action<string>? ErrorOccurred;

    public PtyWebSocketSession(string ptyId, string cwd, int cols = 100, int rows = 26)
    {
        PtyId = ptyId;
        WorkingDirectory = cwd;
        Emulator = new Vt100Emulator(cols, rows);
    }

    public async Task ConnectAsync(string host, int port, string bearerToken, CancellationToken ct = default)
    {
        var uri = new Uri($"ws://{host}:{port}/api/v1/ws/pty/{Uri.EscapeDataString(PtyId)}");
        _ws = new ClientWebSocket();
        if (!string.IsNullOrWhiteSpace(bearerToken))
        {
            _ws.Options.SetRequestHeader("Authorization", $"Bearer {bearerToken}");
        }
        await _ws.ConnectAsync(uri, ct).ConfigureAwait(false);
        _cts = new CancellationTokenSource();
        _recvTask = Task.Run(() => ReceiveLoopAsync(_cts.Token));
    }

    public async Task SendInputAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct = default)
    {
        var ws = _ws;
        if (ws is null || ws.State != WebSocketState.Open || bytes.IsEmpty)
            return;

        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (ws.State == WebSocketState.Open)
                await ws.SendAsync(bytes, WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public Task SendTextAsync(string text, CancellationToken ct = default)
        => SendInputAsync(Encoding.UTF8.GetBytes(text), ct);

    public async Task ResizeAsync(ushort cols, ushort rows, CancellationToken ct = default)
    {
        Emulator.Resize(cols, rows);
        var ws = _ws;
        if (ws is null || ws.State != WebSocketState.Open)
            return;

        var json = JsonSerializer.Serialize<PtyControlMessage>(new PtyResizeMessage(cols, rows), OwbmJson.Options);
        var bytes = Encoding.UTF8.GetBytes(json);

        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (ws.State == WebSocketState.Open)
                await ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        var ws = _ws;
        if (ws is null) return;

        var buf = new byte[16 * 1024];
        using var textMs = new MemoryStream();
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var res = await ws.ReceiveAsync(buf, ct).ConfigureAwait(false);
                if (res.MessageType == WebSocketMessageType.Close)
                {
                    Exited?.Invoke(null);
                    break;
                }

                if (res.MessageType == WebSocketMessageType.Binary)
                {
                    if (res.Count > 0)
                        Emulator.Feed(buf.AsSpan(0, res.Count));
                }
                else if (res.MessageType == WebSocketMessageType.Text)
                {
                    textMs.Write(buf, 0, res.Count);
                    if (res.EndOfMessage)
                    {
                        var json = Encoding.UTF8.GetString(textMs.ToArray());
                        textMs.SetLength(0);
                        try
                        {
                            var ctrl = JsonSerializer.Deserialize<PtyControlMessage>(json, OwbmJson.Options);
                            if (ctrl is PtyExitMessage exit)
                            {
                                Emulator.FeedText($"\r\n[终端进程已退出，退出码: {exit.Code?.ToString() ?? "未知"}]\r\n");
                                Exited?.Invoke(exit.Code);
                                break;
                            }
                        }
                        catch { }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(ex.Message);
            Exited?.Invoke(null);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_cts is not null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            if (_ws is { State: WebSocketState.Open })
            {
                try
                {
                    await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "closed", CancellationToken.None).ConfigureAwait(false);
                }
                catch { }
            }
            if (_recvTask is not null)
            {
                try { await _recvTask.ConfigureAwait(false); } catch { }
            }
            _cts.Dispose();
            _cts = null;
        }
        _ws?.Dispose();
        _ws = null;
        _sendLock.Dispose();
    }
}
