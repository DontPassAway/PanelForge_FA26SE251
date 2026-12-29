using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Application.Features.ScriptVersions;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.FreezeScript;

/// <summary>
/// D12 / Gate 1: Producer bấm <b>Start Production</b> khi kịch bản đang <c>InReview</c> → <c>Frozen</c>,
/// chương PreProduction → InProduction. Không chặn theo ý kiến Editor (Editor chỉ góp ý), không kiểm Bible Gate
/// <c>@Tag</c> (D11: kịch bản là chữ thuần), không tự dựng trang (khung Trang/Panel đã lưu theo kịch bản).
/// Khoá là vĩnh viễn, không có lệnh mở lại (Q32).
/// </summary>
public sealed record FreezeChapterScriptCommand(Guid ChapterId, Guid UserId, Guid? SubmittedVersionId = null)
    : IRequest<Result<ChapterDetailDto>>;

public sealed class FreezeChapterScriptCommandHandler : IRequestHandler<FreezeChapterScriptCommand, Result<ChapterDetailDto>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly IChapterCastGate _castGate;

    public FreezeChapterScriptCommandHandler(IPanelForgeDbContext dbContext, IChapterCastGate castGate)
    {
        _dbContext = dbContext;
        _castGate = castGate;
    }

    public async Task<Result<ChapterDetailDto>> Handle(FreezeChapterScriptCommand cmd, CancellationToken ct)
    {
        var chapter = await _dbContext.Chapters
            .Include(c => c.Pages)
            .FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);

        if (chapter is null)
            return Result<ChapterDetailDto>.Failure("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);
        // COL-01: không gian viết riêng không có Gate 1 (cùng luật StartChapterProduction, chặn cả khi lệnh được gọi riêng)
        if (await _dbContext.Series.AnyAsync(s => s.Id == chapter.SeriesId && s.Workspace.Kind == WorkspaceKind.Personal, ct))
            return Result<ChapterDetailDto>.Failure(StudioWorkspace.PersonalTextOnlyMessage, ResultErrorCodes.Forbidden);
        if (!chapter.IsContentEditable)
            return Result<ChapterDetailDto>.Failure($"Chương đang ở trạng thái {chapter.Status}, không thể bắt đầu sản xuất.", ResultErrorCodes.Conflict);
        if (chapter.ScriptStatus != ScriptStatus.InReview)
            return Result<ChapterDetailDto>.Failure(
                chapter.ScriptStatus == ScriptStatus.Frozen
                    ? "Kịch bản của chương này đã được chốt trước đó."
                    : "Writer chưa gửi duyệt kịch bản. Chỉ bắt đầu sản xuất được khi kịch bản đang chờ duyệt.",
                ResultErrorCodes.Conflict);

        var snapshot = await ScriptSnapshotBuilder.BuildWithChoicesAsync(_dbContext, chapter.Id, ct);
        if (snapshot.LineCount == 0)
            return Result<ChapterDetailDto>.Failure(
                "Kịch bản chương phải có ít nhất một dòng trước khi bắt đầu sản xuất.", ResultErrorCodes.Validation);

        // Producer chốt đúng bản đã nộp (push); Writer lưu thêm sau lần nộp thì phải nộp lại trước
        var pushed = (cmd.SubmittedVersionId ?? chapter.LastSubmittedVersionId) is { } pushedId
            ? await _dbContext.ScriptVersions.AsNoTracking()
                .Where(v => v.Id == pushedId && v.ChapterId == chapter.Id)
                .Select(v => new { v.Id, v.VersionNumber, v.ContentHash })
                .FirstOrDefaultAsync(ct)
            : null;
        if (pushed is not null && pushed.ContentHash != snapshot.Hash)
            return Result<ChapterDetailDto>.Failure(
                $"Writer đã sửa kịch bản sau lần nộp v{pushed.VersionNumber}. Cần Writer nộp lại để bản chốt sản xuất trùng bản Editor đã đọc.",
                ResultErrorCodes.Conflict);

        // BIB-14: Gate 1 check trước khi StartProduction
        var startGate = await _castGate.EvaluateStartAsync(chapter.Id, ct);
        if (!startGate.CanStart)
        {
            var blockerSummary = string.Join("; ", startGate.Blockers.Select(b => $"{b.EntryName}: {b.Reason} ({b.SourceExplanation ?? "chương"})"));
            return Result<ChapterDetailDto>.Failure(
                $"Không thể bắt đầu sản xuất do Series Bible chưa sẵn sàng: {blockerSummary}",
                ResultErrorCodes.Conflict);
        }

        // Đóng băng is_crowd_at_bind và bound_revision_id
        var chapterBindings = await _dbContext.ChapterBibleBindings
            .Include(b => b.BibleEntry)
            .Where(b => b.ChapterId == chapter.Id)
            .ToListAsync(ct);
        foreach (var b in chapterBindings)
        {
            b.SetCrowdAtBind(b.BibleEntry.IsCrowd);
        }

        // Mã băm dùng chung với phiên bản kịch bản (Trang → Panel → dòng), chốt frozen_script_version_id
        chapter.StartProduction(cmd.UserId, snapshot.Hash, pushed?.Id);
        chapter.UpdatedBy = cmd.UserId.ToString();

        await ScriptNotifications.NotifyWritersAsync(_dbContext, chapter, cmd.UserId,
            $"Kịch bản Chương {chapter.ChapterNumber} đã được chốt",
            $"Producer đã bắt đầu sản xuất Chương {chapter.ChapterNumber}. Kịch bản chuyển sang chỉ đọc.", ct);

        await _dbContext.SaveChangesAsync(ct);
        return Result<ChapterDetailDto>.Success(ChapterDetailDtoFactory.Create(chapter));
    }
}

