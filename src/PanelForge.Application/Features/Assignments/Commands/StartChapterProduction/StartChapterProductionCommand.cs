using PanelForge.Domain.Entities.Workspaces;
using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Models;
using PanelForge.Application.Features.Chapters.Commands.FreezeScript;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Application.Features.Consistency.Commands;
using PanelForge.Application.Features.ScriptPool;
using PanelForge.Application.Features.TaskGrid.Commands.GenerateStageTasks;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Assignments.Commands.StartChapterProduction;

public sealed record StartChapterProductionCommand(
    Guid ChapterId,
    Guid UserId,
    Guid? ExpectedSubmittedVersionId = null,
    string? Reason = null)
    : IRequest<Result<StartChapterProductionResultDto>>;

/// <summary>
/// Gate 1 (Kiên chốt 2026-12-09): chỉ kiểm Bible, đóng băng kịch bản và chuyển chương PreProduction → InProduction.
/// Gate 1 không giao việc; Producer giao người và hạn trên Lưới V3 sau đó. Lưới được sinh ngay để có ô mà giao.
/// Series bật AI sinh ảnh (Q45) thì không sinh lưới vì Editor làm ảnh trên AI Studio và ô trống sẽ chặn duyệt chương.
/// </summary>
public sealed class StartChapterProductionCommandHandler
    : IRequestHandler<StartChapterProductionCommand, Result<StartChapterProductionResultDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IChapterCastGate _castGate;

    public StartChapterProductionCommandHandler(
        IPanelForgeDbContext db,
        IUnitOfWork unitOfWork,
        IChapterCastGate castGate)
    {
        _db = db;
        _unitOfWork = unitOfWork;
        _castGate = castGate;
    }

    public async Task<Result<StartChapterProductionResultDto>> Handle(
        StartChapterProductionCommand cmd,
        CancellationToken ct)
    {
        static Result<StartChapterProductionResultDto> Fail(
            string message,
            string code = ResultErrorCodes.Validation,
            object? details = null) =>
            Result<StartChapterProductionResultDto>.Failure(message, code, details);

        try
        {
            return await _unitOfWork.ExecuteInTransactionAsync(async tct =>
            {
                await _db.LockChapterAsync(cmd.ChapterId, tct);

                var chapter = await _db.Chapters
                    .Include(c => c.Pages)
                    .FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, tct);
                if (chapter is null)
                    return Fail($"Chapter {cmd.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);
                if (await _db.Series.AnyAsync(s => s.Id == chapter.SeriesId && s.Workspace.Kind == WorkspaceKind.Personal, tct))
                    return Fail(StudioWorkspace.PersonalTextOnlyMessage, ResultErrorCodes.Forbidden);
                if (chapter.Status != ChapterStatus.PreProduction)
                    return Fail(
                        "Chương đã bắt đầu sản xuất, kịch bản đã khoá vĩnh viễn (Q32).",
                        ResultErrorCodes.Conflict);

                // Q26: Producer phải chốt đúng bản đang xem. Kiểm trước mọi ghi DB (freeze, lưới).
                if (cmd.ExpectedSubmittedVersionId is not { } expectedVersionId || expectedVersionId == Guid.Empty)
                    return Fail("Cần xác nhận phiên bản kịch bản đã nộp. Vui lòng tải lại kịch bản trước khi bắt đầu sản xuất.");

                // Mirror readiness for older chapters with submitted versions but no pointer on the chapter row.
                var submittedPointer = chapter.LastSubmittedVersionId;
                var submittedVersion = await _db.ScriptVersions.AsNoTracking()
                    .Where(v => v.ChapterId == chapter.Id &&
                        (submittedPointer.HasValue ? v.Id == submittedPointer : v.SubmittedAt != null))
                    .OrderByDescending(v => v.VersionNumber)
                    .Select(v => new { v.Id, v.VersionNumber })
                    .FirstOrDefaultAsync(tct);
                if (expectedVersionId != submittedVersion?.Id)
                {
                    return Fail(
                        submittedVersion?.VersionNumber is { } n
                            ? $"Có phiên bản mới v{n}. Writer đã gửi lại kịch bản; xem lại thay đổi rồi xác nhận bắt đầu sản xuất."
                            : "Kịch bản đã thay đổi so với bản bạn đang xem. Vui lòng tải lại và xác nhận lại.",
                        ResultErrorCodes.ScriptVersionOutdated,
                        new ScriptVersionOutdatedDto(expectedVersionId, submittedVersion?.Id, submittedVersion?.VersionNumber));
                }

                // Gate 1 starts with the single authoritative Bible check. Script comments are deliberately not queried.
                var bibleGate = await _castGate.EvaluateStartAsync(chapter.Id, tct);
                if (!bibleGate.CanStart)
                    return Fail(
                        "Không thể bắt đầu sản xuất do Series Bible chưa sẵn sàng.",
                        ResultErrorCodes.Conflict,
                        bibleGate.Blockers);

                // D2: Bible chương đang dùng (đã tính lại ở trên) phải trùng manifest lúc Writer gửi duyệt bản này,
                // trừ mục lúc gửi chưa có phiên bản nào (xem OutdatedChanges). Lần gửi trước khi có manifest thì bỏ qua.
                var changes = await SubmittedScriptManifestBuilder.OutdatedSinceSubmitAsync(_db, chapter.Id, expectedVersionId, tct);
                if (changes.Count > 0)
                {
                    var names = string.Join(", ", changes.Select(c => c.EntryName).Where(n => n.Length > 0).Distinct());
                    return Fail(
                        $"Series Bible của chương đã đổi sau khi Writer gửi duyệt{(names.Length > 0 ? $" ({names})" : "")}. " +
                        "Writer cần gửi duyệt lại để Editor đọc đúng bản thiết kế đang dùng.",
                        ResultErrorCodes.ScriptManifestOutdated,
                        new ScriptManifestOutdatedDto(expectedVersionId, changes));
                }

                if (chapter.Pages.Count == 0)
                    return Fail("Chương chưa có trang để sản xuất.");

                // WQ3 / MK-8: backend tự tính lệch thứ tự, không tin cờ từ frontend. Lệch mà thiếu lý do thì 400 (spec §5.4).
                var reason = string.IsNullOrWhiteSpace(cmd.Reason) ? null : cmd.Reason.Trim();
                if (reason?.Length > ScriptPoolRules.OutOfOrderReasonMaxLength)
                    return Fail($"Lý do tối đa {ScriptPoolRules.OutOfOrderReasonMaxLength} ký tự.");
                var outOfOrder = ScriptPoolRules.OutOfOrder(
                    chapter.ChapterNumber, await ScriptPoolRules.LoadOrderRowsAsync(_db, chapter.SeriesId, tct));
                if (outOfOrder.Count > 0 && reason is null)
                    return Fail(
                        $"Còn chương nhỏ hơn chưa khoá kịch bản ({string.Join(", ", outOfOrder)}). Cần nhập lý do để bắt đầu sản xuất lệch thứ tự.",
                        ResultErrorCodes.Validation,
                        new { OutOfOrderChapterNumbers = outOfOrder });

                // MK-9, WQ4, PG-4: không chặn, trả về cùng kết quả. Đếm góp ý trước khi GY-6 đổi trạng thái.
                var openCommentCount = await _db.ScriptComments.CountAsync(
                    c => c.ChapterId == chapter.Id && c.ResolvedAt == null && c.WithdrawnAt == null && c.UnresolvedAtFreezeAt == null, tct);
                var warnings = ScriptPoolRules.Gate1Warnings(
                    await ScriptPoolRules.CrewGapsAsync(_db, chapter.SeriesId, tct), openCommentCount, chapter, chapter.Pages.Count);

                var series = await _db.Series.AsNoTracking()
                    .Where(s => s.Id == chapter.SeriesId)
                    .Select(s => new { s.WorkspaceId, s.AiImageLevel })
                    .SingleAsync(tct);

                // Reuse D12's submitted-version hash check and freeze implementation.
                var freeze = await new FreezeChapterScriptCommandHandler(_db, _castGate)
                    .Handle(new FreezeChapterScriptCommand(chapter.Id, cmd.UserId, expectedVersionId), tct);
                if (!freeze.IsSuccess)
                    return Fail(freeze.ErrorMessage!, freeze.ErrorCode ?? ResultErrorCodes.Conflict);

                // GY-6: góp ý còn chờ Writer thành "Không xử lý trước khi khoá", lưu cùng transaction với Frozen.
                var pendingComments = await _db.ScriptComments
                    .Where(c => c.ChapterId == chapter.Id && c.ResolvedAt == null && c.WithdrawnAt == null && c.UnresolvedAtFreezeAt == null)
                    .ToListAsync(tct);
                foreach (var comment in pendingComments)
                    comment.MarkUnresolvedAtFreeze();

                var taskCount = 0;
                if (series.AiImageLevel != AiImageLevel.DraftPerStep)
                {
                    // Từ đây đã ghi DB: lỗi phải ném ra để transaction rollback (ExecuteInTransactionAsync commit cả khi trả Fail).
                    var generated = await new GenerateStageTasksCommandHandler(_db)
                        .Handle(new GenerateStageTasksCommand(chapter.Id, cmd.UserId), tct);
                    if (!generated.IsSuccess)
                        throw new Gate1AbortException(generated.ErrorMessage!, generated.ErrorCode ?? ResultErrorCodes.Conflict);
                    taskCount = generated.Value!.Total;
                }

                // WQ2: arc chứa chương đang Planned chuyển Active cùng transaction.
                var arcIds = await _db.StoryArcChapters.Where(l => l.ChapterId == chapter.Id).Select(l => l.StoryArcId).ToListAsync(tct);
                var activatedArcIds = (await _db.StoryArcs.Where(a => arcIds.Contains(a.Id)).ToListAsync(tct))
                    .Where(a => a.Activate()).Select(a => a.Id).ToList();

                _db.AuditLogs.Add(AuditLog.Create(
                    "START_CHAPTER_PRODUCTION",
                    nameof(Chapter),
                    chapter.Id.ToString(),
                    series.WorkspaceId,
                    cmd.UserId,
                    changesJson: JsonSerializer.Serialize(new
                    {
                        ChapterStatus = ChapterStatus.InProduction.ToString(),
                        TaskCount = taskCount,
                        OutOfOrderChapterNumbers = outOfOrder,
                        OutOfOrderReason = outOfOrder.Count > 0 ? reason : null,
                        ActivatedArcIds = activatedArcIds
                    }),
                    details: "Gate 1: froze script and generated the task grid; work is assigned on the grid."));

                await _db.SaveChangesAsync(tct);

                // CF3: kiểm nhất quán script (bằng code) ngay khi script vừa đóng băng, để finding hiện ra sớm cho Editor.
                // Kết quả không chặn Gate 1 (cổng của Gate 1 là Bible); lượt kiểm lúc ApproveChapter mới là cổng chặn.
                await RunConsistencyCheckCommandHandler.RunAsync(_db, new RunConsistencyCheckCommand(chapter.Id, cmd.UserId), tct);

                return Result<StartChapterProductionResultDto>.Success(new(
                    ChapterDetailDtoFactory.Create(chapter), warnings));
            }, ct);
        }
        catch (Gate1AbortException ex)
        {
            return Fail(ex.Message, ex.Code);
        }
        catch (DbUpdateException)
        {
            return Fail(
                "Không thể bắt đầu sản xuất vì dữ liệu chương vừa thay đổi. Vui lòng tải lại và thử lại.",
                ResultErrorCodes.Conflict);
        }
    }

    private sealed class Gate1AbortException(string message, string code) : Exception(message)
    {
        public string Code { get; } = code;
    }
}
