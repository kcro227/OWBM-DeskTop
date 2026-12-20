using System.Text;
using System.Text.Json;
using Owbm.Protocol;

namespace Owbm.Core.Logs;

public sealed record ArchivedRunRecord(
    string ProfileId,
    string RunId,
    string TaskKind,
    string Title,
    string Status,
    ulong StartedEpoch,
    ulong EndedEpoch,
    ulong DurationMs,
    int? ExitCode,
    bool Success,
    bool Interrupted,
    ulong LastArchivedSeq,
    int ErrorCount,
    int WarnCount,
    string OwbmTarget,
    string OwrtTarget,
    string LogFilePath,
    bool ServerAcked);

public sealed class ClientLogArchive
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();
    public string BaseDirectory { get; private set; }

    public ClientLogArchive(string baseDirectory)
    {
        BaseDirectory = baseDirectory;
    }

    public void UpdateBaseDirectory(string newDirectory)
    {
        lock (_gate)
        {
            BaseDirectory = newDirectory;
        }
    }

    public string GetRunDirectory(string profileId, string runId)
        => Path.Combine(BaseDirectory, SanitizeSegment(profileId), SanitizeSegment(runId));

    public ArchivedRunRecord? TryGetRecord(string profileId, string runId)
    {
        var metaPath = Path.Combine(GetRunDirectory(profileId, runId), "meta.json");
        if (!File.Exists(metaPath))
            return null;
        try
        {
            return JsonSerializer.Deserialize<ArchivedRunRecord>(File.ReadAllText(metaPath), JsonOpts);
        }
        catch
        {
            return null;
        }
    }

    public ArchivedRunRecord EnsureRunStarted(string profileId, TaskSummary task)
    {
        lock (_gate)
        {
            var dir = GetRunDirectory(profileId, task.RunId);
            Directory.CreateDirectory(dir);
            var logPath = Path.Combine(dir, "build.log");
            var existing = TryGetRecord(profileId, task.RunId);
            var rec = new ArchivedRunRecord(
                ProfileId: profileId,
                RunId: task.RunId,
                TaskKind: task.TaskKind,
                Title: task.Title,
                Status: task.Status,
                StartedEpoch: task.StartedEpoch,
                EndedEpoch: task.EndedEpoch,
                DurationMs: task.DurationMs,
                ExitCode: task.ExitCode,
                Success: task.Success,
                Interrupted: task.Interrupted,
                LastArchivedSeq: existing?.LastArchivedSeq ?? 0,
                ErrorCount: existing?.ErrorCount ?? 0,
                WarnCount: existing?.WarnCount ?? 0,
                OwbmTarget: task.OwbmTarget,
                OwrtTarget: task.OwrtTarget,
                LogFilePath: logPath,
                ServerAcked: existing?.ServerAcked ?? false);
            SaveRecordLocked(dir, rec);
            return rec;
        }
    }

    public ulong AppendEntries(string profileId, string runId, IReadOnlyList<LogEntryDto> entries)
    {
        if (entries.Count == 0)
            return TryGetRecord(profileId, runId)?.LastArchivedSeq ?? 0;

        lock (_gate)
        {
            var dir = GetRunDirectory(profileId, runId);
            Directory.CreateDirectory(dir);
            var logPath = Path.Combine(dir, "build.log");
            var existing = TryGetRecord(profileId, runId) ?? new ArchivedRunRecord(
                profileId, runId, "unknown", runId, "running",
                0, 0, 0, null, false, false, 0, 0, 0,
                string.Empty, string.Empty, logPath, false);

            var lastSeq = existing.LastArchivedSeq;
            var errCount = existing.ErrorCount;
            var warnCount = existing.WarnCount;
            var sb = new StringBuilder();

            foreach (var e in entries.OrderBy(x => x.Seq))
            {
                if (e.Seq <= lastSeq)
                    continue;
                lastSeq = e.Seq;
                if (e.Level == LogLevelDto.Error) errCount++;
                else if (e.Level == LogLevelDto.Warn) warnCount++;
                sb.AppendLine(e.Text);
            }

            if (sb.Length > 0)
            {
                File.AppendAllText(logPath, sb.ToString(), Encoding.UTF8);
                var updated = existing with
                {
                    LastArchivedSeq = lastSeq,
                    ErrorCount = errCount,
                    WarnCount = warnCount,
                    LogFilePath = logPath
                };
                SaveRecordLocked(dir, updated);
            }

            return lastSeq;
        }
    }

    /// <summary>
    /// Pull any missing log entries (after_seq) from server spool, finalize local Windows archive,
    /// and send POST /api/v1/logs/{run_id}/ack so owbmd immediately deletes server-side temporary spool.
    /// </summary>
    public async Task<ArchivedRunRecord> SyncAndAckCompletedRunAsync(
        OwbmApiClient api,
        string profileId,
        TaskSummary task,
        CancellationToken ct = default)
    {
        EnsureRunStarted(profileId, task);
        var lastSeq = TryGetRecord(profileId, task.RunId)?.LastArchivedSeq ?? 0;

        while (true)
        {
            TaskLogsResponse page;
            try
            {
                page = await api.GetTaskLogsAsync(task.RunId, afterSeq: lastSeq, limit: 2000, ct).ConfigureAwait(false);
            }
            catch (OwbmApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                break;
            }

            if (page.Entries.Count > 0)
            {
                lastSeq = AppendEntries(profileId, task.RunId, page.Entries);
            }

            if (!page.HasMore || page.Entries.Count == 0)
                break;
        }

        // ACK server to delete ephemeral spool once archived on Windows
        var acked = false;
        if (!string.Equals(task.Status, "running", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var ack = await api.AckLogAsync(task.RunId, ct).ConfigureAwait(false);
                acked = ack.Deleted || true;
            }
            catch
            {
                acked = false;
            }
        }

        lock (_gate)
        {
            var dir = GetRunDirectory(profileId, task.RunId);
            var existing = TryGetRecord(profileId, task.RunId);
            var logPath = Path.Combine(dir, "build.log");
            var finalRec = new ArchivedRunRecord(
                ProfileId: profileId,
                RunId: task.RunId,
                TaskKind: task.TaskKind,
                Title: task.Title,
                Status: task.Status,
                StartedEpoch: task.StartedEpoch,
                EndedEpoch: task.EndedEpoch,
                DurationMs: task.DurationMs,
                ExitCode: task.ExitCode,
                Success: task.Success,
                Interrupted: task.Interrupted,
                LastArchivedSeq: Math.Max(lastSeq, existing?.LastArchivedSeq ?? 0),
                ErrorCount: existing?.ErrorCount ?? 0,
                WarnCount: existing?.WarnCount ?? 0,
                OwbmTarget: task.OwbmTarget,
                OwrtTarget: task.OwrtTarget,
                LogFilePath: logPath,
                ServerAcked: acked);
            SaveRecordLocked(dir, finalRec);
            return finalRec;
        }
    }

    /// <summary>
    /// Pull a CLI `owbm build` log into Windows client archive and optionally prune server copy.
    /// </summary>
    public async Task<ArchivedRunRecord> ArchiveCliLogAsync(
        OwbmApiClient api,
        string profileId,
        CliBuildLogDto cliLog,
        bool deleteFromServer,
        CancellationToken ct = default)
    {
        var content = await api.GetCliLogContentAsync(cliLog.Id, ct).ConfigureAwait(false);
        var lines = content.Split('\n');
        int errs = 0, warns = 0;
        foreach (var l in lines)
        {
            var low = l.ToLowerInvariant();
            if (low.Contains("error:") || low.Contains("fatal:") || (low.Contains("make[") && low.Contains("***")))
                errs++;
            else if (low.Contains("warning:") || low.StartsWith("警告"))
                warns++;
        }

        ArchivedRunRecord rec;
        lock (_gate)
        {
            var dir = GetRunDirectory(profileId, cliLog.Id);
            Directory.CreateDirectory(dir);
            var logPath = Path.Combine(dir, "build.log");
            File.WriteAllText(logPath, content, Encoding.UTF8);
            rec = new ArchivedRunRecord(
                ProfileId: profileId,
                RunId: cliLog.Id,
                TaskKind: "cli_build",
                Title: $"CLI 构建 ({string.Join(" ", cliLog.Argv.Skip(2))})".Trim(),
                Status: cliLog.EndedEpoch == 0 ? "running" : cliLog.Success ? "succeeded" : cliLog.Interrupted ? "cancelled" : "failed",
                StartedEpoch: cliLog.StartedEpoch,
                EndedEpoch: cliLog.EndedEpoch,
                DurationMs: cliLog.DurationMs,
                ExitCode: cliLog.ExitCode,
                Success: cliLog.Success,
                Interrupted: cliLog.Interrupted,
                LastArchivedSeq: (ulong)lines.Length,
                ErrorCount: errs,
                WarnCount: warns,
                OwbmTarget: cliLog.OwbmTarget,
                OwrtTarget: cliLog.OwrtTarget,
                LogFilePath: logPath,
                ServerAcked: false);
            SaveRecordLocked(dir, rec);
        }

        if (deleteFromServer && cliLog.EndedEpoch > 0)
        {
            try
            {
                await api.DeleteCliLogAsync(cliLog.Id, ct).ConfigureAwait(false);
                lock (_gate)
                {
                    var dir = GetRunDirectory(profileId, cliLog.Id);
                    rec = rec with { ServerAcked = true };
                    SaveRecordLocked(dir, rec);
                }
            }
            catch
            {
                // Ignore if already pruned
            }
        }

        return rec;
    }

    public IReadOnlyList<ArchivedRunRecord> ListRuns(string? profileId = null)
    {
        var results = new List<ArchivedRunRecord>();
        try
        {
            if (!Directory.Exists(BaseDirectory))
                return results;

            var profileDirs = profileId is not null
                ? [Path.Combine(BaseDirectory, SanitizeSegment(profileId))]
                : Directory.GetDirectories(BaseDirectory);

            foreach (var pdir in profileDirs)
            {
                if (!Directory.Exists(pdir)) continue;
                foreach (var rdir in Directory.GetDirectories(pdir))
                {
                    var meta = Path.Combine(rdir, "meta.json");
                    if (!File.Exists(meta)) continue;
                    try
                    {
                        var rec = JsonSerializer.Deserialize<ArchivedRunRecord>(File.ReadAllText(meta), JsonOpts);
                        if (rec is not null) results.Add(rec);
                    }
                    catch { }
                }
            }
        }
        catch
        {
            return results;
        }

        return results
            .OrderByDescending(r => r.StartedEpoch)
            .ThenByDescending(r => r.RunId, StringComparer.Ordinal)
            .ToList();
    }

    public IReadOnlyList<string> ReadLogLines(string logFilePath, string? filterKeyword = null, string? levelFilter = null, int maxLines = 15000)
    {
        if (!File.Exists(logFilePath))
            return [];

        var matched = new List<string>();
        foreach (var line in File.ReadLines(logFilePath, Encoding.UTF8))
        {
            if (!string.IsNullOrEmpty(levelFilter) && !string.Equals(levelFilter, "all", StringComparison.OrdinalIgnoreCase))
            {
                var low = line.ToLowerInvariant();
                var isErr = low.Contains("error:") || low.Contains("fatal:") || (low.Contains("make[") && low.Contains("***"));
                var isWarn = low.Contains("warning:") || low.StartsWith("警告");
                if (levelFilter == "error" && !isErr) continue;
                if (levelFilter == "warn" && !isWarn && !isErr) continue;
            }
            if (!string.IsNullOrWhiteSpace(filterKeyword) &&
                !line.Contains(filterKeyword, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            matched.Add(line);
        }

        if (matched.Count > maxLines)
            return matched.GetRange(matched.Count - maxLines, maxLines);
        return matched;
    }

    public bool DeleteArchivedRun(string profileId, string runId)
    {
        lock (_gate)
        {
            var dir = GetRunDirectory(profileId, runId);
            if (!Directory.Exists(dir)) return false;
            Directory.Delete(dir, recursive: true);
            return true;
        }
    }

    private static void SaveRecordLocked(string dir, ArchivedRunRecord rec)
    {
        var json = JsonSerializer.Serialize(rec, JsonOpts);
        File.WriteAllText(Path.Combine(dir, "meta.json"), json, Encoding.UTF8);
    }

    private static string SanitizeSegment(string s)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(s.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(clean) ? "default" : clean;
    }
}
