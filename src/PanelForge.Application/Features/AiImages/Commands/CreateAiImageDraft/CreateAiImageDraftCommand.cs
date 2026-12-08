using System.Text.Json;
using MediatR;
using PanelForge.Application.Features.SeriesPipeline.Common;
using PanelForge.AI.Contracts;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Commands.RunThumbnail;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiConfig.Common;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Commands.CreateAiImageDraft;

/// <summary>
/// Xếp một job nháp ảnh AI cho panel (TASK-425.5/6/8/9/13). Kiểm hết quyền và luật TRƯỚC khi vào hàng đợi: mức AI của Series,
/// panel thuộc Series (BR-03), Chapter sửa được (BR-12), người gọi là Editor của Series (Q45), AI bật + quota ảnh + giới hạn hàng đợi
/// theo người và Series.
/// Prompt, template và Bible revision được chốt và lưu ngay (BR-10). Lưu nháp trước khi trả để tải lại trang không mất.
/// <paramref name="ParentDraftId"/> khác null = "Sinh lại kèm yêu cầu": giữ mục đích/kiểu của nháp gốc.
/// <paramref name="EditedPrompt"/>: phần prompt người dùng đã sửa (ràng buộc khoá vẫn do server ghép). <paramref name="DryRun"/> = chỉ
/// trả prompt sẽ dùng (xem trước), không lưu, không xếp hàng, không kiểm quota.
/// <paramref name="DiscardOldest"/>: panel đã đủ <see cref="AiImageDraftRules.MaxPendingPerPanel"/> nháp ở bước này thì Editor đồng ý
/// bỏ bản chờ duyệt cũ nhất (TASK-425.30); không gửi thì trả <see cref="ResultErrorCodes.AiDraftLimit"/> để báo trước.
/// </summary>
public sealed record CreateAiImageDraftCommand(
    Guid SeriesId, Guid PanelId, Guid UserId, AiImageDraftPurpose Purpose, bool BackgroundOnly, string? Instruction,
    Guid? ParentDraftId = null, string? EditedPrompt = null, bool UsePreviousPanel = false, bool DryRun = false,
    bool DiscardOldest = false, bool UseParentAsReference = false)
    : IRequest<Result<AiImageDraftDto>>;

