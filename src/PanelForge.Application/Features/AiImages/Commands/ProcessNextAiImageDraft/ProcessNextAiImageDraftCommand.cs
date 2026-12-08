using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Commands.RunThumbnail;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiConfig.Common;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Commands.ProcessNextAiImageDraft;

/// <summary>
/// Worker nền (TASK-425.11) chạy MỘT job nháp ảnh AI; trả false khi hàng đợi trống. Hàng đợi công bằng: ưu tiên người lâu nhất
/// chưa được chạy job, rồi tới job tạo sớm nhất; Series không vượt <c>ImageJobsPerSeries</c> job đồng thời. Kiểm lại toàn bộ cổng
/// (mức AI, AI bật, quota token/ảnh, dung lượng, credential, model được phép) vì có thể đã đổi từ lúc xếp hàng.
/// Ảnh lưu vào kho theo hash (BR-13) nhưng chỉ là nháp: chưa thành version cho tới khi người bấm "Dùng" (BR-02).
/// ponytail: một job mỗi lượt, một worker; nhiều instance thì cần FOR UPDATE SKIP LOCKED (xmin đã chặn hai worker cùng nhận).
/// </summary>
public sealed record ProcessNextAiImageDraftCommand : IRequest<bool>;

public sealed class ProcessNextAiImageDraftCommandHandler : IRequestHandler<ProcessNextAiImageDraftCommand, bool>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IAiUsageService _usage;
    private readonly IAiKeyProtector _keyProtector;
    private readonly IAiClient _aiClient;
    private readonly IAssetStorage _storage;
    private readonly AiAgentSettings _settings;

    public ProcessNextAiImageDraftCommandHandler(IPanelForgeDbContext db, IAiUsageService usage, IAiKeyProtector keyProtector,
        IAiClient aiClient, IAssetStorage storage, AiAgentSettings settings)
    {
        _db = db;
        _usage = usage;
        _keyProtector = keyProtector;
        _aiClient = aiClient;
        _storage = storage;
        _settings = settings;
    }

    public async Task<bool> Handle(ProcessNextAiImageDraftCommand request, CancellationToken ct)
    {
        // Job Running quá hạn (worker dừng giữa chừng) → Failed để người dùng sinh lại. Gấp đôi thời gian chờ: có thể gọi thêm model dự phòng
        var staleBefore = DateTime.UtcNow.AddSeconds(-(_settings.ImageTimeoutSeconds * 2 + 60));
        var stale = await _db.AiImageDrafts.Where(d => d.Status == AiImageDraftStatus.Running && d.StartedAt < staleBefore).ToListAsync(ct);
        foreach (var s in stale) s.MarkFailed("AI_INTERRUPTED", "Job sinh ảnh bị gián đoạn. Hãy sinh lại.");
        if (stale.Count > 0) await _db.SaveChangesAsync(ct);

        var draft = await PickFairAsync(ct);
        if (draft is null) return false;

        if (draft.BibleEntryId is not null) return await ProcessModelSheetAsync(draft, ct);

        var series = await _db.Series.AsNoTracking().FirstOrDefaultAsync(s => s.Id == draft.SeriesId, ct);
        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == draft.ChapterId, ct);
        var panel = await _db.Panels.AsNoTracking().FirstOrDefaultAsync(p => p.Id == draft.PanelId, ct);
        if (series is null || chapter is null || panel is null)
            return await FailAsync(draft, null, ResultErrorCodes.NotFound, "Panel của nháp không còn tồn tại.", ct);
        if (series.AiImageLevel == AiImageLevel.Off)
            return await FailAsync(draft, null, ResultErrorCodes.AiDisabled, "AI sinh ảnh đã bị tắt cho Series này.", ct);

        // ── Cổng: AI bật, availability (reset tháng + token), quota ảnh, dung lượng, provider, credential, model ──
        var config = await _db.WorkspaceAiConfigs.FirstOrDefaultAsync(c => c.WorkspaceId == draft.WorkspaceId, ct);
        if (config is null || !config.IsEnabled)
            return await FailAsync(draft, null, ResultErrorCodes.AiDisabled, "Tính năng AI chưa được bật cho Workspace này.", ct);
        var availability = await _usage.CheckAvailabilityAsync(draft.WorkspaceId, ct);
        if (!availability.IsAvailable)
        {
            await _usage.RecordAsync(new AiUsageEntry(draft.WorkspaceId, AiImageDraftRules.Feature, availability.BlockedReason!.Value,
                ErrorMessage: availability.Message, UserId: draft.RequestedByUserId), ct);
            return await FailAsync(draft, null, availability.BlockedReason == AiUsageStatus.QuotaExceeded
                ? ResultErrorCodes.AiQuotaExceeded : ResultErrorCodes.AiDisabled, availability.Message ?? "AI không khả dụng.", ct);
        }
        if (!config.HasImageQuotaFor(1))
            return await FailAsync(draft, null, ResultErrorCodes.AiQuotaExceeded,
                $"Workspace đã dùng hết quota ảnh tháng này ({config.UsedImagesCurrentMonth}/{config.MonthlyImageQuota}).", ct);
        var hasRoom = await _db.StudioWorkspaces.AsNoTracking().Where(w => w.Id == draft.WorkspaceId)
            .Select(w => w.StorageQuotaBytes == 0 || w.UsedStorageBytes + AiImageDraftRules.EstimatedImageBytes <= w.StorageQuotaBytes)
            .FirstOrDefaultAsync(ct);
        if (!hasRoom)
            return await FailAsync(draft, null, ResultErrorCodes.Conflict, "Vượt quota dung lượng của Workspace, không đủ chỗ lưu ảnh AI.", ct);

        // TASK-425.34, plan 24: tuyến Ảnh của nền tảng, Series đã ghim thì theo model ghim
        var route = await AiRoutes.ResolveAsync(_db, _keyProtector, AiCapability.Image, ct);
        if (!route.IsSuccess)
            return await FailAsync(draft, null, route.ErrorCode!, route.ErrorMessage!, ct);
        var chosen = AiImageModels.Choose(route.Value!, series);
        if (!chosen.IsSuccess)
            return await FailAsync(draft, null, chosen.ErrorCode!, chosen.ErrorMessage!, ct);
        var choice = chosen.Value!;
        var (provider, model) = (choice.Provider, choice.Model);
        // Lên nét / Tô phẳng cần nhà cung cấp nhận ảnh đầu vào: bỏ lần thử trên API khác loại
        var attempts = draft.InputAssetReferenceId is null ? choice.Attempts
            : choice.Attempts.Where(a => a.Provider == ImageProviders.Gemini).ToList();
        if (attempts.Count == 0)
            return await FailAsync(draft, null, ResultErrorCodes.Validation,
                "Provider ảnh hiện tại không nhận ảnh đầu vào nên không chạy được Lên nét / Tô phẳng.", ct);

        // ── Nhận job: xmin chặn hai worker (hoặc người bấm Bỏ) cùng lúc ──
        var run = AiWorkflowRun.Create(draft.WorkspaceId, draft.SeriesId, chapter.Id, panel.SceneId, draft.RequestedByUserId,
            provider, model, $"image-draft:{draft.Tool}", series.ReadingDirection, 0, chapter.VersionVector, null,
            AiJson.Serialize(new { draftId = draft.Id, panelId = draft.PanelId, pageId = draft.PageId, stageId = draft.PipelineStageId,
                draft.Tool, draft.Purpose, draft.PromptTemplate, draft.InputAssetReferenceId, draft.Prompt }),
            draft.BibleRevisionIdsJson, AiWorkflowType.ImageDraft);
        run.Touch();
        _db.AiWorkflowRuns.Add(run);
        draft.Start(run.Id);
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return true; }

        var started = await _usage.TryStartRequestAsync(draft.WorkspaceId, 0, ct);
        if (!started.IsAvailable)
        {
            await _usage.RecordAsync(new AiUsageEntry(draft.WorkspaceId, AiImageDraftRules.Feature, started.BlockedReason!.Value,
                ErrorMessage: started.Message, UserId: draft.RequestedByUserId), ct);
            return await FailAsync(draft, run, ResultErrorCodes.AiQuotaExceeded, started.Message ?? "Đã chạm giới hạn lượt gọi AI.", ct);
        }

        // Ảnh đầu vào (bản đã duyệt của bước trước) đứng ĐẦU danh sách tham chiếu như prompt mô tả; sau đó là character sheet
        var references = new List<ImageReference>();
        if (draft.InputAssetReferenceId is { } inputId)
        {
            var input = await ReadArtworkAsync(inputId, ct);
            if (input is null)
                return await FailAsync(draft, run, ResultErrorCodes.Conflict, "Ảnh đầu vào của bước trước không còn trong kho.", ct);
            references.Add(input);
        }
        if (draft.PreviousPanelAssetReferenceId is { } previousId && provider == ImageProviders.Gemini
            && await ReadArtworkAsync(previousId, ct) is { } previous)
            references.Add(previous with { Label = ImageReference.PreviousPanelLabel });
        // Plan 19 §6.8: "Sinh lại từ ảnh này" gửi ảnh nháp gốc; ảnh gốc đã mất thì vẫn sinh theo prompt (không làm hỏng lượt)
        if (provider == ImageProviders.Gemini && draft.ParentDraftId is { } parentId && AiImageDraftRules.UsesParentImage(draft.PromptTemplate)
            && await ReadDraftImageAsync(parentId, ct) is { } parentImage)
            references.Add(parentImage);
        if (provider == ImageProviders.Gemini && !draft.BackgroundOnly)
            references.AddRange(await AiImageDraftRules.LoadSheetsAsync(_db, _storage, draft.SeriesId,
                JsonSerializer.Deserialize<List<Guid>>(draft.ReferenceEntryIdsJson) ?? [],
                JsonSerializer.Deserialize<List<Guid>>(draft.BibleRevisionIdsJson) ?? [],
                Math.Max(0, Math.Min(AiImageDraftRules.MaxReferences, ImageGenRequest.MaxReferences - references.Count)), ct));

        // TASK-425.34, plan 24: lỗi phía nhà cung cấp → model dự phòng cùng API → API dự phòng. Một lượt gọi AI đã tính ở trên;
        // lượt lỗi vẫn ghi log. Bị chặn an toàn thì KHÔNG thử tiếp.
        ImageGenResponse response = null!;
        byte[]? bytes = null;
        string? contentType = null;
        var current = attempts[0];
        var attempt = 1;
        for (var i = 0; i < attempts.Count; i++)
        {
            if (i > 0)
            {
                if (!AiImageModels.ShouldTryNext(response, current, attempts[i])) break;
                await RecordStepAsync(run, current, references.Count, draft, response, null, i, ct);
            }
            (current, attempt) = (attempts[i], i + 1);
            (provider, model) = (current.Provider, current.Model);
            response = await _aiClient.GenerateImageAsync(new ImageGenRequest(provider, model, current.Credential.ApiKey, draft.Prompt,
                provider == ImageProviders.Gemini ? references : [],
                AccountId: current.Credential.AccountId, Seed: ImageProviders.SupportsSeed(provider, model) ? draft.Seed : null), ct);
            bytes = response is { Succeeded: true, ImageBase64: { Length: > 0 } b64 } ? TryDecode(b64) : null;
            contentType = bytes is null ? null : AssetRules.DetectImageContentType(bytes);
            if (response.Succeeded && (contentType is null || bytes!.Length > AssetRules.MaxArtworkBytes))
                response = response with { Succeeded = false, ErrorCode = "INVALID_OUTPUT", ErrorMessage = "Ảnh trả về không hợp lệ (không phải PNG/JPEG/WebP hoặc quá lớn)." };
        }

        Asset? asset = null;
        if (response.Succeeded)
        {
            var hash = AssetRules.ComputeSha256(bytes!);
            asset = await _db.Assets.FirstOrDefaultAsync(a => a.WorkspaceId == draft.WorkspaceId && a.Sha256 == hash, ct);
            if (asset is null)
            {
                var workspace = await _db.StudioWorkspaces.FirstOrDefaultAsync(w => w.Id == draft.WorkspaceId, ct);
                if (workspace is null || !workspace.TryReserveStorage(bytes!.Length))
                    response = response with { Succeeded = false, ErrorCode = "STORAGE_QUOTA", ErrorMessage = "Vượt quota dung lượng của Workspace, không lưu được ảnh." };
                else
                {
                    asset = Asset.Create(draft.WorkspaceId, hash, bytes.Length, contentType!);
                    await _storage.SaveAsync(asset.StorageKey, bytes, new AssetObjectInfo(contentType!, new Dictionary<string, string>
                    {
                        ["series"] = series.Title, ["chapter"] = $"{chapter.ChapterNumber:0.##}", ["panel"] = panel.PanelNumber.ToString(),
                        ["source"] = $"ai-image-draft {draft.Tool} {provider}/{model}",
                        ["generated-at"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")
                    }), ct);
                    _db.Assets.Add(asset);
                }
            }
            if (response.Succeeded)
            {
                var wasNear = config.IsImageQuotaNearLimit(DateTime.UtcNow);
                config.RecordImages(1);
                if (!wasNear && config.IsImageQuotaNearLimit(DateTime.UtcNow)) await WarnProducersAsync(config, ct);
            }
        }

        await RecordStepAsync(run, current, references.Count, draft, response, asset, attempt, ct);

        if (!response.Succeeded)
            return await FailAsync(draft, run, response.SafetyBlocked ? "SAFETY_BLOCKED" : response.ErrorCode ?? ResultErrorCodes.AiUnavailable,
                response.ErrorMessage ?? "Không sinh được ảnh.", ct);

        draft.MarkReady(asset!.Id, asset.Sha256, provider, model);
        run.MarkCompleted();
        AiRunHelpers.NotifyRequesterOfFinish(_db, run);
        await _db.SaveChangesAsync(ct);
        if (!choice.Pinned && !current.IsFallbackApi) await PinSeriesAsync(series.Id, current, ct);
        return true;
    }

    /// <summary>
    /// Plan 19 AIIMG-02: nháp Model Sheet cho mục Bible. Cùng các cổng (AI bật, quota, dung lượng, model) và cùng cách lưu ảnh như nháp
    /// panel, nhưng không tạo AiWorkflowRun (run bắt buộc gắn Chapter): lượt gọi ghi thẳng vào AiUsageRecord, truy vết nằm ở nháp.
    /// </summary>
    private async Task<bool> ProcessModelSheetAsync(AiImageDraft draft, CancellationToken ct)
    {
        var series = await _db.Series.AsNoTracking().FirstOrDefaultAsync(s => s.Id == draft.SeriesId, ct);
        var entryName = await _db.BibleEntries.AsNoTracking().Where(e => e.Id == draft.BibleEntryId).Select(e => e.Name).FirstOrDefaultAsync(ct);
        if (series is null || entryName is null)
            return await FailAsync(draft, null, ResultErrorCodes.NotFound, "Mục Bible của nháp không còn tồn tại.", ct);
        if (series.AiImageLevel == AiImageLevel.Off)
            return await FailAsync(draft, null, ResultErrorCodes.AiDisabled, "AI sinh ảnh đã bị tắt cho Series này.", ct);

        var config = await _db.WorkspaceAiConfigs.FirstOrDefaultAsync(c => c.WorkspaceId == draft.WorkspaceId, ct);
        if (config is null || !config.IsEnabled)
            return await FailAsync(draft, null, ResultErrorCodes.AiDisabled, "Tính năng AI chưa được bật cho Workspace này.", ct);
        if (!config.HasImageQuotaFor(1))
            return await FailAsync(draft, null, ResultErrorCodes.AiQuotaExceeded,
                $"Workspace đã dùng hết quota ảnh tháng này ({config.UsedImagesCurrentMonth}/{config.MonthlyImageQuota}).", ct);
        var hasRoom = await _db.StudioWorkspaces.AsNoTracking().Where(w => w.Id == draft.WorkspaceId)
            .Select(w => w.StorageQuotaBytes == 0 || w.UsedStorageBytes + AiImageDraftRules.EstimatedImageBytes <= w.StorageQuotaBytes)
            .FirstOrDefaultAsync(ct);
        if (!hasRoom)
            return await FailAsync(draft, null, ResultErrorCodes.Conflict, "Vượt quota dung lượng của Workspace, không đủ chỗ lưu ảnh AI.", ct);

        var route = await AiRoutes.ResolveAsync(_db, _keyProtector, AiCapability.Image, ct);
        if (!route.IsSuccess) return await FailAsync(draft, null, route.ErrorCode!, route.ErrorMessage!, ct);
        var chosen = AiImageModels.Choose(route.Value!, series);
        if (!chosen.IsSuccess) return await FailAsync(draft, null, chosen.ErrorCode!, chosen.ErrorMessage!, ct);
        var choice = chosen.Value!;
        var provider = choice.Provider;

        draft.Start(null);
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return true; }

        var started = await _usage.TryStartRequestAsync(draft.WorkspaceId, 0, ct);
        if (!started.IsAvailable)
        {
            await _usage.RecordAsync(new AiUsageEntry(draft.WorkspaceId, ModelSheetFeature, started.BlockedReason!.Value,
                ErrorMessage: started.Message, UserId: draft.RequestedByUserId), ct);
            return await FailAsync(draft, null, ResultErrorCodes.AiQuotaExceeded, started.Message ?? "Đã chạm giới hạn lượt gọi AI.", ct);
        }
        var references = !choice.Attempts.Any(a => a.Provider == ImageProviders.Gemini) ? [] : await AiImageDraftRules.LoadSheetsAsync(_db, _storage, draft.SeriesId,
            JsonSerializer.Deserialize<List<Guid>>(draft.ReferenceEntryIdsJson) ?? [],
            JsonSerializer.Deserialize<List<Guid>>(draft.BibleRevisionIdsJson) ?? [], 1, ct);

        ImageGenResponse response = null!;
        byte[]? bytes = null;
        string? contentType = null;
        var model = choice.Model;
        var current = choice.Attempts[0];
        for (var i = 0; i < choice.Attempts.Count; i++)
        {
            if (i > 0 && !AiImageModels.ShouldTryNext(response, current, choice.Attempts[i])) break;
            current = choice.Attempts[i];
            (provider, model) = (current.Provider, current.Model);
            response = await _aiClient.GenerateImageAsync(new ImageGenRequest(provider, model, current.Credential.ApiKey, draft.Prompt,
                provider == ImageProviders.Gemini ? references : [],
                AccountId: current.Credential.AccountId, Seed: ImageProviders.SupportsSeed(provider, model) ? draft.Seed : null), ct);
            bytes = response is { Succeeded: true, ImageBase64: { Length: > 0 } b64 } ? TryDecode(b64) : null;
            contentType = bytes is null ? null : AssetRules.DetectImageContentType(bytes);
            if (response.Succeeded && (contentType is null || bytes!.Length > AssetRules.MaxArtworkBytes))
                response = response with { Succeeded = false, ErrorCode = "INVALID_OUTPUT", ErrorMessage = "Ảnh trả về không hợp lệ (không phải PNG/JPEG/WebP hoặc quá lớn)." };
            await RecordModelSheetUsageAsync(draft, current, response, ct);
        }

        Asset? asset = null;
        if (response.Succeeded)
        {
            var hash = AssetRules.ComputeSha256(bytes!);
            asset = await _db.Assets.FirstOrDefaultAsync(a => a.WorkspaceId == draft.WorkspaceId && a.Sha256 == hash, ct);
            if (asset is null)
            {
                var workspace = await _db.StudioWorkspaces.FirstOrDefaultAsync(w => w.Id == draft.WorkspaceId, ct);
                if (workspace is null || !workspace.TryReserveStorage(bytes!.Length))
                    response = response with { Succeeded = false, ErrorCode = "STORAGE_QUOTA", ErrorMessage = "Vượt quota dung lượng của Workspace, không lưu được ảnh." };
                else
                {
                    asset = Asset.Create(draft.WorkspaceId, hash, bytes.Length, contentType!);
                    await _storage.SaveAsync(asset.StorageKey, bytes, new AssetObjectInfo(contentType!, new Dictionary<string, string>
                    {
                        ["series"] = series.Title, ["bible-entry"] = entryName,
                        ["source"] = $"ai-model-sheet {provider}/{model}",
                        ["generated-at"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")
                    }), ct);
                    _db.Assets.Add(asset);
                }
            }
            if (response.Succeeded)
            {
                var wasNear = config.IsImageQuotaNearLimit(DateTime.UtcNow);
                config.RecordImages(1);
                if (!wasNear && config.IsImageQuotaNearLimit(DateTime.UtcNow)) await WarnProducersAsync(config, ct);
            }
        }
        if (!response.Succeeded)
            return await FailAsync(draft, null, response.SafetyBlocked ? "SAFETY_BLOCKED" : response.ErrorCode ?? ResultErrorCodes.AiUnavailable,
                response.ErrorMessage ?? "Không sinh được ảnh.", ct);

        draft.MarkReady(asset!.Id, asset.Sha256, provider, model);
        await _db.SaveChangesAsync(ct);
        if (!choice.Pinned && !current.IsFallbackApi) await PinSeriesAsync(series.Id, current, ct);
        return true;
    }

    public const string ModelSheetFeature = "AiImages.BibleModelSheet";

    private async Task RecordModelSheetUsageAsync(AiImageDraft draft, AiImageAttempt attempt, ImageGenResponse response, CancellationToken ct)
    {
        if (AiAlerts.PrimaryRejected(response.ErrorCode, attempt.IsFallbackApi, primaryAuthFailed: false))
            await AiAlerts.PrimaryRejectedAsync(_db, AiCapability.Image, ct);
        await _usage.RecordAsync(new AiUsageEntry(draft.WorkspaceId, ModelSheetFeature,
            response.Succeeded ? AiUsageStatus.Succeeded
                : response.ErrorCode == ResultErrorCodes.AiUnavailable ? AiUsageStatus.ProviderUnavailable : AiUsageStatus.Failed,
            Model: attempt.Model, PromptTokens: response.PromptTokens ?? 0, CompletionTokens: response.CompletionTokens ?? 0,
            ErrorMessage: response.ErrorMessage,
            DurationMs: (int)Math.Max(0, (response.CompletedAtUtc - response.StartedAtUtc).TotalMilliseconds),
            UserId: draft.RequestedByUserId, Provider: attempt.Provider, CredentialId: attempt.Credential.CredentialId,
            Capability: AiCapability.Image, IsFallback: attempt.IsFallbackApi), ct);
    }

    /// <summary>Ảnh AI đầu tiên của Series ghim model chính + dự phòng (TASK-425.34). Lưu riêng: lỗi ghim không làm mất ảnh vừa sinh.</summary>
    private async Task PinSeriesAsync(Guid seriesId, AiImageAttempt succeeded, CancellationToken ct)
    {
        var series = await _db.Series.FirstOrDefaultAsync(s => s.Id == seriesId, ct);
        if (series is null || series.AiImageModel is not null) return;
        var cred = succeeded.Credential;
        // Ghim cả cặp model của API đã trả lời, kể cả khi ảnh ra từ model dự phòng: Series đã ghim vẫn được thử model dự phòng (Q3)
        series.PinAiImageModel(cred.Provider, cred.ImageModel ?? succeeded.Model, cred.ImageFallbackModel);
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { } // Series vừa được sửa: ảnh kế tiếp ghim lại
    }

    private async Task RecordStepAsync(AiWorkflowRun run, AiImageAttempt attempt, int referenceCount,
        AiImageDraft draft, ImageGenResponse response, Asset? asset, int stepIndex, CancellationToken ct) =>
        await CopilotGate.RecordAttemptAsync(_db, _usage, run, AiAgentType.Artist, attempt.Credential, attempt.Model,
            AiCapability.Image, attempt.IsFallbackApi, 0, $"AiAgents.Copilot.{draft.PromptTemplate}", draft.PromptTemplate,
            new CopilotResponse(response.Succeeded, null, null, draft.PromptTemplate, $"image:{attempt.Provider}", response.PromptTokens,
                response.CompletionTokens, 0, response.StartedAtUtc, response.CompletedAtUtc, response.ErrorCode, response.ErrorMessage),
            new { provider = attempt.Provider, model = attempt.Model, references = referenceCount, timeoutSeconds = _settings.ImageTimeoutSeconds },
            new { draftId = draft.Id, draft.Tool, draft.Prompt, draft.InputAssetReferenceId, response.SafetyBlocked },
            response.Succeeded ? AiJson.Serialize(new { draftId = draft.Id, assetId = asset!.Id, asset.Sha256 }) : null,
            draft.RequestedByUserId, ct, stepIndex);

    /// <summary>Ưu tiên người lâu nhất chưa được chạy job (không ai chiếm hết hàng đợi), rồi job tạo sớm nhất.</summary>
    private async Task<AiImageDraft?> PickFairAsync(CancellationToken ct)
    {
        var candidates = await _db.AiImageDrafts.Where(d => d.Status == AiImageDraftStatus.Queued)
            .OrderBy(d => d.CreatedAt).Take(50).ToListAsync(ct);
        if (candidates.Count == 0) return null;
        var running = await _db.AiImageDrafts.AsNoTracking().Where(d => d.Status == AiImageDraftStatus.Running)
            .Select(d => d.SeriesId).ToListAsync(ct);
        var users = candidates.Select(d => d.RequestedByUserId).Distinct().ToList();
        var lastStart = await _db.AiImageDrafts.AsNoTracking()
            .Where(d => users.Contains(d.RequestedByUserId) && d.StartedAt != null)
            .GroupBy(d => d.RequestedByUserId).Select(g => new { g.Key, Last = g.Max(x => x.StartedAt) })
            .ToDictionaryAsync(x => x.Key, x => x.Last, ct);
        return candidates
            .Where(d => running.Count(s => s == d.SeriesId) < _settings.ImageJobsPerSeries)
            .OrderBy(d => lastStart.GetValueOrDefault(d.RequestedByUserId) ?? DateTime.MinValue).ThenBy(d => d.CreatedAt)
            .FirstOrDefault();
    }

    /// <summary>Mục 13: quota ảnh vừa chạm 80% → báo mọi Producer của Studio (một lần khi vượt ngưỡng).</summary>
    private async Task WarnProducersAsync(WorkspaceAiConfig config, CancellationToken ct)
    {
        var producers = await _db.WorkspaceMembers.AsNoTracking().Where(m => m.WorkspaceId == config.WorkspaceId
            && m.Role == WorkspaceRole.Producer && m.Status == WorkspaceMemberStatus.Active).Select(m => m.UserId).ToListAsync(ct);
        var day = config.DailyImageQuota > 0 ? $", hôm nay {config.ImagesUsedOn(DateTime.UtcNow)}/{config.DailyImageQuota}" : "";
        foreach (var userId in producers)
            _db.Notifications.Add(Notification.Create(userId, NotificationType.AiImageQuotaWarning, "Quota ảnh AI sắp hết",
                $"Studio đã dùng {config.UsedImagesCurrentMonth}/{config.MonthlyImageQuota} ảnh tháng này{day}."));
    }

    private async Task<bool> FailAsync(AiImageDraft draft, AiWorkflowRun? run, string code, string message, CancellationToken ct)
    {
        draft.MarkFailed(code, message);
        if (run is not null)
        {
            run.MarkFailed(code, message);
            AiRunHelpers.NotifyRequesterOfFinish(_db, run);
        }
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { } // người dùng vừa bỏ job: giữ quyết định của người
        return true;
    }

    private async Task<ImageReference?> ReadDraftImageAsync(Guid draftId, CancellationToken ct)
    {
        var asset = await (from d in _db.AiImageDrafts.AsNoTracking()
                           join a in _db.Assets.AsNoTracking() on d.AssetId equals a.Id
                           where d.Id == draftId
                           select new { a.StorageKey, a.ContentType, a.SizeBytes }).FirstOrDefaultAsync(ct);
        return asset is null ? null : (await ReadAsync(asset.StorageKey, asset.ContentType, asset.SizeBytes, ct)) is { } image
            ? image with { Label = ImageReference.ParentDraftLabel } : null;
    }

    private async Task<ImageReference?> ReadArtworkAsync(Guid assetReferenceId, CancellationToken ct)
    {
        var asset = await (from r in _db.AssetReferences.AsNoTracking()
                           join a in _db.Assets.AsNoTracking() on r.AssetId equals a.Id
                           where r.Id == assetReferenceId
                           select new { a.StorageKey, a.ContentType, a.SizeBytes }).FirstOrDefaultAsync(ct);
        return asset is null ? null : await ReadAsync(asset.StorageKey, asset.ContentType, asset.SizeBytes, ct);
    }

    private async Task<ImageReference?> ReadAsync(string storageKey, string contentType, long sizeBytes, CancellationToken ct)
    {
        if (sizeBytes > AiImageDraftRules.MaxReferenceBytes * 2) return null;
        await using var stream = await _storage.OpenReadAsync(storageKey, ct);
        if (stream is null) return null;
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct);
        return new ImageReference(ImageReference.InputLabel, contentType, Convert.ToBase64String(ms.ToArray()));
    }

    private static byte[]? TryDecode(string b64)
    {
        try { return Convert.FromBase64String(b64); }
        catch (FormatException) { return null; }
    }
}
