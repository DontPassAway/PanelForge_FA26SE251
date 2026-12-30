using PanelForge.Application.Features.AiConfig.Common;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.AI.Contracts;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Application.Features.Bible.Common;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Application.Features.Consistency.Common;
using PanelForge.Application.Features.Consistency.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Services;

/// <summary>
/// Kiểm tra nhất quán hình ảnh (Bước A5): tải artwork + character sheet đã khoá, nhờ PanelForge.AI (VisionAgent) chấm điểm,
/// ghi ConsistencyFinding mức Warning khi dưới ngưỡng. Đây là đường DUY NHẤT để kiểm ảnh (panel, trang, cả chương đều đi qua đây).
/// </summary>
public sealed class ImageConsistencyService : IImageConsistencyService
{
    private readonly IPanelForgeDbContext _db;
    private readonly IAssetStorage _storage;
    private readonly IAiKeyProtector _keyProtector;
    private readonly IAiUsageService _usageService;
    private readonly IAiClient _aiClient;
    private readonly AiAgentSettings _aiSettings;
    private readonly ILogger<ImageConsistencyService> _logger;

    public ImageConsistencyService(
        IPanelForgeDbContext db,
        IAssetStorage storage,
        IAiKeyProtector keyProtector,
        IAiUsageService usageService,
        IAiClient aiClient,
        AiAgentSettings aiSettings,
        ILogger<ImageConsistencyService> logger)
    {
        _db = db;
        _storage = storage;
        _keyProtector = keyProtector;
        _usageService = usageService;
        _aiClient = aiClient;
        _aiSettings = aiSettings;
        _logger = logger;
    }

    public async Task<ImageConsistencyResultDto> CheckPanelConsistencyAsync(
        Guid panelId,
        string? revisionRef = null,
        decimal? threshold = null,
        Guid? userId = null,
        CancellationToken cancellationToken = default)
    {
        var targetThreshold = threshold ?? ConsistencyChecker.DefaultVisualSimilarityThreshold;

        // 1. Tải thông tin Panel, Page, Chapter, Series, Workspace
        var panel = await _db.Panels.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == panelId, cancellationToken);
        if (panel is null)
            throw new KeyNotFoundException("Khung tranh này không tồn tại hoặc đã bị xoá.");

