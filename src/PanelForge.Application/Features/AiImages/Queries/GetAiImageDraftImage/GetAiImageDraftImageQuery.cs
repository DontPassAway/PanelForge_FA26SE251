using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.Assets.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Queries.GetAiImageDraftImage;

/// <summary>
/// Bản xem WebP của nháp để hiển thị trên web, không phải file gốc (KE_HOACH mục 7): ảnh tham khảo rộng tối đa <see cref="PreviewWidth"/>
/// (TASK-425.6), nháp để nộp rộng tối đa <see cref="DraftPreviewWidth"/>. File gốc chỉ lấy qua "Tải PNG gốc"
/// (DownloadAiImageDraftCommand, có ghi lượt tải — TASK-425.27).
/// </summary>
public sealed record GetAiImageDraftImageQuery(Guid SeriesId, Guid DraftId, Guid UserId) : IRequest<Result<AssetDownloadDto>>
{
    public const int PreviewWidth = 768;
    public const int DraftPreviewWidth = 1280;
}

public sealed class GetAiImageDraftImageQueryHandler : IRequestHandler<GetAiImageDraftImageQuery, Result<AssetDownloadDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;
    private readonly IAssetStorage _storage;
    private readonly IImageThumbnailer _thumbnailer;

    public GetAiImageDraftImageQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth, IAssetStorage storage,
        IImageThumbnailer thumbnailer)
    {
        _db = db;
        _auth = auth;
        _storage = storage;
        _thumbnailer = thumbnailer;
    }

    private static Result<AssetDownloadDto> Fail(string message, string code) => AiRunHelpers.Fail<AssetDownloadDto>(message, code);

    public async Task<Result<AssetDownloadDto>> Handle(GetAiImageDraftImageQuery q, CancellationToken ct)
    {
        if (await _auth.GetSeriesMemberRoleAsync(q.UserId, q.SeriesId, ct) is null)
            return Fail("Bạn không thuộc Series này.", ResultErrorCodes.Forbidden);
        var draft = await _db.AiImageDrafts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == q.DraftId && d.SeriesId == q.SeriesId, ct);
        if (draft is null) return Fail("Nháp ảnh AI không tồn tại trong Series này.", ResultErrorCodes.NotFound);
        if (draft.AssetId is null) return Fail($"Nháp đang ở trạng thái {draft.Status}, chưa có ảnh.", ResultErrorCodes.Conflict);

        var asset = await _db.Assets.AsNoTracking().FirstOrDefaultAsync(a => a.Id == draft.AssetId && a.WorkspaceId == draft.WorkspaceId, ct);
        var stream = asset is null ? null : await _storage.OpenReadAsync(asset.StorageKey, ct);
        if (asset is null || stream is null) return Fail("Ảnh của nháp không còn trong kho.", ResultErrorCodes.NotFound);

        var reference = draft.Purpose == AiImageDraftPurpose.Reference;
        await using (stream)
        {
            var webp = _thumbnailer.CreateWebp(stream, reference ? GetAiImageDraftImageQuery.PreviewWidth : GetAiImageDraftImageQuery.DraftPreviewWidth);
            if (webp is null) return Fail("Không đọc được ảnh của nháp.", ResultErrorCodes.Conflict);
            return Result<AssetDownloadDto>.Success(new AssetDownloadDto(new MemoryStream(webp), "image/webp",
                $"ai-{(reference ? "reference" : "draft-preview")}-{draft.Id:N}.webp"));
        }
    }
}
