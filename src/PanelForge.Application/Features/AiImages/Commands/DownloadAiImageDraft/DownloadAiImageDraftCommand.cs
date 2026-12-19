using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Commands.RunThumbnail;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.Assets.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Commands.DownloadAiImageDraft;

/// <summary>
/// "Tải PNG gốc" (KE_HOACH_AI_SINH_ANH mục 7, TASK-425.27): trả file gốc của nháp và ghi lượt tải, để lần tải lên kế tiếp của chính
/// người này ở (trang, bước) mang nguồn AI. Chỉ Artist được giao ô (trang × công đoạn) được tải ở mức "Nháp theo bước"; ảnh tham khảo
/// và Model Sheet không tải ảnh gốc ở đây. Xem ảnh trên web chỉ qua bản xem (GetAiImageDraftImageQuery), không ghi gì.
/// </summary>
public sealed record DownloadAiImageDraftCommand(Guid SeriesId, Guid DraftId, Guid UserId) : IRequest<Result<AssetDownloadDto>>;

public sealed class DownloadAiImageDraftCommandHandler : IRequestHandler<DownloadAiImageDraftCommand, Result<AssetDownloadDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IAssetStorage _storage;
    private readonly IWorkspaceAuthorizationService _auth;

    public DownloadAiImageDraftCommandHandler(IPanelForgeDbContext db, IAssetStorage storage, IWorkspaceAuthorizationService auth)
    {
        _db = db;
        _storage = storage;
        _auth = auth;
    }

    public async Task<Result<AssetDownloadDto>> Handle(DownloadAiImageDraftCommand cmd, CancellationToken ct)
    {
        var loaded = await LoadAsync(_db, _storage, _auth, cmd.SeriesId, cmd.DraftId, cmd.UserId, ct);
        if (!loaded.IsSuccess) return AiRunHelpers.Fail<AssetDownloadDto>(loaded.ErrorMessage!, loaded.ErrorCode!);
        var file = loaded.Value!;

        var download = AiImageDraftDownload.Create(file.Draft, cmd.UserId);
        download.CreatedBy = cmd.UserId.ToString();
        _db.AiImageDraftDownloads.Add(download);
        await _db.SaveChangesAsync(ct);
        return Result<AssetDownloadDto>.Success(new AssetDownloadDto(new MemoryStream(file.Bytes, writable: false), file.ContentType, file.FileName));
    }

    /// <summary>Một file "Tải PNG gốc" đã kiểm đủ điều kiện, đã gắn nhãn AI; chưa ghi lượt tải.</summary>
    internal sealed record DraftFile(AiImageDraft Draft, byte[] Bytes, string ContentType, string FileName);

    /// <summary>Kiểm điều kiện tải và đọc file gốc của một nháp; dùng chung cho tải một nháp và tải cả trang (TASK-425.35).</summary>
    internal static async Task<Result<DraftFile>> LoadAsync(IPanelForgeDbContext db, IAssetStorage storage,
        IWorkspaceAuthorizationService auth, Guid seriesId, Guid draftId, Guid userId, CancellationToken ct)
    {
        static Result<DraftFile> Fail(string message, string code) => AiRunHelpers.Fail<DraftFile>(message, code);
        var draft = await db.AiImageDrafts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == draftId && d.SeriesId == seriesId, ct);
        if (draft is null) return Fail("Nháp ảnh AI không tồn tại trong Series này.", ResultErrorCodes.NotFound);
        if (draft.Kind == AiImageDraftKind.Bible || draft.Purpose == AiImageDraftPurpose.Reference
            || draft.ChapterId is not { } chapterId || draft.PageId is not { } pageId || draft.PipelineStageId is not { } stageId)
            return Fail("Ảnh tham khảo hoặc Model Sheet không tải ảnh gốc được.", ResultErrorCodes.Forbidden);
        if (draft.Kind == AiImageDraftKind.Panel && draft.PanelId is null)
            return Fail("Nháp panel thiếu thông tin khung.", ResultErrorCodes.Validation);
        if (draft.Status is not (AiImageDraftStatus.Ready or AiImageDraftStatus.Used) || draft.AssetId is null)
            return Fail($"Nháp đang ở trạng thái {draft.Status}, không tải được.", ResultErrorCodes.Conflict);

        var target = await AiPageDraftRules.TargetAsync(db, chapterId, pageId, stageId, ct);
        if (target is null || target.Series.Id != draft.SeriesId)
            return Fail("Trang, chương hoặc công đoạn của nháp không còn hợp lệ.", ResultErrorCodes.Conflict);
        if (!target.Series.AiEnabled || target.Series.AiImageLevel != AiImageLevel.DraftPerStep)
            return Fail(target.Series.AiEnabled && target.Series.AiImageLevel == AiImageLevel.SuggestOnly
                ? "Series đang ở mức \"Chỉ gợi ý\": ảnh AI chỉ để xem, không tải ảnh gốc."
                : "AI sinh ảnh đang tắt cho Series này.", ResultErrorCodes.Forbidden);
        if (!target.Chapter.IsContentEditable || target.Chapter.Status == ChapterStatus.PreProduction)
            return Fail($"Chapter đang ở trạng thái {target.Chapter.Status} (chỉ đọc hoặc chưa sản xuất).", ResultErrorCodes.Conflict);
        if (await AiPageDraftRules.AssignmentAsync(db, auth, target.Chapter, draft.WorkspaceId, stageId, pageId, userId,
                AiPageDraftRules.UseStates, ct) is { } denied)
            return Fail(denied.Message, denied.Code);
        // Luật 3: Lên nét / Tô phẳng chỉ dựa trên bản đã duyệt hiện hành của bước trước
        if (draft.Kind is AiImageDraftKind.Page or AiImageDraftKind.Patch)
        {
            if (draft.Tool is AiImageTool.LineArt or AiImageTool.FlatColor || draft.InputAssetReferenceId is not null)
            {
                var prior = await AiImageDraftRules.ResolveApprovedPriorPageInputAsync(db, chapterId, pageId, stageId, ct);
                if (!AiImageDraftRules.MatchesPageInput(draft, prior))
                    return Fail("Bản đã duyệt của bước trước đã đổi sau khi sinh nháp. Sinh lại từ bản mới.", ResultErrorCodes.Conflict);
            }
        }
        else if (draft.InputAssetReferenceId is not null)
        {
            var current = await AiImageDraftRules.ApprovedPriorInputAsync(db, chapterId, pageId, draft.PanelId!.Value, stageId, ct);
            if (current?.Id != draft.InputAssetReferenceId)
                return Fail("Bản đã duyệt của bước trước đã đổi sau khi sinh nháp. Sinh lại từ bản mới.", ResultErrorCodes.Conflict);
        }

        var asset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(a => a.Id == draft.AssetId && a.WorkspaceId == draft.WorkspaceId, ct);
        var stream = asset is null ? null : await storage.OpenReadAsync(asset.StorageKey, ct);
        if (asset is null || stream is null) return Fail("Ảnh của nháp không còn trong kho.", ResultErrorCodes.NotFound);
        byte[] bytes;
        await using (stream)
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, ct);
            bytes = buffer.ToArray();
        }

        // TASK-425.19: file tải về mang nhãn IPTC "ảnh do AI sinh"; tải lên lại nguyên file vẫn bị nhận ra (UploadArtwork gỡ nhãn rồi so hash)
        var ext = asset.ContentType switch { "image/jpeg" => "jpg", "image/webp" => "webp", _ => "png" };
        // Nháp vá đã ghép vào nền (có CanvasTransform) lần ngược nền như file Dùng rồi tải (DownloadAsset); ảnh thô chưa ghép (lệch tỉ lệ) là ảnh AI nguyên
        var label = draft.Kind == AiImageDraftKind.Patch && draft.CanvasTransformJson is not null
            ? await AiImageProvenanceRules.PatchBaseLabelAsync(db, draft.BaseReferenceId, null, ct)
            : AiContentLabel.TrainedAlgorithmicMedia;
        return Result<DraftFile>.Success(new DraftFile(draft, AiContentLabel.Embed(bytes, label),
            asset.ContentType, $"ai-draft-{draft.Id:N}.{ext}"));
    }
}
