using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Owbm.Protocol;

public sealed class OwbmApiException : Exception
{
    public HttpStatusCode StatusCode { get; }
    public string ErrorCode { get; }

    public OwbmApiException(HttpStatusCode statusCode, string errorCode, string message)
        : base(message)
    {
        StatusCode = statusCode;
        ErrorCode = errorCode;
    }
}

public sealed class OwbmApiClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsClient;

    public Uri BaseUri { get; }
    public string? BearerToken { get; set; }

    public OwbmApiClient(string baseUrl, string? bearerToken = null, HttpClient? httpClient = null)
    {
        BaseUri = new Uri(baseUrl.TrimEnd('/') + "/");
        BearerToken = bearerToken;
        _ownsClient = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    public void Dispose()
    {
        if (_ownsClient)
            _http.Dispose();
    }

    public Task<HealthResponse> GetHealthAsync(CancellationToken ct = default)
        => SendAsync<HealthResponse>(HttpMethod.Get, "api/v1/health", null, requiresAuth: false, ct);

    public Task<DaemonConfigDto> GetDaemonConfigAsync(CancellationToken ct = default)
        => SendAsync<DaemonConfigDto>(HttpMethod.Get, "api/v1/daemon/config", null, true, ct);

    public Task<DaemonConfigDto> UpdateDaemonConfigAsync(UpdateDaemonConfigRequest req, CancellationToken ct = default)
        => SendAsync<DaemonConfigDto>(HttpMethod.Patch, "api/v1/daemon/config", req, true, ct);

    public Task<ShutdownResponse> ShutdownDaemonAsync(ShutdownRequest req, CancellationToken ct = default)
        => SendAsync<ShutdownResponse>(HttpMethod.Post, "api/v1/daemon/shutdown", req, true, ct);

    public Task<HostMetricsDto> GetHostMetricsAsync(CancellationToken ct = default)
        => SendAsync<HostMetricsDto>(HttpMethod.Get, "api/v1/host/metrics", null, true, ct);

    public Task<StatusResponse> GetStatusAsync(CancellationToken ct = default)
        => SendAsync<StatusResponse>(HttpMethod.Get, "api/v1/status", null, true, ct);

    public Task<SimpleOkResponse> RefreshAsync(CancellationToken ct = default)
        => SendAsync<SimpleOkResponse>(HttpMethod.Post, "api/v1/refresh", null, true, ct);

    public Task<SourceTargetsResponse> GetSourceTargetsAsync(CancellationToken ct = default)
        => SendAsync<SourceTargetsResponse>(HttpMethod.Get, "api/v1/source-targets", null, true, ct);

    public Task<SimpleOkResponse> CreateSourceTargetAsync(CreateSourceTargetRequest req, CancellationToken ct = default)
        => SendAsync<SimpleOkResponse>(HttpMethod.Post, "api/v1/source-targets", req, true, ct);

    public Task<SimpleOkResponse> DeleteSourceTargetAsync(string name, bool removeSrc = true, CancellationToken ct = default)
        => SendAsync<SimpleOkResponse>(
            HttpMethod.Delete,
            $"api/v1/source-targets/{Uri.EscapeDataString(name)}?remove_src={(removeSrc ? "true" : "false")}",
            null,
            true,
            ct);

    public Task<SimpleOkResponse> SelectSourceTargetAsync(string name, CancellationToken ct = default)
        => SendAsync<SimpleOkResponse>(
            HttpMethod.Post,
            $"api/v1/source-targets/{Uri.EscapeDataString(name)}/select",
            null,
            true,
            ct);

    public Task<ExportManifestDto> ExportSourceTargetsAsync(string path, CancellationToken ct = default)
        => SendAsync<ExportManifestDto>(HttpMethod.Post, "api/v1/source-targets/export", new ExportImportRequest(path), true, ct);

    public async Task DownloadExportArchiveAsync(string format, string destinationFile, CancellationToken ct = default)
    {
        using var req = CreateRequest(
            HttpMethod.Get,
            $"api/v1/source-targets/export/archive?format={Uri.EscapeDataString(format)}",
            null,
            true);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);

        var dir = Path.GetDirectoryName(destinationFile);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dst = File.Create(destinationFile);
        await src.CopyToAsync(dst, ct).ConfigureAwait(false);
    }

    public Task<ImportPreviewResponse> PreviewImportSourceTargetsAsync(string path, CancellationToken ct = default)
        => SendAsync<ImportPreviewResponse>(HttpMethod.Post, "api/v1/source-targets/import/preview", new ExportImportRequest(path), true, ct);

    public async Task<ImportPreviewResponse> UploadPreviewImportSourceTargetsAsync(
        string fileName,
        byte[] archiveBytes,
        CancellationToken ct = default)
    {
        using var req = CreateRequest(
            HttpMethod.Post,
            $"api/v1/source-targets/import/upload-preview?filename={Uri.EscapeDataString(fileName)}",
            null,
            true);
        req.Content = new ByteArrayContent(archiveBytes);
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);
        var result = await resp.Content.ReadFromJsonAsync<ImportPreviewResponse>(OwbmJson.Options, ct).ConfigureAwait(false);
        return result ?? throw new InvalidOperationException("Empty JSON response from upload-preview");
    }

    public Task<ExportManifestDto> ImportSourceTargetsAsync(string path, CancellationToken ct = default)
        => SendAsync<ExportManifestDto>(HttpMethod.Post, "api/v1/source-targets/import", new ImportTargetsRequest(Path: path), true, ct);

    public Task<ExportManifestDto> ImportSourceTargetsAsync(ImportTargetsRequest req, CancellationToken ct = default)
        => SendAsync<ExportManifestDto>(HttpMethod.Post, "api/v1/source-targets/import", req, true, ct);

    public Task<DotConfigPreviewResponse> PreviewDotConfigAsync(string content, CancellationToken ct = default)
        => SendAsync<DotConfigPreviewResponse>(HttpMethod.Post, "api/v1/platforms/config/preview", new DotConfigPreviewRequest(content), true, ct);

    public Task<ImportDotConfigResponse> ImportDotConfigAsync(ImportDotConfigRequest req, CancellationToken ct = default)
        => SendAsync<ImportDotConfigResponse>(HttpMethod.Post, "api/v1/platforms/config/import", req, true, ct);

    public async Task<(string SuggestedFileName, string Content)> ExportDotConfigAsync(
        bool fromSource = true,
        string? targetPlatform = null,
        CancellationToken ct = default)
    {
        var qs = new List<string> { $"source={(fromSource ? "active" : "archive")}" };
        if (!string.IsNullOrWhiteSpace(targetPlatform))
            qs.Add($"target={Uri.EscapeDataString(targetPlatform)}");
        using var req = CreateRequest(HttpMethod.Get, $"api/v1/platforms/config/export?{string.Join("&", qs)}", null, true);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);
        var fname = resp.Content.Headers.ContentDisposition?.FileNameStar
            ?? resp.Content.Headers.ContentDisposition?.FileName?.Trim('"')
            ?? "openwrt.config";
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return (fname, text);
    }

    public Task<PlatformsResponse> GetPlatformsAsync(string? filter = null, bool archivedOnly = false, CancellationToken ct = default)
    {
        var qs = new List<string>();
        if (!string.IsNullOrWhiteSpace(filter))
            qs.Add($"filter={Uri.EscapeDataString(filter)}");
        if (archivedOnly)
            qs.Add("archived_only=true");
        var path = qs.Count > 0 ? $"api/v1/platforms?{string.Join("&", qs)}" : "api/v1/platforms";
        return SendAsync<PlatformsResponse>(HttpMethod.Get, path, null, true, ct);
    }

    public Task<PlatformUseResponse> UsePlatformAsync(PlatformUseRequest req, CancellationToken ct = default)
        => SendAsync<PlatformUseResponse>(HttpMethod.Post, "api/v1/platforms/use", req, true, ct);

    public Task<SimpleOkResponse> SavePlatformArchiveAsync(CancellationToken ct = default)
        => SendAsync<SimpleOkResponse>(HttpMethod.Post, "api/v1/platforms/save", null, true, ct);

    public Task<SimpleOkResponse> LoadPlatformArchiveAsync(PlatformLoadRequest? req = null, CancellationToken ct = default)
        => SendAsync<SimpleOkResponse>(HttpMethod.Post, "api/v1/platforms/load", req ?? new PlatformLoadRequest(), true, ct);

    public Task<BuildStagesResponse> GetBuildStagesAsync(CancellationToken ct = default)
        => SendAsync<BuildStagesResponse>(HttpMethod.Get, "api/v1/build/stages", null, true, ct);

    public Task<TaskSummary> RunBuildStageAsync(RunStageRequest req, CancellationToken ct = default)
        => SendAsync<TaskSummary>(HttpMethod.Post, "api/v1/build/stage", req, true, ct);

    public Task<TasksResponse> GetTasksAsync(CancellationToken ct = default)
        => SendAsync<TasksResponse>(HttpMethod.Get, "api/v1/tasks", null, true, ct);

    public Task<TaskSummary> GetTaskAsync(string runId, CancellationToken ct = default)
        => SendAsync<TaskSummary>(HttpMethod.Get, $"api/v1/tasks/{Uri.EscapeDataString(runId)}", null, true, ct);

    public Task<SimpleOkResponse> CancelTaskAsync(string runId, CancellationToken ct = default)
        => SendAsync<SimpleOkResponse>(HttpMethod.Post, $"api/v1/tasks/{Uri.EscapeDataString(runId)}/cancel", null, true, ct);

    public Task<TaskLogsResponse> GetTaskLogsAsync(string runId, ulong afterSeq = 0, int limit = 1000, CancellationToken ct = default)
        => SendAsync<TaskLogsResponse>(
            HttpMethod.Get,
            $"api/v1/tasks/{Uri.EscapeDataString(runId)}/logs?after_seq={afterSeq}&limit={limit}",
            null,
            true,
            ct);

    public Task<AckLogResponse> AckLogAsync(string runId, CancellationToken ct = default)
        => SendAsync<AckLogResponse>(HttpMethod.Post, $"api/v1/logs/{Uri.EscapeDataString(runId)}/ack", null, true, ct);

    public async Task<string> GetCliLogContentAsync(string runId, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Get, $"api/v1/cli-logs/{Uri.EscapeDataString(runId)}", null, true);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);
        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    public Task<AckLogResponse> DeleteCliLogAsync(string runId, CancellationToken ct = default)
        => SendAsync<AckLogResponse>(HttpMethod.Delete, $"api/v1/cli-logs/{Uri.EscapeDataString(runId)}", null, true, ct);

    public Task<ArtifactsResponse> GetArtifactsAsync(CancellationToken ct = default)
        => SendAsync<ArtifactsResponse>(HttpMethod.Get, "api/v1/artifacts", null, true, ct);

    public async Task<string?> DownloadArtifactToFileAsync(
        string artifactId,
        string destinationFile,
        IProgress<(long BytesRead, long? TotalBytes)>? progress = null,
        CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Get, $"api/v1/artifacts/{Uri.EscapeDataString(artifactId)}/download", null, true);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);

        var sha = resp.Headers.TryGetValues("x-owbm-sha256", out var vals) ? vals.FirstOrDefault() : null;
        var total = resp.Content.Headers.ContentLength;
        Directory.CreateDirectory(Path.GetDirectoryName(destinationFile)!);

        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dst = File.Create(destinationFile);
        var buf = new byte[64 * 1024];
        long readTotal = 0;
        int n;
        while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
            readTotal += n;
            progress?.Report((readTotal, total));
        }
        return sha;
    }

    public Task<CreatePtyResponse> CreatePtyAsync(CreatePtyRequest? req = null, CancellationToken ct = default)
        => SendAsync<CreatePtyResponse>(HttpMethod.Post, "api/v1/pty", req ?? new CreatePtyRequest(), true, ct);

    public Task<SimpleOkResponse> DeletePtyAsync(string ptyId, CancellationToken ct = default)
        => SendAsync<SimpleOkResponse>(HttpMethod.Delete, $"api/v1/pty/{Uri.EscapeDataString(ptyId)}", null, true, ct);

    // Kconfig Session Engine
    public Task<KconfigSessionInfoDto> OpenKconfigSessionAsync(bool forceReload = false, CancellationToken ct = default)
        => SendAsync<KconfigSessionInfoDto>(HttpMethod.Post, "api/v1/kconfig/session/open", new OpenKconfigSessionRequest(forceReload), true, ct);

    public Task<KconfigMenuContentDto> GetKconfigMenuAsync(string menuId, CancellationToken ct = default)
        => SendAsync<KconfigMenuContentDto>(HttpMethod.Get, $"api/v1/kconfig/menus/{Uri.EscapeDataString(menuId)}", null, true, ct);

    public Task<KconfigSearchResponse> SearchKconfigAsync(string query, int limit = 120, bool includeHidden = false, CancellationToken ct = default)
        => SendAsync<KconfigSearchResponse>(
            HttpMethod.Get,
            $"api/v1/kconfig/search?q={Uri.EscapeDataString(query)}&limit={limit}&include_hidden={(includeHidden ? "true" : "false")}",
            null,
            true,
            ct);

    public Task<KconfigSymbolDetailDto> GetKconfigSymbolAsync(string symbol, CancellationToken ct = default)
        => SendAsync<KconfigSymbolDetailDto>(HttpMethod.Get, $"api/v1/kconfig/symbols/{Uri.EscapeDataString(symbol)}", null, true, ct);

    public Task<KconfigChangeResponse> ToggleKconfigSymbolAsync(string symbol, CancellationToken ct = default)
        => SendAsync<KconfigChangeResponse>(HttpMethod.Post, "api/v1/kconfig/toggle", new KconfigToggleRequest(symbol), true, ct);

    public Task<KconfigChangeResponse> SetKconfigValueAsync(string symbol, string value, CancellationToken ct = default)
        => SendAsync<KconfigChangeResponse>(HttpMethod.Post, "api/v1/kconfig/set-value", new KconfigSetValueRequest(symbol, value), true, ct);

    public Task<KconfigSyncResponse> SyncKconfigOlddefconfigAsync(CancellationToken ct = default)
        => SendAsync<KconfigSyncResponse>(HttpMethod.Post, "api/v1/kconfig/sync-olddefconfig", null, true, ct);

    public Task<SimpleOkResponse> SaveKconfigArchiveAsync(CancellationToken ct = default)
        => SendAsync<SimpleOkResponse>(HttpMethod.Post, "api/v1/kconfig/save-archive", null, true, ct);

    public Task<SimpleOkResponse> DiscardKconfigChangesAsync(CancellationToken ct = default)
        => SendAsync<SimpleOkResponse>(HttpMethod.Post, "api/v1/kconfig/discard", null, true, ct);

    // Scripts & Pipelines
    public Task<ScriptsResponse> GetScriptsAsync(CancellationToken ct = default)
        => SendAsync<ScriptsResponse>(HttpMethod.Get, "api/v1/scripts", null, true, ct);

    public Task<ScriptContentDto> GetScriptContentAsync(string name, CancellationToken ct = default)
        => SendAsync<ScriptContentDto>(HttpMethod.Get, $"api/v1/scripts/{Uri.EscapeDataString(name)}", null, true, ct);

    public Task<CustomScriptDto> SaveScriptAsync(string name, string content, CancellationToken ct = default)
        => SendAsync<CustomScriptDto>(HttpMethod.Put, $"api/v1/scripts/{Uri.EscapeDataString(name)}", new SaveScriptRequest(content), true, ct);

    public Task<SimpleOkResponse> DeleteScriptAsync(string name, CancellationToken ct = default)
        => SendAsync<SimpleOkResponse>(HttpMethod.Delete, $"api/v1/scripts/{Uri.EscapeDataString(name)}", null, true, ct);

    public Task<TaskSummary> RunScriptAsync(string name, string args = "", CancellationToken ct = default)
        => SendAsync<TaskSummary>(HttpMethod.Post, $"api/v1/scripts/{Uri.EscapeDataString(name)}/run", new RunScriptRequest(args), true, ct);

    public Task<PipelineStoreDto> GetPipelinesAsync(CancellationToken ct = default)
        => SendAsync<PipelineStoreDto>(HttpMethod.Get, "api/v1/pipelines", null, true, ct);

    public Task<PipelineStoreDto> SavePipelinesAsync(PipelineStoreDto store, CancellationToken ct = default)
        => SendAsync<PipelineStoreDto>(HttpMethod.Put, "api/v1/pipelines", store, true, ct);

    public Task<PipelineTemplatesResponse> GetPipelineTemplatesAsync(CancellationToken ct = default)
        => SendAsync<PipelineTemplatesResponse>(HttpMethod.Get, "api/v1/pipelines/templates", null, true, ct);

    public Task<TaskSummary> RunPipelineAsync(string pipelineId, CancellationToken ct = default)
        => SendAsync<TaskSummary>(HttpMethod.Post, $"api/v1/pipelines/{Uri.EscapeDataString(pipelineId)}/run", null, true, ct);

    // Packages Center
    public Task<PackageFeedsResponse> GetPackageFeedsAsync(CancellationToken ct = default)
        => SendAsync<PackageFeedsResponse>(HttpMethod.Get, "api/v1/packages/feeds", null, true, ct);

    public Task<PackageFeedsResponse> AddPackageFeedAsync(AddPackageFeedRequest req, CancellationToken ct = default)
        => SendAsync<PackageFeedsResponse>(HttpMethod.Post, "api/v1/packages/feeds", req, true, ct);

    public Task<PackageFeedsResponse> SavePackageFeedsRawAsync(string content, CancellationToken ct = default)
        => SendAsync<PackageFeedsResponse>(HttpMethod.Put, "api/v1/packages/feeds/raw", new SaveRawTextRequest(content), true, ct);

    public Task<PackageFeedsResponse> DeletePackageFeedAsync(string name, CancellationToken ct = default)
        => SendAsync<PackageFeedsResponse>(HttpMethod.Delete, $"api/v1/packages/feeds/{Uri.EscapeDataString(name)}", null, true, ct);

    public Task<FeedUpdatesResponse> CheckFeedUpdatesAsync(IReadOnlyList<string>? names = null, CancellationToken ct = default)
        => SendAsync<FeedUpdatesResponse>(HttpMethod.Post, "api/v1/packages/feeds/check-updates", new CheckFeedUpdatesRequest(names), true, ct);

    public Task<TaskSummary> SyncFeedsAsync(IReadOnlyList<string>? names = null, CancellationToken ct = default)
        => SendAsync<TaskSummary>(HttpMethod.Post, "api/v1/packages/feeds/sync", new SyncFeedsRequest(names), true, ct);

    public Task<PackageListResponse> GetPackageListAsync(CancellationToken ct = default)
        => SendAsync<PackageListResponse>(HttpMethod.Get, "api/v1/packages/list", null, true, ct);

    public Task<PackageListResponse> SavePackageListAsync(SavePackageListRequest req, CancellationToken ct = default)
        => SendAsync<PackageListResponse>(HttpMethod.Put, "api/v1/packages/list", req, true, ct);

    public Task<PackageSyncCheckResponse> GetPackageSyncCheckAsync(CancellationToken ct = default)
        => SendAsync<PackageSyncCheckResponse>(HttpMethod.Get, "api/v1/packages/sync-check", null, true, ct);

    public Task<InstalledPackagesResponse> GetInstalledPackagesAsync(CancellationToken ct = default)
        => SendAsync<InstalledPackagesResponse>(HttpMethod.Get, "api/v1/packages/installed", null, true, ct);

    public Task<InstallPackagesResponse> InstallPackagesAsync(IReadOnlyList<string>? packages = null, CancellationToken ct = default)
        => SendAsync<InstallPackagesResponse>(HttpMethod.Post, "api/v1/packages/install", new InstallPackagesRequest(packages), true, ct);

    public Task<SimpleOkResponse> RemoveInstalledPackageAsync(string name, CancellationToken ct = default)
        => SendAsync<SimpleOkResponse>(HttpMethod.Delete, $"api/v1/packages/installed/{Uri.EscapeDataString(name)}", null, true, ct);

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativePath, object? body, bool requiresAuth)
    {
        var req = new HttpRequestMessage(method, new Uri(BaseUri, relativePath));
        if (requiresAuth && !string.IsNullOrWhiteSpace(BearerToken))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", BearerToken);
        }
        if (body is not null)
        {
            req.Content = JsonContent.Create(body, options: OwbmJson.Options);
        }
        return req;
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string relativePath, object? body, bool requiresAuth, CancellationToken ct)
    {
        using var req = CreateRequest(method, relativePath, body, requiresAuth);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp, ct).ConfigureAwait(false);
        var result = await resp.Content.ReadFromJsonAsync<T>(OwbmJson.Options, ct).ConfigureAwait(false);
        return result ?? throw new InvalidOperationException($"Empty JSON response from {relativePath}");
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode)
            return;

        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        try
        {
            var err = JsonSerializer.Deserialize<ApiError>(raw, OwbmJson.Options);
            if (err is not null && !string.IsNullOrWhiteSpace(err.Message))
                throw new OwbmApiException(resp.StatusCode, err.Code, err.Message);
        }
        catch (JsonException)
        {
            // Fall through to raw message
        }
        throw new OwbmApiException(
            resp.StatusCode,
            resp.StatusCode.ToString(),
            string.IsNullOrWhiteSpace(raw) ? $"HTTP {(int)resp.StatusCode}" : raw);
    }
}