public sealed class CreateAiImageDraftCommandHandler : IRequestHandler<CreateAiImageDraftCommand, Result<AiImageDraftDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;
    private readonly AiAgentSettings _settings;
    private readonly IAiKeyProtector _keyProtector;

    public CreateAiImageDraftCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth, AiAgentSettings settings,
        IAiKeyProtector keyProtector)
    {
        _db = db;
        _auth = auth;
        _settings = settings;
        _keyProtector = keyProtector;
    }

    private static Result<AiImageDraftDto> Fail(string message, string code) => AiRunHelpers.Fail<AiImageDraftDto>(message, code);

    public async Task<Result<AiImageDraftDto>> Handle(CreateAiImageDraftCommand cmd, CancellationToken ct)
    {
        if (cmd.Instruction is { Length: > CopilotRules.MaxInstructionLength })
            return Fail($"instruction tối đa {CopilotRules.MaxInstructionLength} ký tự.", ResultErrorCodes.Validation);
        if (cmd.EditedPrompt is { Length: > AiImageDraftRules.MaxEditedPromptChars })
            return Fail($"Prompt sửa tối đa {AiImageDraftRules.MaxEditedPromptChars} ký tự.", ResultErrorCodes.Validation);
        if (!Enum.IsDefined(cmd.Purpose))
            return Fail($"purpose '{cmd.Purpose}' không hợp lệ (Draft | Reference).", ResultErrorCodes.Validation);

        var series = await _db.Series.AsNoTracking().FirstOrDefaultAsync(s => s.Id == cmd.SeriesId, ct);
        if (series is null) return Fail($"Series {cmd.SeriesId} không tồn tại.", ResultErrorCodes.NotFound);
        if (series.AiImageLevel == AiImageLevel.Off)
            return Fail("AI sinh ảnh đang tắt cho Series này. Producer bật ở cài đặt Series.", ResultErrorCodes.AiDisabled);
        var seriesRole = await _auth.GetSeriesMemberRoleAsync(cmd.UserId, series.Id, ct);
        if (seriesRole is null)
            return Fail("Bạn không thuộc Series này.", ResultErrorCodes.Forbidden);
        // Q45 (Plan 19): chỉ Editor sinh ảnh thuần (đủ màu, không chữ) cho panel trên màn AI Studio, không cần giữ ô Artist.
        // Artist vẽ tay; Producer duyệt ảnh nên không tự sinh (BR-06).
        if (seriesRole != WorkspaceRole.Editor)
            return Fail("Chỉ Editor của Series sinh được ảnh AI (Q45).", ResultErrorCodes.Forbidden);

        // BR-03: panel → page → chapter thuộc Series trên route
        var panel = await _db.Panels.AsNoTracking().FirstOrDefaultAsync(p => p.Id == cmd.PanelId, ct);
        var page = panel is null ? null : await _db.Pages.AsNoTracking().FirstOrDefaultAsync(p => p.Id == panel.PageId, ct);
        var chapter = page is null ? null
            : await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == page.ChapterId && c.SeriesId == series.Id, ct);
        if (panel is null || page is null || chapter is null) return Fail("Panel không thuộc Series này.", ResultErrorCodes.NotFound);
        if (!chapter.IsContentEditable)
            return Fail($"Chapter đang ở trạng thái {chapter.Status} (chỉ đọc).", ResultErrorCodes.Conflict);
        // Plan 19 §6.8: ảnh panel đọc kịch bản đã chốt, nên chỉ sinh sau Gate 1 như luồng thường (Artist chỉ vẽ khi chương InProduction).
        if (chapter.Status == ChapterStatus.PreProduction)
            return Result<AiImageDraftDto>.Failure(
                "Chương chưa bắt đầu sản xuất: kịch bản cần được duyệt và Producer chốt Gate 1 trước khi sinh ảnh.",
                ResultErrorCodes.AiChapterNotStarted,
                new { chapterStatus = chapter.Status.ToString(), scriptStatus = chapter.ScriptStatus.ToString() });
        if ((await AiChapterSubmissionRules.EvaluateAsync(_db, chapter.Id, ct)).State != AiChapterSubmissionState.Editing)
            return Fail(AiChapterSubmissionRules.SubmittedMessage, ResultErrorCodes.AiChapterSubmitted);

        AiImageDraft? parent = null;
        if (cmd.ParentDraftId is { } parentId)
        {
            parent = await _db.AiImageDrafts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == parentId && d.SeriesId == series.Id, ct);
            if (parent is null || parent.PanelId != panel.Id) return Fail("Nháp gốc không thuộc panel này.", ResultErrorCodes.NotFound);
            if (!parent.IsFinished) return Fail("Nháp gốc còn đang chạy, chờ xong rồi sinh lại.", ResultErrorCodes.Conflict);
        }
        // Plan 19 §6.8: sinh lại từ ảnh nháp gốc (giữ bố cục, chỉ đổi theo yêu cầu). Cloudflare không nhận ảnh đầu vào nên chỉ Gemini dùng.
        if (cmd.UseParentAsReference && parent?.AssetId is null)
            return Fail("Chỉ dùng được ảnh nháp gốc làm tham chiếu khi nháp gốc đã có ảnh.", ResultErrorCodes.Validation);
        var purpose = parent?.Purpose ?? cmd.Purpose;
        var instruction = string.IsNullOrWhiteSpace(cmd.Instruction) ? parent?.Instruction : cmd.Instruction.Trim();

        // Ảnh gắn vào bước vẽ bật cuối cùng để FinalArtwork đọc ra bản cuối. Luôn Tạo ảnh từ chữ, ảnh hoàn chỉnh.
        if (await AiImageDraftRules.EditorTargetStageAsync(_db, series.Id, ct) is not { } stage)
            return Fail("Series chưa có bước vẽ nào đang bật để gắn ảnh AI.", ResultErrorCodes.Conflict);
        const AiImageTool tool = AiImageTool.TextToImage;
        if (!_settings.IsImageToolEnabled(tool))
            return Fail($"Công cụ \"{AiImageStageRules.Label(tool)}\" đang tạm tắt (chưa đạt ngưỡng chất lượng).", ResultErrorCodes.AiDisabled);
        var backgroundOnly = parent?.BackgroundOnly ?? cmd.BackgroundOnly;

        // Mục 12 bậc 8: bản đã duyệt của panel liền trước cùng cảnh làm tham chiếu (chỉ Tạo ảnh từ chữ, không áp cho ảnh chỉ nền)
        AssetReference? previous = null;
        if ((cmd.UsePreviousPanel || parent?.PreviousPanelAssetReferenceId is not null) && !backgroundOnly)
        {
            previous = await AiImageDraftRules.PreviousPanelArtworkAsync(_db, chapter.Id, panel, page, ct);
            if (previous is null)
                return Fail("Panel liền trước (cùng cảnh) chưa có bản đã duyệt để làm tham chiếu.", ResultErrorCodes.Validation);
        }

        var scene = await AiImageDraftRules.LoadSceneAsync(_db, panel, ct);
        if (string.IsNullOrWhiteSpace(scene.Scene) && string.IsNullOrWhiteSpace(instruction)
            && string.IsNullOrWhiteSpace(cmd.EditedPrompt) && parent is null)
            return Fail("Panel chưa có prompt ảnh hay mô tả. Nhập yêu cầu để AI biết cần vẽ gì.", ResultErrorCodes.Validation);
        var characters = backgroundOnly ? []
            : await AiImageDraftRules.LoadCharactersAsync(_db, panel.Id, chapter.Id, scene.EntryIds, ct);
        // Sinh lại từ nháp có prompt đã sửa: giữ phần đã sửa, yêu cầu mới (nếu có) nối thêm
        var editedPrompt = !string.IsNullOrWhiteSpace(cmd.EditedPrompt) ? cmd.EditedPrompt.Trim()
            : parent?.PromptTemplate.EndsWith("+edited", StringComparison.Ordinal) == true
                ? AiImageDraftDto.From(parent).EditablePrompt
                  + (string.IsNullOrWhiteSpace(cmd.Instruction) ? "" : $"{Environment.NewLine}Additional request: {cmd.Instruction.Trim()}")
                : null;
        var edited = editedPrompt is not null;
        const AiImageDraftRules.ImageMedium medium = AiImageDraftRules.ImageMedium.Finished;
        var editable = edited ? editedPrompt!
            : AiImageDraftRules.BuildEditable(tool, backgroundOnly, _settings.ThumbnailStylePrefix, scene.Scene, characters, instruction,
                previous is not null, medium, scene.Script);
        if (cmd.UseParentAsReference && !editable.Contains(AiImageDraftRules.ParentImageLine, StringComparison.Ordinal))
            editable = editable + Environment.NewLine + AiImageDraftRules.ParentImageLine;
        var prompt = AiImageDraftRules.Compose(editable, AiImageDraftRules.LockedConstraints(tool, backgroundOnly, characters.Count > 0, medium));
        var template = AiImageDraftRules.Template(tool, medium) + (cmd.UseParentAsReference ? AiImageDraftRules.ParentImageSuffix : "")
            + (edited ? "+edited" : "");
        var bibleIds = characters.Where(c => c.RevisionId is not null).Select(c => c.RevisionId!.Value).Distinct().ToList();
        AiImageDraft NewDraft(string provider, string model, int? seed = null) => AiImageDraft.Create(series.WorkspaceId, series.Id, chapter.Id, page.Id, panel.Id,
            purpose == AiImageDraftPurpose.Draft ? stage.Id : null, tool, purpose, backgroundOnly, cmd.UserId, instruction,
            prompt, template, JsonSerializer.Serialize(bibleIds), JsonSerializer.Serialize(characters.Select(c => c.EntryId)),
            null, parent?.Id, provider, model, previous?.Id, AiImageDraftRules.ContentFingerprint(scene, characters), seed);
        // TASK-425.32: từ cấm phía mình (mẫu "theo phong cách hoạ sĩ X" + danh sách của Studio) ở yêu cầu thêm và prompt sửa tay,
        // kiểm trước khi xếp hàng: bị chặn thì không tạo nháp, không trừ quota, không tự thử lại. Xem trước cũng báo luôn.
        // ponytail: từ cấm thêm sau khi nháp đã vào hàng đợi không chặn nháp đó; kiểm lại trong worker nếu cần
        var studioTerms = await _db.WorkspaceAiConfigs.AsNoTracking().Where(c => c.WorkspaceId == series.WorkspaceId)
            .Select(c => c.ImageBlockedTerms).FirstOrDefaultAsync(ct) ?? [];
        if (AiPromptBlocklist.FindBlocked([instruction, editedPrompt], studioTerms) is { } blocked)
            return Fail($"Yêu cầu có từ bị chặn: \"{blocked}\". Không mô tả theo tên hay phong cách của hoạ sĩ cụ thể; "
                        + "phong cách lấy từ mô tả của Series. Sửa yêu cầu rồi thử lại (không trừ quota).", ResultErrorCodes.AiPromptBlocked);

        if (cmd.DryRun)
        {
            var (p, m) = ThumbnailRules.ResolveProvider(_settings);
            return Result<AiImageDraftDto>.Success(AiImageDraftDto.From(NewDraft(p ?? _settings.ImageProvider, m)));
        }

        // ── Cổng rẻ trước khi vào hàng đợi; worker kiểm lại đầy đủ (quota token, credential) lúc chạy ──
        var config = await _db.WorkspaceAiConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.WorkspaceId == series.WorkspaceId, ct);
        if (config is null || !config.IsEnabled)
            return Fail("Tính năng AI chưa được bật cho Workspace này.", ResultErrorCodes.AiDisabled);
        var pendingInWorkspace = await _db.AiImageDrafts.AsNoTracking().CountAsync(d => d.WorkspaceId == series.WorkspaceId
            && (d.Status == AiImageDraftStatus.Queued || d.Status == AiImageDraftStatus.Running), ct);
        if (!config.HasImageQuotaFor(pendingInWorkspace + 1))
            return Fail($"Workspace đã dùng hết quota ảnh tháng này ({config.UsedImagesCurrentMonth}/{config.MonthlyImageQuota}, đang chờ {pendingInWorkspace}).",
                ResultErrorCodes.AiQuotaExceeded);
        // TASK-425.34: model theo API ảnh của Studio / model ghim của Series (worker chọn lại lúc chạy, có thể sang model dự phòng)
        var route = await AiRoutes.ResolveAsync(_db, _keyProtector, AiCapability.Image, ct);
        if (!route.IsSuccess) return Fail(route.ErrorMessage!, route.ErrorCode!);
        var chosen = AiImageModels.Choose(route.Value!, series);
        if (!chosen.IsSuccess) return Fail(chosen.ErrorMessage!, chosen.ErrorCode!);
        var (provider, model) = (chosen.Value!.Provider, chosen.Value.Model);

        // TASK-425.11: giới hạn theo người và theo Series để một người không chiếm hết hàng đợi
        var mine = await _db.AiImageDrafts.AsNoTracking().CountAsync(d => d.RequestedByUserId == cmd.UserId
            && (d.Status == AiImageDraftStatus.Queued || d.Status == AiImageDraftStatus.Running), ct);
        if (mine >= AiImageDraftRules.MaxQueuedPerUser)
            return Fail($"Bạn đang có {mine} ảnh chờ sinh (tối đa {AiImageDraftRules.MaxQueuedPerUser}). Chờ xong rồi thử lại.", ResultErrorCodes.AiQuotaExceeded);
        var inSeries = await _db.AiImageDrafts.AsNoTracking().CountAsync(d => d.SeriesId == series.Id
            && (d.Status == AiImageDraftStatus.Queued || d.Status == AiImageDraftStatus.Running), ct);
        if (inSeries >= AiImageDraftRules.MaxQueuedPerSeries)
            return Fail($"Series đang có {inSeries} ảnh chờ sinh (tối đa {AiImageDraftRules.MaxQueuedPerSeries}). Chờ xong rồi thử lại.", ResultErrorCodes.AiQuotaExceeded);

        // TASK-425.30: tối đa 3 nháp còn sống mỗi panel ở bước này; đủ thì báo trước, Editor đồng ý thì bỏ bản chờ duyệt cũ nhất
        // (trừ nháp gốc đang sinh lại, để còn so). ponytail: hai yêu cầu cùng lúc có thể vượt 3 một bản; khoá theo panel nếu cần
        if (purpose == AiImageDraftPurpose.Draft)
        {
            var pending = await _db.AiImageDrafts.Where(d => d.PanelId == panel.Id && d.PipelineStageId == stage.Id
                && d.Purpose == AiImageDraftPurpose.Draft
                && (d.Status == AiImageDraftStatus.Queued || d.Status == AiImageDraftStatus.Running || d.Status == AiImageDraftStatus.Ready))
                .ToListAsync(ct);
            var excess = pending.Count - AiImageDraftRules.MaxPendingPerPanel + 1;
            if (excess > 0)
            {
                var oldest = pending.Where(d => d.Status == AiImageDraftStatus.Ready && d.Id != parent?.Id)
                    .OrderBy(d => d.CompletedAt ?? d.CreatedAt).Take(excess).ToList();
                if (oldest.Count < excess)
                    return Fail($"Panel đang có {pending.Count} nháp AI ở bước này (tối đa {AiImageDraftRules.MaxPendingPerPanel}) và chưa có "
                                + "bản chờ duyệt nào bỏ được. Chờ sinh xong rồi thử lại.", ResultErrorCodes.Conflict);
                if (!cmd.DiscardOldest)
                    return Result<AiImageDraftDto>.Failure(
                        $"Panel đã có {pending.Count} nháp chờ duyệt ở bước này (tối đa {AiImageDraftRules.MaxPendingPerPanel}). "
                        + "Sinh tiếp sẽ bỏ bản cũ nhất.", ResultErrorCodes.AiDraftLimit,
                        new { discardDraftIds = oldest.Select(d => d.Id).ToList() });
                foreach (var d in oldest)
                {
                    d.Discard(cmd.UserId);
                    d.UpdatedBy = cmd.UserId.ToString();
                }
            }
        }

        // TASK-425.34: "Sinh lại kèm yêu cầu" cùng model giữ seed của nháp gốc (seed chỉ có nghĩa trong một model);
        // model không nhận seed thì không lưu
        int? seed = !ImageProviders.SupportsSeed(provider, model) ? null
            // Nháp gốc lỗi (vd. bộ lọc an toàn chặn ảnh) thì đổi seed: giữ seed cũ dễ ra lại đúng ảnh bị chặn
            : parent is { Seed: { } kept, Status: AiImageDraftStatus.Ready or AiImageDraftStatus.Used or AiImageDraftStatus.Discarded }
              && parent.Provider == provider && parent.Model == model ? kept
            : Random.Shared.Next(1, int.MaxValue);
        var draft = NewDraft(provider, model, seed);
        draft.CreatedBy = cmd.UserId.ToString();
        _db.AiImageDrafts.Add(draft);
        await _db.SaveChangesAsync(ct);

        return Result<AiImageDraftDto>.Success(AiImageDraftDto.From(draft, await AiImageDraftRules.QueuePositionAsync(_db, draft, ct)));
    }
}
