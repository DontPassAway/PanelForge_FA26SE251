using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiConfig.Common;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Commands.CreateBibleAiImageDraft;

/// <summary>
/// Plan 19 AIIMG-02 (Q45): Editor của Series xếp một job sinh ảnh Model Sheet cho mục Bible có thiết kế hình (Nhân vật, Địa điểm,
/// Đạo cụ). Mô tả lấy từ định nghĩa của Writer, Editor thêm yêu cầu; ảnh Concept / reference hiện hành của mục gửi kèm để giữ thiết kế.
/// Kiểm quyền, mức AI, quota và giới hạn hàng đợi trước khi lưu; worker nền sinh ảnh. Prompt và bản Bible tham chiếu chốt lúc tạo (BR-10).
/// </summary>
public sealed record CreateBibleAiImageDraftCommand(
    Guid SeriesId, Guid BibleEntryId, Guid UserId, string? Instruction, Guid? ParentDraftId = null)
    : IRequest<Result<AiImageDraftDto>>;

public sealed class CreateBibleAiImageDraftCommandHandler : IRequestHandler<CreateBibleAiImageDraftCommand, Result<AiImageDraftDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;
    private readonly AiAgentSettings _settings;
    private readonly IAiKeyProtector _keyProtector;

    public CreateBibleAiImageDraftCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth, AiAgentSettings settings,
        IAiKeyProtector keyProtector)
    {
        _db = db;
        _auth = auth;
        _settings = settings;
        _keyProtector = keyProtector;
    }

    private static Result<AiImageDraftDto> Fail(string message, string code) => AiRunHelpers.Fail<AiImageDraftDto>(message, code);

    public async Task<Result<AiImageDraftDto>> Handle(CreateBibleAiImageDraftCommand cmd, CancellationToken ct)
    {
        if (cmd.Instruction is { Length: > CopilotRules.MaxInstructionLength })
            return Fail($"Yêu cầu tối đa {CopilotRules.MaxInstructionLength} ký tự.", ResultErrorCodes.Validation);

        var series = await _db.Series.AsNoTracking().FirstOrDefaultAsync(s => s.Id == cmd.SeriesId, ct);
        if (series is null) return Fail($"Series {cmd.SeriesId} không tồn tại.", ResultErrorCodes.NotFound);
        if (series.AiImageLevel == AiImageLevel.Off)
            return Fail("AI sinh ảnh đang tắt cho Series này. Producer bật ở cài đặt Series.", ResultErrorCodes.AiDisabled);
        if (await _auth.GetSeriesMemberRoleAsync(cmd.UserId, series.Id, ct) != WorkspaceRole.Editor)
            return Fail("Chỉ Editor của Series sinh được ảnh AI (Q45).", ResultErrorCodes.Forbidden);

        // BR-03: mục phải thuộc Bible của Series trên route
        var bibleId = await _db.SeriesBibles.AsNoTracking().Where(b => b.SeriesId == series.Id)
            .Select(b => (Guid?)b.Id).FirstOrDefaultAsync(ct);
        var entry = bibleId is null ? null : await _db.BibleEntries.AsNoTracking().Include(e => e.Revisions)
            .FirstOrDefaultAsync(e => e.Id == cmd.BibleEntryId && e.SeriesBibleId == bibleId.Value, ct);
        if (entry is null) return Fail("Mục Bible không thuộc Series này.", ResultErrorCodes.NotFound);
        if (!entry.IsVisualDesign)
            return Fail("Chỉ sinh Model Sheet cho mục có thiết kế hình (Nhân vật, Địa điểm, Đạo cụ).", ResultErrorCodes.Validation);
        if (entry.IsStub || string.IsNullOrWhiteSpace(entry.Description))
            return Fail("Writer chưa viết định nghĩa cho mục này nên AI chưa biết cần vẽ gì.", ResultErrorCodes.Conflict);

        AiImageDraft? parent = null;
        if (cmd.ParentDraftId is { } parentId)
        {
            parent = await _db.AiImageDrafts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == parentId && d.SeriesId == series.Id, ct);
            if (parent is null || parent.BibleEntryId != entry.Id) return Fail("Nháp gốc không thuộc mục Bible này.", ResultErrorCodes.NotFound);
            if (!parent.IsFinished) return Fail("Nháp gốc còn đang chạy, chờ xong rồi sinh lại.", ResultErrorCodes.Conflict);
        }
        var instruction = string.IsNullOrWhiteSpace(cmd.Instruction) ? parent?.Instruction : cmd.Instruction.Trim();

        var studioTerms = await _db.WorkspaceAiConfigs.AsNoTracking().Where(c => c.WorkspaceId == series.WorkspaceId)
            .Select(c => c.ImageBlockedTerms).FirstOrDefaultAsync(ct) ?? [];
        if (AiPromptBlocklist.FindBlocked([instruction], studioTerms) is { } blocked)
            return Fail($"Yêu cầu có từ bị chặn: \"{blocked}\". Không mô tả theo tên hay phong cách của hoạ sĩ cụ thể. "
                        + "Sửa yêu cầu rồi thử lại (không trừ quota).", ResultErrorCodes.AiPromptBlocked);

        var config = await _db.WorkspaceAiConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.WorkspaceId == series.WorkspaceId, ct);
        if (config is null || !config.IsEnabled)
            return Fail("Tính năng AI chưa được bật cho Workspace này.", ResultErrorCodes.AiDisabled);
        var pendingInWorkspace = await _db.AiImageDrafts.AsNoTracking().CountAsync(d => d.WorkspaceId == series.WorkspaceId
            && (d.Status == AiImageDraftStatus.Queued || d.Status == AiImageDraftStatus.Running), ct);
        if (!config.HasImageQuotaFor(pendingInWorkspace + 1))
            return Fail($"Workspace đã dùng hết quota ảnh tháng này ({config.UsedImagesCurrentMonth}/{config.MonthlyImageQuota}, đang chờ {pendingInWorkspace}).",
                ResultErrorCodes.AiQuotaExceeded);
        var route = await AiRoutes.ResolveAsync(_db, _keyProtector, AiCapability.Image, ct);
        if (!route.IsSuccess) return Fail(route.ErrorMessage!, route.ErrorCode!);
        var chosen = AiImageModels.Choose(route.Value!, series);
        if (!chosen.IsSuccess) return Fail(chosen.ErrorMessage!, chosen.ErrorCode!);
        var (provider, model) = (chosen.Value!.Provider, chosen.Value.Model);

        var mine = await _db.AiImageDrafts.AsNoTracking().CountAsync(d => d.RequestedByUserId == cmd.UserId
            && (d.Status == AiImageDraftStatus.Queued || d.Status == AiImageDraftStatus.Running), ct);
        if (mine >= AiImageDraftRules.MaxQueuedPerUser)
            return Fail($"Bạn đang có {mine} ảnh chờ sinh (tối đa {AiImageDraftRules.MaxQueuedPerUser}). Chờ xong rồi thử lại.", ResultErrorCodes.AiQuotaExceeded);
        var inSeries = await _db.AiImageDrafts.AsNoTracking().CountAsync(d => d.SeriesId == series.Id
            && (d.Status == AiImageDraftStatus.Queued || d.Status == AiImageDraftStatus.Running), ct);
        if (inSeries >= AiImageDraftRules.MaxQueuedPerSeries)
            return Fail($"Series đang có {inSeries} ảnh chờ sinh (tối đa {AiImageDraftRules.MaxQueuedPerSeries}). Chờ xong rồi thử lại.", ResultErrorCodes.AiQuotaExceeded);
        var pendingForEntry = await _db.AiImageDrafts.AsNoTracking().CountAsync(d => d.BibleEntryId == entry.Id
            && (d.Status == AiImageDraftStatus.Queued || d.Status == AiImageDraftStatus.Running || d.Status == AiImageDraftStatus.Ready), ct);
        if (pendingForEntry >= AiImageDraftRules.MaxPendingPerPanel)
            return Fail($"Mục này đang có {pendingForEntry} Model Sheet chờ (tối đa {AiImageDraftRules.MaxPendingPerPanel}). Dùng hoặc bỏ bớt rồi sinh tiếp.",
                ResultErrorCodes.Conflict);

        // Ảnh hiện hành của mục (Concept của bản đang hiển thị, hoặc reference của mục) làm tham chiếu để giữ thiết kế
        var display = entry.GetDisplayRevision();
        var hasReference = !string.IsNullOrWhiteSpace(display?.ConceptImageUrl) || !string.IsNullOrWhiteSpace(entry.ReferenceImageUrl);
        var editable = AiImageDraftRules.BuildModelSheet(entry.Category, entry.Name, entry.Description, instruction);
        var prompt = AiImageDraftRules.Compose(editable, AiImageDraftRules.ModelSheetConstraints(hasReference));
        int? seed = ImageProviders.SupportsSeed(provider, model) ? Random.Shared.Next(1, int.MaxValue) : null;

        var draft = AiImageDraft.CreateForBibleEntry(series.WorkspaceId, series.Id, entry.Id, cmd.UserId, instruction, prompt,
            AiImageDraftRules.ModelSheetTemplate, JsonSerializer.Serialize(display is null ? [] : new[] { display.Id }),
            JsonSerializer.Serialize(hasReference ? new[] { entry.Id } : []), parent?.Id, provider, model, seed);
        draft.CreatedBy = cmd.UserId.ToString();
        _db.AiImageDrafts.Add(draft);
        await _db.SaveChangesAsync(ct);

        return Result<AiImageDraftDto>.Success(AiImageDraftDto.From(draft, await AiImageDraftRules.QueuePositionAsync(_db, draft, ct)));
    }
}
