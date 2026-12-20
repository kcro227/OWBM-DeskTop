using System.Text.Json.Serialization;

namespace Owbm.Protocol;

[JsonConverter(typeof(JsonStringEnumConverter<PackageListStateDto>))]
public enum PackageListStateDto
{
    [JsonStringEnumMemberName("enabled")]
    Enabled,
    [JsonStringEnumMemberName("commented")]
    Commented,
    [JsonStringEnumMemberName("absent")]
    Absent
}

public sealed record FeedStatusDto(
    string Name,
    bool InFeedsConfig,
    string FeedType,
    string Url,
    string? ConfigRevision,
    bool DirExists,
    bool IsGit,
    string LocalBranch,
    string LocalCommit,
    string LocalShort,
    string LocalDate,
    string LocalSubject,
    string RemoteUrl,
    bool RemoteMismatch,
    int DirtyCount,
    bool InstalledInCustom,
    bool CustomOutdated,
    PackageListStateDto ListState);

public sealed record PackageFeedsResponse(
    string ConfigPath,
    string RawConfig,
    IReadOnlyList<FeedStatusDto> Feeds);

public sealed record AddPackageFeedRequest(
    string FeedType,
    string Name,
    string Url,
    string? Revision = null);

public sealed record SaveRawTextRequest(string Content);

public sealed record CheckFeedUpdatesRequest(IReadOnlyList<string>? Names = null);

[JsonConverter(typeof(JsonStringEnumConverter<FeedUpdateStatusDto>))]
public enum FeedUpdateStatusDto
{
    [JsonStringEnumMemberName("unchecked")]
    Unchecked,
    [JsonStringEnumMemberName("not_downloaded")]
    NotDownloaded,
    [JsonStringEnumMemberName("up_to_date")]
    UpToDate,
    [JsonStringEnumMemberName("update_available")]
    UpdateAvailable,
    [JsonStringEnumMemberName("error")]
    Error
}

public sealed record FeedUpdateResultDto(
    string Name,
    FeedUpdateStatusDto Status,
    string? LocalShort,
    string? RemoteShort,
    string? RemoteCommit,
    string? TargetRef,
    string? Error);

public sealed record FeedUpdatesResponse(IReadOnlyList<FeedUpdateResultDto> Results);

public sealed record SyncFeedsRequest(IReadOnlyList<string>? Names = null);

public sealed record PackageListEntryDto(
    int LineIdx,
    string Name,
    bool Enabled);

public sealed record PackageListResponse(
    string FilePath,
    string RawText,
    IReadOnlyList<PackageListEntryDto> Entries);

public sealed record SetPackageListItemRequest(string Package, bool Enable);

public sealed record SavePackageListRequest(
    string? RawText = null,
    int? ToggleLine = null,
    int? RemoveLine = null,
    SetPackageListItemRequest? SetPackage = null);

public sealed record PackageSyncCheckResponse(IReadOnlyList<string> Missing);

public sealed record InstalledCustomPkgDto(
    string Name,
    string Path,
    int FileCount,
    ulong MtimeSecs,
    string? SourceInPackages,
    bool Outdated,
    PackageListStateDto ListState);

public sealed record InstalledPackagesResponse(IReadOnlyList<InstalledCustomPkgDto> Items);

public sealed record InstallPackagesRequest(IReadOnlyList<string>? Packages = null);

public sealed record InstallPackagesResponse(
    IReadOnlyList<string> Installed,
    IReadOnlyList<string> Errors);
