using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.SeriesWork.Models;

/// <param name="BlockedReason"><c>HOLDS_PRODUCTION_WORK</c> hoặc <c>REVIEWER_LOCKED</c> khi <paramref name="IsEligible"/> = false.</param>
public sealed record AssignableMemberDto(
    Guid UserId, string DisplayName, string? AvatarUrl, IReadOnlyList<WorkType> HeldWorkTypes, int OpenTaskCount,
    bool IsEligible, string? BlockedReason);

public sealed record WorkSlotHolderDto(Guid UserId, string DisplayName, string? AvatarUrl, DateTime StartedAt);

/// <summary>Khe mặc định đang hiệu lực của một loại việc (màn Phân việc).</summary>
public sealed record WorkSlotDto(WorkType WorkType, IReadOnlyList<WorkSlotHolderDto> Holders);

public sealed record SetWorkSlotRequest(IReadOnlyList<Guid> UserIds);
