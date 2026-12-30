using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.Consistency.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Commands.CheckAiImageDraftConsistency;

/// <summary>
/// Plan 19 §6.8: Editor kiểm Vision một nháp ảnh panel trước khi "Dùng". So với Model Sheet của đúng các mục Bible và bản đã dùng để
/// sinh nháp (ReferenceEntryIdsJson / BibleRevisionIdsJson), cùng dịch vụ Vision của luồng thường. Chỉ cảnh báo: không ghi finding,
/// không chặn "Dùng"; vẫn tính một lượt gọi AI cho mỗi mục được so.
/// </summary>
public sealed record CheckAiImageDraftConsistencyCommand(Guid SeriesId, Guid DraftId, Guid UserId)
    : IRequest<Result<ImageConsistencyResultDto>>;

public sealed class CheckAiImageDraftConsistencyCommandHandler
    : IRequestHandler<CheckAiImageDraftConsistencyCommand, Result<ImageConsistencyResultDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;
    private readonly IImageConsistencyService _vision;
    private readonly IAssetStorage _storage;

    public CheckAiImageDraftConsistencyCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth,
        IImageConsistencyService vision, IAssetStorage storage)
    {
        _db = db;
        _auth = auth;
        _vision = vision;
        _storage = storage;
    }

    public async Task<Result<ImageConsistencyResultDto>> Handle(CheckAiImageDraftConsistencyCommand cmd, CancellationToken ct)
    {
        var series = await _db.Series.AsNoTracking().FirstOrDefaultAsync(s => s.Id == cmd.SeriesId, ct);
        if (series is null) return Fail("Series này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);
        if (series.AiImageLevel == AiImageLevel.Off)
            return Fail("AI sinh ảnh đang tắt cho Series này. Producer bật ở cài đặt Series.", ResultErrorCodes.AiDisabled);
        if (await _auth.GetSeriesMemberRoleAsync(cmd.UserId, series.Id, ct) != WorkspaceRole.Editor)
            return Fail("Chỉ Editor của Series kiểm được nháp ảnh AI.", ResultErrorCodes.Forbidden);

        var draft = await _db.AiImageDrafts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == cmd.DraftId && d.SeriesId == series.Id, ct);
        if (draft is not { PanelId: { } panelId, ChapterId: { } chapterId })
            return Fail("Không tìm thấy nháp ảnh panel này trong Series.", ResultErrorCodes.NotFound);
        if (draft.AssetId is not { } assetId || draft.Status is not (AiImageDraftStatus.Ready or AiImageDraftStatus.Used))
            return Fail("Nháp chưa có ảnh để kiểm (chờ sinh xong).", ResultErrorCodes.Conflict);

        const decimal threshold = AiDraftVision.Threshold;
        var entryIds = JsonSerializer.Deserialize<List<Guid>>(draft.ReferenceEntryIdsJson) ?? [];
        if (draft.BackgroundOnly || entryIds.Count == 0)
            return Skipped(panelId, threshold, "Nháp không gắn nhân vật, địa điểm hay đạo cụ Bible nào để so.");

        var asset = await _db.Assets.AsNoTracking().Where(a => a.Id == assetId)
            .Select(a => new { a.StorageKey, a.ContentType }).FirstOrDefaultAsync(ct);
        var artwork = asset is null ? null : await AiDraftVision.ReadAsync(_storage, asset.StorageKey, ct);
        if (asset is null || artwork is null) return Fail("Ảnh của nháp không còn trong kho.", ResultErrorCodes.Conflict);

        var results = new List<ImageConsistencyResultDto>();
        try
        {
            await AiDraftVision.CompareAsync(_db, _storage, _vision, draft, chapterId, cmd.UserId, artwork, asset.ContentType, results, ct);
        }
        catch (InvalidOperationException ex)
        {
            return Fail(ex.Message, (ex as AiCallException)?.Code ?? ResultErrorCodes.Validation);
        }

        if (results.Count == 0)
            return Skipped(panelId, threshold, "Các mục Bible của nháp chưa có ảnh Model Sheet để đối chiếu.");
        var evaluated = results.Where(r => !r.Skipped).ToList();
        return Result<ImageConsistencyResultDto>.Success(evaluated.Count == 0
            ? new ImageConsistencyResultDto(panelId, null, null, null, 0m, threshold, false,
                string.Join(" ", results.Select(r => r.SummaryReason)), [], Skipped: true, Characters: results)
            : evaluated.OrderBy(r => r.Score).First() with { Characters = results });
    }

    private static Result<ImageConsistencyResultDto> Skipped(Guid panelId, decimal threshold, string reason) =>
        Result<ImageConsistencyResultDto>.Success(
            new ImageConsistencyResultDto(panelId, null, null, null, 0m, threshold, false, reason, [], Skipped: true));

    private static Result<ImageConsistencyResultDto> Fail(string message, string code) =>
        Result<ImageConsistencyResultDto>.Failure(message, code);
}
