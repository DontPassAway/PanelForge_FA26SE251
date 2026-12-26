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
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Commands.UseAiImageDraft;

/// <summary>
/// "Dùng" nháp ảnh AI (Panel, Page hoặc Patch): tạo version artwork MỚI của (Page, Panel?, Stage) với nguồn AI
/// (<c>SourceAiImageDraftId</c>); version cũ giữ nguyên (BR-01). Chỉ ở mức "Nháp theo bước", chỉ nháp để nộp, chỉ Artist được giao ô
/// (trang × công đoạn), Chapter sửa được (BR-12). Kiểm lại mã băm khung, đầu vào bước trước (và bản nền với Patch), dấu vân tay nội dung,
/// ảnh trong kho và chất liệu đơn sắc. Chạy trong transaction và khoá Chapter trước khi đọc lại và tính số version (BR-11).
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

    private static Result<AssetReferenceDto> Fail(string message, string code, object? details = null) =>
        Result<AssetReferenceDto>.Failure(message, code, details);

    public async Task<Result<AssetReferenceDto>> Handle(UseAiImageDraftCommand cmd, CancellationToken ct)
    {
        var probe = await _db.AiImageDrafts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == cmd.DraftId && d.SeriesId == cmd.SeriesId, ct);
        if (probe is null) return Fail("Nháp ảnh AI không tồn tại trong Series này.", ResultErrorCodes.NotFound);
        if (probe.Kind == AiImageDraftKind.Bible || probe.ChapterId is not { } chapterId || probe.PageId is not { } pageId)
            return Fail("Nháp Model Sheet áp vào mục Bible, không gắn vào trang hay panel.", ResultErrorCodes.Validation);
        if (probe.Purpose == AiImageDraftPurpose.Reference || probe.PipelineStageId is not { } stageId)
            return Fail("Ảnh tham khảo chỉ để xem, không nộp được.", ResultErrorCodes.Forbidden);
        if (probe.Kind == AiImageDraftKind.Panel && probe.PanelId is null)
            return Fail("Nháp panel thiếu thông tin khung.", ResultErrorCodes.Validation);

        await _db.LockChapterAsync(chapterId, ct);

        var draft = await _db.AiImageDrafts.FirstOrDefaultAsync(d => d.Id == cmd.DraftId && d.SeriesId == cmd.SeriesId, ct);
        if (draft is null) return Fail("Nháp ảnh AI không tồn tại trong Series này.", ResultErrorCodes.NotFound);
        if (draft.Status != AiImageDraftStatus.Ready)
            return Fail($"Nháp đang ở trạng thái {draft.Status}, không dùng được.", ResultErrorCodes.Conflict);
        if (draft.CheckResult is { BlockingErrors.Count: > 0 } check)
            return Fail("Nháp có lỗi kiểm tra chặn, không dùng được.", ResultErrorCodes.Conflict, check.BlockingErrors);
        if (draft.Kind == AiImageDraftKind.Patch && draft.CheckResult is null)
            return Fail("Nháp vá khung chưa có kết quả kiểm tra nên không dùng được.", ResultErrorCodes.Conflict);

        var series = await _db.Series.AsNoTracking().Where(s => s.Id == draft.SeriesId)
            .Select(s => new { s.AiEnabled, s.AiImageLevel }).FirstOrDefaultAsync(ct);
        if (series is null || !series.AiEnabled || series.AiImageLevel != AiImageLevel.DraftPerStep)
            return Fail(series?.AiEnabled == true && series.AiImageLevel == AiImageLevel.SuggestOnly
                ? "Series đang ở mức \"Chỉ gợi ý\": ảnh AI chỉ để xem, không gắn vào bản nộp."
                : "AI sinh ảnh đang tắt cho Series này.", ResultErrorCodes.Forbidden);

        var target = await AiPageDraftRules.TargetAsync(_db, chapterId, pageId, stageId, ct);
        if (target is null || target.Series.Id != draft.SeriesId)
            return Fail("Trang, chương hoặc công đoạn của nháp không còn hợp lệ.", ResultErrorCodes.Conflict);
        if (!target.Chapter.IsContentEditable || target.Chapter.Status == ChapterStatus.PreProduction)
            return Fail($"Chapter đang ở trạng thái {target.Chapter.Status} (chỉ đọc hoặc chưa sản xuất).", ResultErrorCodes.Conflict);
        if (await AiPageDraftRules.AssignmentAsync(_db, _auth, target.Chapter, draft.WorkspaceId, stageId, pageId, cmd.UserId,
                AiPageDraftRules.UseStates, ct) is { } denied)
            return Fail(denied.Message, denied.Code);

        var isPageOrPatch = draft.Kind is AiImageDraftKind.Page or AiImageDraftKind.Patch;
        List<Panel>? panels = null;
        int? patchVersion = null; // Patch: version mới = bản nền đã kiểm + 1; bản chen vào giữa thành xung đột unique (409)
        Panel? panel = null;
        if (isPageOrPatch)
        {
            var snapshot = PageDraftSnapshot.Read(draft.GeometrySnapshotJson);
            if (!snapshot.IsSuccess) return Fail(snapshot.ErrorMessage!, ResultErrorCodes.Conflict);
            panels = await _db.Panels.AsNoTracking().Where(p => p.PageId == pageId).ToListAsync(ct);
            var live = PageGeometry.Read(target.Page.WidthPx, target.Page.HeightPx, panels, [snapshot.Value!.Geometry.Canvas]);
            if (!live.IsSuccess || PageGeometry.Hash(live.Value!) != draft.LayoutHash
                || PageGeometry.Hash(snapshot.Value.Geometry) != draft.LayoutHash)
                return Fail("Khung trang đã thay đổi sau khi sinh nháp. Hãy sinh lại.", ResultErrorCodes.Conflict);
        }
        else
        {
            panel = await _db.Panels.AsNoTracking().FirstOrDefaultAsync(p => p.Id == draft.PanelId!.Value && p.PageId == pageId, ct);
            if (panel is null)
                return Fail("Panel của nháp không còn tồn tại trong Chapter.", ResultErrorCodes.Conflict);
        }

        if (isPageOrPatch)
        {
            if (draft.Tool is AiImageTool.LineArt or AiImageTool.FlatColor || draft.InputAssetReferenceId is not null)
            {
                var prior = await AiImageDraftRules.ResolveApprovedPriorPageInputAsync(_db, chapterId, pageId, stageId, ct);
                if (!AiImageDraftRules.MatchesPageInput(draft, prior))
                    return Fail("Bản đã duyệt của bước trước đã đổi sau khi sinh nháp. Sinh lại từ bản mới.", ResultErrorCodes.Conflict);
            }
            if (draft.Kind == AiImageDraftKind.Patch)
            {
                var (baseRef, baseReason) = await AiPageDraftRules.ResolvePatchBaseAsync(
                    _db, pageId, stageId, panels!.Select(p => p.Id).ToList(), ct);
                if (baseReason is not null || baseRef?.Id != draft.BaseReferenceId)
                    return Fail(baseReason ?? "Bản cả trang mới nhất đã thay đổi sau khi sinh nháp vá. Hãy sinh lại trên bản mới nhất.",
                        ResultErrorCodes.Conflict);
                patchVersion = baseRef?.VersionNumber + 1;
            }
        }
        else if (draft.InputAssetReferenceId is not null)
        {
            var current = await AiImageDraftRules.ApprovedPriorInputAsync(_db, chapterId, pageId, panel!.Id, stageId, ct);
            if (current?.Id != draft.InputAssetReferenceId)
                return Fail("Bản đã duyệt của bước trước đã đổi sau khi sinh nháp. Sinh lại từ bản mới.", ResultErrorCodes.Conflict);
        }

        if (draft.ContentFingerprint is not null && !cmd.AcceptOutdatedContent)
        {
            if (isPageOrPatch)
            {
                var content = await AiPageContent.LoadAsync(_db, draft.SeriesId, chapterId, panels!, ct);
                if (content.ContentFingerprint() != draft.ContentFingerprint)
                    return Fail("Ảnh dựa trên nội dung cũ: mô tả, kịch bản hoặc nhân vật của trang đã đổi sau khi sinh. Đồng ý vẫn dùng, hoặc sinh lại.",
                        ResultErrorCodes.AiDraftOutdated);
            }
            else if (await AiImageDraftRules.CurrentContentFingerprintAsync(_db, panel!, chapterId, draft.BackgroundOnly, ct) != draft.ContentFingerprint)
            {
                return Fail("Ảnh dựa trên nội dung cũ: mô tả hoặc nhân vật của panel đã đổi sau khi sinh. Đồng ý vẫn dùng, hoặc sinh lại.",
                    ResultErrorCodes.AiDraftOutdated);
            }
        }

        var asset = await _db.Assets.AsNoTracking().FirstOrDefaultAsync(a => a.Id == draft.AssetId && a.WorkspaceId == draft.WorkspaceId, ct);
        if (asset is null || asset.Sha256 != draft.Sha256)
            return Fail("Ảnh của nháp không còn trong kho.", ResultErrorCodes.Conflict);
        try
        {
            var stream = await _storage.OpenReadAsync(asset.StorageKey, ct);
            if (stream is null)
                return Fail("Ảnh của nháp không còn trong kho.", ResultErrorCodes.Conflict);
            await using (stream)
            {
                // Ảnh phải đúng chất liệu của bước: AI tô màu ở bước phác/nét = bỏ qua các bước sau, không cho làm bản chính.
                // Bỏ qua đo màu cả trang cho nháp Patch vì bản nền vẽ tay (vd bút chì xanh/đỏ) ngoài vùng vá là hợp lệ;
                // an toàn vì worker đã đo màu đúng ruột ô được vá (SLOT_HAS_COLOR là lỗi chặn và CheckResult bắt buộc khác null ở trên),
                // ảnh trong kho bất biến theo SHA-256, còn bản nền AI đã qua kiểm màu khi được Dùng.
                if (draft.Kind != AiImageDraftKind.Patch
                    && AiImageDraftRules.MustBeMonochrome(draft.Kind, draft.Tool, draft.PromptTemplate))
                {
                    var color = AiImageProvenanceRules.CheckColor(_images, stream);
                    if (color == AiImageProvenanceRules.ColorCheckResult.Colored)
                        return Fail("Ảnh AI này có màu, trong khi bước này chỉ nhận phác/nét không màu (ảnh màu đã bỏ qua các bước sản xuất). "
                                    + "Sinh lại nháp khác.", ResultErrorCodes.Conflict);
                    if (color == AiImageProvenanceRules.ColorCheckResult.Unverifiable)
                        return Fail("Chưa kiểm tra được màu của ảnh AI do lỗi đọc kho. Hãy thử lại sau.", ResultErrorCodes.Conflict);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or TimeoutException)
        {
            return Fail("Chưa kiểm tra được ảnh của nháp do lỗi đọc kho. Hãy thử lại sau.", ResultErrorCodes.Conflict);
        }

        Guid? refPanelId = isPageOrPatch ? null : draft.PanelId;
        var reference = AssetReference.Create(asset.Id, draft.WorkspaceId, chapterId, pageId, stageId,
            patchVersion ?? await ArtworkWriteRules.NextVersionAsync(_db, pageId, refPanelId, stageId, ct), null,
            $"ai-draft-{draft.Id:N}", cmd.UserId, refPanelId, sourceAiImageDraftId: draft.Id);
        reference.CreatedBy = cmd.UserId.ToString();
        _db.AssetReferences.Add(reference);
        draft.MarkUsed(reference.Id, cmd.UserId);
        draft.UpdatedBy = cmd.UserId.ToString();
        // ART-06: tranh nét/màu mới có thể làm lệch bóng thoại → cờ Check Balloon Fit, như tải artwork tay
        if (await ArtworkWriteRules.IsLaterArtStageAsync(_db, target.Chapter.SeriesId, stageId, ct))
            await BalloonFitRules.FlagAsync(_db, _pages, pageId, refPanelId, ct);

        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            return Fail("Có người vừa đổi nháp hoặc tải ảnh lên cùng chỗ này. Tải lại rồi thử lại.", ResultErrorCodes.StaleData);
        }
        return Result<AssetReferenceDto>.Success(AssetReferenceDto.From(reference, asset));
    }
}
