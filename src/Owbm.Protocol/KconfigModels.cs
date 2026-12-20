namespace Owbm.Protocol;

public sealed record OpenKconfigSessionRequest(bool ForceReload = false);

public sealed record KconfigBreadcrumbDto(string MenuId, string Title);

public sealed record KconfigMenuNodeDto(
    string MenuId,
    string? ParentId,
    string Title,
    IReadOnlyList<string> Path,
    bool IsChoice,
    int VisibleItemCount,
    int EnabledItemCount,
    bool HasChildren);

public sealed record KconfigItemDto(
    string Symbol,
    string Prompt,
    string Kind,
    string Value,
    string Tri,
    string Badge,
    bool Visible,
    bool Locked,
    string? LockReason,
    bool IsChoiceMember,
    string? ChoiceTitle,
    bool ChoiceOptional,
    string MinTri,
    string MaxTri,
    string MenuId,
    IReadOnlyList<string> MenuPath);

public sealed record KconfigSessionInfoDto(
    string OwbmTarget,
    string OwrtTarget,
    int TotalItems,
    int VisibleItems,
    int TotalMenus,
    bool Dirty,
    IReadOnlyList<KconfigMenuNodeDto> RootMenus,
    IReadOnlyList<KconfigItemDto> RootItems);

public sealed record KconfigMenuContentDto(
    string MenuId,
    string Title,
    IReadOnlyList<KconfigBreadcrumbDto> Breadcrumbs,
    IReadOnlyList<KconfigMenuNodeDto> Submenus,
    IReadOnlyList<KconfigItemDto> Items);

public sealed record KconfigSearchResponse(
    string Query,
    int TotalMatches,
    IReadOnlyList<KconfigItemDto> Items);

public sealed record KconfigSymbolRefDto(
    string Symbol,
    string Prompt,
    string Tri,
    string MenuId,
    IReadOnlyList<string> MenuPath,
    string? Contrib);

public sealed record KconfigSymbolDetailDto(
    KconfigItemDto Item,
    string Help,
    string DependsText,
    string DefaultText,
    long? RangeMin,
    long? RangeMax,
    IReadOnlyList<KconfigSymbolRefDto> Selects,
    IReadOnlyList<KconfigSymbolRefDto> ActiveSelectors,
    IReadOnlyList<KconfigSymbolRefDto> ActiveImpliers,
    IReadOnlyList<KconfigSymbolRefDto> RevSelects);

public sealed record KconfigToggleRequest(string Symbol);

public sealed record KconfigSetValueRequest(string Symbol, string Value);

public sealed record KconfigChangedEntryDto(string Key, string Value);

public sealed record KconfigChangeResponse(
    string Symbol,
    string NewValue,
    IReadOnlyList<KconfigChangedEntryDto> ChangedEntries,
    IReadOnlyList<string> AutoEnabled,
    IReadOnlyList<string> AutoDisabled,
    bool Dirty,
    KconfigItemDto Item);

public sealed record KconfigSyncResponse(
    bool Ok,
    string Message,
    string Output,
    bool Dirty);