/// <summary>D12: Writer nộp kịch bản (Draft → InReview), báo Editor và Producer. Writer vẫn sửa được tới khi Producer chốt (Frozen).</summary>
public sealed record SubmitScriptCommand(Guid ChapterId, Guid UserId, string? Message = null) : IRequest<Result<ChapterDetailDto>>;

/// <summary>D12: chỉ Writer rút kịch bản về sửa (InReview → Draft). Editor / Producer không đẩy kịch bản về Draft.</summary>
public sealed record RecallScriptCommand(Guid ChapterId, Guid UserId) : IRequest<Result<ChapterDetailDto>>;

public sealed class ScriptLifecycleCommandHandler :
    IRequestHandler<SubmitScriptCommand, Result<ChapterDetailDto>>,
    IRequestHandler<RecallScriptCommand, Result<ChapterDetailDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;
    private readonly IChapterCastGate _castGate;
    private readonly IChapterCastService _castService;

    public ScriptLifecycleCommandHandler(
        IPanelForgeDbContext db,
        IWorkspaceAuthorizationService auth,
        IChapterCastGate castGate,
        IChapterCastService castService)
    {
        _db = db;
        _auth = auth;
        _castGate = castGate;
        _castService = castService;
    }

    public async Task<Result<ChapterDetailDto>> Handle(SubmitScriptCommand cmd, CancellationToken ct)
    {
        var loaded = await LoadForWriterAsync(cmd.ChapterId, cmd.UserId, ct);
        if (!loaded.IsSuccess) return Result<ChapterDetailDto>.Failure(loaded.ErrorMessage!, loaded.ErrorCode);
        var (chapter, workspaceId) = loaded.Value;

        // D9c: Gửi duyệt trỏ vào phiên bản đã Lưu; còn bản nháp tự lưu thì Writer đang thấy nội dung khác bản sẽ gửi
        if (await _db.ChapterScriptWorkingCopies.AnyAsync(w => w.ChapterId == chapter.Id, ct))
            return Result<ChapterDetailDto>.Failure(
                "Còn bản nháp tự lưu chưa lưu thành phiên bản. Bấm Lưu (hoặc Gửi duyệt từ trình soạn thảo) rồi gửi lại.",
                ResultErrorCodes.UnsavedScriptDraft);

        // Gửi duyệt = push: commit bản hiện tại (nếu khác bản gần nhất) rồi đánh dấu đã gửi
        var version = await ScriptSnapshotBuilder.CommitAsync(_db, chapter.Id, cmd.UserId, cmd.Message, ct, _castService);
        if (version.LineCount == 0)
            return Result<ChapterDetailDto>.Failure("Kịch bản còn trống, chưa gửi duyệt được.", ResultErrorCodes.Validation);

        // Nộp KHÔNG chặn theo cổng Bible (Gate 1 mới chặn, xem StartChapterProduction). Vẫn gọi EvaluateSubmitAsync
        // vì nó cập nhật cast (RecomputeAsync) trước khi nộp; kết quả blocker không dùng để chặn.
        await _castGate.EvaluateSubmitAsync(chapter.Id, ct);

        if (await ScriptSubmitRules.ApplySubmitAsync(_db, chapter, version, cmd.UserId, workspaceId, ct) is { } submitError)
            return Result<ChapterDetailDto>.Failure(submitError.Message, submitError.Code);

        await _db.SaveChangesAsync(ct);
        return Result<ChapterDetailDto>.Success(ChapterDetailDtoFactory.Create(chapter));
    }

    public async Task<Result<ChapterDetailDto>> Handle(RecallScriptCommand cmd, CancellationToken ct)
    {
        var loaded = await LoadForWriterAsync(cmd.ChapterId, cmd.UserId, ct);
        if (!loaded.IsSuccess) return Result<ChapterDetailDto>.Failure(loaded.ErrorMessage!, loaded.ErrorCode);
        var (chapter, _) = loaded.Value;

        try
        {
            chapter.RecallScript(cmd.UserId);
        }
        catch (InvalidOperationException ex)
        {
            return Result<ChapterDetailDto>.Failure(ex.Message, ResultErrorCodes.Conflict);
        }
        chapter.UpdatedBy = cmd.UserId.ToString();

        await _db.SaveChangesAsync(ct);
        return Result<ChapterDetailDto>.Success(ChapterDetailDtoFactory.Create(chapter));
    }

    /// <summary>Chỉ Writer của Workspace được nộp / rút kịch bản (spec §5.1: Writer độc quyền viết kịch bản).</summary>
    private async Task<Result<(Chapter Chapter, Guid WorkspaceId)>> LoadForWriterAsync(Guid chapterId, Guid userId, CancellationToken ct)
    {
        var chapter = await _db.Chapters
            .Include(c => c.Pages)
            .FirstOrDefaultAsync(c => c.Id == chapterId, ct);
        if (chapter is null)
            return Result<(Chapter, Guid)>.Failure("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);

        var workspaceId = await _db.Series.AsNoTracking()
            .Where(s => s.Id == chapter.SeriesId).Select(s => s.WorkspaceId).FirstAsync(ct);
        if (await _auth.GetSeriesMemberRoleAsync(userId, chapter.SeriesId, ct) != WorkspaceRole.Writer)
            return Result<(Chapter, Guid)>.Failure("Chỉ Writer mới gửi duyệt hoặc hủy gửi duyệt kịch bản.", ResultErrorCodes.Forbidden);

        return Result<(Chapter, Guid)>.Success((chapter, workspaceId));
    }
}
