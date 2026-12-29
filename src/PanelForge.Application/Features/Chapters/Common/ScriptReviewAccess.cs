using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Common;

public enum ScriptReviewAction
{
    /// <summary>Đọc phiên bản kịch bản đã gửi (danh sách, chi tiết).</summary>
    ReadSubmitted,
    /// <summary>Đọc kịch bản sống: dòng hiện tại, bản làm việc, nháp tự lưu.</summary>
    ReadLive,
    AddComment,
    /// <summary>Writer đóng góp ý (Fixed / Kept).</summary>
    CloseComment,
    /// <summary>Người góp ý mở lại hoặc rút góp ý của mình.</summary>
    AuthorComment
}

public sealed record ScriptReviewGrant(Chapter Chapter, WorkspaceRole Role)
{
    public bool IsWriter => Role == WorkspaceRole.Writer;

    /// <summary>GY-1: ngoài Writer, chỉ đọc phiên bản đã gửi duyệt, không đọc bản Writer mới lưu.</summary>
    public bool CanRead(ScriptVersion version) =>
        IsWriter || version.SubmittedAt.HasValue
        || version.Id == Chapter.LastSubmittedVersionId || version.Id == Chapter.FrozenScriptVersionId;
}

/// <summary>
/// R-BE3 / GY-5 (spec V3 §5.7): một luật quyền đọc và góp ý kịch bản cho truy vấn đọc bản gửi và mọi lệnh góp ý.
/// Editor, Producer của Series (Producer của Studio tính như hiện tại) đọc và góp ý trên <c>LastSubmittedVersionId</c>
/// khi kịch bản chưa <c>Frozen</c>; chưa gửi lần nào thì 409. Writer giữ quyền đóng góp ý (Q33). Sau Gate 1 góp ý chỉ đọc (GY-6).
/// Bản Writer đang sửa chỉ Writer đọc, vai khác đọc được khi kịch bản đã <c>Frozen</c> (lúc đó bản sống là bản khoá).
/// </summary>
public static class ScriptReviewAccess
{
    public static bool IsReviewer(WorkspaceRole role) => role is WorkspaceRole.Editor or WorkspaceRole.Producer;

    public static async Task<Result<ScriptReviewGrant>> CheckAsync(
        IPanelForgeDbContext db, IWorkspaceAuthorizationService auth, Guid chapterId, Guid userId,
        ScriptReviewAction action, CancellationToken ct)
    {
        var chapter = await db.Chapters.FirstOrDefaultAsync(c => c.Id == chapterId, ct);
        if (chapter is null)
            return Result<ScriptReviewGrant>.Failure("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);

        var seriesRole = await auth.GetSeriesMemberRoleAsync(userId, chapter.SeriesId, ct);
        // SWS-D16 (plan 43 A5): thành viên Studio không giữ việc vẫn đọc bản gửi và góp ý.
        var studioReader = await auth.HasSeriesReadRoleAsync(userId, chapter.SeriesId, [WorkspaceRole.Editor], ct);
        if (seriesRole is null && !studioReader)
            return Result<ScriptReviewGrant>.Failure("Bạn không phải thành viên của Series này.", ResultErrorCodes.Forbidden);
        WorkspaceRole? role = seriesRole ?? WorkspaceRole.Member;
        var canComment = IsReviewer(role.Value) || (studioReader && role != WorkspaceRole.Writer);

        var frozen = chapter.ScriptStatus == ScriptStatus.Frozen;
        var forbidden = action switch
        {
            ScriptReviewAction.AddComment when !canComment => "Chỉ Editor hoặc Producer của Series góp ý kịch bản.",
            ScriptReviewAction.CloseComment when role != WorkspaceRole.Writer => "Chỉ Writer của chương mới có quyền đóng góp ý.",
            ScriptReviewAction.ReadLive when role != WorkspaceRole.Writer && !frozen =>
                "Bản Writer đang sửa chỉ Writer xem được; hãy đọc bản gửi gần nhất.",
            _ => null
        };
        if (forbidden is not null)
            return Result<ScriptReviewGrant>.Failure(forbidden, ResultErrorCodes.Forbidden);

        if (frozen && action is ScriptReviewAction.AddComment or ScriptReviewAction.CloseComment or ScriptReviewAction.AuthorComment)
            return Result<ScriptReviewGrant>.Failure(
                "Kịch bản đã khoá khi bắt đầu sản xuất, góp ý chỉ còn xem được.", ResultErrorCodes.Conflict);

        var needsSubmission = action == ScriptReviewAction.AddComment
            || (action == ScriptReviewAction.ReadSubmitted && IsReviewer(role.Value));
        if (needsSubmission && chapter.LastSubmittedVersionId is null)
            return Result<ScriptReviewGrant>.Failure("Writer chưa gửi bản thảo đầu tiên.", ResultErrorCodes.Conflict);

        return Result<ScriptReviewGrant>.Success(new ScriptReviewGrant(chapter, role.Value));
    }
}
