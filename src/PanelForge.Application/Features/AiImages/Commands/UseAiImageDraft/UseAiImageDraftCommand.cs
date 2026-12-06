using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Commands.RunThumbnail;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Application.Features.Assets.Models;
using PanelForge.Application.Features.CanvasElements.Common;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Commands.UseAiImageDraft;

/// <summary>
/// "Dùng" nháp ảnh AI: tạo version artwork MỚI của (Page, Panel, Stage) với nguồn AI (<c>SourceAiImageDraftId</c>); version cũ giữ
/// nguyên (BR-01). Chỉ ở mức "Nháp theo bước", chỉ nháp để nộp, chỉ Editor của Series (Q45), Chapter sửa
/// được (BR-12). Công cụ biến đổi: bản đã duyệt của bước trước phải còn là bản lúc sinh (luật 3), không thì sinh lại.
/// Dữ liệu panel đổi sau khi sinh ("dựa trên nội dung cũ", TASK-425.31): chỉ dùng khi <paramref name="AcceptOutdatedContent"/>.
/// Chạy trong transaction và khoá Chapter trước khi kiểm trạng thái và tính số version (BR-11, Plan 19 AIIMG-01): hai lượt "Dùng" /
/// tải ảnh cùng ô không lấy trùng số version, và Chapter không bị khoá duyệt giữa lúc kiểm và lúc ghi.
/// ponytail: chưa lưu việc đồng ý dùng nội dung cũ vào truy vết; thêm cột trên nháp nếu cần kiểm toán
/// </summary>
public sealed record UseAiImageDraftCommand(Guid SeriesId, Guid DraftId, Guid UserId, bool AcceptOutdatedContent = false)
    : IRequest<Result<AssetReferenceDto>>, ITransactionalCommand;

