using System.Text.Json.Serialization;

namespace Owbm.Protocol;

public sealed record ApiError(string Code, string Message);

[JsonConverter(typeof(JsonStringEnumConverter<ShutdownMode>))]
public enum ShutdownMode
{
    [JsonStringEnumMemberName("immediate")]
    Immediate,
    [JsonStringEnumMemberName("after_active_task")]
    AfterActiveTask
}

[JsonConverter(typeof(JsonStringEnumConverter<SwitchDecisionDto>))]
public enum SwitchDecisionDto
{
    [JsonStringEnumMemberName("save")]
    Save,
    [JsonStringEnumMemberName("discard")]
    Discard,
    [JsonStringEnumMemberName("cancel")]
    Cancel
}

[JsonConverter(typeof(JsonStringEnumConverter<BuildStageKind>))]
public enum BuildStageKind
{
    [JsonStringEnumMemberName("source_init")]
    SourceInit,
    [JsonStringEnumMemberName("source_update")]
    SourceUpdate,
    [JsonStringEnumMemberName("source_reclone")]
    SourceReclone,
    [JsonStringEnumMemberName("feeds")]
    Feeds,
    [JsonStringEnumMemberName("defconfig")]
    Defconfig,
    [JsonStringEnumMemberName("download")]
    Download,
    [JsonStringEnumMemberName("compile")]
    Compile
}

[JsonConverter(typeof(JsonStringEnumConverter<LogStreamDto>))]
public enum LogStreamDto
{
    [JsonStringEnumMemberName("stdout")]
    Stdout,
    [JsonStringEnumMemberName("stderr")]
    Stderr,
    [JsonStringEnumMemberName("system")]
    System
}

[JsonConverter(typeof(JsonStringEnumConverter<LogLevelDto>))]
public enum LogLevelDto
{
    [JsonStringEnumMemberName("info")]
    Info,
    [JsonStringEnumMemberName("warn")]
    Warn,
    [JsonStringEnumMemberName("error")]
    Error
}

public sealed record ExternalLockInfo(
    int Pid,
    string Owner,
    string Kind,
    string? TaskId,
    ulong StartedEpoch,
    string? LogPath,
    string Cmdline);

public sealed record TaskSummary(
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
    ulong FinalSeq,
    ulong TotalBytes,
    bool Truncated,
    string OwbmTarget,
    string OwrtTarget);

public sealed record HealthResponse(
    string ServerVersion,
    string ProtocolVersion,
    string MinClientVersion,
    string WorkspaceRoot,
    string WorkspaceHash,
    bool ManagedByClient,
    uint Pid,
    ulong UptimeSecs,
    TaskSummary? ActiveTask,
    ExternalLockInfo? ExternalLock,
    int UnackedLogCount);

public sealed record DaemonConfigDto(
    ulong IdleTimeoutSecs,
    int MaxUnackedRuns,
    ulong MaxTotalSpoolBytes,
    ulong MaxSingleRunBytes);

public sealed record UpdateDaemonConfigRequest(
    ulong? IdleTimeoutSecs = null,
    int? MaxUnackedRuns = null,
    ulong? MaxTotalSpoolBytes = null);

public sealed record ShutdownRequest(
    ShutdownMode Mode,
    bool ForceEvenIfUnmanaged = false);

public sealed record ShutdownResponse(
    bool Scheduled,
    ShutdownMode Mode,
    string Message);

public sealed record HostMetricsDto(
    float CpuPercent,
    int CpuCores,
    ulong MemUsedMb,
    ulong MemTotalMb,
    ulong SwapUsedMb,
    ulong SwapTotalMb,
    ulong ZramUsedMb,
    ulong ZramTotalMb,
    double DiskFreeGb,
    double DiskTotalGb,
    float LoadAvg1m);

public sealed record GitSummaryDto(
    bool IsGitRepo,
    string Branch,
    string HeadShort,
    string HeadFull,
    int DirtyFiles);

public sealed record StatusResponse(
    string WorkspaceRoot,
    string OwbmTarget,
    string OwrtTarget,
    string SrcDir,
    bool SrcExists,
    string SrcConfig,
    bool SrcConfigExists,
    string ArchiveConfig,
    bool ArchiveConfigExists,
    bool Dirty,
    string FirmwarePath,
    ulong? FirmwareTimeEpoch,
    int ArchivedPlatformCount,
    int TotalPlatformCount,
    int CustomScriptCount,
    int PipelineCount,
    GitSummaryDto SourceGit,
    TaskSummary? ActiveTask,
    ExternalLockInfo? ExternalLock,
    IReadOnlyList<TaskSummary> UnackedRuns);

public sealed record SourceConfigDto(string Url, string Revision);

public sealed record SourceTargetDto(
    string Name,
    bool IsCurrent,
    bool IsTemplate,
    bool HasSourceDir,
    SourceConfigDto? SourceConfig,
    int ArchivedPlatformCount,
    GitSummaryDto? SourceGit);

public sealed record SourceTargetsResponse(
    string? Current,
    IReadOnlyList<SourceTargetDto> Items);

public sealed record CreateSourceTargetRequest(
    string Name,
    SourceConfigDto? SourceConfig = null);

public sealed record ExportImportRequest(string Path);

