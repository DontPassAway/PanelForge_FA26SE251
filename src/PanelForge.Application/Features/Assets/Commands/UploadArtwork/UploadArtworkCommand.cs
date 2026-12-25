using MediatR;
using PanelForge.Application.Features.AiImages.Common;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Application.Features.Assets.Models;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.CanvasElements.Common;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Application.Features.Quotas.Common;

namespace PanelForge.Application.Features.Assets.Commands.UploadArtwork;

/// <summary>
/// CF2 bước 10: Artist tải artwork của một Page ở một Stage. BR-04: server tự tính SHA-256 và so với hash client gửi.
/// BR-13: nội dung trùng trong Workspace thì dùng lại Asset (không lưu thêm byte, không tốn quota), chỉ tạo AssetReference mới.
/// Cho phép người đang giữ việc InProgress ở đúng stage hoặc thành viên Artist/Producer của Workspace tải lên.
/// </summary>
public sealed record UploadArtworkCommand(
    Guid ChapterId,
    Guid PageId,
    Guid StageId,
    Guid UserId,
    byte[] Content,
    string? FileName,
    string? ClientSha256,
    string? LayerType,
    Guid? PanelId = null,  // ảnh cho một Panel (khung) của Page; null = artwork cả trang
    bool DeclineDownloadedAi = false  // "Tôi không dùng ảnh AI đã tải" (TASK-425.27)
) : IRequest<Result<AssetReferenceDto>>;

