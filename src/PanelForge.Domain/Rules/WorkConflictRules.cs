using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Rules;

/// <summary>
/// Luật xung đột việc trong một Series (plan 41, SWS-D4/D5/D6/D9/D10/D11). Khác Series thì không xung đột (SWS-D7).
/// </summary>
public static class WorkConflictRules
{
    /// <summary>Đang giữ việc sản xuất còn mở (Vẽ, Chữ, Dịch) nên chưa nhận Duyệt được.</summary>
    public const string HoldsProductionWork = "HOLDS_PRODUCTION_WORK";

    /// <summary>Đã từng nhận Duyệt ở Series này, không nhận việc sản xuất được nữa.</summary>
    public const string ReviewerLocked = "REVIEWER_LOCKED";

    /// <summary>Khóa Duyệt theo chương (SWS-D15): đã duyệt ở chính chương này.</summary>
    public const string ReviewerLockedChapter = "REVIEWER_LOCKED_CHAPTER";

    /// <param name="held">Loại việc đang giữ ở Series (khe mặc định còn hiệu lực và việc còn mở).</param>
    /// <param name="everReviewed">Đã từng có dòng Review ở Series, kể cả đã kết thúc.</param>
    /// <param name="chapterScoped">Lịch sử duyệt chỉ tính ở một chương: báo mã theo chương.</param>
    /// <returns>Mã lý do chặn, hoặc null nếu nhận được.</returns>
    public static string? Check(IReadOnlySet<WorkType> held, bool everReviewed, WorkType requested, bool chapterScoped = false) => requested switch
    {
        WorkType.Review when held.Any(t => t.IsProduction()) => HoldsProductionWork,
        _ when requested.IsProduction() && held.Contains(WorkType.Review) => ReviewerLocked,
        _ when requested.IsProduction() && everReviewed => chapterScoped ? ReviewerLockedChapter : ReviewerLocked,
        _ => null
    };
}
