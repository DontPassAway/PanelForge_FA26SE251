namespace PanelForge.Domain.Enums;

/// <summary>Sự kiện nộp chương ảnh AI của Editor (Plan 19 §6, quyết định 2026-12-06).</summary>
public enum AiChapterSubmissionAction
{
    /// <summary>Editor nộp cả chương cho Producer duyệt.</summary>
    Submitted = 1,
    /// <summary>Editor bấm "Chỉnh sửa": rút bản nộp để sửa tiếp.</summary>
    Reopened = 2
}
