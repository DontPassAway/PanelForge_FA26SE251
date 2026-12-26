using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.ScriptComments;

public sealed record ScriptCommentDto(
    Guid Id,
    Guid ChapterId,
    Guid? ScriptLineId,
    string? QuotedText,
    string Body,
    Guid AuthorUserId,
    string? AuthorName,
    DateTime CreatedAt,
    DateTime? ResolvedAt,
    Guid? ResolvedById,
    string? Resolution,
    string? ResolutionReply,
    DateTime? WithdrawnAt,
    bool IsLineDeleted,
    // GY-2, GY-4, GY-6 (spec V3 §5.7): thêm cuối, không đổi tên trường cũ
    Guid ScriptVersionId,
    int? ScriptVersionNumber,
    Guid? ResolvedInVersionId,
    int? ResolvedInVersionNumber,
    /// <summary>Open | Reopened | Resolved | Withdrawn | UnresolvedAtFreeze.</summary>
    string Status,
    int ReopenCount,
    string? ReopenReason,
    DateTime? ReopenedAt,
    string? PreviousResolution,
    string? PreviousResolutionReply);

/// <summary>D12: mọi thành viên Workspace đọc góp ý kịch bản của chương.</summary>
public sealed record GetScriptCommentsQuery(Guid ChapterId, Guid UserId) : IRequest<Result<IReadOnlyList<ScriptCommentDto>>>;

/// <summary>D12: Editor (chính) hoặc Producer góp ý theo dòng; không đổi trạng thái kịch bản.</summary>
public sealed record AddScriptCommentCommand(
    Guid ChapterId, Guid UserId, Guid? ScriptLineId, string? QuotedText, string Body)
    : IRequest<Result<ScriptCommentDto>>;

/// <summary>BR-37.4: Writer đóng góp ý kịch bản (Fixed hoặc Kept) kèm phản hồi tùy chọn.</summary>
public sealed record CloseScriptCommentCommand(
    Guid ChapterId,
    Guid CommentId,
    Guid UserId,
    ScriptCommentResolution Resolution,
    string? Reply
) : IRequest<Result<ScriptCommentDto>>;

/// <summary>GY-4: người góp ý mở lại góp ý Writer đã đóng, một lần, bắt buộc lý do (tối đa 500 ký tự).</summary>
public sealed record ReopenScriptCommentCommand(
    Guid ChapterId,
    Guid CommentId,
    Guid UserId,
    string? Reason
) : IRequest<Result<ScriptCommentDto>>;

/// <summary>BR-37.5: Tác giả rút góp ý kịch bản (ghi WithdrawnAt, không xóa cứng).</summary>
public sealed record WithdrawScriptCommentCommand(
    Guid ChapterId,
    Guid CommentId,
    Guid UserId
) : IRequest<Result<ScriptCommentDto>>;

