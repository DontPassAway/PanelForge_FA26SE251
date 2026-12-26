using System.Text.Json;
using PanelForge.Application.Features.Bible.Common;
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
/// Artist tạo Model Sheet cho biến thể được giao. Chỉ dùng concept đã khoá Canon làm ảnh tham chiếu.
/// Kiểm quyền, mức AI, quota và giới hạn hàng đợi trước khi lưu; worker nền sinh ảnh. Prompt và bản Bible tham chiếu chốt lúc tạo (BR-10).
/// </summary>
public sealed record CreateBibleAiImageDraftCommand(
    Guid SeriesId, Guid BibleEntryId, Guid UserId, string? Instruction, Guid? ParentDraftId = null, Guid? TargetRevisionId = null)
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
        if (series is null) return Fail("Series này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);
        if (series.AiImageLevel == AiImageLevel.Off)
            return Fail("AI sinh ảnh đang tắt cho Series này. Producer bật ở cài đặt Series.", ResultErrorCodes.AiDisabled);
        if (!await BibleConceptAccess.IsArtistAsync(_auth, cmd.UserId, series.Id, ct))
            return Fail("Chỉ Artist của Series được tạo Model Sheet.", ResultErrorCodes.Forbidden);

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
        var parentTarget = parent == null ? null : AiImageDraftRules.BibleTarget(parent);
        if (cmd.TargetRevisionId.HasValue && parentTarget.HasValue && cmd.TargetRevisionId != parentTarget)
            return Fail("Biến thể không khớp nháp gốc.", ResultErrorCodes.Conflict);
        var targetId = cmd.TargetRevisionId ?? parentTarget;
        var target = targetId == null ? entry.GetDisplayRevision() : entry.Revisions.FirstOrDefault(r => r.Id == targetId);
        if (targetId.HasValue && target == null) return Fail("Không tìm thấy biến thể.", ResultErrorCodes.NotFound);
        if (!BibleConceptAccess.CanSubmit(entry, target, cmd.UserId))
            return Fail("Thiết kế đã giao cho Artist khác.", ResultErrorCodes.Forbidden);
        if (target is { IsLocked: true }) return Fail("Thiết kế này đã khoá Canon nên không sửa được. Muốn đổi, Writer tạo thời kỳ mới.", ResultErrorCodes.CanonLocked);
        if (target != null && !entry.LatestRevisionPerStage().Contains(target))
            return Fail("Hãy tạo Model Sheet cho bản mới nhất của biến thể.", ResultErrorCodes.Conflict);
        var instruction = string.IsNullOrWhiteSpace(cmd.Instruction) ? parent?.Instruction : cmd.Instruction.Trim();

        var config = await _db.WorkspaceAiConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.WorkspaceId == series.WorkspaceId, ct);
        var terms = AiPageDraftRules.BlockedTerms(config?.ImageBlockedTerms ?? [], instruction);
        if (terms.Length > 0) return Result<AiImageDraftDto>.Failure("Lời dặn chứa từ bị cấm.", ResultErrorCodes.AiBlockedTerms, terms);
        var chosen = await AiPageDraftRules.ChooseAsync(_db, _keyProtector, series, ct);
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

        // Mảng truy vết Model Sheet: bản đích trước, sau đó là bản Canon tham chiếu (nếu có).
        var reference = entry.Revisions.Where(r => r.IsLocked && !string.IsNullOrWhiteSpace(r.ConceptImageUrl))
            .OrderByDescending(r => r.LockedAt).ThenBy(r => r.Id).FirstOrDefault();
        var hasReference = reference != null;
        var revisionIds = new[] { target?.Id, reference?.Id }.OfType<Guid>();
        var editable = AiImageDraftRules.BuildModelSheet(entry.Category, entry.Name, AiImageDraftRules.SnapshotDescription(target) ?? entry.Description, instruction);
        if (target != null) editable += $"\nVariant: {target.StageName}";
        var prompt = AiImageDraftRules.Compose(editable, AiImageDraftRules.ModelSheetConstraints(hasReference));

        var draft = AiImageDraft.CreateForBibleEntry(series.WorkspaceId, series.Id, entry.Id, cmd.UserId, instruction, prompt,
            AiImageDraftRules.ModelSheetTemplate, JsonSerializer.Serialize(revisionIds),
            JsonSerializer.Serialize(hasReference ? new[] { entry.Id } : []), parent?.Id, provider, model);
        draft.CreatedBy = cmd.UserId.ToString();
        _db.AiImageDrafts.Add(draft);
        await _db.SaveChangesAsync(ct);

        return Result<AiImageDraftDto>.Success(AiImageDraftDto.From(draft, await AiImageDraftRules.QueuePositionAsync(_db, draft, ct)));
    }
}
