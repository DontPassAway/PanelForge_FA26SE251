namespace PanelForge.Application.Features.Admin.Models;

// Shape JSON giữ nguyên như response cũ của AdminController (FE đang dùng).

public sealed record AdminUserListItemDto(
    Guid Id,
    string Email,
    string FullName,
    string? PhoneNumber,
    string Role,
    bool CanCreateStudio,
    bool IsActive,
    bool IsEmailConfirmed,
    bool TwoFactorEnabled,
    DateTime CreatedAt,
    string? CurrentPlanName = null);

public sealed record AdminUserListResponse(
    int Total,
    int Page,
    int PageSize,
    IReadOnlyList<AdminUserListItemDto> Items);

public sealed record AdminUserDto(
    Guid Id,
    string Email,
    string FullName,
    string? PhoneNumber,
    string Role,
    bool IsActive,
    bool IsEmailConfirmed,
    DateTime CreatedAt);

public sealed record AssignUserRoleResponse(
    string Message,
    Guid UserId,
    string NewRole,
    bool CanCreateStudio);

public sealed record AdminUserStatusDto(
    Guid Id,
    string Email,
    bool IsActive);

public sealed record OperationsWeekDto(DateOnly Start, int Users, int Studios, long RetainedBytes,
    int AiCalls, int AiUnsuccessful, int TranslationFailures, long Characters, long Tokens, int EmailsSent, int EmailsFailed);
public sealed record StudioForecastDto(Guid WorkspaceId, string Name, int DaysLeft);
public sealed record PlanSalesDto(string Name, int Purchases);

public sealed record SystemStatsDto(
    int TotalUsers,
    int Admins,
    int RegisteredUsers,
    int TotalWorkspaces,
    int TotalWorkspaceMembers,
    DateTime ServerTimeUtc,
    IReadOnlyList<OperationsWeekDto>? Weeks = null,
    IReadOnlyList<StudioForecastDto>? Forecasts = null,
    IReadOnlyList<PlanSalesDto>? PlanSales = null);
