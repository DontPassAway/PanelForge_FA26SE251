using System.Text.Json;
using PanelForge.Application.Features.SeriesMembers.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.Assignments.Models;
using PanelForge.Application.Features.Chapters.Commands.FreezeScript;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Application.Features.Consistency.Commands;
using PanelForge.Application.Features.TaskGrid.Commands.AssignStageTaskLots;
using PanelForge.Application.Features.TaskGrid.Commands.GenerateStageTasks;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Assignments.Commands.StartChapterProduction;

public sealed record StartChapterProductionCommand(
    Guid ChapterId,
    Guid UserId,
    IReadOnlyList<ProductionPageAssignmentRequest> PageAssignments,
    IReadOnlyList<ProductionPageAssignmentRequest>? LettererAssignments = null,
    bool FirstStageOnly = false,
    Guid? ExpectedSubmittedVersionId = null,
    IReadOnlyList<ProductionStageAssignmentRequest>? StageAssignments = null,
    ProductionSplitMode? SplitMode = null,
    bool SaveSplitModeAsSeriesDefault = false)
    : IRequest<Result<StartChapterProductionResultDto>>;

/// <summary>
/// Gate 1 một chạm trên Lưới V3: đóng băng kịch bản (PreProduction → InProduction), sinh ô lưới và giao lô theo dải trang.
/// Dải trang của Artist phủ mọi công đoạn cấp trang dành cho Artist (Pencil, Ink, ...) và cả Lettering khi không giao
/// Letterer phụ việc (Spec §Module 2, BR-31). Ô trong dải đã giao đúng người thì giữ nguyên, nên gọi được cả với chương
/// đã sinh/giao một phần lưới trước Gate 1; công đoạn sau Pencil mà Producer đã giao người khác thì giữ nguyên người đó.
/// Series bật AI sinh ảnh (Q45): được bắt đầu mà không giao dải nào; khi đó không sinh lưới, Editor làm ảnh trên AI Studio.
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

        var byStage = cmd.StageAssignments is { Count: > 0 };
        var pageAssignments = cmd.PageAssignments ?? [];
        // Q45 (Plan 19 §2.6): Series bật AI sinh ảnh thì Editor làm ảnh trên AI Studio, Gate 1 được phép không giao Artist/Letterer
        var noAssignments = !byStage && pageAssignments.Count == 0 && cmd.LettererAssignments is not { Count: > 0 };
        // ASG-09: mọi lô tạo ở Gate 1 (và phần kế hoạch R1 giao sau) phải có hạn.
        if (byStage && cmd.StageAssignments!.Any(a => a.DueDate is null))
            return Fail("Mỗi dải trang giao ở Gate 1 phải có hạn.");

        try
        {
            return await _unitOfWork.ExecuteInTransactionAsync(async tct =>
            {
                await _db.LockChapterAsync(cmd.ChapterId, tct);

                var chapter = await _db.Chapters
                    .Include(c => c.Scenes)
                    .Include(c => c.Pages)
                    .FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, tct);
                if (chapter is null)
                    return Fail($"Chapter {cmd.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);
                if (chapter.Status != ChapterStatus.PreProduction)
                    return Fail(
                        "Chương đã bắt đầu sản xuất, kịch bản đã khoá vĩnh viễn (Q32).",
                        ResultErrorCodes.Conflict);

                // Q26: Producer phải chốt đúng bản đang xem. Kiểm trước mọi ghi DB (freeze, lưới, giao lô).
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
                            ? $"Writer đã nộp kịch bản mới v{n}. Vui lòng xem lại thay đổi và xác nhận bắt đầu sản xuất lại."
                            : "Kịch bản đã thay đổi so với bản bạn đang xem. Vui lòng tải lại và xác nhận lại.",
                        ResultErrorCodes.ScriptVersionOutdated,
                        new ScriptVersionOutdatedDto(expectedVersionId, submittedVersion?.Id, submittedVersion?.VersionNumber));
                }

                if (noAssignments && await _db.Series.AsNoTracking().Where(s => s.Id == chapter.SeriesId)
                        .Select(s => s.AiImageLevel).FirstAsync(tct) != AiImageLevel.DraftPerStep)
                    return Fail("Phải giao ít nhất một dải trang cho Artist.");

                // Gate 1 starts with the single authoritative Bible check. Script comments are deliberately not queried.
                var bibleGate = await _castGate.EvaluateStartAsync(chapter.Id, tct);
                if (!bibleGate.CanStart)
                    return Fail(
                        "Không thể bắt đầu sản xuất do Series Bible chưa sẵn sàng.",
                        ResultErrorCodes.Conflict,
                        bibleGate.Blockers);

                // D2: Bible chương đang dùng (đã tính lại ở trên) phải trùng manifest lúc Writer gửi duyệt bản này.
                // Lần gửi trước khi có manifest (dữ liệu cũ) thì bỏ qua.
                if (await _db.SubmittedScriptManifests.AsNoTracking()
                        .Where(m => m.ChapterId == chapter.Id && m.ScriptVersionId == expectedVersionId)
                        .OrderByDescending(m => m.CreatedAt).FirstOrDefaultAsync(tct) is { } manifest)
                {
                    var current = await SubmittedScriptManifestBuilder.ResolveAsync(_db, chapter.Id, tct);
                    if (SubmittedScriptManifestBuilder.Hash(current) != manifest.ManifestHash)
                    {
                        var changes = SubmittedScriptManifestBuilder.Diff(SubmittedScriptManifestBuilder.Read(manifest), current);
                        var names = string.Join(", ", changes.Select(c => c.EntryName).Where(n => n.Length > 0).Distinct());
                        return Fail(
                            $"Series Bible của chương đã đổi sau khi Writer gửi duyệt{(names.Length > 0 ? $" ({names})" : "")}. " +
                            "Writer cần gửi duyệt lại để Editor đọc đúng bản thiết kế đang dùng.",
                            ResultErrorCodes.ScriptManifestOutdated,
                            new ScriptManifestOutdatedDto(expectedVersionId, changes));
                    }
                }

                var pages = chapter.Pages.OrderBy(p => p.PageNumber).ToList();
                if (pages.Count == 0)
                    return Fail("Chương chưa có trang để giao việc.");

                if (!byStage && ValidateRanges(pageAssignments, pages, "Artist") is { } artistError)
                    return Fail(artistError.Message, artistError.Code);
                if (!byStage && cmd.LettererAssignments is { Count: > 0 } letterers &&
                    ValidateRanges(letterers, pages, "Letterer") is { } lettererError)
                    return Fail(lettererError.Message, lettererError.Code);

                var stages = (await TaskGridRules.LoadStagesAsync(_db, chapter.SeriesId, tct))
                    .Where(s => s.IsEnabled && !(s.IsTerminal && !s.IsApprovalGate))
                    .OrderBy(s => s.StageOrder)
                    .ToList();
                var artistStages = stages.Where(s => s.AllowedRole == WorkspaceRole.Artist).ToList();
                if (artistStages.Count == 0)
                    return Fail("Pipeline của Series chưa có stage Artist đang bật.");
                var firstArtistStage = artistStages[0];
                var lettererStage = stages.FirstOrDefault(s => s.AllowedRole == WorkspaceRole.Letterer);
                var hasLetterers = !byStage && cmd.LettererAssignments is { Count: > 0 };
                if (hasLetterers && lettererStage is null)
                    return Fail("Pipeline của Series chưa có stage Letterer đang bật.");

                List<(PipelineStage Stage, ProductionPageAssignmentRequest Range, bool Strict, DateTime? DueDate)> ranges;
                if (byStage)
                {
                    // ASG-09: FE đã quy mode Theo trang / Theo công đoạn / Kết hợp về danh sách dải theo từng công đoạn.
                    // Trang không ai nhận chỉ là cảnh báo ở FE (A5), BE không bắt phủ kín.
                    var requested = cmd.StageAssignments!.AsEnumerable();
                    if (cmd.FirstStageOnly)
                        requested = requested.Where(a => a.PipelineStageId == firstArtistStage.Id);
                    ranges = [];
                    foreach (var group in requested.GroupBy(a => a.PipelineStageId))
                    {
                        var stage = stages.FirstOrDefault(s => s.Id == group.Key);
                        if (stage is null || stage.AssignmentGranularity != WorkflowEntityType.Page)
                            return Fail("Gate 1 chỉ giao được công đoạn theo trang đang bật của Series.");
                        var stageRanges = group.Select(a => new ProductionPageAssignmentRequest(a.AssigneeId, a.PageFrom, a.PageTo)).ToList();
                        if (ValidateRanges(stageRanges, pages, stage.Name) is { } stageError)
                            return Fail(stageError.Message, stageError.Code);
                        ranges.AddRange(group.Select(a =>
                            (stage, new ProductionPageAssignmentRequest(a.AssigneeId, a.PageFrom, a.PageTo), true, a.DueDate)));
                    }
                    if (ranges.Count == 0)
                        return Fail("Phải giao ít nhất một dải trang cho công đoạn đầu.");
                }
                else
                {
                    // N2 (Assign Automation): chỉ giao công đoạn Artist đầu tiên, các công đoạn sau để R1 tự giao khi đến lượt.
                    // Bỏ nhánh Artist kiêm Letterer, nhưng Letterer Producer đã chỉ định trên form thì vẫn giao (không mất dữ liệu nhập).
                    if (cmd.FirstStageOnly) artistStages = [firstArtistStage];

                    // Strict = ô đã giao người khác thì báo xung đột (Pencil, Letterer được chỉ định); công đoạn còn lại
                    // chỉ nhận ô còn trống để không đè lựa chọn Producer đã làm trên lưới.
                    ranges = pageAssignments
                        .SelectMany(r => artistStages.Select(s => (Stage: s, Range: r, Strict: s.Id == firstArtistStage.Id, DueDate: (DateTime?)null)))
                        .Concat(hasLetterers
                            ? cmd.LettererAssignments!.Select(r => (Stage: lettererStage!, Range: r, Strict: true, DueDate: (DateTime?)null))
                            : lettererStage is null || cmd.FirstStageOnly
                                ? []
                                : pageAssignments.Select(r => (Stage: lettererStage, Range: r, Strict: false, DueDate: (DateTime?)null)))
                        .ToList();
                }

                // Kiểm tra người nhận trước mọi thay đổi để lỗi không để lại chương nửa chừng.
                var workspaceId = await _db.Series.AsNoTracking()
                    .Where(s => s.Id == chapter.SeriesId)
                    .Select(s => s.WorkspaceId)
                    .SingleAsync(tct);
                var assigneeIds = ranges.Select(x => x.Range.ArtistId).Distinct().ToList();
                // D10: vai trò người nhận lấy theo Series
                var roles = await SeriesRoles.AssignableRoleMapAsync(_db, workspaceId, chapter.SeriesId, tct);
                foreach (var (stage, range, _, _) in ranges)
                {
                    if (!roles.TryGetValue(range.ArtistId, out var role))
                        return Fail($"Người nhận dải trang {range.PageFrom}-{range.PageTo} không phải thành viên đang hoạt động của Workspace.");
                    if (!stage.CanBeHeldBy(role))
                        return Fail($"Dải trang {range.PageFrom}-{range.PageTo} của '{stage.Name}' cần vai trò {stage.AllowedRole}, người nhận đang là {role}.");
                }

                // Reuse D12's submitted-version hash check and freeze implementation.
                var freeze = await new FreezeChapterScriptCommandHandler(_db, _castGate)
                    .Handle(new FreezeChapterScriptCommand(chapter.Id, cmd.UserId, expectedVersionId), tct);
                if (!freeze.IsSuccess)
                    return Fail(freeze.ErrorMessage!, freeze.ErrorCode ?? ResultErrorCodes.Conflict);

                var lots = new List<StageTaskLotDto>();
                // Q45: chương AI không giao Artist/Letterer thì không sinh lưới (ô trống sẽ chặn duyệt chương); Gate 3 dùng duyệt ảnh AI
                if (!noAssignments)
                {
                    // Từ đây đã ghi DB: lỗi phải ném ra để transaction rollback (ExecuteInTransactionAsync commit cả khi trả Fail).
                    var generated = await new GenerateStageTasksCommandHandler(_db)
                        .Handle(new GenerateStageTasksCommand(chapter.Id, cmd.UserId), tct);
                    if (!generated.IsSuccess)
                        throw new Gate1AbortException(generated.ErrorMessage!, generated.ErrorCode ?? ResultErrorCodes.Conflict);

                    var cells = await _db.StageTasks.AsNoTracking()
                        .Where(t => t.ChapterId == chapter.Id && t.PageId != null && t.Status != StageTaskStatus.Cancelled)
                        .ToListAsync(tct);
                    var lotOwners = await _db.StageTaskLots.AsNoTracking()
                        .Where(l => l.ChapterId == chapter.Id)
                        .ToDictionaryAsync(l => l.Id, l => l.AssigneeUserId, tct);
                    var pageIdByNumber = pages.ToDictionary(p => p.PageNumber, p => p.Id);

                    var lotRequests = new List<StageTaskLotRequest>();
                    foreach (var (stage, range, strict, dueDate) in ranges)
                    {
                        var rangePageIds = Enumerable.Range(range.PageFrom, range.PageTo - range.PageFrom + 1)
                            .Select(n => pageIdByNumber[n]).ToHashSet();
                        var rangeCells = cells.Where(t => t.PipelineStageId == stage.Id && rangePageIds.Contains(t.PageId!.Value)).ToList();
                        if (strict && rangeCells.FirstOrDefault(t => t.LotId is { } lotId && lotOwners[lotId] != range.ArtistId) is not null)
                            throw new Gate1AbortException(
                                $"Dải trang {range.PageFrom}-{range.PageTo} của '{stage.Name}' đã có ô giao cho người khác trên lưới.",
                                ResultErrorCodes.Conflict);
                        var free = rangeCells.Where(t => t.Status == StageTaskStatus.Unassigned).Select(t => t.Id).ToList();
                        if (free.Count > 0)
                            lotRequests.Add(new StageTaskLotRequest(stage.Id, range.ArtistId, free,
                                $"Sản xuất trang {range.PageFrom}-{range.PageTo}", dueDate));
                    }

                    if (lotRequests.Count > 0)
                    {
                        var assigned = await new AssignStageTaskLotsCommandHandler(_db)
                            .Handle(new AssignStageTaskLotsCommand(chapter.Id, cmd.UserId, lotRequests, DryRun: false), tct);
                        if (!assigned.IsSuccess)
                            throw new Gate1AbortException(assigned.ErrorMessage!, assigned.ErrorCode ?? ResultErrorCodes.Conflict);
                        lots.AddRange(assigned.Value!.Lots);
                    }
                }

                if (byStage)
                {
                    // ASG-10: lưu cả công đoạn chưa giao (Chỉ giao công đoạn đầu) để R1 giao theo kế hoạch khi đến lượt.
                    chapter.SetSplitPlan(cmd.SplitMode ?? ProductionSplitMode.ByPage, ChapterSplitPlan.Write(cmd.StageAssignments!));
                    if (cmd.SaveSplitModeAsSeriesDefault && cmd.SplitMode is { } mode)
                        (await _db.Series.FirstAsync(s => s.Id == chapter.SeriesId, tct)).SetDefaultSplitMode(mode);
                }

                _db.AuditLogs.Add(AuditLog.Create(
                    "START_CHAPTER_PRODUCTION",
                    nameof(Chapter),
                    chapter.Id.ToString(),
                    workspaceId,
                    cmd.UserId,
                    changesJson: JsonSerializer.Serialize(new
                    {
                        ChapterStatus = ChapterStatus.InProduction.ToString(),
                        LotCount = lots.Count,
                        TaskCount = lots.Sum(l => l.TaskCount),
                        SplitMode = byStage ? (cmd.SplitMode ?? ProductionSplitMode.ByPage).ToString() : null
                    }),
                    details: "Gate 1: froze script, generated the task grid and assigned production page ranges."));

                await _db.SaveChangesAsync(tct);

                // CF3: kiểm nhất quán script (bằng code) ngay khi script vừa đóng băng, để finding hiện ra sớm cho Editor.
                // Kết quả không chặn Gate 1 (cổng của Gate 1 là Bible); lượt kiểm lúc ApproveChapter mới là cổng chặn.
                await RunConsistencyCheckCommandHandler.RunAsync(_db, new RunConsistencyCheckCommand(chapter.Id, cmd.UserId), tct);

                return Result<StartChapterProductionResultDto>.Success(new(
                    ChapterDetailDtoFactory.Create(chapter), [], lots));
            }, ct);
        }
        catch (Gate1AbortException ex)
        {
            return Fail(ex.Message, ex.Code);
        }
        catch (DbUpdateException)
        {
            return Fail(
                "Không thể bắt đầu sản xuất vì dữ liệu giao việc vừa thay đổi. Vui lòng tải lại và thử lại.",
                ResultErrorCodes.Conflict);
        }
    }

    private static RangeError? ValidateRanges(
        IReadOnlyList<ProductionPageAssignmentRequest> ranges,
        IReadOnlyList<Page> pages,
        string stageName)
    {
        var pageNumbers = pages.Select(p => p.PageNumber).ToHashSet();
        foreach (var range in ranges)
        {
            if (range.ArtistId == Guid.Empty)
                return new("Người nhận việc không hợp lệ.", ResultErrorCodes.Validation);
            if (range.PageFrom > range.PageTo ||
                !pageNumbers.Contains(range.PageFrom) ||
                !pageNumbers.Contains(range.PageTo) ||
                Enumerable.Range(range.PageFrom, range.PageTo - range.PageFrom + 1).Any(n => !pageNumbers.Contains(n)))
                return new(
                    $"Dải trang {range.PageFrom}-{range.PageTo} nằm ngoài các trang của chương.",
                    ResultErrorCodes.Validation);
        }

        for (var i = 0; i < ranges.Count; i++)
        for (var j = i + 1; j < ranges.Count; j++)
        {
            if (ranges[i].PageFrom <= ranges[j].PageTo && ranges[j].PageFrom <= ranges[i].PageTo)
                return new(
                    $"Dải trang {ranges[i].PageFrom}-{ranges[i].PageTo} chồng lấn dải " +
                    $"{ranges[j].PageFrom}-{ranges[j].PageTo} trong cùng stage {stageName}.",
                    ResultErrorCodes.Conflict);
        }

        return null;
    }

    private sealed record RangeError(string Message, string Code);

    private sealed class Gate1AbortException(string message, string code) : Exception(message)
    {
        public string Code { get; } = code;
    }
}
