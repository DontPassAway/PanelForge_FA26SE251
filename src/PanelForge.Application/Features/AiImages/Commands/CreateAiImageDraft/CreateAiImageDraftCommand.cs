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
/// panel thuộc Series (BR-03), Chapter sửa được (BR-12), người gọi đang giữ việc ở panel/trang, công cụ gắn ở bước đó (luật 1),
/// đầu vào đã duyệt của bước trước cho công cụ biến đổi (luật 3), AI bật + quota ảnh + giới hạn hàng đợi theo người và Series.
/// Prompt, template và Bible revision được chốt và lưu ngay (BR-10). Lưu nháp trước khi trả để tải lại trang không mất.
/// <paramref name="ParentDraftId"/> khác null = "Sinh lại kèm yêu cầu": giữ mục đích/kiểu của nháp gốc.
/// <paramref name="EditedPrompt"/>: phần prompt người dùng đã sửa (ràng buộc khoá vẫn do server ghép). <paramref name="DryRun"/> = chỉ
/// trả prompt sẽ dùng (xem trước), không lưu, không xếp hàng, không kiểm quota.
/// <paramref name="DiscardOldest"/>: panel đã đủ <see cref="AiImageDraftRules.MaxPendingPerPanel"/> nháp ở bước này thì Artist đồng ý
/// bỏ bản chờ duyệt cũ nhất (TASK-425.30); không gửi thì trả <see cref="ResultErrorCodes.AiDraftLimit"/> để báo trước.
/// </summary>
public sealed record CreateAiImageDraftCommand(
    Guid SeriesId, Guid PanelId, Guid UserId, AiImageDraftPurpose Purpose, bool BackgroundOnly, string? Instruction,
    Guid? ParentDraftId = null, string? EditedPrompt = null, bool UsePreviousPanel = false, bool DryRun = false,
    bool DiscardOldest = false, bool Finished = false)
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
        // Q45 (Plan 19): Editor sinh ảnh thuần (đủ màu, không chữ) cho panel trên màn AI Studio, không cần giữ ô Artist
        var editorFlow = seriesRole == WorkspaceRole.Editor;

        // BR-03: panel → page → chapter thuộc Series trên route
        var panel = await _db.Panels.AsNoTracking().FirstOrDefaultAsync(p => p.Id == cmd.PanelId, ct);
        var page = panel is null ? null : await _db.Pages.AsNoTracking().FirstOrDefaultAsync(p => p.Id == panel.PageId, ct);
        var chapter = page is null ? null
            : await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == page.ChapterId && c.SeriesId == series.Id, ct);
        if (panel is null || page is null || chapter is null) return Fail("Panel không thuộc Series này.", ResultErrorCodes.NotFound);
        if (!chapter.IsContentEditable)
            return Fail($"Chapter đang ở trạng thái {chapter.Status} (chỉ đọc).", ResultErrorCodes.Conflict);

        AiImageDraft? parent = null;
        if (cmd.ParentDraftId is { } parentId)
        {
            parent = await _db.AiImageDrafts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == parentId && d.SeriesId == series.Id, ct);
            if (parent is null || parent.PanelId != panel.Id) return Fail("Nháp gốc không thuộc panel này.", ResultErrorCodes.NotFound);
            if (!parent.IsFinished) return Fail("Nháp gốc còn đang chạy, chờ xong rồi sinh lại.", ResultErrorCodes.Conflict);
        }
        var purpose = parent?.Purpose ?? cmd.Purpose;
        var finished = parent is not null ? AiImageDraftRules.IsFinished(parent.PromptTemplate) : cmd.Finished;
        if (finished && purpose != AiImageDraftPurpose.Reference && !editorFlow)
            return Fail("Ảnh hoàn chỉnh (màu) đã bỏ qua các bước sản xuất nên chỉ tạo được dạng ảnh tham khảo, không nộp được.",
                ResultErrorCodes.Validation);
        var instruction = string.IsNullOrWhiteSpace(cmd.Instruction) ? parent?.Instruction : cmd.Instruction.Trim();

        PipelineStage stage;
        if (editorFlow)
        {
            if (await AiImageDraftRules.EditorTargetStageAsync(_db, series.Id, ct) is not { } target)
                return Fail("Series chưa có bước vẽ nào đang bật để gắn ảnh AI.", ResultErrorCodes.Conflict);
            stage = target;
            finished = true;
        }
        else
        {
            var heldStageId = await ThumbnailRules.HeldStageAsync(_db, cmd.UserId, chapter.Id, page.Id, panel.Id, null, ct);
            if (heldStageId is null)
                return Fail("Bạn cần đang giữ việc (InProgress) cho panel/trang này mới sinh được ảnh AI.", ResultErrorCodes.Forbidden);
            stage = await _db.PipelineStages.AsNoTracking().FirstAsync(s => s.Id == heldStageId.Value, ct);
        }

        // Ảnh tham khảo: không gắn bước, ai đang giữ bước vẽ nào cũng tạo được. Nháp để nộp: theo công cụ Producer gắn ở bước.
        // Editor luôn dùng Tạo ảnh từ chữ (ảnh thuần cho panel), không theo công cụ của bước Artist.
        var tool = purpose == AiImageDraftPurpose.Reference || editorFlow ? AiImageTool.TextToImage : stage.AiImageTool;
        if (tool == AiImageTool.None)
            return Fail($"Bước '{stage.Name}' chưa được gắn công cụ AI (Producer gắn trong cấu hình pipeline).", ResultErrorCodes.Forbidden);
        if (!_settings.IsImageToolEnabled(tool))
            return Fail($"Công cụ \"{AiImageStageRules.Label(tool)}\" đang tạm tắt (chưa đạt ngưỡng chất lượng).", ResultErrorCodes.AiDisabled);
        if (purpose == AiImageDraftPurpose.Draft && tool == AiImageTool.LineArt && series.AiImageLevel == AiImageLevel.SuggestOnly)
            return Fail("Mức \"Chỉ gợi ý\" không có gợi ý ở bước Lên nét.", ResultErrorCodes.Forbidden);
        var backgroundOnly = tool == AiImageTool.TextToImage && (parent?.BackgroundOnly ?? cmd.BackgroundOnly);

        AssetReference? input = null;
        if (tool is AiImageTool.LineArt or AiImageTool.FlatColor)
        {
            input = await AiImageDraftRules.ApprovedPriorInputAsync(_db, chapter.Id, page.Id, panel.Id, stage.Id, ct);
            if (input is null)
                return Fail("Bước trước chưa có bản đã duyệt cho panel này; công cụ biến đổi chỉ dùng bản đã duyệt.", ResultErrorCodes.Validation);
        }

        // Mục 12 bậc 8: bản đã duyệt của panel liền trước cùng cảnh làm tham chiếu (chỉ Tạo ảnh từ chữ, không áp cho ảnh chỉ nền)
        AssetReference? previous = null;
        if ((cmd.UsePreviousPanel || parent?.PreviousPanelAssetReferenceId is not null) && tool == AiImageTool.TextToImage && !backgroundOnly)
        {
            previous = await AiImageDraftRules.PreviousPanelArtworkAsync(_db, chapter.Id, panel, page, ct);
            if (previous is null)
                return Fail("Panel liền trước (cùng cảnh) chưa có bản đã duyệt để làm tham chiếu.", ResultErrorCodes.Validation);
        }

        var scene = await AiImageDraftRules.LoadSceneAsync(_db, panel, ct);
        if (tool == AiImageTool.TextToImage && string.IsNullOrWhiteSpace(scene.Scene) && string.IsNullOrWhiteSpace(instruction)
            && string.IsNullOrWhiteSpace(cmd.EditedPrompt) && parent is null)
            return Fail("Panel chưa có prompt ảnh hay mô tả. Nhập yêu cầu để AI biết cần vẽ gì.", ResultErrorCodes.Validation);
        // Lên nét và Tô phẳng cũng gửi character sheet (mục 4): giữ đúng nhân vật khi làm sạch nét / chọn màu
        var characters = backgroundOnly ? []
            : await AiImageDraftRules.LoadCharactersAsync(_db, panel.Id, chapter.Id, scene.EntryIds, ct);
        // Sinh lại từ nháp có prompt đã sửa: giữ phần đã sửa, yêu cầu mới (nếu có) nối thêm
        var editedPrompt = !string.IsNullOrWhiteSpace(cmd.EditedPrompt) ? cmd.EditedPrompt.Trim()
            : parent?.PromptTemplate.EndsWith("+edited", StringComparison.Ordinal) == true
                ? AiImageDraftDto.From(parent).EditablePrompt
                  + (string.IsNullOrWhiteSpace(cmd.Instruction) ? "" : $"{Environment.NewLine}Additional request: {cmd.Instruction.Trim()}")
                : null;
        var edited = editedPrompt is not null;
        // Ảnh theo bước đang làm: Pencil ra phác chì, Ink ra nét mực, Color ra màu phẳng (ảnh tham khảo cũng vậy, trừ "Ảnh hoàn chỉnh")
        var medium = finished ? AiImageDraftRules.ImageMedium.Finished : AiImageDraftRules.MediumOf(stage.AiImageTool);
        var editable = edited ? editedPrompt!
            : AiImageDraftRules.BuildEditable(tool, backgroundOnly, _settings.ThumbnailStylePrefix, scene.Scene, characters, instruction,
                previous is not null, medium);
        var prompt = AiImageDraftRules.Compose(editable, AiImageDraftRules.LockedConstraints(tool, backgroundOnly, characters.Count > 0, medium));
        var template = AiImageDraftRules.Template(tool, medium) + (edited ? "+edited" : "");
        var bibleIds = characters.Where(c => c.RevisionId is not null).Select(c => c.RevisionId!.Value).Distinct().ToList();
        AiImageDraft NewDraft(string provider, string model, int? seed = null) => AiImageDraft.Create(series.WorkspaceId, series.Id, chapter.Id, page.Id, panel.Id,
            purpose == AiImageDraftPurpose.Draft ? stage.Id : null, tool, purpose, backgroundOnly, cmd.UserId, instruction,
            prompt, template, JsonSerializer.Serialize(bibleIds), JsonSerializer.Serialize(characters.Select(c => c.EntryId)),
            input?.Id, parent?.Id, provider, model, previous?.Id, AiImageDraftRules.ContentFingerprint(scene, characters), seed);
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
        var chosen = AiImageModels.Choose(_settings, config,
            await AiCredentials.ResolveImageAsync(_db, _keyProtector, config, _settings.GeminiModel, ct), series);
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

        // TASK-425.30: tối đa 3 nháp còn sống mỗi panel ở bước này; đủ thì báo trước, Artist đồng ý thì bỏ bản chờ duyệt cũ nhất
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