public sealed class ScriptCommentHandlers :
    IRequestHandler<GetScriptCommentsQuery, Result<IReadOnlyList<ScriptCommentDto>>>,
    IRequestHandler<AddScriptCommentCommand, Result<ScriptCommentDto>>,
    IRequestHandler<CloseScriptCommentCommand, Result<ScriptCommentDto>>,
    IRequestHandler<ReopenScriptCommentCommand, Result<ScriptCommentDto>>,
    IRequestHandler<WithdrawScriptCommentCommand, Result<ScriptCommentDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;

    public ScriptCommentHandlers(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    {
        _db = db;
        _auth = auth;
    }

    public async Task<Result<IReadOnlyList<ScriptCommentDto>>> Handle(GetScriptCommentsQuery q, CancellationToken ct)
    {
        var role = await RoleAsync(q.ChapterId, q.UserId, ct);
        if (!role.IsSuccess) return Result<IReadOnlyList<ScriptCommentDto>>.Failure(role.ErrorMessage!, role.ErrorCode);

        var comments = await _db.ScriptComments.AsNoTracking()
            .Where(c => c.ChapterId == q.ChapterId)
            .OrderBy(c => c.CreatedAt)
            .ToListAsync(ct);

        var liveLineIds = (await _db.ScriptLines.AsNoTracking()
            .Where(l => !l.IsDeleted &&
                l.ChapterId == q.ChapterId)
            .Select(l => l.Id)
            .ToListAsync(ct)).ToHashSet();

        var names = await NamesAsync(comments.Select(c => c.AuthorUserId), ct);
        var versions = await VersionNumbersAsync(comments, ct);
        return Result<IReadOnlyList<ScriptCommentDto>>.Success(
            comments.Select(c => ToDto(c, names, versions,
                c.ScriptLineId.HasValue && !liveLineIds.Contains(c.ScriptLineId.Value))).ToList());
    }

    public async Task<Result<ScriptCommentDto>> Handle(AddScriptCommentCommand cmd, CancellationToken ct)
    {
        var access = await ScriptReviewAccess.CheckAsync(_db, _auth, cmd.ChapterId, cmd.UserId, ScriptReviewAction.AddComment, ct);
        if (!access.IsSuccess) return Result<ScriptCommentDto>.Failure(access.ErrorMessage!, access.ErrorCode);

        if (string.IsNullOrWhiteSpace(cmd.Body))
            return Result<ScriptCommentDto>.Failure("Góp ý không được để trống.", ResultErrorCodes.Validation);
        if (cmd.Body.Trim().Length > ScriptComment.MaxBodyLength)
            return Result<ScriptCommentDto>.Failure($"Góp ý tối đa {ScriptComment.MaxBodyLength} ký tự.", ResultErrorCodes.Validation);

        if (cmd.ScriptLineId is { } lineId &&
            !await _db.ScriptLines.AnyAsync(l => l.Id == lineId && !l.IsDeleted &&
                l.ChapterId == cmd.ChapterId, ct))
            return Result<ScriptCommentDto>.Failure("Dòng kịch bản không thuộc chương này.", ResultErrorCodes.Validation);

        var chapter = access.Value!.Chapter;
        var comment = ScriptComment.Create(
            cmd.ChapterId, cmd.ScriptLineId, cmd.QuotedText, cmd.Body, cmd.UserId, chapter.LastSubmittedVersionId!.Value);
        _db.ScriptComments.Add(comment);

        await NotifyWritersGroupedAsync(chapter, cmd.UserId, Preview(comment.Body), ct);

        await _db.SaveChangesAsync(ct);
        return Result<ScriptCommentDto>.Success(await ToDtoAsync(comment, ct));
    }

    /// <summary>MK-7: góp ý trong cùng nhóm 5 phút sửa một thông báo, tiêu đề đếm số góp ý mới.</summary>
    private async Task NotifyWritersGroupedAsync(Chapter chapter, Guid actorUserId, string preview, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        foreach (var writerId in await ScriptNotifications.WriterRecipientsAsync(_db, chapter, actorUserId, ct))
        {
            var group = await ScriptNotifications.FindGroupAsync(_db, writerId, NotificationType.ScriptCommentAdded, chapter.Id, now, ct);
            if (group is null)
            {
                _db.Notifications.Add(Notification.Create(writerId, NotificationType.ScriptCommentAdded,
                    $"Góp ý mới trên kịch bản Chương {chapter.ChapterNumber:0.##}", preview, chapterId: chapter.Id));
                continue;
            }

            // ponytail: số góp ý đọc lại từ tiêu đề do chính hàm này viết; thêm cột đếm nếu tiêu đề đổi định dạng
            var count = 1 + (int.TryParse(group.Title.Split(' ')[0], out var grouped) ? grouped : 1);
            group.Refresh($"{count} góp ý mới trên Chương {chapter.ChapterNumber:0.##}", preview, now);
        }
    }

    public async Task<Result<ScriptCommentDto>> Handle(CloseScriptCommentCommand cmd, CancellationToken ct)
    {
        var access = await ScriptReviewAccess.CheckAsync(_db, _auth, cmd.ChapterId, cmd.UserId, ScriptReviewAction.CloseComment, ct);
        if (!access.IsSuccess) return Result<ScriptCommentDto>.Failure(access.ErrorMessage!, access.ErrorCode);

        var comment = await _db.ScriptComments.FirstOrDefaultAsync(c => c.Id == cmd.CommentId && c.ChapterId == cmd.ChapterId, ct);
        if (comment is null)
            return Result<ScriptCommentDto>.Failure("Góp ý không tồn tại.", ResultErrorCodes.NotFound);

        try
        {
            comment.Close(cmd.UserId, cmd.Resolution, cmd.Reply, access.Value!.Chapter.LastSubmittedVersionId);
        }
        catch (InvalidOperationException ex)
        {
            return Result<ScriptCommentDto>.Failure(ex.Message, ResultErrorCodes.Conflict);
        }
        catch (ArgumentException ex)
        {
            return Result<ScriptCommentDto>.Failure(ex.Message, ResultErrorCodes.Validation);
        }

        NotifyClosed(comment, access.Value.Chapter, cmd.UserId);
        await _db.SaveChangesAsync(ct);
        return Result<ScriptCommentDto>.Success(await ToDtoAsync(comment, ct));
    }

    public async Task<Result<ScriptCommentDto>> Handle(ReopenScriptCommentCommand cmd, CancellationToken ct)
    {
        var access = await ScriptReviewAccess.CheckAsync(_db, _auth, cmd.ChapterId, cmd.UserId, ScriptReviewAction.AuthorComment, ct);
        if (!access.IsSuccess) return Result<ScriptCommentDto>.Failure(access.ErrorMessage!, access.ErrorCode);

        var comment = await _db.ScriptComments.FirstOrDefaultAsync(c => c.Id == cmd.CommentId && c.ChapterId == cmd.ChapterId, ct);
        if (comment is null)
            return Result<ScriptCommentDto>.Failure("Góp ý không tồn tại.", ResultErrorCodes.NotFound);
        if (comment.AuthorUserId != cmd.UserId)
            return Result<ScriptCommentDto>.Failure("Chỉ người góp ý mới mở lại được góp ý.", ResultErrorCodes.Forbidden);

        try
        {
            comment.Reopen(cmd.UserId, cmd.Reason);
        }
        catch (InvalidOperationException ex)
        {
            return Result<ScriptCommentDto>.Failure(ex.Message, ResultErrorCodes.Conflict);
        }
        catch (ArgumentException ex)
        {
            return Result<ScriptCommentDto>.Failure(ex.Message, ResultErrorCodes.Validation);
        }

        var chapter = access.Value!.Chapter;
        await ScriptNotifications.NotifyWritersAsync(_db, chapter, cmd.UserId,
            $"Góp ý kịch bản Chương {chapter.ChapterNumber:0.##} được mở lại", comment.ReopenReason!, ct,
            NotificationType.ScriptCommentReopened);
        await _db.SaveChangesAsync(ct);
        return Result<ScriptCommentDto>.Success(await ToDtoAsync(comment, ct));
    }

    public async Task<Result<ScriptCommentDto>> Handle(WithdrawScriptCommentCommand cmd, CancellationToken ct)
    {
        var access = await ScriptReviewAccess.CheckAsync(_db, _auth, cmd.ChapterId, cmd.UserId, ScriptReviewAction.AuthorComment, ct);
        if (!access.IsSuccess) return Result<ScriptCommentDto>.Failure(access.ErrorMessage!, access.ErrorCode);

        var comment = await _db.ScriptComments.FirstOrDefaultAsync(c => c.Id == cmd.CommentId && c.ChapterId == cmd.ChapterId, ct);
        if (comment is null)
            return Result<ScriptCommentDto>.Failure("Góp ý không tồn tại.", ResultErrorCodes.NotFound);

        if (comment.AuthorUserId != cmd.UserId)
            return Result<ScriptCommentDto>.Failure("Chỉ tác giả mới có quyền rút góp ý.", ResultErrorCodes.Forbidden);

        try
        {
            comment.Withdraw(cmd.UserId);
        }
        catch (InvalidOperationException ex)
        {
            return Result<ScriptCommentDto>.Failure(ex.Message, ResultErrorCodes.Conflict);
        }

        await _db.SaveChangesAsync(ct);
        return Result<ScriptCommentDto>.Success(await ToDtoAsync(comment, ct));
    }

    /// <summary>
    /// GY-3: báo người góp ý và người đã trả lời trong thẻ (Writer đóng lần trước, nếu khác) kèm câu phản hồi của Writer.
    /// </summary>
    private void NotifyClosed(ScriptComment comment, Chapter chapter, Guid actorUserId)
    {
        var title = comment.Resolution == ScriptCommentResolution.Fixed
            ? $"Writer đã sửa theo góp ý kịch bản Chương {chapter.ChapterNumber:0.##}"
            : $"Writer giữ nguyên dòng được góp ý ở Chương {chapter.ChapterNumber:0.##}";
        var message = comment.ResolutionReply ?? Preview(comment.Body);
        var recipients = new HashSet<Guid> { comment.AuthorUserId };
        if (comment.PreviousResolvedById is { } previous) recipients.Add(previous);
        recipients.Remove(actorUserId);
        foreach (var userId in recipients)
            _db.Notifications.Add(Notification.Create(
                userId, NotificationType.ScriptCommentClosed, title, message, chapterId: chapter.Id));
    }

    private static string Preview(string text) => text.Length > 120 ? text[..120] + "…" : text;

    private async Task<Result<WorkspaceRole>> RoleAsync(Guid chapterId, Guid userId, CancellationToken ct)
    {
        var seriesId = await _db.Chapters.AsNoTracking()
            .Where(c => c.Id == chapterId)
            .Select(c => (Guid?)c.SeriesId)
            .FirstOrDefaultAsync(ct);
        if (seriesId is null)
            return Result<WorkspaceRole>.Failure("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);

        var role = await _auth.GetSeriesMemberRoleAsync(userId, seriesId.Value, ct);
        return role is null
            ? Result<WorkspaceRole>.Failure("Bạn không phải thành viên của Workspace này.", ResultErrorCodes.Forbidden)
            : Result<WorkspaceRole>.Success(role.Value);
    }

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid> userIds, CancellationToken ct)
    {
        var ids = userIds.Distinct().ToList();
        return await _db.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
    }

    private async Task<ScriptCommentDto> ToDtoAsync(ScriptComment c, CancellationToken ct)
    {
        var names = await NamesAsync([c.AuthorUserId], ct);
        var versions = await VersionNumbersAsync([c], ct);
        var isLineDeleted = c.ScriptLineId is { } lineId && !await _db.ScriptLines.AsNoTracking()
            .AnyAsync(l => l.Id == lineId && !l.IsDeleted && l.ChapterId == c.ChapterId, ct);
        return ToDto(c, names, versions, isLineDeleted);
    }

    private async Task<Dictionary<Guid, int>> VersionNumbersAsync(IReadOnlyCollection<ScriptComment> comments, CancellationToken ct)
    {
        var ids = comments.Select(c => c.ScriptVersionId)
            .Concat(comments.Where(c => c.ResolvedInVersionId.HasValue).Select(c => c.ResolvedInVersionId!.Value))
            .Distinct().ToList();
        return await _db.ScriptVersions.AsNoTracking()
            .Where(v => ids.Contains(v.Id))
            .ToDictionaryAsync(v => v.Id, v => v.VersionNumber, ct);
    }

    private static ScriptCommentDto ToDto(
        ScriptComment c, IReadOnlyDictionary<Guid, string> names, IReadOnlyDictionary<Guid, int> versions, bool isLineDeleted) => new(
        c.Id,
        c.ChapterId,
        c.ScriptLineId,
        c.QuotedText,
        c.Body,
        c.AuthorUserId,
        names.GetValueOrDefault(c.AuthorUserId),
        c.CreatedAt,
        c.ResolvedAt,
        c.ResolvedById,
        c.Resolution?.ToString(),
        c.ResolutionReply,
        c.WithdrawnAt,
        isLineDeleted,
        c.ScriptVersionId,
        versions.TryGetValue(c.ScriptVersionId, out var number) ? number : null,
        c.ResolvedInVersionId,
        c.ResolvedInVersionId is { } resolvedIn && versions.TryGetValue(resolvedIn, out var resolvedNumber) ? resolvedNumber : null,
        c.Status.ToString(),
        c.ReopenCount,
        c.ReopenReason,
        c.ReopenedAt,
        c.PreviousResolution?.ToString(),
        c.PreviousResolutionReply);
}
