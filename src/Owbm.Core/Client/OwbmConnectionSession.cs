using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Owbm.Core.Bootstrap;
using Owbm.Core.Logs;
using Owbm.Core.Settings;
using Owbm.Protocol;

namespace Owbm.Core.Client;

public enum ConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
    Error
}

public sealed class OwbmConnectionSession : IAsyncDisposable
{
    private readonly WslBootstrapper _bootstrapper = new();
    private CancellationTokenSource? _wsCts;
    private Task? _wsLoopTask;

    public ConnectionProfile? CurrentProfile { get; private set; }
    public string? CurrentToken { get; private set; }
    public HealthResponse? ServerHealth { get; private set; }
    public OwbmApiClient? Api { get; private set; }
    public ConnectionState State { get; private set; } = ConnectionState.Disconnected;
    public ClientLogArchive LogArchive { get; }

    public event Action<ConnectionState, string>? ConnectionStateChanged;
    public event Action<ServerEvent>? ServerEventReceived;
    public event Action<ArchivedRunRecord>? RunArchived;

    public OwbmConnectionSession(ClientLogArchive logArchive)
    {
        LogArchive = logArchive;
    }

    public async Task ConnectAsync(
        ConnectionProfile profile,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        await DisconnectAsync().ConfigureAwait(false);
        CurrentProfile = profile;
        SetState(ConnectionState.Connecting, $"正在连接 {profile.Name} …");

        try
        {
            var boot = await _bootstrapper.EnsureConnectedAsync(profile, progress, ct).ConfigureAwait(false);
            ServerHealth = boot.Health;
            CurrentToken = boot.BearerToken;
            Api = new OwbmApiClient(profile.BaseUrl, boot.BearerToken);
            SetState(
                ConnectionState.Connected,
                boot.WasAutoStarted
                    ? $"已自动拉起并连接 {profile.Name} (owbmd v{boot.Health.ServerVersion})"
                    : $"已连接 {profile.Name} (owbmd v{boot.Health.ServerVersion})");

            _wsCts = new CancellationTokenSource();
            _wsLoopTask = Task.Run(() => RunWebSocketLoopAsync(profile, boot.BearerToken, _wsCts.Token));
        }
        catch (Exception ex)
        {
            SetState(ConnectionState.Error, ex.Message);
            throw;
        }
    }

    public async Task DisconnectAsync()
    {
        if (_wsCts is not null)
        {
            await _wsCts.CancelAsync().ConfigureAwait(false);
            if (_wsLoopTask is not null)
            {
                try { await _wsLoopTask.ConfigureAwait(false); } catch { }
            }
            _wsCts.Dispose();
            _wsCts = null;
            _wsLoopTask = null;
        }
        Api?.Dispose();
        Api = null;
        CurrentToken = null;
        ServerHealth = null;
        SetState(ConnectionState.Disconnected, "未连接");
    }

    private async Task RunWebSocketLoopAsync(ConnectionProfile profile, string token, CancellationToken ct)
    {
        var wsUri = new Uri($"ws://{profile.Host}:{profile.Port}/api/v1/ws/events");
        var retryDelayMs = 1000;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var ws = new ClientWebSocket();
                ws.Options.SetRequestHeader("Authorization", $"Bearer {token}");
                await ws.ConnectAsync(wsUri, ct).ConfigureAwait(false);
                retryDelayMs = 1000;
                SetState(ConnectionState.Connected, $"已连接 {profile.Name}");

                var buffer = new byte[32 * 1024];
                using var ms = new MemoryStream();
                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    ms.SetLength(0);
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                        if (result.MessageType == WebSocketMessageType.Close)
                            break;
                        ms.Write(buffer, 0, result.Count);
                    } while (!result.EndOfMessage);

                    if (result.MessageType == WebSocketMessageType.Close)
                        break;

                    if (result.MessageType == WebSocketMessageType.Text)
                    {
                        var json = Encoding.UTF8.GetString(ms.ToArray());
                        var ev = JsonSerializer.Deserialize<ServerEvent>(json, OwbmJson.Options);
                        if (ev is not null)
                        {
                            HandleServerEventInternal(profile, ev, ct);
                            ServerEventReceived?.Invoke(ev);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                SetState(ConnectionState.Reconnecting, $"连接断开，正在重连（{ex.Message}）…");
                try
                {
                    await Task.Delay(retryDelayMs, ct).ConfigureAwait(false);
                    retryDelayMs = Math.Min(retryDelayMs * 2, 8000);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private void HandleServerEventInternal(ConnectionProfile profile, ServerEvent ev, CancellationToken ct)
    {
        switch (ev)
        {
            case SnapshotEvent snap:
                if (snap.ActiveTask is not null)
                {
                    LogArchive.EnsureRunStarted(profile.Id, snap.ActiveTask);
                    // Catch up any entries missed while disconnected
                    _ = Task.Run(async () =>
                    {
                        if (Api is null) return;
                        var lastSeq = LogArchive.TryGetRecord(profile.Id, snap.ActiveTask.RunId)?.LastArchivedSeq ?? 0;
                        try
                        {
                            var page = await Api.GetTaskLogsAsync(snap.ActiveTask.RunId, afterSeq: lastSeq, limit: 2000, ct).ConfigureAwait(false);
                            if (page.Entries.Count > 0)
                            {
                                LogArchive.AppendEntries(profile.Id, snap.ActiveTask.RunId, page.Entries);
                                ServerEventReceived?.Invoke(new TaskLogBatchEvent(snap.ActiveTask.RunId, page.Entries));
                            }
                        }
                        catch { }
                    }, ct);
                }
                foreach (var unacked in snap.UnackedRuns)
                {
                    _ = Task.Run(async () =>
                    {
                        if (Api is null) return;
                        try
                        {
                            var rec = await LogArchive.SyncAndAckCompletedRunAsync(Api, profile.Id, unacked, ct).ConfigureAwait(false);
                            RunArchived?.Invoke(rec);
                        }
                        catch { }
                    }, ct);
                }
                break;

            case TaskStartedEvent started:
                LogArchive.EnsureRunStarted(profile.Id, started.Task);
                break;

            case TaskLogBatchEvent batch:
                LogArchive.AppendEntries(profile.Id, batch.RunId, batch.Entries);
                break;

            case TaskFinishedEvent finished:
                _ = Task.Run(async () =>
                {
                    if (Api is null) return;
                    try
                    {
                        var rec = await LogArchive.SyncAndAckCompletedRunAsync(Api, profile.Id, finished.Task, ct).ConfigureAwait(false);
                        RunArchived?.Invoke(rec);
                    }
                    catch { }
                }, ct);
                break;
        }
    }

    private void SetState(ConnectionState state, string message)
    {
        State = state;
        ConnectionStateChanged?.Invoke(state, message);
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
    }
}