public sealed class UploadArtworkCommandHandler : IRequestHandler<UploadArtworkCommand, Result<AssetReferenceDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IAssetStorage _storage;
    private readonly IPageRepository _pages;

    public UploadArtworkCommandHandler(IPanelForgeDbContext db, IAssetStorage storage, IPageRepository pages)
    {
        _db = db;
        _storage = storage;
        _pages = pages;
    }

    public async Task<Result<AssetReferenceDto>> Handle(UploadArtworkCommand cmd, CancellationToken ct)
    {
        static Result<AssetReferenceDto> Fail(string msg, string code = ResultErrorCodes.Validation) =>
            Result<AssetReferenceDto>.Failure(msg, code);

        // ── Kiểm nội dung (không cần DB) ──
        if (cmd.Content.Length == 0)
            return Fail("File rỗng.");
        if (await UploadLimits.CheckAsync(_db, UploadKind.Artwork, cmd.Content.Length, ct) is { } tooLarge)
            return Fail(tooLarge, ResultErrorCodes.FileTooLarge);

        var clientHash = AssetRules.NormalizeSha256(cmd.ClientSha256);
        if (clientHash is null)
            return Fail("clientSha256 phải là SHA-256 dạng 64 ký tự hex.");

        var contentType = AssetRules.DetectImageContentType(cmd.Content);
        if (contentType is null)
            return Fail("Chỉ nhận ảnh PNG, JPEG hoặc WebP.");
        if (AssetRules.ExceedsPixelLimit(cmd.Content))
            return Fail(AssetRules.ImageTooLargeMessage);

        // BR-04: hash client chỉ để tham khảo, server tính lại và từ chối nếu lệch
        var hash = AssetRules.ComputeSha256(cmd.Content);
        if (hash != clientHash)
            return Fail("SHA-256 client gửi không khớp nội dung server nhận được, file bị từ chối (BR-04).");

        // ── Ngữ cảnh: Chapter, Page, Stage (BR-03, BR-12) ──
        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null)
            return Fail($"Chapter {cmd.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);
        if (AssignmentRules.ChapterNotEditableReason(chapter) is { } locked)
            return Fail(locked, ResultErrorCodes.Conflict);

        if (!await _db.Pages.AsNoTracking().AnyAsync(p => p.Id == cmd.PageId && p.ChapterId == chapter.Id, ct))
            return Fail("Page không thuộc Chapter.", ResultErrorCodes.NotFound);

        if (cmd.PanelId is { } panelId &&
            !await _db.Panels.AsNoTracking().AnyAsync(p => p.Id == panelId && p.PageId == cmd.PageId, ct))
            return Fail("Panel không thuộc Page.", ResultErrorCodes.NotFound);

        var workspaceId = await _db.Series.AsNoTracking()
            .Where(s => s.Id == chapter.SeriesId).Select(s => s.WorkspaceId).FirstOrDefaultAsync(ct);

        var pipelineIds = await _db.PipelineDefinitions.AsNoTracking()
            .Where(d => d.SeriesId == chapter.SeriesId).Select(d => d.Id).ToListAsync(ct);

        var stageId = cmd.StageId;
        if (stageId == Guid.Empty)
        {
            stageId = await _db.PipelineStages.AsNoTracking()
                .Where(s => pipelineIds.Contains(s.PipelineDefinitionId))
                .OrderBy(s => s.StageOrder)
                .Select(s => s.Id)
                .FirstOrDefaultAsync(ct);
        }

        // IMP-0.5: không mượn công đoạn của Series khác; Series chưa có quy trình sản xuất thì không nhận ảnh
        if (pipelineIds.Count == 0 || stageId == Guid.Empty)
            return Fail("Series chưa có quy trình sản xuất (pipeline stage) nên chưa tải ảnh lên được. Producer cần thiết lập quy trình trước.",
                ResultErrorCodes.Conflict);

        if (cmd.StageId != Guid.Empty)
        {
            var belongsToSeries = await _db.PipelineStages.AsNoTracking().AnyAsync(
                s => s.Id == cmd.StageId && pipelineIds.Contains(s.PipelineDefinitionId), ct);
            if (!belongsToSeries)
            {
                return Fail($"Công đoạn {cmd.StageId} không thuộc quy trình sản xuất của Series.", ResultErrorCodes.Validation);
            }
        }

        // Layer khai báo phải là một loại Element có thật (nếu có truyền)
        var layerType = string.IsNullOrWhiteSpace(cmd.LayerType) ? null : cmd.LayerType.Trim();
        if (layerType is not null && !await _db.ElementTypes.AnyAsync(t => t.Code == layerType, ct))
            return Fail($"Loại layer '{layerType}' không tồn tại.");

        // BC-03: ô (trang × công đoạn) đã duyệt thì không ai tải đè, kể cả Producer — phải mở lại trang trước
        if (await _db.StageTasks.AsNoTracking().AnyAsync(t =>
                t.ChapterId == chapter.Id && t.PageId == cmd.PageId && t.PipelineStageId == stageId &&
                t.Status == StageTaskStatus.Approved, ct))
            return Fail("Trang đã được duyệt ở công đoạn này. Cần Editor/Producer mở lại trang trước khi tải ảnh mới.",
                ResultErrorCodes.PageApproved);

        // ── Quyền theo ô lưới — dùng chung với khôi phục bản cũ (ART-16) ──
        if (await ArtworkWriteRules.DeniedReasonAsync(_db, chapter, workspaceId, stageId, cmd.PageId, cmd.PanelId, cmd.UserId, ct) is { } denied)
            return Fail(denied, ResultErrorCodes.Forbidden);
        // KE_HOACH mục 7 "chặn nộp nguyên xi": file trùng hash bất kỳ ảnh AI nào bị chặn. Ảnh tham khảo chỉ để xem (TASK-425.6);
        // nháp để nộp phải qua "Dùng" để version ghi nguồn AI, không lách được bằng tải về rồi tải lên nguyên file (TASK-425.27)
        // TASK-425.19: file tải về có nhãn AI của PanelForge thì gỡ nhãn rồi so, ra đúng hash của ảnh nháp trong kho
        var unlabeled = AiContentLabel.Strip(cmd.Content);
        var unlabeledHash = unlabeled.Length == cmd.Content.Length ? hash : AssetRules.ComputeSha256(unlabeled);
        var matches = await _db.AiImageDrafts.AsNoTracking()
            .Where(d => d.WorkspaceId == workspaceId && (d.Sha256 == hash || d.Sha256 == unlabeledHash))
            .ToListAsync(ct);
        if (matches.Count > 0)
        {
            // Một ảnh có thể thuộc nhiều nháp. Chỉ trả id của nháp dùng được ngay tại đích tải lên.
            if (matches.Any(d => d.Purpose == AiImageDraftPurpose.Reference))
                return Fail("Đây là ảnh tham khảo do AI tạo, chỉ để xem, không nộp làm artwork được.");

            var sameStage = matches.Where(d => d.PageId == cmd.PageId && d.PipelineStageId == stageId).ToList();
            var sameTarget = sameStage.Where(d => d.PanelId == cmd.PanelId).ToList();
            var usable = sameTarget.Where(d => d.Status == AiImageDraftStatus.Ready && d.CheckResult?.BlockingErrors.Count is null or 0)
                .OrderByDescending(d => d.CreatedAt).ThenBy(d => d.Id).FirstOrDefault();
            if (usable is not null)
                return Result<AssetReferenceDto>.Failure(
                    "File này trùng ảnh nháp AI. Hãy bấm “Dùng” trên nháp để ghi nhận nguồn AI.",
                    ResultErrorCodes.Validation, new { draftId = usable.Id });
            if (sameTarget.Count > 0)
                return Fail("File này trùng ảnh nháp AI không còn dùng được. Hãy sinh nháp mới hoặc vẽ tiếp rồi tải bản đã sửa lên.");
            return Fail(sameStage.Count > 0
                ? "File này trùng ảnh nháp AI ở khung khác."
                : "File này trùng ảnh nháp AI ở trang hoặc công đoạn khác.");
        }

        // TASK-425.27 / TASK-456.11: lượt "Tải PNG gốc" đang chờ của chính người này ở (trang, bước).
        // Tải lên cả trang: tính mọi lượt tải chưa dùng của trang rồi Consume hết.
        // Tải lên một khung: lượt tải đúng khung được Consume; lượt tải cấp trang (PanelId null) hoặc của khung đã bị xoá
        // khi đổi bố cục được ghi vào AiDownloadDraftIds nhưng không Consume, và bỏ qua nếu khung đã có version chứa DraftId đó tạo sau lượt tải.
        var pendingDownloads = await _db.AiImageDraftDownloads
            .Where(d => d.UserId == cmd.UserId && d.PageId == cmd.PageId && d.PipelineStageId == stageId
                        && d.ConsumedByAssetReferenceId == null
                        && (cmd.PanelId == null
                            || d.PanelId == null
                            || d.PanelId == cmd.PanelId
                            || !_db.Panels.Any(p => (Guid?)p.Id == d.PanelId && p.PageId == cmd.PageId)))
            .OrderBy(d => d.CreatedAt).ToListAsync(ct);
        if (cmd.PanelId is { } uploadPanelId && pendingDownloads.Any(d => d.PanelId != uploadPanelId))
        {
            var priorPanelRefs = await _db.AssetReferences.AsNoTracking()
                .Where(r => r.PageId == cmd.PageId && r.PanelId == uploadPanelId && r.PipelineStageId == stageId
                            && r.AiDownloadDraftIds.Count > 0)
                .Select(r => new { r.CreatedAt, r.AiDownloadDraftIds })
                .ToListAsync(ct);
            pendingDownloads = pendingDownloads.Where(d =>
                d.PanelId == uploadPanelId
                || !priorPanelRefs.Any(r => r.CreatedAt > d.CreatedAt && r.AiDownloadDraftIds.Contains(d.DraftId)))
                .ToList();
        }

        // ── BR-13: dùng lại Asset nếu nội dung đã có; ngược lại giữ chỗ quota rồi lưu ──
        var asset = await _db.Assets.FirstOrDefaultAsync(a => a.WorkspaceId == workspaceId && a.Sha256 == hash, ct);
        var reused = asset is not null;
        if (asset is null)
        {
            var workspace = await _db.StudioWorkspaces!.FirstOrDefaultAsync(w => w.Id == workspaceId, ct);
            if (workspace is null)
                return Fail("Workspace không tồn tại.", ResultErrorCodes.NotFound);
            if (!workspace.TryReserveStorage(cmd.Content.Length))
                return Fail("Vượt quota dung lượng của Workspace, không thể tải thêm.", ResultErrorCodes.Conflict);

            asset = Asset.Create(workspaceId, hash, cmd.Content.Length, contentType);
            // Lưu file trước khi ghi DB: nếu Save lỗi chỉ để lại file mồ côi theo hash, vô hại và dùng lại được
            var info = await DescribeAsync(workspace.Name, chapter, cmd, stageId, contentType, layerType, ct);
            await _storage.SaveAsync(asset.StorageKey, cmd.Content, info, ct);
            _db.Assets.Add(asset);
        }

        // Phiên bản mới của (Page, Panel, Stage), chỉ thêm (BR-01)
        var reference = AssetReference.Create(
            asset.Id, workspaceId, chapter.Id, cmd.PageId, stageId,
            await ArtworkWriteRules.NextVersionAsync(_db, cmd.PageId, cmd.PanelId, stageId, ct),
            layerType, AssetRules.SanitizeFileName(cmd.FileName), cmd.UserId, cmd.PanelId,
            aiDownloadDraftIds: pendingDownloads.Select(d => d.DraftId).ToList(), aiDownloadDeclined: cmd.DeclineDownloadedAi);
        reference.MarkAiDraftHashChecked();
        reference.CreatedBy = cmd.UserId.ToString();

        _db.AssetReferences.Add(reference);
        // Cùng SaveChanges với version: tải lên lỗi / xung đột thì lượt tải vẫn còn chờ.
        // Tải lên cả trang hoặc lượt tải đúng khung mới Consume; lượt tải cấp trang / khung đã xoá giữ lại cho các khung khác.
        foreach (var d in pendingDownloads)
            if (cmd.PanelId == null || d.PanelId == cmd.PanelId)
                d.Consume(reference.Id);
        // ART-06: tranh nét/màu mới (công đoạn vẽ sau Pencil) có thể làm lệch bóng thoại đã đặt → cờ Check Balloon Fit
        if (await ArtworkWriteRules.IsLaterArtStageAsync(_db, chapter.SeriesId, stageId, ct))
            await BalloonFitRules.FlagAsync(_db, _pages, cmd.PageId, cmd.PanelId, ct);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // ART-17: người khác vừa lưu đúng file này. Bên thua đụng unique index hoặc xmin của quota, tuỳ lệnh nào chạy trước.
            // Làm lại từ đầu thì thấy Asset đã có: dùng lại, không giữ quota lần hai (BR-13).
            if (!reused && _db is DbContext efDb
                && (ex is DbUpdateConcurrencyException || DbErrors.IsUniqueViolation(ex, "ix_assets_workspace_sha256"))
                && await _db.Assets.AsNoTracking().AnyAsync(a => a.WorkspaceId == workspaceId && a.Sha256 == hash, ct)
                && await ArtworkWriteRules.NextVersionAsync(_db, cmd.PageId, cmd.PanelId, stageId, ct) == reference.VersionNumber)
            {
                efDb.ChangeTracker.Clear();
                return await Handle(cmd, ct);
            }

            // BR-11: hai upload cùng (Page, Panel, Stage) cùng lúc tính trùng VersionNumber (unique index, kể cả artwork
            // cấp trang), hoặc hai upload cùng giữ quota Workspace (xmin) — người sau nhận 409 để tải lên lại, thay vì 500
            return Fail("Có người vừa tải ảnh lên cùng chỗ này. Tải lại rồi thử lại.", ResultErrorCodes.Conflict);
        }

        return Result<AssetReferenceDto>.Success(AssetReferenceDto.From(reference, asset, reused));
    }

    /// <summary>
    /// Nhãn dễ đọc gắn lên file trên kho (vd. Custom Metadata ở R2) để người xem bucket biết ảnh thuộc Studio/Series/trang nào.
    /// Chỉ ghi lúc lưu lần đầu – file trùng nội dung dùng lại ở chỗ khác vẫn giữ nhãn lần đầu; DB mới là nguồn sự thật.
    /// </summary>
    private async Task<AssetObjectInfo> DescribeAsync(
        string workspaceName, Chapter chapter, UploadArtworkCommand cmd, Guid stageId, string contentType, string? layerType, CancellationToken ct)
    {
        var seriesTitle = await _db.Series.AsNoTracking().Where(s => s.Id == chapter.SeriesId).Select(s => s.Title).FirstOrDefaultAsync(ct);
        var pageNumber = await _db.Pages.AsNoTracking().Where(p => p.Id == cmd.PageId).Select(p => p.PageNumber).FirstOrDefaultAsync(ct);
        int? panelNumber = cmd.PanelId is { } panelId
            ? await _db.Panels.AsNoTracking().Where(p => p.Id == panelId).Select(p => (int?)p.PanelNumber).FirstOrDefaultAsync(ct)
            : null;
        var stageName = stageId != Guid.Empty
            ? await _db.PipelineStages.AsNoTracking().Where(s => s.Id == stageId).Select(s => s.Name).FirstOrDefaultAsync(ct)
            : "Artwork";
        var uploader = await _db.Users.AsNoTracking().Where(u => u.Id == cmd.UserId).Select(u => u.Email).FirstOrDefaultAsync(ct);

        var metadata = new Dictionary<string, string>
        {
            ["workspace"] = workspaceName,
            ["series"] = seriesTitle ?? "",
            ["chapter"] = $"{chapter.ChapterNumber:0.##}{(string.IsNullOrWhiteSpace(chapter.Title) ? "" : " - " + chapter.Title)}",
            ["page"] = pageNumber.ToString(),
            ["panel"] = panelNumber?.ToString() ?? "ca trang",
            ["stage"] = stageName ?? "Artwork",
            ["layer"] = layerType ?? "",
            ["file-name"] = AssetRules.SanitizeFileName(cmd.FileName) ?? "",
            ["uploaded-by"] = uploader ?? "",
            ["uploaded-at"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")
        };
        return new AssetObjectInfo(contentType, metadata);
    }
}