[JsonConverter(typeof(JsonStringEnumConverter<FeedsConflictModeDto>))]
public enum FeedsConflictModeDto
{
    [JsonStringEnumMemberName("merge")]
    Merge,
    [JsonStringEnumMemberName("overwrite")]
    Overwrite
}

[JsonConverter(typeof(JsonStringEnumConverter<TargetConflictModeDto>))]
public enum TargetConflictModeDto
{
    [JsonStringEnumMemberName("overwrite")]
    Overwrite,
    [JsonStringEnumMemberName("merge")]
    Merge,
    [JsonStringEnumMemberName("skip")]
    Skip
}

public sealed record ImportTargetPreviewDto(
    string Name,
    bool ExistsLocally,
    bool HasSourceJson,
    string SourceUrl,
    string SourceRevision,
    IReadOnlyList<string> ArchivedPlatforms,
    IReadOnlyList<string> CustomScripts,
    bool HasPipelines,
    int PatchCount);

public sealed record ImportPreviewResponse(
    uint Version,
    string SourceKind,
    string ResolvedPath,
    string? UploadId,
    bool HasFeedsConfig,
    int FeedsCount,
    int NewFeedsCount,
    bool FeedsDiffers,
    IReadOnlyList<ImportTargetPreviewDto> Targets);

public sealed record ImportTargetsRequest(
    string? Path = null,
    string? UploadId = null,
    IReadOnlyList<string>? Targets = null,
    bool ImportFeeds = true,
    FeedsConflictModeDto? FeedsMode = null,
    TargetConflictModeDto? TargetConflict = null,
    string? SelectTarget = null);

public sealed record ExportManifestDto(
    uint Version,
    string PackageConfig,
    IReadOnlyList<string> Targets,
    IReadOnlyList<string>? SkippedTargets = null,
    bool FeedsImported = false,
    int FeedsAddedCount = 0,
    int NormalizedScripts = 0,
    string? SelectedTarget = null,
    string? ResolvedPath = null,
    string? Message = null);

public sealed record DotConfigPreviewRequest(string Content);

public sealed record DotConfigPreviewResponse(
    int LineCount,
    int EnabledYCount,
    int ModuleMCount,
    string? DetectedPlatform,
    string CurrentOwbmTarget,
    string? CurrentPlatform,
    bool ArchiveExists,
    bool IsValidConfig,
    IReadOnlyList<string> Warnings);

public sealed record ImportDotConfigRequest(
    string Content,
    string? TargetPlatform = null,
    bool ApplyToSrc = true,
    bool SaveArchive = true);

public sealed record ImportDotConfigResponse(
    bool Ok,
    string OwbmTarget,
    string Platform,
    bool AppliedToSrc,
    bool SavedArchive,
    string Message);

public sealed record SimpleOkResponse(bool Ok, string Message);

public sealed record PlatformDto(
    string Id,
    string Board,
    string? Subtarget,
    bool Archived,
    bool IsCurrent);

public sealed record PlatformsResponse(
    string OwbmTarget,
    string? CurrentPlatform,
    int TotalCount,
    int ArchivedCount,
    IReadOnlyList<PlatformDto> Items);

public sealed record PlatformUseRequest(
    string Target,
    SwitchDecisionDto? Decision = null);

public sealed record PlatformUseResponse(
    string Outcome,
    string? BackupPath,
    string Message);

public sealed record PlatformLoadRequest(
    string? Target = null,
    SwitchDecisionDto? Decision = null);

public sealed record BuildStagesResponse(
    string OwbmTarget,
    string OwrtTarget,
    string SrcDir,
    bool SourceExists,
    SourceConfigDto? SourceConfig,
    bool FeedsReady,
    bool ConfigExists,
    bool ConfigDirty,
    int DlFileCount,
    int DlTinyCount,
    IReadOnlyList<string> DlTinyFiles,
    string? LatestFirmware);

public sealed record RunStageRequest(
    BuildStageKind Stage,
    IReadOnlyList<string>? ExtraArgs = null,
    bool RunHooks = true);

public sealed record CliBuildLogDto(
    string Id,
    string StartedAt,
    ulong StartedEpoch,
    ulong EndedEpoch,
    ulong DurationMs,
    string OwbmTarget,
    string OwrtTarget,
    int? ExitCode,
    bool Success,
    bool Interrupted,
    IReadOnlyList<string> Argv,
    string LogFile);

public sealed record TasksResponse(
    TaskSummary? Active,
    IReadOnlyList<TaskSummary> Unacked,
    IReadOnlyList<CliBuildLogDto> CliLogs);

public sealed record LogEntryDto(
    ulong Seq,
    ulong TsMs,
    LogStreamDto Stream,
    LogLevelDto Level,
    string Text);

public sealed record TaskLogsResponse(
    string RunId,
    IReadOnlyList<LogEntryDto> Entries,
    bool HasMore,
    ulong FinalSeq);

public sealed record AckLogResponse(string RunId, bool Deleted);

public sealed record ArtifactDto(
    string Id,
    string FileName,
    string FullPath,
    ulong SizeBytes,
    ulong ModifiedEpoch,
    string Sha256,
    string OwbmTarget,
    string OwrtTarget);

public sealed record ArtifactsResponse(IReadOnlyList<ArtifactDto> Items);

public sealed record CreatePtyRequest(
    string? CwdMode = null,
    ushort? Cols = null,
    ushort? Rows = null);

public sealed record CreatePtyResponse(string PtyId, string Cwd);
