using System.IO.Compression;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiImages.Commands.DownloadAiImageDraft;
using PanelForge.Application.Features.Assets.Models;
using PanelForge.Domain.Entities.Ai;

namespace PanelForge.Application.Features.AiImages.Commands.DownloadAiImageDraftPage;

/// <summary>
/// "Tải cả trang" (KE_HOACH_AI_SINH_ANH mục 6, 7; TASK-425.35): gói ZIP ảnh nháp theo panel do Artist được giao ô chọn trên MỘT trang.
/// Mỗi ảnh qua đúng điều kiện và nhãn AI của "Tải PNG gốc" và được ghi một lượt tải, nên lần tải lên kế tiếp của người
/// này ở trang + bước đó mang nguồn AI. Tất cả hoặc không: một nháp không tải được thì không trả gói, không ghi lượt nào.
/// </summary>
public sealed record DownloadAiImageDraftPageCommand(Guid SeriesId, Guid PageId, IReadOnlyList<Guid> DraftIds, Guid UserId)
    : IRequest<Result<AssetDownloadDto>>
{
    public const int MaxDrafts = 30;
}

public sealed class DownloadAiImageDraftPageCommandHandler : IRequestHandler<DownloadAiImageDraftPageCommand, Result<AssetDownloadDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IAssetStorage _storage;
    private readonly IWorkspaceAuthorizationService _auth;

    public DownloadAiImageDraftPageCommandHandler(IPanelForgeDbContext db, IAssetStorage storage, IWorkspaceAuthorizationService auth)
    {
        _db = db;
        _storage = storage;
        _auth = auth;
    }

    private static Result<AssetDownloadDto> Fail(string message, string code) => Result<AssetDownloadDto>.Failure(message, code);

    public async Task<Result<AssetDownloadDto>> Handle(DownloadAiImageDraftPageCommand cmd, CancellationToken ct)
    {
        var ids = (cmd.DraftIds ?? []).Distinct().ToList();
        if (ids.Count == 0) return Fail("Chọn ít nhất một nháp để tải.", ResultErrorCodes.Validation);
        if (ids.Count > DownloadAiImageDraftPageCommand.MaxDrafts)
            return Fail($"Tải tối đa {DownloadAiImageDraftPageCommand.MaxDrafts} nháp một lần.", ResultErrorCodes.Validation);

        var files = new List<DownloadAiImageDraftCommandHandler.DraftFile>();
        foreach (var id in ids)
        {
            var loaded = await DownloadAiImageDraftCommandHandler.LoadAsync(_db, _storage, _auth, cmd.SeriesId, id, cmd.UserId, ct);
            if (!loaded.IsSuccess)
                return Result<AssetDownloadDto>.Failure($"Nháp {id}: {loaded.ErrorMessage}", loaded.ErrorCode, new { draftId = id });
            if (loaded.Value!.Draft.PageId != cmd.PageId)
                return Result<AssetDownloadDto>.Failure($"Nháp {id} không thuộc trang này.", ResultErrorCodes.Validation, new { draftId = id });
            if (loaded.Value.Draft.PanelId is null)
                return Result<AssetDownloadDto>.Failure($"Nháp {id} là nháp cả trang, hãy tải trực tiếp.", ResultErrorCodes.Validation, new { draftId = id });
            files.Add(loaded.Value);
        }
        if (files.GroupBy(f => f.Draft.PanelId).Any(g => g.Count() > 1))
            return Fail("Mỗi panel chọn một nháp.", ResultErrorCodes.Validation);

        var panelIds = files.Select(f => f.Draft.PanelId).ToList();
        var panels = await _db.Panels.AsNoTracking().Where(p => panelIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => new { p.PanelNumber, p.ReadingOrder }, ct);
        var pageNumber = await _db.Pages.AsNoTracking().Where(p => p.Id == cmd.PageId).Select(p => p.PageNumber).FirstOrDefaultAsync(ct);

        // Ảnh đã nén sẵn (PNG/JPEG/WebP) nên không nén thêm; tên theo thứ tự đọc để lót layer đúng chỗ
        var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var f in files.OrderBy(f => panels.GetValueOrDefault(f.Draft.PanelId!.Value)?.ReadingOrder ?? int.MaxValue))
            {
                var number = panels.GetValueOrDefault(f.Draft.PanelId!.Value)?.PanelNumber ?? 0;
                var entry = archive.CreateEntry($"panel-{number:00}-{f.FileName}", CompressionLevel.NoCompression);
                await using var es = entry.Open();
                await es.WriteAsync(f.Bytes, ct);
            }
        }
        zip.Position = 0;

        foreach (var f in files)
        {
            var download = AiImageDraftDownload.Create(f.Draft, cmd.UserId);
            download.CreatedBy = cmd.UserId.ToString();
            _db.AiImageDraftDownloads.Add(download);
        }
        await _db.SaveChangesAsync(ct);
        return Result<AssetDownloadDto>.Success(new AssetDownloadDto(zip, "application/zip", $"ai-drafts-page-{pageNumber:00}.zip"));
    }
}