        var page = await _db.Pages.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == panel.PageId, cancellationToken);
        if (page is null)
            throw new KeyNotFoundException("Trang chứa khung tranh này không tồn tại hoặc đã bị xoá.");

        var chapter = await _db.Chapters.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == page.ChapterId, cancellationToken);
        if (chapter is null)
            throw new KeyNotFoundException("Chương chứa khung tranh này không tồn tại hoặc đã bị xoá.");

        var series = await _db.Series.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == chapter.SeriesId, cancellationToken);
        if (series is null)
            throw new KeyNotFoundException("Series của chương này không tồn tại hoặc đã bị xoá.");

        var workspaceId = series.WorkspaceId;

        // 2. Tìm Artwork của Panel (theo revisionRef nếu có, hoặc bản mới nhất)
        var artworkQuery = _db.AssetReferences.AsNoTracking()
            .Where(a => a.PanelId == panel.Id || (a.PageId == page.Id && a.PanelId == null));

        if (!string.IsNullOrWhiteSpace(revisionRef) && Guid.TryParse(revisionRef, out var refId))
        {
            artworkQuery = artworkQuery.Where(a => a.Id == refId);
        }

        // TASK-409: ảnh panel Artist đã tách luôn thắng ảnh cả trang.
        // Số phiên bản đánh riêng theo (trang, panel, công đoạn) nên không so version chéo công đoạn:
        // lấy công đoạn muộn nhất của pipeline (thumbnail < pencil < ink < color), rồi version, rồi bản tạo sau.
        var artworkRef = await (
                from a in artworkQuery
                join s in _db.PipelineStages.AsNoTracking() on a.PipelineStageId equals s.Id into stages
                from s in stages.DefaultIfEmpty()
                orderby a.PanelId == panel.Id descending,
                    (s == null ? -1 : s.StageOrder) descending,
                    a.VersionNumber descending,
                    a.CreatedAt descending
                select a)
            .FirstOrDefaultAsync(cancellationToken);

        byte[]? artworkBytes = null;
        string artworkMime = "image/png";

        if (artworkRef is not null)
        {
            var asset = await _db.Assets.AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == artworkRef.AssetId, cancellationToken);
            if (asset is not null)
            {
                artworkMime = asset.ContentType;
                artworkBytes = await ReadAssetBytesAsync(asset.StorageKey, cancellationToken);
            }
        }

        // Không có ảnh thật → không gọi AI (không so với ảnh giả, không tốn token, không tạo finding sai)
        if (artworkBytes is null || artworkBytes.Length == 0)
            return Skipped(panel.Id, targetThreshold, "Panel chưa có ảnh artwork để kiểm.", revisionRef);

        // 3. Tìm nhân vật xuất hiện trong Panel qua Bible Links và Speaker Labels
        var panelLines = await _db.ScriptLines.AsNoTracking()
            .Where(l => l.PanelId == panel.Id)
            .Select(l => new { l.Id, l.SpeakerLabel })
            .ToListAsync(cancellationToken);

        var panelLineIds = panelLines.Select(l => l.Id).ToList();
        var linkedEntryIds = await _db.ScriptLineBibleLinks.AsNoTracking()
            .Where(k => panelLineIds.Contains(k.ScriptLineId))
            .Select(k => k.BibleEntryId)
            .Distinct()
            .ToListAsync(cancellationToken);

        var bibleIds = await _db.SeriesBibles.AsNoTracking()
            .Where(b => b.SeriesId == series.Id)
            .Select(b => b.Id)
            .ToListAsync(cancellationToken);

        // Mọi danh mục có thiết kế hình (BibleEntry.IsVisualDesign): Nhân vật, Địa điểm, Đạo cụ
        var characterEntries = await _db.BibleEntries.AsNoTracking()
            .Include(e => e.Revisions)
            .Where(e => bibleIds.Contains(e.SeriesBibleId) && (e.Category == BibleEntryCategory.Character
                || e.Category == BibleEntryCategory.Location || e.Category == BibleEntryCategory.Prop))
            .ToListAsync(cancellationToken);

        var speakerNames = panelLines
            .Where(l => !string.IsNullOrWhiteSpace(l.SpeakerLabel))
            .Select(l => SpeakerResolver.NormalizeSpeaker(l.SpeakerLabel!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Chỉ mục thật sự có mặt trong Panel: được dòng thoại liên kết, hoặc (nhân vật) đang nói. Nhân vật trước, rồi địa điểm, đạo cụ.
        var targets = characterEntries.Where(c => linkedEntryIds.Contains(c.Id)
                || (c.Category == BibleEntryCategory.Character && speakerNames.Contains(c.NormalizedName)))
            .OrderBy(c => c.Category).ThenBy(c => c.Name).ToList();

        // TASK-400: không biết panel có ai/cái gì thì là "chưa kiểm được", không phải "đạt" (báo cáo chương đếm riêng)
        if (targets.Count == 0)
            return Skipped(panel.Id, targetThreshold,
                "Panel chưa xác định nhân vật, địa điểm hay đạo cụ nào: gắn mục Series Bible cho dòng kịch bản của panel "
                + "(hoặc ghi người nói) để kiểm được.", revisionRef);

        // Phiên bản hiệu lực tại Panel (BR-15, BIB-11): cùng hàm với sinh ảnh, nên Vision chấm theo đúng ảnh AI đã dùng để vẽ
        var sheets = await BibleImageReader.PickSheetsAsync(_db, panel.Id, chapter.Id, targets, cancellationToken);

        var results = new List<ImageConsistencyResultDto>();
        foreach (var character in targets)
        {
            var (revision, sheetUrl) = sheets[character.Id];
            var sheetBytes = await ReadSheetBytesAsync(series.Id, sheetUrl, cancellationToken);
            if (sheetBytes is null || sheetBytes.Length == 0) continue;

            results.Add(await CompareImagesAsync(new ImageConsistencyInput(
                PanelId: panel.Id,
                UserId: userId,
                RevisionRef: artworkRef?.Id.ToString() ?? revisionRef,
                AssetReferenceId: artworkRef?.Id,
                WorkspaceId: workspaceId,
                ChapterId: chapter.Id,
                CharacterName: character.Name,
                CharacterId: character.Id,
                CharacterVersion: revision?.VersionNumber ?? 1,
                CharacterSheetBytes: sheetBytes,
                CharacterSheetMimeType: SniffMime(sheetBytes),
                ArtworkBytes: artworkBytes,
                ArtworkMimeType: artworkMime,
                Threshold: targetThreshold,
                IsLatestArtwork: string.IsNullOrWhiteSpace(revisionRef),
                Category: character.Category
            ), cancellationToken));
        }

        if (results.Count == 0)
            return Skipped(panel.Id, targetThreshold,
                $"Nhân vật '{targets[0].Name}' chưa có ảnh character sheet (ReferenceImageUrl) để đối chiếu.", revisionRef);

        // Kết quả chính là đối tượng điểm thấp nhất trong số chấm được; từng đối tượng nằm trong Characters.
        // Không đối tượng nào so được (TASK-408) thì cả panel là "chưa kiểm được".
        var evaluated = results.Where(r => !r.Skipped).ToList();
        if (evaluated.Count == 0)
            return Skipped(panel.Id, targetThreshold, string.Join(" ", results.Select(r => r.SummaryReason)), revisionRef)
                with { Characters = results };
        return evaluated.OrderBy(r => r.Score).First() with { Characters = results };
    }

    public async Task<ImageConsistencyResultDto> CompareImagesAsync(
        ImageConsistencyInput input,
        CancellationToken cancellationToken = default)
    {
        const string feature = ConsistencyChecker.ImageCheckFeature;
        var threshold = input.Threshold ?? ConsistencyChecker.DefaultVisualSimilarityThreshold;

        // Cùng cổng với mọi tính năng AI: Workspace bật AI + còn quota (UC-02, E-29). Gọi qua PanelForge.AI như mọi agent khác:
        // một nơi giữ key/gọi provider, cùng timeout/retry/giãn cách. Key chỉ lấy từ Workspace (không còn key dự phòng cấp hệ thống).
        var availability = await _usageService.CheckAvailabilityAsync(input.WorkspaceId, cancellationToken);
        if (!availability.IsAvailable)
            throw new AiCallException(availability.ErrorCode, availability.Message ?? "AI không khả dụng cho Workspace này.");
        var route = await AiRoutes.ResolveAsync(_db, _keyProtector, AiCapability.Text, cancellationToken);
        if (!route.IsSuccess)
            throw new AiCallException(route.ErrorCode ?? ResultErrorCodes.AiUnavailable, route.ErrorMessage ?? "Chưa cấu hình AI.");
        var primary = route.Value!.Primary;

        // OPS-24: một lần so ảnh là một lượt gọi AI của Studio (giới hạn tháng/phút)
        var reserved = _aiSettings.VisionReservedTokens;
        var reservedAt = DateTime.UtcNow;
        var started = await _usageService.TryStartRequestAsync(input.WorkspaceId, reserved, cancellationToken);
        if (!started.IsAvailable)
            throw new AiCallException(started.ErrorCode, started.Message ?? "AI không khả dụng cho Workspace này.");

        // Tiền tố loại đối tượng: prompt vision_compare.md dùng để chọn tiêu chí chấm (nhân vật / địa điểm / đạo cụ)
        var subject = input.Category switch
        {
            BibleEntryCategory.Location => $"Địa điểm: {input.CharacterName}",
            BibleEntryCategory.Prop => $"Đạo cụ: {input.CharacterName}",
            _ => input.CharacterName
        };
        VisionCompareResponse response;
        try
        {
            response = await _aiClient.CompareImagesAsync(new VisionCompareRequest(primary.Provider, primary.TextModel, primary.ApiKey, subject,
                new ImageReference("character-sheet", input.CharacterSheetMimeType, Convert.ToBase64String(input.CharacterSheetBytes)),
                new ImageReference("artwork", input.ArtworkMimeType, Convert.ToBase64String(input.ArtworkBytes)), AccountId: primary.AccountId,
                Fallback: route.Value.Fallback?.TextEndpoint(), Monochrome: input.Monochrome, WholePage: input.WholePage), cancellationToken);
        }
        catch
        {
            // Bị huỷ giữa chừng: không có kết quả để chốt nên trả hết phần giữ chỗ
            await _usageService.ReleaseReservedTokensAsync(input.WorkspaceId, reserved, CancellationToken.None, reservedAt);
            throw;
        }
        var answered = route.Value.Answered(response.IsFallbackUsed);
        var durationMs = (int)(response.CompletedAtUtc - response.StartedAtUtc).TotalMilliseconds;
        await _usageService.RecordAsync(new AiUsageEntry(input.WorkspaceId, feature,
            response.Succeeded ? AiUsageStatus.Succeeded
                : response.ErrorCode is "AI_UNAVAILABLE" or "PROVIDER_UNAVAILABLE" ? AiUsageStatus.ProviderUnavailable : AiUsageStatus.Failed,
            Model: response.Model, PromptTokens: response.PromptTokens ?? 0, CompletionTokens: response.CompletionTokens ?? 0,
            ErrorMessage: response.ErrorMessage, DurationMs: durationMs, UserId: input.UserId, Provider: answered.Provider,
            CredentialId: answered.CredentialId, Capability: AiCapability.Text, IsFallback: answered.IsRouteFallback,
            ReservedTokens: reserved, ReservedAtUtc: reservedAt), CancellationToken.None);
        if (AiAlerts.PrimaryRejected(response.ErrorCode, answered.IsRouteFallback, response.PrimaryAuthFailed))
            await AiAlerts.PrimaryRejectedAsync(_db, AiCapability.Text, cancellationToken);

        // TASK-408: AI đọc được ảnh nhưng không có gì để so → "chưa kiểm được", không tạo hay mở lại finding lệch
        if (response.Succeeded && !response.Comparable)
            return new ImageConsistencyResultDto(input.PanelId, input.CharacterId, input.CharacterName, input.CharacterVersion,
                0m, threshold, false, $"Chưa kiểm được '{input.CharacterName}': {response.SummaryReason}",
                Array.Empty<ImageConsistencyDeviationDto>(), RevisionRef: input.RevisionRef,
                AssetReferenceId: input.AssetReferenceId, Skipped: true);

        // Không đoán điểm khi AI lỗi / trả kết quả không đọc được: báo lỗi thay vì "đạt" giả
        if (!response.Succeeded || response.Score is not { } score)
            throw new AiCallException(ResultErrorCodes.AiUnavailable, response.ErrorMessage ?? "AI Vision không trả được kết quả, thử lại sau.");

        var deviations = response.Deviations.Select(d => new ImageConsistencyDeviationDto(d.Aspect, d.Description, d.RegionHint)).ToList();
        var summaryReason = string.IsNullOrWhiteSpace(response.SummaryReason) ? "Khớp với tạo hình nhân vật." : response.SummaryReason;
        var passed = score >= threshold;
        var findingId = input.RecordFinding
            ? await SyncFindingsAsync(input, passed, score, threshold, deviations, summaryReason, cancellationToken)
            : null;

        return new ImageConsistencyResultDto(
            PanelId: input.PanelId,
            CharacterId: input.CharacterId,
            CharacterName: input.CharacterName,
            CharacterSheetVersion: input.CharacterVersion,
            Score: score,
            Threshold: threshold,
            Passed: passed,
            SummaryReason: summaryReason,
            Deviations: deviations,
            FindingId: findingId,
            RevisionRef: input.RevisionRef,
            AssetReferenceId: input.AssetReferenceId,
            Flags: input.Category == BibleEntryCategory.Character ? response.Flags : null
        );
    }

    /// <summary>
    /// Đồng bộ finding ảnh của (Panel, nhân vật) với lần chấm này. Đạt → các lỗi đang mở được đóng (Confirmed → Resolved,
    /// Open → Stale); kiểm bản artwork mới nhất → lỗi của các bản artwork cũ (đã vẽ lại) cũng đóng. Không đạt → tạo hoặc
    /// làm mới finding của bản artwork này. Ignored/Rejected giữ nguyên (BR-21). Trả id finding khi không đạt.
    /// </summary>
    private async Task<Guid?> SyncFindingsAsync(
        ImageConsistencyInput input,
        bool passed,
        decimal score,
        decimal threshold,
        IReadOnlyList<ImageConsistencyDeviationDto> deviations,
        string summaryReason,
        CancellationToken cancellationToken)
    {
        var fingerprint = ComputeFingerprint(input.ChapterId, input.PanelId, input.CharacterId, input.RevisionRef);
        var now = DateTime.UtcNow;
        var previous = await _db.ConsistencyFindings
            .Where(f => f.ChapterId == input.ChapterId && f.RuleCode == ConsistencyChecker.ImageInconsistency
                && f.PanelId == input.PanelId && f.BibleEntryId == input.CharacterId)
            .ToListAsync(cancellationToken);
        foreach (var f in previous.Where(f => f.Fingerprint == fingerprint ? passed : input.IsLatestArtwork))
            f.NoLongerDetected(now);
        if (passed)
        {
            await _db.SaveChangesAsync(cancellationToken);
            return null;
        }

        var panel = await _db.Panels.AsNoTracking().FirstOrDefaultAsync(p => p.Id == input.PanelId, cancellationToken);
        var page = panel != null ? await _db.Pages.AsNoTracking().FirstOrDefaultAsync(p => p.Id == panel.PageId, cancellationToken) : null;

        // Vision chỉ cảnh báo, không chặn duyệt chương: kết luận của model có thể sai, người quyết định qua Review
        var severity = ConsistencyFindingSeverity.Warning;

        var subjectLabel = input.Category switch
        {
            BibleEntryCategory.Location => "Thiết kế địa điểm",
            BibleEntryCategory.Prop => "Thiết kế đạo cụ",
            _ => "Ngoại hình nhân vật"
        };
        var message = $"{subjectLabel} '{input.CharacterName}' trong Khung {panel?.PanelNumber ?? 1} (Trang {page?.PageNumber ?? 1}) có độ lệch hình ảnh ({score:P0} < {threshold:P0}) so với Character Sheet khóa v{input.CharacterVersion}: {summaryReason}";

        var evidenceObj = new
        {
            characterId = input.CharacterId,
            characterName = input.CharacterName,
            characterSheetVersion = input.CharacterVersion,
            panelId = input.PanelId,
            panelNumber = panel?.PanelNumber ?? 1,
            pageId = page?.Id,
            pageNumber = page?.PageNumber ?? 1,
            assetReferenceId = input.AssetReferenceId,
            revisionRef = input.RevisionRef,
            similarityScore = score,
            threshold = threshold,
            summaryReason = summaryReason,
            deviations = deviations.Select(d => new
            {
                aspect = d.Aspect,
                description = d.Description,
                regionHint = d.RegionHint
            }).ToList()
        };

        var jsonOptions = new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        var evidenceJson = JsonSerializer.Serialize(evidenceObj, jsonOptions);

        // Cùng bản artwork chấm lại vẫn lệch: làm mới điểm / mô tả, không tạo finding trùng
        var existingFinding = previous.FirstOrDefault(f => f.Fingerprint == fingerprint)
            ?? await _db.ConsistencyFindings
                .FirstOrDefaultAsync(f => f.ChapterId == input.ChapterId && f.Fingerprint == fingerprint, cancellationToken);

        if (existingFinding is not null)
        {
            existingFinding.Redetected(now, message, evidenceJson);
            await _db.SaveChangesAsync(cancellationToken);
            return existingFinding.Id;
        }

        var finding = ConsistencyFinding.Create(
            chapterId: input.ChapterId,
            ruleCode: ConsistencyChecker.ImageInconsistency,
            severity: severity,
            message: message,
            fingerprint: fingerprint,
            evidence: evidenceJson,
            panelId: input.PanelId,
            bibleEntryId: input.CharacterId
        );

        if (input.UserId.HasValue)
        {
            finding.CreatedBy = input.UserId.Value.ToString();
        }

        _db.ConsistencyFindings.Add(finding);
        await _db.SaveChangesAsync(cancellationToken);
        return finding.Id;
    }

    private static string ComputeFingerprint(Guid chapterId, Guid panelId, Guid characterId, string? revisionRef)
    {
        var raw = $"IMAGE_INCONSISTENCY|{chapterId}|{panelId}|{characterId}|{revisionRef}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
    }

    private async Task<byte[]?> ReadAssetBytesAsync(string storageKey, CancellationToken cancellationToken)
    {
        try
        {
            using var stream = await _storage.OpenReadAsync(storageKey, cancellationToken);
            if (stream is null) return null;

            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, cancellationToken);
            return ms.ToArray();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không đọc được file từ storage theo key {Key}", storageKey);
            return null;
        }
    }

    /// <summary>Character sheet qua <see cref="BibleImageReader"/> (data URL, kho Bible của series, Asset). Lỗi kho → bỏ qua nhân vật này.</summary>
    private async Task<byte[]?> ReadSheetBytesAsync(Guid seriesId, string? url, CancellationToken cancellationToken)
    {
        try
        {
            return await BibleImageReader.ReadAsync(_db, _storage, seriesId, url, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Không đọc được character sheet {Url}", url);
            return null;
        }
    }

    private static string SniffMime(byte[] b) => b switch
    {
        [0xFF, 0xD8, ..] => "image/jpeg",
        [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => "image/webp",
        _ => "image/png"
    };

    // Passed = false: không gọi AI thì không có gì để coi là đạt; nơi gọi xét Skipped trước
    private static ImageConsistencyResultDto Skipped(Guid panelId, decimal threshold, string reason, string? revisionRef) =>
        new(panelId, null, null, null, 0m, threshold, false, reason, Array.Empty<ImageConsistencyDeviationDto>(),
            RevisionRef: revisionRef, Skipped: true);
}
