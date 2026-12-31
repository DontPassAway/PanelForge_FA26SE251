using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiConfig.Common;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Application.Features.Bible.Common;
using PanelForge.Application.Features.SeriesPipeline.Common;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Commands.ProcessNextAiImageDraft;

public sealed record ProcessNextAiImageDraftCommand : IRequest<bool>;

public sealed class ProcessNextAiImageDraftCommandHandler(
    IPanelForgeDbContext _db, IAiUsageService _usage, IAiKeyProtector _keyProtector,
    IAiClient _aiClient, IAssetStorage _storage, AiAgentSettings _settings, IUnitOfWork transactions,
    IWorkspaceAuthorizationService auth, IPageFrameRenderer frames, IPageLetteringCompositor compositor,
    ILogger<ProcessNextAiImageDraftCommandHandler> logger) : IRequestHandler<ProcessNextAiImageDraftCommand, bool>
{
    public const string ModelSheetFeature = "AiImages.BibleModelSheet";
    private const int MaxInputBytes = 8 * 1024 * 1024;
    // Ngưỡng chỉnh tay: dưới 0,2% điểm ảnh có chi tiết thì coi như ô trống.
    private const double MinDetailRatio = 0.002;

    private sealed class DraftFailure(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    private sealed record Attempt(int Index, AiImageAttempt Model, ImageGenResponse Response, bool ReceivedImage);
    private sealed record Output(Asset Asset, bool IsNew, AiImageCheckResult? Checks, CanvasTransform? Transform);

    // Trạng thái riêng của một lượt. Pending chỉ giữ bước chưa ghi usage, kể cả khi kiểm ảnh hoặc lưu kho ném lỗi.
    private sealed class Job(AiImageDraft draft)
    {
        public AiImageDraft Draft { get; } = draft;
        public string Feature => Draft.Kind == AiImageDraftKind.Bible ? ModelSheetFeature : AiImageModels.Feature(Draft.PromptTemplate);
        public AiImageModelChoice Choice { get; set; } = null!;
        public AiWorkflowRun? Run { get; set; }
        public string? EntryName { get; set; }
        public Dictionary<string, string> Metadata { get; } = [];
        public List<ImageReference> References { get; } = [];
        public PageGeometry? Geometry { get; set; }
        public PageSlot? PatchSlot { get; set; }
        public IReadOnlyList<PageCanvas>? PatchCanvases { get; set; }
        public byte[]? BaseImage { get; set; }
        public ApprovedPriorPageInput? Prior { get; set; }
        public CanvasTransform? Transform { get; set; }
        public double? Aspect { get; set; }
        public bool Started { get; set; }
        public bool ReceivedAny { get; set; }
        public Attempt? Pending { get; set; }
        public Output? Output { get; set; }
        public DraftFailure? Failure { get; set; }
    }

    public async Task<bool> Handle(ProcessNextAiImageDraftCommand request, CancellationToken ct)
    {
        await SweepAsync(ct);
        var draft = await PickFairAsync(ct);
        if (draft is null) return false;
        var job = new Job(draft);
        var finished = false;
        try
        {
            await PrepareAsync(job, ct);
            if (!await StartAsync(job, ct)) return true;
            await BuildReferencesAsync(job, ct);
            await GenerateAsync(job, ct);
        }
        catch (DraftFailure error) { job.Failure = error; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (job.Started) job.Failure = Interrupted();
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Lỗi xử lý nháp ảnh {DraftId}", draft.Id);
            job.Failure = ex is OperationCanceledException or TimeoutException
                ? new("AI_TIMEOUT", "Nhà cung cấp hết thời gian trả ảnh.")
                : new("AI_IMAGE_PROCESSING_FAILED", "Không xử lý được ảnh nháp. Hãy sinh lại.");
        }
        finally
        {
            if (job.Started || job.Failure is not null)
                finished = await FinishAsync(job);
        }

        if (finished && draft.Status == AiImageDraftStatus.Ready)
        {
            await RecordImageStatAsync(draft.WorkspaceId, ct);
            if (job.Pending is { Model.IsFallbackApi: false } sent && !job.Choice.Pinned)
                await PinSeriesAsync(draft.SeriesId, sent.Model, ct);
        }
        return true;
    }

    private static DraftFailure Interrupted() => new("AI_INTERRUPTED", "Job sinh ảnh bị gián đoạn. Hãy sinh lại.");

    private async Task ReloadBalancesAsync(CancellationToken ct)
    {
        foreach (var config in _db.WorkspaceAiConfigs.Local.ToList())
            await _db.WorkspaceAiConfigs.Entry(config).ReloadAsync(ct);
        foreach (var pool in _db.StudioResourcePools.Local.ToList())
            await _db.StudioResourcePools.Entry(pool).ReloadAsync(ct);
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        var cutoff = DateTime.UtcNow.AddSeconds(-((long)_settings.ImageTimeoutSeconds * AiImageModels.MaxAttempts + 60));
        var stale = await _db.AiImageDrafts.Where(d => d.Status == AiImageDraftStatus.Running && d.StartedAt < cutoff).ToListAsync(ct);
        foreach (var draft in stale)
        {
            try
            {
                await transactions.ExecuteInTransactionAsync(async token =>
                {
                    _db.DiscardChanges();
                    await ReloadBalancesAsync(token);
                    await _db.LockAiImageDraftAsync(draft, token);
                    if (draft.Status != AiImageDraftStatus.Running || draft.StartedAt >= cutoff) return false;
                    var held = draft.TakeReservation();
                    var error = Interrupted();
                    draft.MarkFailed(error.Code, error.Message);
                    draft.ExcludeFromTryLimit();
                    await _db.SaveChangesAsync(token);
                    if (held > 0) await _usage.ReleaseReservedTokensAsync(draft.WorkspaceId, held, token, draft.StartedAt);
                    return true;
                }, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _db.DiscardChanges();
                logger.LogError(ex, "Không thu hồi được nháp {DraftId} bị gián đoạn", draft.Id);
            }
        }
    }

    private async Task<bool> StartAsync(Job job, CancellationToken ct)
    {
        var d = job.Draft;
        var (_, reserved) = await AiImageModels.EstimateAsync(_db, d.WorkspaceId, job.Choice, job.Feature, ct);
        var decision = await transactions.ExecuteInTransactionAsync<AiAvailability?>(async token =>
        {
            _db.DiscardChanges();
            await ReloadBalancesAsync(token);
            await _db.LockAiImageDraftAsync(d, token);
            if (d.Status != AiImageDraftStatus.Queued) return null;
            if (job.Run is { } run)
            {
                run.Touch();
                _db.AiWorkflowRuns.Entry(run).State = EntityState.Added;
            }
            d.Start(job.Run?.Id);
            await _db.SaveChangesAsync(token);
            // TryStart có thể tải lại các entity xung đột xmin. Chỉ ghi khoản giữ lên nháp sau khi nó thành công.
            var result = await _usage.TryStartRequestAsync(d.WorkspaceId, reserved, token);
            if (result.IsAvailable)
            {
                d.HoldReservation(reserved);
                await _db.SaveChangesAsync(token);
            }
            return result;
        }, ct);
        if (decision is null) return false;
        job.Started = true;
        if (!decision.IsAvailable) await RejectQuotaAsync(job, decision, ct);
        return true;
    }

    private async Task RejectQuotaAsync(Job job, AiAvailability decision, CancellationToken ct)
    {
        await _usage.RecordAsync(new AiUsageEntry(job.Draft.WorkspaceId, job.Feature, decision.BlockedReason!.Value,
            ErrorMessage: decision.Message, UserId: job.Draft.RequestedByUserId), ct);
        throw new DraftFailure(decision.ErrorCode, decision.Message ?? "AI không khả dụng.");
    }

    private async Task PrepareAsync(Job job, CancellationToken ct)
    {
        var d = job.Draft;
        var series = await _db.Series.AsNoTracking().FirstOrDefaultAsync(s => s.Id == d.SeriesId && s.WorkspaceId == d.WorkspaceId, ct)
            ?? throw new DraftFailure(ResultErrorCodes.NotFound, "Không tìm thấy bộ truyện của nháp.");
        if (!series.AiEnabled || series.AiImageLevel == AiImageLevel.Off ||
            (d.Kind is AiImageDraftKind.Page or AiImageDraftKind.Patch && series.AiImageLevel != AiImageLevel.DraftPerStep))
            throw new DraftFailure(ResultErrorCodes.AiDisabled, "Bộ truyện không bật chế độ sinh ảnh phù hợp.");
        if (d.Kind != AiImageDraftKind.Bible && !_settings.IsImageToolEnabled(d.Tool))
            throw new DraftFailure("IMAGE_TOOL_DISABLED", "Công cụ sinh ảnh đang tắt.");
        if (!await _db.WorkspaceAiConfigs.AsNoTracking().AnyAsync(c => c.WorkspaceId == d.WorkspaceId, ct))
        {
            _db.WorkspaceAiConfigs.Add(WorkspaceAiConfig.Create(d.WorkspaceId));
            await _db.SaveChangesAsync(ct);
        }
        var availability = await _usage.CheckAvailabilityAsync(d.WorkspaceId, ct);
        if (!availability.IsAvailable) await RejectQuotaAsync(job, availability, ct);
        if (!await _db.StudioWorkspaces.AsNoTracking().AnyAsync(w => w.Id == d.WorkspaceId &&
                (w.StorageQuotaBytes == 0 || w.UsedStorageBytes + AiImageDraftRules.EstimatedImageBytes <= w.StorageQuotaBytes), ct))
            throw new DraftFailure("STORAGE_QUOTA", "Workspace không đủ dung lượng để lưu ảnh AI.");

        var chosen = await AiPageDraftRules.ChooseAsync(_db, _keyProtector, series, ct);
        if (!chosen.IsSuccess) throw new DraftFailure(chosen.ErrorCode!, chosen.ErrorMessage!);
        job.Choice = chosen.Value!;
        var caps = AiImageModels.Capabilities(job.Choice);
        job.Metadata["series"] = series.Title;
        if (d.Kind == AiImageDraftKind.Bible)
        {
            await PrepareBibleAsync(job, caps, ct);
            return;
        }

        // Nháp tham khảo panel không lưu công đoạn. Dùng lại đúng bước mà lệnh tạo đã kiểm.
        var assignedStage = d.Kind == AiImageDraftKind.Panel && d.Purpose == AiImageDraftPurpose.Reference
            ? (await AiImageDraftRules.EditorTargetStageAsync(_db, d.SeriesId, ct))?.Id : d.PipelineStageId;
        var target = d.ChapterId is { } chapterId && d.PageId is { } pageId && assignedStage is { } stageId
            ? await AiPageDraftRules.TargetAsync(_db, chapterId, pageId, stageId, ct) : null;
        if (target is null || target.Series.Id != series.Id)
            throw new DraftFailure("IMAGE_TARGET_MISSING", "Trang hoặc công đoạn không còn thuộc bộ truyện.");
        var (chapter, _, page, stage) = target;
        if (await AiPageDraftRules.AssignmentAsync(_db, auth, chapter, d.WorkspaceId, stage.Id, page.Id, d.RequestedByUserId,
                AiPageDraftRules.CreateStates, ct) is { } denied)
            throw new DraftFailure("IMAGE_ASSIGNMENT_CHANGED", denied.Message);
        if (!chapter.IsContentEditable || chapter.Status == ChapterStatus.PreProduction)
            throw new DraftFailure("CHAPTER_NOT_EDITABLE", "Chương chưa sản xuất hoặc đã khoá.");

        if (d.Kind == AiImageDraftKind.Page)
            await PreparePageAsync(job, target, caps, ct);
        else if (d.Kind == AiImageDraftKind.Patch)
            await PreparePatchAsync(job, target, caps, ct);
        else
        {
            var panel = await _db.Panels.AsNoTracking().FirstOrDefaultAsync(p => p.Id == d.PanelId && p.PageId == page.Id, ct)
                ?? throw new DraftFailure(ResultErrorCodes.NotFound, "Panel của nháp không còn tồn tại.");
            job.Aspect = AiImageDraftRules.PanelAspectRatio(panel.BoundingBox, page.WidthPx, page.HeightPx);
            job.Metadata["panel"] = panel.PanelNumber.ToString();
        }

        job.Metadata["chapter"] = $"{chapter.ChapterNumber:0.##}";
        job.Run = AiWorkflowRun.Create(d.WorkspaceId, d.SeriesId, chapter.Id, d.RequestedByUserId,
            job.Choice.Provider, job.Choice.Model, $"image-draft:{d.Tool}", series.ReadingDirection, 0, chapter.VersionVector, null,
            AiJson.Serialize(new { draftId = d.Id, d.PanelId, d.PageId, stageId = d.PipelineStageId, d.Tool, d.Purpose,
                d.PromptTemplate, d.InputAssetReferenceId, d.Prompt }), d.BibleRevisionIdsJson, AiWorkflowType.ImageDraft);
    }

    private async Task PrepareBibleAsync(Job job, AiImageChainCapabilities caps, CancellationToken ct)
    {
        var d = job.Draft;
        var entry = await _db.BibleEntries.AsNoTracking().Include(e => e.Revisions)
            .FirstOrDefaultAsync(e => e.Id == d.BibleEntryId && _db.SeriesBibles.Any(b => b.Id == e.SeriesBibleId && b.SeriesId == d.SeriesId), ct)
            ?? throw new DraftFailure(ResultErrorCodes.NotFound, "Mục Bible của nháp không còn tồn tại.");
        var ids = JsonSerializer.Deserialize<Guid[]>(d.BibleRevisionIdsJson) ?? [];
        var target = entry.Revisions.FirstOrDefault(r => r.Id == ids.FirstOrDefault());
        if (!await BibleConceptAccess.IsArtistAsync(auth, d.RequestedByUserId, d.SeriesId, ct)
            || !BibleConceptAccess.CanSubmit(entry, target, d.RequestedByUserId))
            throw new DraftFailure(ResultErrorCodes.Forbidden, "Artist không còn được giao thiết kế này.");
        job.EntryName = job.Metadata["bible-entry"] = entry.Name;
        // Phần tử đầu là bản đích. Không gửi chính bản nháp đang chờ vẽ làm ảnh tham chiếu.
        if (ids is [_, var referenceId])
            await RequireSheetsAsync(job, [new(entry.Id, referenceId, [])], caps.BibleSheetLimit, ct);
    }

    private async Task PreparePageAsync(Job job, PageTarget target, AiImageChainCapabilities caps, CancellationToken ct)
    {
        var d = job.Draft;
        var (chapter, _, page, stage) = target;
        if (AiImageStageRules.ToolForStage(stage.Slug) != d.Tool)
            throw new DraftFailure("IMAGE_STAGE_CHANGED", "Công đoạn không còn dùng công cụ của nháp.");
        var snapshot = PageDraftSnapshot.Read(d.GeometrySnapshotJson);
        if (!snapshot.IsSuccess) throw new DraftFailure("IMAGE_SNAPSHOT_INVALID", snapshot.ErrorMessage!);
        var geometry = snapshot.Value!.Geometry;
        if (!caps.Canvases.Contains(geometry.Canvas))
            throw new DraftFailure("IMAGE_CANVAS_UNSUPPORTED", "Chuỗi model hiện tại không hỗ trợ khổ ảnh đã chọn.");
        var panels = await _db.Panels.AsNoTracking().Where(p => p.PageId == page.Id).ToListAsync(ct);
        var live = PageGeometry.Read(page.WidthPx, page.HeightPx, panels, caps.Canvases);
        if (!live.IsSuccess || PageGeometry.Hash(live.Value!) != d.LayoutHash || PageGeometry.Hash(geometry) != d.LayoutHash)
            throw new DraftFailure("IMAGE_LAYOUT_CHANGED", "Khung trang đã thay đổi. Hãy sinh lại.");
        if (d.Tool is AiImageTool.LineArt or AiImageTool.FlatColor)
        {
            var input = await AiImageDraftRules.ResolveApprovedPriorPageInputAsync(_db, chapter.Id, page.Id, stage.Id, ct);
            if (!AiImageDraftRules.MatchesPageInput(d, input))
                throw new DraftFailure("IMAGE_INPUT_CHANGED", "Bản đã duyệt của bước trước không còn khớp với nháp.");
            job.Prior = input;
        }
        job.Geometry = geometry;
        job.Aspect = (double)geometry.Canvas.Width / geometry.Canvas.Height;
        await RequireSheetsAsync(job, snapshot.Value.Sheets, caps.PageSheetLimit(d.Tool), ct);
    }

    private async Task PreparePatchAsync(Job job, PageTarget target, AiImageChainCapabilities caps, CancellationToken ct)
    {
        var d = job.Draft;
        var (chapter, _, page, stage) = target;
        if (AiImageStageRules.ToolForStage(stage.Slug) != d.Tool)
            throw new DraftFailure("IMAGE_STAGE_CHANGED", "Công đoạn không còn dùng công cụ của nháp.");
        var snapshot = PageDraftSnapshot.Read(d.GeometrySnapshotJson);
        if (!snapshot.IsSuccess || snapshot.Value!.ChangeRequestId is not { } changeRequestId
            || d.PatchPanelId is not { } patchPanelId || d.BaseReferenceId is not { } baseRefId)
            throw new DraftFailure("IMAGE_SNAPSHOT_INVALID",
                snapshot.IsSuccess ? "Nháp vá khung thiếu thông tin yêu cầu sửa hoặc bản nền." : snapshot.ErrorMessage!);

        var crOpen = await (from cr in _db.ChangeRequests.AsNoTracking()
                            join t in _db.StageTasks.AsNoTracking() on cr.StageTaskId equals t.Id
                            where cr.Id == changeRequestId
                                  && cr.ChapterId == chapter.Id
                                  && cr.Status == ChangeRequestStatus.Open
                                  && cr.Layer == ChangeRequestLayer.Artwork
                                  && cr.PanelId == patchPanelId
                                  && t.ChapterId == chapter.Id
                                  && t.PageId == page.Id
                                  && t.PipelineStageId == stage.Id
                                  && t.Status != StageTaskStatus.Cancelled
                            select cr.Id).AnyAsync(ct);
        if (!crOpen)
            throw new DraftFailure(ResultErrorCodes.PatchChangeRequestClosed, "Yêu cầu sửa không còn mở hoặc không khớp khung cần vá.");

        var geometry = snapshot.Value.Geometry;
        if (!caps.Canvases.Contains(geometry.Canvas))
            throw new DraftFailure("IMAGE_CANVAS_UNSUPPORTED", "Chuỗi model hiện tại không hỗ trợ khổ ảnh đã chọn.");
        var panels = await _db.Panels.AsNoTracking().Where(p => p.PageId == page.Id).ToListAsync(ct);
        var live = PageGeometry.Read(page.WidthPx, page.HeightPx, panels, caps.Canvases);
        var slot = geometry.Slots.FirstOrDefault(s => s.PanelId == patchPanelId);
        if (!live.IsSuccess || PageGeometry.Hash(live.Value!) != d.LayoutHash || PageGeometry.Hash(geometry) != d.LayoutHash || slot is null)
            throw new DraftFailure("IMAGE_LAYOUT_CHANGED", "Khung trang đã thay đổi. Hãy sinh lại.");

        if (d.Tool is AiImageTool.LineArt or AiImageTool.FlatColor)
        {
            var input = await AiImageDraftRules.ResolveApprovedPriorPageInputAsync(_db, chapter.Id, page.Id, stage.Id, ct);
            if (!AiImageDraftRules.MatchesPageInput(d, input))
                throw new DraftFailure("IMAGE_INPUT_CHANGED", "Bản đã duyệt của bước trước không còn khớp với nháp.");
            job.Prior = input;
        }

        var (baseRef, baseReason) = await AiPageDraftRules.ResolvePatchBaseAsync(_db, page.Id, stage.Id, panels.Select(p => p.Id).ToList(), ct);
        if (baseReason is not null || baseRef?.Id != baseRefId)
            throw new DraftFailure("PATCH_BASE_CHANGED", "Bản cả trang nền đã thay đổi.");

        await RequireSheetsAsync(job, snapshot.Value.Sheets, caps.PatchSheetLimit, ct);
        job.Geometry = geometry;
        job.PatchSlot = slot;
        job.PatchCanvases = caps.Canvases;
        job.Metadata["panel"] = slot.ReadingOrder.ToString();
    }

    private async Task RequireSheetsAsync(Job job, IReadOnlyList<AiImageDraftRules.SheetSource> sources, int limit, CancellationToken ct)
    {
        if (sources.Count > limit) throw new DraftFailure(ResultErrorCodes.AiSheetLimit, "Không đủ chỗ cho ảnh tham chiếu.");
        var sheets = await AiImageDraftRules.LoadSheetsAsync(_db, _storage, job.Draft.SeriesId, sources, limit, requireCanon: true, ct);
        if (sheets.Missing.FirstOrDefault() is { } missing)
            throw new DraftFailure(ResultErrorCodes.AiSheetMissing, missing.Reason);
        job.References.AddRange(sheets.References);
    }

    private async Task BuildReferencesAsync(Job job, CancellationToken ct)
    {
        var draft = job.Draft;
        var references = job.References;
        if (draft.Kind == AiImageDraftKind.Patch)
        {
            var baseImage = await ReadBaseReferenceAsync(draft.BaseReferenceId!.Value, ct);
            job.BaseImage = baseImage;
            try
            {
                var (crop, transform) = frames.CropForPatch(baseImage, job.PatchSlot!, job.Geometry!, job.PatchCanvases!);
                if (crop.Length > MaxInputBytes)
                    crop = frames.AlignInput(crop, new(transform.Canvas, 0, 0, 1, 1), MaxInputBytes);
                job.Transform = transform;
                job.Aspect = (double)transform.Canvas.Width / transform.Canvas.Height;
                references.Insert(0, new(ImageReference.InputLabel, "image/png", Convert.ToBase64String(crop)));
            }
            catch (Exception ex) when (ex is InvalidImageException or InvalidOperationException)
            {
                logger.LogWarning(ex, "Không cắt được bản nền nháp vá {DraftId}", draft.Id);
                throw new DraftFailure("IMAGE_INPUT_UNREADABLE", "Không đọc hoặc cắt được bản cả trang nền.");
            }
            return;
        }
        if (job.Geometry is { } geometry)
        {
            var (guide, transform) = frames.RenderGuide(geometry, geometry.Canvas);
            job.Transform = transform;
            references.Insert(0, new(ImageReference.GuideFrameLabel, "image/png", Convert.ToBase64String(guide)));
            if (job.Prior is { } prior)
            {
                try
                {
                    var source = await AiImageDraftRules.BuildApprovedPriorPageInputAsync(_db, _storage, compositor, draft.PageId!.Value, prior, ct);
                    var aligned = frames.AlignInput(source.Content, transform, MaxInputBytes);
                    references.Insert(0, new(ImageReference.InputLabel, "image/png", Convert.ToBase64String(aligned)));
                }
                catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidImageException or InvalidOperationException)
                {
                    logger.LogWarning(ex, "Không đọc được đầu vào nháp {DraftId}", draft.Id);
                    throw new DraftFailure("IMAGE_INPUT_UNREADABLE", "Không đọc được ảnh đã duyệt của bước trước.");
                }
            }
            return;
        }
        if (draft.Kind != AiImageDraftKind.Panel) return;
        // Thứ tự gửi ảnh tham chiếu (TASK-451): input → bản cha → Character → Location → Prop → panel trước (bỏ panel trước đầu tiên khi chạm trần).
        var caps = AiImageModels.Capabilities(job.Choice);
        var maxRefs = Math.Min(caps.MaxReferences, ImageGenRequest.MaxReferences);
        if (draft.InputAssetReferenceId is { } inputId)
            references.Add(await ReadArtworkAsync(inputId, ct)
                ?? throw new DraftFailure("IMAGE_INPUT_UNREADABLE", "Ảnh đầu vào của bước trước không còn trong kho."));
        if (draft.ParentDraftId is { } parentId && AiImageDraftRules.UsesParentImage(draft.PromptTemplate)
            && references.Count < maxRefs
            && await ReadDraftImageAsync(parentId, ct) is { } parent)
            references.Add(parent);
        if (!draft.BackgroundOnly)
            references.AddRange(await LoadDraftSheetsAsync(draft, caps.PanelSheetLimit(references.Count), ct));
        if (draft.PreviousPanelAssetReferenceId is { } previousId
            && references.Count < maxRefs
            && await ReadArtworkAsync(previousId, ct) is { } previous)
            references.Add(previous with { Label = ImageReference.PreviousPanelLabel });
    }

    private async Task GenerateAsync(Job job, CancellationToken ct)
    {
        var d = job.Draft;
        var attempts = AiImageModels.Usable(job.Choice, job.References.Count);
        for (var i = 0; i < attempts.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (i > 0 && !await _db.AiImageDrafts.AsNoTracking().AnyAsync(x => x.Id == d.Id && x.Status == AiImageDraftStatus.Running, ct))
                throw Interrupted();
            if (job.Run is { } run)
            {
                run.Touch();
                await _db.SaveChangesAsync(ct);
            }
            var model = attempts[i];
            var start = DateTime.UtcNow;
            ImageGenResponse response;
            var prompt = job.References.Any(r => r.Label == ImageReference.PreviousPanelLabel)
                ? d.Prompt
                : AiImageDraftRules.WithoutPreviousPanelInstruction(d.Prompt);
            try
            {
                response = await _aiClient.GenerateImageAsync(new ImageGenRequest(model.Provider, model.Model, model.Credential.ApiKey,
                    prompt, job.References, AccountId: model.Credential.AccountId, AspectRatio: job.Aspect,
                    StrictAspect: job.Geometry is not null, Tool: job.Geometry is null ? null : d.Tool.ToString()), ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TimeoutException || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Lỗi nhà cung cấp ảnh cho nháp {DraftId}", d.Id);
                response = new(false, null, null, false, null, null, start, DateTime.UtcNow, "PROVIDER_ERROR",
                    "Nhà cung cấp không trả được ảnh hoặc đã hết thời gian.");
            }
            var received = !response.SafetyBlocked && !string.IsNullOrWhiteSpace(response.ImageBase64);
            job.ReceivedAny |= received;
            var bytes = received ? TryDecode(response.ImageBase64!) : null;
            var mime = bytes is null ? null : AssetRules.DetectImageContentType(bytes);
            if (response.Succeeded && (mime is null || bytes!.Length > AssetRules.MaxArtworkBytes))
                response = response with { Succeeded = false, ErrorCode = "INVALID_OUTPUT", ErrorMessage = "Ảnh trả về không hợp lệ hoặc quá lớn." };
            job.Pending = new(i + 1, model, response, received);
            ct.ThrowIfCancellationRequested();

            if (i + 1 < attempts.Count && AiImageModels.ShouldTryNext(response, model, attempts[i + 1]))
            {
                await RecordAsync(job, job.Pending, 0, final: false);
                job.Pending = null;
                await _db.SaveChangesAsync(CancellationToken.None);
                continue;
            }
            if (!response.Succeeded)
                throw new DraftFailure(response.SafetyBlocked ? "SAFETY_BLOCKED" : response.ErrorCode ?? ResultErrorCodes.AiUnavailable,
                    response.ErrorMessage ?? "Không sinh được ảnh.");

            AiImageCheckResult? checks = null;
            CanvasTransform? enforcedTransform = null;
            if (d.Kind == AiImageDraftKind.Patch)
            {
                if (!await IsPatchBaseCurrentAsync(d, ct))
                    throw new DraftFailure("PATCH_BASE_CHANGED", "Bản cả trang nền đã thay đổi trong lúc sinh nháp vá.");
                (bytes, mime, checks, enforcedTransform) = CheckPatch(job, bytes!, mime!);
            }
            else if (job.Geometry is not null)
                (bytes, mime, checks, enforcedTransform) = CheckPage(job, bytes!, mime!);
            job.Metadata["source"] = (job.EntryName is null ? $"ai-image-draft {d.Tool}" : "ai-model-sheet") + $" {model.Provider}/{model.Model}";
            job.Output = await StoreAsync(job, bytes!, mime!, checks, enforcedTransform, ct);
            return;
        }
    }

    private (byte[] Bytes, string Mime, AiImageCheckResult Checks, CanvasTransform? Transform) CheckPage(Job job, byte[] image, string mime)
    {
        var transform = job.Transform!;
        if (!frames.MatchesAspect(image, transform))
            return (image, mime, new([new("IMAGE_ASPECT_MISMATCH", "Ảnh trả về sai tỉ lệ. Hãy sinh lại.")], []), null);
        var (png, stats) = frames.Enforce(image, job.Geometry!, transform);
        if (png.Length > AssetRules.MaxArtworkBytes)
            throw new DraftFailure("IMAGE_TOO_LARGE", "Ảnh sau khi ép khung vượt dung lượng artwork cho phép.");
        return (png, "image/png", EvaluateSlots(job, stats), transform);
    }

    private (byte[] Bytes, string Mime, AiImageCheckResult Checks, CanvasTransform? Transform) CheckPatch(Job job, byte[] image, string mime)
    {
        var transform = job.Transform!;
        if (!frames.MatchesAspect(image, transform))
            return (image, mime, new([new("IMAGE_ASPECT_MISMATCH", "Ảnh trả về sai tỉ lệ. Hãy sinh lại.")], []), null);
        var (png, outsideDiff) = frames.Patch(job.BaseImage!, image, transform, job.PatchSlot!, job.Geometry!);
        if (outsideDiff != 0)
            throw new DraftFailure("PATCH_OUTSIDE_CHANGED", "Ảnh sau khi vá làm thay đổi điểm ảnh ngoài vùng khung.");
        if (png.Length > AssetRules.MaxArtworkBytes)
            throw new DraftFailure("IMAGE_TOO_LARGE", "Ảnh sau khi vá vượt dung lượng artwork cho phép.");
        var stat = frames.MeasureSlot(png, job.PatchSlot!, job.Geometry!);
        return (png, "image/png", EvaluateSlots(job, [stat]), transform);
    }

    private static AiImageCheckResult EvaluateSlots(Job job, IEnumerable<SlotStats> stats)
    {
        var errors = new List<AiImageCheckIssue>();
        var warnings = new List<AiImageCheckIssue>();
        var monochrome = AiImageDraftRules.MustBeMonochrome(job.Draft.Kind, job.Draft.Tool, job.Draft.PromptTemplate);
        foreach (var slot in stats)
        {
            if (slot.DetailRatio < MinDetailRatio)
                errors.Add(new("SLOT_EMPTY", "Khung gần như trống.", slot.PanelId));
            if (monochrome && slot.ColorRatio > AiImageDraftRules.MaxMonochromeColorFraction)
                errors.Add(new("SLOT_HAS_COLOR", "Khung cần ảnh đơn sắc.", slot.PanelId));
            if (slot.HasDividerLine)
                warnings.Add(new("SLOT_DIVIDER_LINE", "Có thể có đường chia trong khung.", slot.PanelId));
            // Khung trống đã có lỗi riêng.
            if (slot.FrameMismatch && slot.DetailRatio >= MinDetailRatio)
                warnings.Add(new("SLOT_FRAME_MISMATCH", "Tranh có thể bị vẽ lệch khung của trang. Hãy xem lại trước khi dùng.", slot.PanelId));
        }
        return new(errors, warnings);
    }

    private static DraftFailure StorageQuota() => new("STORAGE_QUOTA", "Vượt quota dung lượng của Workspace, không lưu được ảnh.");

    private async Task<Output> StoreAsync(Job job, byte[] bytes, string mime, AiImageCheckResult? checks,
        CanvasTransform? transform, CancellationToken ct)
    {
        var d = job.Draft;
        if (!await _db.AiImageDrafts.AsNoTracking().AnyAsync(x => x.Id == d.Id && x.Status == AiImageDraftStatus.Running, ct))
            throw Interrupted();
        var hash = AssetRules.ComputeSha256(bytes);
        var existing = await _db.Assets.AsNoTracking().FirstOrDefaultAsync(a => a.WorkspaceId == d.WorkspaceId && a.Sha256 == hash, ct);
        if (existing is not null) return new(existing, false, checks, transform);
        var workspace = await _db.StudioWorkspaces.FirstOrDefaultAsync(w => w.Id == d.WorkspaceId, ct);
        if (workspace is null || !workspace.HasStorageCapacity(bytes.Length)) throw StorageQuota();
        var asset = Asset.Create(d.WorkspaceId, hash, bytes.Length, mime);
        job.Metadata["generated-at"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
        try { await _storage.SaveAsync(asset.StorageKey, bytes, new AssetObjectInfo(mime, job.Metadata), ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Không lưu được ảnh nháp {DraftId}", d.Id);
            throw new DraftFailure("IMAGE_STORAGE_FAILED", "Không lưu được ảnh vào kho. Hãy thử lại sau.");
        }
        return new(asset, true, checks, transform);
    }

    // Không giữ khoá trong lúc gọi AI hay kho ảnh. Khoá và nạp lại nháp trước mọi thao tác trên số dư.
    private Task<bool> FinishAsync(Job job) =>
        transactions.ExecuteInTransactionAsync(async ct =>
        {
            _db.DiscardChanges();
            await ReloadBalancesAsync(ct);
            var d = job.Draft;
            await _db.LockAiImageDraftAsync(d, ct);
            if (job.Started && job.Run is not null)
                await _db.AiWorkflowRuns.Entry(job.Run).ReloadAsync(ct);
            var output = job.Output;
            var failure = job.Failure;
            var ours = job.Started ? d.Status == AiImageDraftStatus.Running : d.Status == AiImageDraftStatus.Queued;
            if (!ours)
            {
                // Vòng quét đã trả hết chỗ. Vẫn ghi phí của ảnh về trễ nhưng không hồi sinh nháp.
                if (job.Pending is { } late && d.ErrorCode == "AI_INTERRUPTED")
                    await RecordAsync(job, Failed(late, Interrupted()), 0, final: true, output);
                await _db.SaveChangesAsync(ct);
                return false;
            }

            var held = d.TakeReservation();
            if (job.ReceivedAny) d.CountReturnedImage();
            else d.ExcludeFromTryLimit();
            if (failure is null && d.Kind == AiImageDraftKind.Patch && !await IsPatchBaseCurrentAsync(d, ct))
            {
                failure = new DraftFailure("PATCH_BASE_CHANGED", "Bản cả trang nền đã thay đổi trong lúc sinh nháp vá.");
                output = null;
            }
            if (output is { IsNew: true } pendingOutput)
            {
                // Trong lúc đợi AI, job khác có thể đã ghi cùng hash hoặc dùng hết dung lượng.
                await _db.LockWorkspaceAsync(d.WorkspaceId, ct);
                var workspace = await _db.StudioWorkspaces.FirstOrDefaultAsync(w => w.Id == d.WorkspaceId, ct);
                if (workspace is not null) await _db.StudioWorkspaces.Entry(workspace).ReloadAsync(ct);
                var duplicate = await _db.Assets.AsNoTracking()
                    .FirstOrDefaultAsync(a => a.WorkspaceId == d.WorkspaceId && a.Sha256 == pendingOutput.Asset.Sha256, ct);
                if (duplicate is not null)
                    output = pendingOutput with { Asset = duplicate, IsNew = false };
                else if (workspace is null || !workspace.TryReserveStorage(pendingOutput.Asset.SizeBytes))
                    failure = StorageQuota();
                else
                    _db.Assets.Entry(pendingOutput.Asset).State = EntityState.Added;
            }
            // Lưu trước RecordAsync: retry xmin của dịch vụ chỉ được phép tính lại token, không lấy chỗ lần nữa.
            await _db.SaveChangesAsync(ct);
            if (job.Pending is { } last)
                await RecordAsync(job, failure is { } f ? Failed(last, f) : last, held, final: true, output);
            else if (held > 0)
                await _usage.ReleaseReservedTokensAsync(d.WorkspaceId, held, ct, d.StartedAt);

            if (failure is { } error)
            {
                d.MarkFailed(error.Code, error.Message);
                if (job.Started && job.Run is { IsActive: true }) job.Run.MarkFailed(error.Code, error.Message);
            }
            else
            {
                var result = output!;
                var model = job.Pending!.Model;
                d.MarkReady(result.Asset.Id, result.Asset.Sha256, model.Provider, model.Model, result.Checks,
                    result.Transform is null ? null : JsonSerializer.Serialize(result.Transform));
                if (job.Run is { IsActive: true }) job.Run.MarkCompleted();
            }
            if (job.Started)
            {
                if (job.Run is not null) AiRunHelpers.NotifyRequesterOfFinish(_db, job.Run);
                else NotifySheetFinished(d, job.EntryName!, failure?.Message);
            }
            await _db.SaveChangesAsync(ct);
            return true;
        }, CancellationToken.None);

    private static Attempt Failed(Attempt attempt, DraftFailure failure) => attempt with
    {
        Response = attempt.Response with { Succeeded = false, ErrorCode = failure.Code, ErrorMessage = failure.Message }
    };

    private async Task RecordAsync(Job job, Attempt step, long held, bool final, Output? output = null)
    {
        var d = job.Draft;
        var (index, model, response, received) = step;
        var charge = received && (!response.Succeeded || output?.Checks?.BlockingErrors.Count > 0);
        if (job.Run is { } run)
        {
            await CopilotGate.RecordAttemptAsync(_db, _usage, run, AiAgentType.Artist, model.Credential, model.Model,
                AiCapability.Image, model.IsFallbackApi, held, job.Feature, d.PromptTemplate,
                new CopilotResponse(response.Succeeded, null, null, d.PromptTemplate, $"image:{model.Provider}", response.PromptTokens,
                    response.CompletionTokens, 0, response.StartedAtUtc, response.CompletedAtUtc, response.ErrorCode, response.ErrorMessage),
                new { provider = model.Provider, model = model.Model, references = job.References.Count,
                    aspectRatio = job.Aspect, timeoutSeconds = _settings.ImageTimeoutSeconds },
                new { draftId = d.Id, d.Tool, d.Prompt, d.InputAssetReferenceId, response.SafetyBlocked },
                response.Succeeded && output is { Asset: var asset }
                    ? AiJson.Serialize(new { draftId = d.Id, assetId = asset.Id, asset.Sha256 }) : null,
                d.RequestedByUserId, CancellationToken.None, index, final, charge);
            return;
        }

        if (AiAlerts.PrimaryRejected(response.ErrorCode, model.IsFallbackApi, primaryAuthFailed: false))
            await AiAlerts.PrimaryRejectedAsync(_db, AiCapability.Image, CancellationToken.None);
        await _usage.RecordAsync(new AiUsageEntry(d.WorkspaceId, job.Feature,
            response.Succeeded ? AiUsageStatus.Succeeded
                : response.ErrorCode == ResultErrorCodes.AiUnavailable ? AiUsageStatus.ProviderUnavailable : AiUsageStatus.Failed,
            Model: model.Model, PromptTokens: response.PromptTokens ?? 0, CompletionTokens: response.CompletionTokens ?? 0,
            ErrorMessage: response.ErrorMessage, DurationMs: (int)Math.Max(0, (response.CompletedAtUtc - response.StartedAtUtc).TotalMilliseconds),
            UserId: d.RequestedByUserId, Provider: model.Provider, CredentialId: model.Credential.CredentialId,
            Capability: AiCapability.Image, IsFallback: model.IsFallbackApi, ReservedTokens: held,
            ReservedAtUtc: d.StartedAt, ChargeActualTokens: charge), CancellationToken.None);
    }

    /// <summary>Model Sheet không có AiWorkflowRun nên báo người yêu cầu trực tiếp, như nháp panel báo qua NotifyRequesterOfFinish.</summary>
    private void NotifySheetFinished(AiImageDraft draft, string entryName, string? error) =>
        _db.Notifications.Add(Notification.Create(draft.RequestedByUserId,
            error is null ? NotificationType.AiRunCompleted : NotificationType.AiRunFailed,
            error is null ? "Model Sheet AI đã xong" : "Không sinh được Model Sheet AI",
            error is null ? $"Nháp Model Sheet của {entryName} đang chờ bạn quyết định." : error,
            seriesId: draft.SeriesId, bibleEntryId: draft.BibleEntryId));

    /// <summary>Thống kê số ảnh đã sinh. Lưu riêng sau giao dịch chốt nháp: lỗi xung đột xmin không hoàn tác nháp.</summary>
    private async Task RecordImageStatAsync(Guid workspaceId, CancellationToken ct)
    {
        var config = await _db.WorkspaceAiConfigs.FirstOrDefaultAsync(c => c.WorkspaceId == workspaceId, ct);
        if (config is null) return;
        config.RecordImages(1);
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { _db.DiscardChanges(); }
    }

    /// <summary>Ảnh AI đầu tiên của Series ghim model chính + dự phòng (TASK-425.34). Lưu riêng: lỗi ghim không làm mất ảnh vừa sinh.</summary>
    private async Task PinSeriesAsync(Guid seriesId, AiImageAttempt succeeded, CancellationToken ct)
    {
        var series = await _db.Series.FirstOrDefaultAsync(s => s.Id == seriesId, ct);
        if (series is null || series.AiImageModel is not null) return;
        var cred = succeeded.Credential;
        // Ghim cả cặp model của API đã trả lời, kể cả khi ảnh ra từ model dự phòng: Series đã ghim vẫn được thử model dự phòng (Q3)
        series.PinAiImageModel(cred.Provider, cred.ImageModel ?? succeeded.Model, cred.ImageFallbackModel);
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { _db.DiscardChanges(); } // Series vừa được sửa: ảnh kế tiếp ghim lại
    }

    /// <summary>Ưu tiên người lâu nhất chưa được chạy job (không ai chiếm hết hàng đợi), rồi job tạo sớm nhất.</summary>
    private async Task<AiImageDraft?> PickFairAsync(CancellationToken ct)
    {
        var candidates = await _db.AiImageDrafts.Where(d => d.Status == AiImageDraftStatus.Queued)
            .OrderBy(d => d.CreatedAt).Take(50).ToListAsync(ct);
        if (candidates.Count == 0) return null;
        var running = await _db.AiImageDrafts.AsNoTracking().Where(d => d.Status == AiImageDraftStatus.Running)
            .Select(d => d.SeriesId).ToListAsync(ct);
        var users = candidates.Select(d => d.RequestedByUserId).Distinct().ToList();
        var lastStart = await _db.AiImageDrafts.AsNoTracking()
            .Where(d => users.Contains(d.RequestedByUserId) && d.StartedAt != null)
            .GroupBy(d => d.RequestedByUserId).Select(g => new { g.Key, Last = g.Max(x => x.StartedAt) })
            .ToDictionaryAsync(x => x.Key, x => x.Last, ct);
        return candidates
            .Where(d => running.Count(s => s == d.SeriesId) < _settings.ImageJobsPerSeries)
            .OrderBy(d => lastStart.GetValueOrDefault(d.RequestedByUserId) ?? DateTime.MinValue).ThenBy(d => d.CreatedAt)
            .FirstOrDefault();
    }

    private async Task<ImageReference?> ReadDraftImageAsync(Guid draftId, CancellationToken ct)
    {
        var asset = await (from d in _db.AiImageDrafts.AsNoTracking()
                           join a in _db.Assets.AsNoTracking() on d.AssetId equals a.Id
                           where d.Id == draftId
                           select new { a.StorageKey, a.ContentType }).FirstOrDefaultAsync(ct);
        return asset is null ? null : (await ReadAsync(asset.StorageKey, asset.ContentType, ct)) is { } image
            ? image with { Label = ImageReference.ParentDraftLabel } : null;
    }

    private async Task<bool> IsPatchBaseCurrentAsync(AiImageDraft d, CancellationToken ct)
    {
        if (d.PageId is not { } pageId || d.PipelineStageId is not { } stageId || d.BaseReferenceId is not { } baseRefId)
            return false;
        var livePanelIds = await _db.Panels.AsNoTracking()
            .Where(p => p.PageId == pageId)
            .Select(p => p.Id)
            .ToListAsync(ct);
        var (baseRef, reason) = await AiPageDraftRules.ResolvePatchBaseAsync(_db, pageId, stageId, livePanelIds, ct);
        return reason is null && baseRef?.Id == baseRefId;
    }

    private async Task<byte[]> ReadBaseReferenceAsync(Guid baseReferenceId, CancellationToken ct)
    {
        var key = await (from r in _db.AssetReferences.AsNoTracking()
                         join a in _db.Assets.AsNoTracking() on r.AssetId equals a.Id
                         where r.Id == baseReferenceId
                         select a.StorageKey).FirstOrDefaultAsync(ct)
            ?? throw new DraftFailure("IMAGE_INPUT_UNREADABLE", "Không tìm thấy bản cả trang nền trong kho.");
        try
        {
            await using var stream = await _storage.OpenReadAsync(key, ct)
                ?? throw new DraftFailure("IMAGE_INPUT_UNREADABLE", "Không đọc được bản cả trang nền từ kho.");
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, ct);
            if (ms.Length == 0) throw new DraftFailure("IMAGE_INPUT_UNREADABLE", "Tệp bản cả trang nền bị rỗng.");
            return ms.ToArray();
        }
        catch (DraftFailure) { throw; }
        catch (Exception ex) when (ex is IOException or HttpRequestException or TimeoutException)
        {
            logger.LogWarning(ex, "Không đọc được bản nền {BaseReferenceId}", baseReferenceId);
            throw new DraftFailure("IMAGE_INPUT_UNREADABLE", "Không đọc được bản cả trang nền từ kho.");
        }
    }

    private async Task<ImageReference?> ReadArtworkAsync(Guid assetReferenceId, CancellationToken ct)
    {
        var asset = await (from r in _db.AssetReferences.AsNoTracking()
                           join a in _db.Assets.AsNoTracking() on r.AssetId equals a.Id
                           where r.Id == assetReferenceId
                           select new { a.StorageKey, a.ContentType }).FirstOrDefaultAsync(ct);
        return asset is null ? null : await ReadAsync(asset.StorageKey, asset.ContentType, ct);
    }

    private async Task<ImageReference?> ReadAsync(string storageKey, string contentType, CancellationToken ct)
    {
        await using var stream = await _storage.OpenReadAsync(storageKey, ct);
        if (stream is null) return null;
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct);
        var bytes = ms.ToArray();
        if (bytes.Length > MaxInputBytes)
        {
            var (width, height) = AssetRules.TryReadImageSize(bytes)
                ?? throw new DraftFailure("IMAGE_INPUT_UNREADABLE", "Không đọc được kích thước ảnh đầu vào.");
            bytes = frames.AlignInput(bytes, new(new(width, height), 0, 0, 1, 1), MaxInputBytes);
            contentType = "image/png";
        }
        return new ImageReference(ImageReference.InputLabel, contentType, Convert.ToBase64String(bytes));
    }

    private static byte[]? TryDecode(string b64)
    {
        try { return Convert.FromBase64String(b64); }
        catch (FormatException) { return null; }
    }

    // Nháp panel/Bible cũ lưu hai mảng riêng, bỏ qua revision null nên không thể ghép theo chỉ số.
    private async Task<List<ImageReference>> LoadDraftSheetsAsync(AiImageDraft draft, int max, CancellationToken ct)
    {
        var entries = JsonSerializer.Deserialize<List<Guid>>(draft.ReferenceEntryIdsJson) ?? [];
        if (entries.Count == 0 || max <= 0) return [];
        var ids = JsonSerializer.Deserialize<List<Guid>>(draft.BibleRevisionIdsJson) ?? [];
        var revisions = await _db.BibleEntryRevisions.AsNoTracking().Where(r => ids.Contains(r.Id))
            .Select(r => new { r.Id, r.BibleEntryId }).ToListAsync(ct);
        var sources = entries.Distinct().Select(entryId => new AiImageDraftRules.SheetSource(
            entryId, revisions.FirstOrDefault(r => r.BibleEntryId == entryId)?.Id, [])).ToList();
        return (await AiImageDraftRules.LoadSheetsAsync(_db, _storage, draft.SeriesId, sources, max, requireCanon: true, ct)).References;
    }
}
