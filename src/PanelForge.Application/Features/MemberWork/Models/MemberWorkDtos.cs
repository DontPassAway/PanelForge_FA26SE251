using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.MemberWork.Models;

/// <summary>Loại việc một người để lại khi rời Studio hoặc Series (spec V3 §12.1).</summary>
public enum MemberWorkItemType { StageTask, ChangeRequest, Edition, TranslationPage, BibleEntry, BibleRevision }

/// <param name="CanReassign">false: việc đang chờ duyệt, lỗi thời hoặc chương đã khoá; việc được giữ nguyên, không chọn người nhận được.</param>
/// <param name="ReceiverRoles">Vai trong Series được nhận việc này; rỗng = mọi vai.</param>
public sealed record MemberWorkItemDto(
    MemberWorkItemType ItemType, Guid ItemId, Guid HolderUserId, Guid SeriesId, string SeriesTitle,
    Guid? ChapterId, decimal? ChapterNumber, int? PageNumber, string? StageName, string? LanguageCode, string? Name,
    string Status, DateTime? DueDate, bool CanReassign, IReadOnlyList<WorkspaceRole> ReceiverRoles);

public sealed record MemberWorkCountsDto(int StageTasks, int ChangeRequests, int Editions, int TranslationPages, int BibleDesigns)
{
    public int Total => StageTasks + ChangeRequests + Editions + TranslationPages + BibleDesigns;

    public static MemberWorkCountsDto From(IReadOnlyCollection<MemberWorkItemDto> items)
    {
        int Count(params MemberWorkItemType[] types) => items.Count(i => types.Contains(i.ItemType));
        return new(Count(MemberWorkItemType.StageTask), Count(MemberWorkItemType.ChangeRequest), Count(MemberWorkItemType.Edition),
            Count(MemberWorkItemType.TranslationPage), Count(MemberWorkItemType.BibleEntry, MemberWorkItemType.BibleRevision));
    }
}

/// <param name="HasLeft">true: người này đã rời ít nhất một Series và còn việc chưa giao ở đó.</param>
public sealed record MemberOpenWorkDto(
    Guid UserId, string FullName, bool HasLeft, MemberWorkCountsDto Counts,
    IReadOnlyList<MemberWorkItemDto> StageTasks, IReadOnlyList<MemberWorkItemDto> ChangeRequests,
    IReadOnlyList<MemberWorkItemDto> Translations, IReadOnlyList<MemberWorkItemDto> BibleDesigns);

/// <summary>Một dòng của card "Việc chưa giao": một người đã rời và số việc chưa ai nhận.</summary>
public sealed record UnassignedMemberWorkDto(Guid UserId, string FullName, MemberWorkCountsDto Counts);

public sealed record MemberWorkReassignment(MemberWorkItemType ItemType, Guid ItemId, Guid NewUserId);

public sealed record MemberWorkReassignmentsRequest(IReadOnlyList<MemberWorkReassignment>? Reassignments = null);

public sealed record MemberWorkResultDto(int ReassignedCount, int UnassignedCount);
