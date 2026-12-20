using System.Text.Json.Serialization;

namespace Owbm.Protocol;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(SnapshotEvent), "snapshot")]
[JsonDerivedType(typeof(TaskStartedEvent), "task_started")]
[JsonDerivedType(typeof(TaskStepChangedEvent), "task_step_changed")]
[JsonDerivedType(typeof(TaskLogBatchEvent), "task_log_batch")]
[JsonDerivedType(typeof(TaskFinishedEvent), "task_finished")]
[JsonDerivedType(typeof(ExternalBuildStatusEvent), "external_build_status")]
[JsonDerivedType(typeof(ExternalBuildLogBatchEvent), "external_build_log_batch")]
[JsonDerivedType(typeof(HostMetricsEvent), "host_metrics")]
[JsonDerivedType(typeof(WorkspaceChangedEvent), "workspace_changed")]
[JsonDerivedType(typeof(DaemonShuttingDownEvent), "daemon_shutting_down")]
public abstract record ServerEvent;

public sealed record SnapshotEvent(
    TaskSummary? ActiveTask,
    ExternalLockInfo? ExternalLock,
    IReadOnlyList<TaskSummary> UnackedRuns,
    HostMetricsDto HostMetrics) : ServerEvent;

public sealed record TaskStartedEvent(TaskSummary Task) : ServerEvent;

public sealed record TaskStepChangedEvent(
    string RunId,
    int StepIndex,
    string StepName,
    string Status,
    ulong DurationMs) : ServerEvent;

public sealed record TaskLogBatchEvent(
    string RunId,
    IReadOnlyList<LogEntryDto> Entries) : ServerEvent;

public sealed record TaskFinishedEvent(TaskSummary Task) : ServerEvent;

public sealed record ExternalBuildStatusEvent(ExternalLockInfo? Active) : ServerEvent;

public sealed record ExternalBuildLogBatchEvent(
    string TaskId,
    IReadOnlyList<string> Lines) : ServerEvent;

public sealed record HostMetricsEvent(HostMetricsDto Metrics) : ServerEvent;

public sealed record WorkspaceChangedEvent(string Reason) : ServerEvent;

public sealed record DaemonShuttingDownEvent(string Reason) : ServerEvent;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(PtyResizeMessage), "resize")]
[JsonDerivedType(typeof(PtyExitMessage), "exit")]
public abstract record PtyControlMessage;

public sealed record PtyResizeMessage(ushort Cols, ushort Rows) : PtyControlMessage;

public sealed record PtyExitMessage(int? Code) : PtyControlMessage;