public sealed class UseAiImageDraftCommandHandler : IRequestHandler<UseAiImageDraftCommand, Result<AssetReferenceDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IPageRepository _pages;
    private readonly IAssetStorage _storage;
    private readonly IImageThumbnailer _images;
    private readonly IWorkspaceAuthorizationService _auth;

    public UseAiImageDraftCommandHandler(IPanelForgeDbContext db, IPageRepository pages, IAssetStorage storage, IImageThumbnailer images,
        IWorkspaceAuthorizationService auth)
    {
        _db = db;
        _auth = auth;
        _pages = pages;
        _storage = storage;
        _images = images;
    }

    private static Result<AssetReferenceDto> Fail(string message, string code) => AiRunHelpers.Fail<AssetReferenceDto>(message, code);

    public async Task<Result<AssetReferenceDto>> Handle(UseAiImageDraftCommand cmd, CancellationToken ct)
    {
        var draft = await _db.AiImageDrafts.FirstOrDefaultAsync(d => d.Id == cmd.DraftId && d.SeriesId == cmd.SeriesId, ct);
        if (draft is null) return Fail("Nháp ảnh AI không tồn tại trong Series này.", ResultErrorCodes.NotFound);
        if (draft.PanelTarget is not var (chapterId, pageId, panelId))
            return Fail("Nháp Model Sheet áp vào mục Bible, không gắn vào panel.", ResultErrorCodes.Validation);
        if (draft.Purpose == AiImageDraftPurpose.Reference || draft.PipelineStageId is not { } stageId)
            return Fail("Ảnh tham khảo chỉ để xem, không nộp được.", ResultErrorCodes.Forbidden);
        if (draft.Status != AiImageDraftStatus.Ready)
            return Fail($"Nháp đang ở trạng thái {draft.Status}, không dùng được.", ResultErrorCodes.Conflict);

        await _db.LockChapterAsync(chapterId, ct);
        var level = await _db.Series.AsNoTracking().Where(s => s.Id == draft.SeriesId).Select(s => s.AiImageLevel).FirstOrDefaultAsync(ct);
        if (level != AiImageLevel.DraftPerStep)
            return Fail(level == AiImageLevel.SuggestOnly
                ? "Series đang ở mức \"Chỉ gợi ý\": ảnh AI chỉ để xem, không gắn vào bản nộp."
                : "AI sinh ảnh đang tắt cho Series này.", ResultErrorCodes.Forbidden);

        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == chapterId, ct);
        if (chapter is null || !await _db.Panels.AsNoTracking().AnyAsync(p => p.Id == panelId && p.PageId == pageId, ct))
            return Fail("Panel của nháp không còn tồn tại trong Chapter.", ResultErrorCodes.Conflict);
        if (!chapter.IsContentEditable)
            return Fail($"Chapter đang ở trạng thái {chapter.Status} (chỉ đọc).", ResultErrorCodes.Conflict);
        if ((await AiChapterSubmissionRules.EvaluateAsync(_db, chapter.Id, ct)).State != AiChapterSubmissionState.Editing)
            return Fail(AiChapterSubmissionRules.SubmittedMessage, ResultErrorCodes.AiChapterSubmitted);
        // Q45 (Plan 19): chỉ Editor của Series chốt ảnh AI cho panel trên AI Studio (không cần giữ ô Artist); Producer duyệt sau (BR-06)
        if (await _auth.GetSeriesMemberRoleAsync(cmd.UserId, draft.SeriesId, ct) != WorkspaceRole.Editor)
            return Fail("Chỉ Editor của Series chốt được ảnh AI (Q45).", ResultErrorCodes.Forbidden);

        if (draft.InputAssetReferenceId is not null)
        {
            var current = await AiImageDraftRules.ApprovedPriorInputAsync(_db, chapter.Id, pageId, panelId, stageId, ct);
            if (current?.Id != draft.InputAssetReferenceId)
                return Fail("Bản đã duyệt của bước trước đã đổi sau khi sinh nháp. Sinh lại từ bản mới.", ResultErrorCodes.Conflict);
        }

        if (draft.ContentFingerprint is not null && !cmd.AcceptOutdatedContent)
        {
            var panel = await _db.Panels.AsNoTracking().FirstAsync(p => p.Id == panelId, ct);
            if (await AiImageDraftRules.CurrentContentFingerprintAsync(_db, panel, chapter.Id, draft.BackgroundOnly, ct) != draft.ContentFingerprint)
                return Fail("Ảnh dựa trên nội dung cũ: mô tả hoặc nhân vật của panel đã đổi sau khi sinh. Đồng ý vẫn dùng, hoặc sinh lại.",
                    ResultErrorCodes.AiDraftOutdated);
        }

        var asset = await _db.Assets.AsNoTracking().FirstOrDefaultAsync(a => a.Id == draft.AssetId && a.WorkspaceId == draft.WorkspaceId, ct);
        if (asset is null || asset.Sha256 != draft.Sha256)
            return Fail("Ảnh của nháp không còn trong kho.", ResultErrorCodes.Conflict);
        // Ảnh phải đúng chất liệu của bước: AI tô màu ở bước phác/nét = bỏ qua các bước sau, không cho làm bản chính
        if (AiImageDraftRules.MustBeMonochrome(draft.Tool, draft.PromptTemplate)
            && await AiImageProvenanceRules.IsColoredAsync(_storage, _images, asset.StorageKey, ct))
            return Fail("Ảnh AI này có màu, trong khi bước này chỉ nhận phác/nét không màu (ảnh màu đã bỏ qua các bước sản xuất). "
                        + "Sinh lại nháp khác.", ResultErrorCodes.Conflict);

        var reference = AssetReference.Create(asset.Id, draft.WorkspaceId, chapter.Id, pageId, stageId,
            await ArtworkWriteRules.NextVersionAsync(_db, pageId, panelId, stageId, ct), null,
            $"ai-draft-{draft.Id:N}", cmd.UserId, panelId, sourceAiImageDraftId: draft.Id);
        reference.CreatedBy = cmd.UserId.ToString();
        _db.AssetReferences.Add(reference);
        draft.MarkUsed(reference.Id, cmd.UserId);
        // ART-06: tranh nét/màu mới có thể làm lệch bóng thoại → cờ Check Balloon Fit, như tải artwork tay
        if (await ArtworkWriteRules.IsLaterArtStageAsync(_db, chapter.SeriesId, stageId, ct))
            await BalloonFitRules.FlagAsync(_db, _pages, pageId, panelId, ct);

        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            return Fail("Có người vừa đổi nháp hoặc tải ảnh lên cùng chỗ này. Tải lại rồi thử lại.", ResultErrorCodes.Conflict);
        }
        return Result<AssetReferenceDto>.Success(AssetReferenceDto.From(reference, asset));
    }
}
