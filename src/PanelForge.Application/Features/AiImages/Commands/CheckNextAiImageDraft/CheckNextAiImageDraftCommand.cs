using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiImages.Commands.CreateAiImageDraft;
using PanelForge.Application.Features.AiImages.Commands.CreateAiPageDraft;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.Consistency.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Commands.CheckNextAiImageDraft;

/// <summary>
/// TASK-453, chạy trong worker: lấy MỘT nháp vừa sinh xong, nhờ Vision so với thiết kế Bible. Đạt khi mọi mục >= 0,75 và không có cờ
/// chặn. Lệch thì gắn cảnh báo và tự vẽ lại tối đa một lượt (nháp con); cả hai bản vẫn chờ người quyết định. Trả false khi không còn việc.
/// </summary>
public sealed record CheckNextAiImageDraftCommand : IRequest<bool>;

public sealed class CheckNextAiImageDraftCommandHandler(
    IPanelForgeDbContext db, IAssetStorage storage, IImageConsistencyService vision, IPageFrameRenderer frames,
    AiAgentSettings settings, ISender sender, ILogger<CheckNextAiImageDraftCommandHandler> logger)
    : IRequestHandler<CheckNextAiImageDraftCommand, bool>
{
    public const string MismatchCode = "VISION_MISMATCH";
    private const int MaxArtworkBytes = 8 * 1024 * 1024;

    public async Task<bool> Handle(CheckNextAiImageDraftCommand cmd, CancellationToken ct)
    {
        // Lượt kiểm bị ngắt giữa chừng (tắt máy chủ): đóng lại, không gọi AI lần hai
        var cutoff = DateTime.UtcNow.AddMinutes(-15);
        var draft = await db.AiImageDrafts.Where(d => (d.SelfCheckStatus == AiImageSelfCheckStatus.Pending && d.Status == AiImageDraftStatus.Ready)
                || (d.SelfCheckStatus == AiImageSelfCheckStatus.Checking && d.UpdatedAt < cutoff))
            .OrderBy(d => d.CompletedAt).FirstOrDefaultAsync(ct);
        if (draft is null) return false;
        if (draft.SelfCheckStatus == AiImageSelfCheckStatus.Checking)
        {
            await CompleteAsync(draft, AiImageSelfCheckStatus.Unavailable, [], ct);
            return true;
        }

        // Nhận việc trước khi gọi AI: mỗi nháp chỉ được kiểm một lần
        draft.BeginSelfCheck();
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            await db.AiImageDrafts.Entry(draft).ReloadAsync(ct);
            return true;
        }

        var results = new List<ImageConsistencyResultDto>();
        var interrupted = false;
        try { await CompareAsync(draft, results, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            interrupted = true;
            db.DiscardChanges();
            logger.LogWarning(ex, "Không tự kiểm được nháp ảnh {DraftId}", draft.Id);
        }

        var failed = results.Where(r => !r.Skipped && (!r.Passed || r.Flags is { Count: > 0 })).OrderBy(r => r.Score).ToList();
        var status = failed.Count > 0 ? AiImageSelfCheckStatus.Failed
            : interrupted ? AiImageSelfCheckStatus.Unavailable
            : results.All(r => r.Skipped) ? AiImageSelfCheckStatus.Skipped : AiImageSelfCheckStatus.Passed;
        await CompleteAsync(draft, status, failed.Select(r =>
            new AiImageCheckIssue(MismatchCode, $"{r.CharacterName} lệch thiết kế ({r.Score:0.00}): {Describe(r)}", draft.PanelId)).ToList(), ct);

        if (status == AiImageSelfCheckStatus.Failed && !draft.IsAutoFix && draft.Status == AiImageDraftStatus.Ready && settings.AutoFixImageDrafts)
            await CreateFixAsync(draft, failed, ct);
        return true;
    }

    private async Task CompareAsync(AiImageDraft draft, List<ImageConsistencyResultDto> results, CancellationToken ct)
    {
        var enabled = await db.Series.AsNoTracking().AnyAsync(s => s.Id == draft.SeriesId && s.AiEnabled && s.AiImageLevel != AiImageLevel.Off, ct);
        var asset = await db.Assets.AsNoTracking().Where(a => a.Id == draft.AssetId)
            .Select(a => new { a.StorageKey, a.ContentType }).FirstOrDefaultAsync(ct);
        if (!enabled || asset is null || draft.ChapterId is not { } chapterId) return;
        var image = await AiDraftVision.ReadAsync(storage, asset.StorageKey, ct);
        if (image is null) return;
        var mime = asset.ContentType;
        if (image.Length > MaxArtworkBytes && draft.CanvasTransformJson is { } json
            && JsonSerializer.Deserialize<CanvasTransform>(json) is { } transform)
            (image, mime) = (frames.AlignInput(image, transform, MaxArtworkBytes), "image/png");
        await AiDraftVision.CompareAsync(db, storage, vision, draft, chapterId, draft.RequestedByUserId, image, mime, results, ct);
    }

    // Trong lúc chờ AI, người dùng có thể đã Dùng hoặc Bỏ nháp: đọc lại rồi mới ghi, không đè quyết định của họ
    private async Task CompleteAsync(AiImageDraft draft, AiImageSelfCheckStatus status, IReadOnlyList<AiImageCheckIssue> warnings, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            await db.AiImageDrafts.Entry(draft).ReloadAsync(ct);
            if (draft.SelfCheckStatus != AiImageSelfCheckStatus.Checking) return;
            draft.CompleteSelfCheck(status, warnings);
            try { await db.SaveChangesAsync(ct); return; }
            catch (DbUpdateConcurrencyException) when (attempt < 2) { }
        }
    }

    /// <summary>Đi qua đúng lệnh tạo nháp của Artist nên vẫn kiểm giao việc, từ cấm, token và số lượt. Không tạo được thì giữ cảnh báo.</summary>
    private async Task CreateFixAsync(AiImageDraft draft, IReadOnlyList<ImageConsistencyResultDto> failed, CancellationToken ct)
    {
        var instruction = FixInstruction(draft.Instruction, failed);
        try
        {
            var result = draft.Kind == AiImageDraftKind.Page
                ? await sender.Send(new CreateAiPageDraftCommand(draft.ChapterId!.Value, draft.PageId!.Value, draft.PipelineStageId!.Value,
                    draft.RequestedByUserId, instruction, draft.Id, AutoFix: true), ct)
                : await sender.Send(new CreateAiImageDraftCommand(draft.SeriesId, draft.PanelId!.Value, draft.RequestedByUserId, draft.Purpose,
                    draft.BackgroundOnly, instruction, draft.Id, UseParentAsReference: true, AutoFix: true), ct);
            if (!result.IsSuccess)
                logger.LogInformation("Không tự vẽ lại nháp {DraftId}: {Code} {Message}", draft.Id, result.ErrorCode, result.ErrorMessage);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            db.DiscardChanges();
            logger.LogWarning(ex, "Lỗi khi tự vẽ lại nháp {DraftId}", draft.Id);
        }
    }

    internal static string FixInstruction(string? original, IEnumerable<ImageConsistencyResultDto> failed)
    {
        var prefix = string.IsNullOrWhiteSpace(original) ? "" : original.Trim() + "\n";
        var text = prefix + "Fix to match the reference sheets: " + string.Join("; ", failed.Select(r => $"{r.CharacterName}: {Describe(r)}"));
        return text.Length <= CopilotRules.MaxInstructionLength ? text : text[..CopilotRules.MaxInstructionLength];
    }

    // Chỉ có cờ (vd vẽ trùng) thì lời tóm tắt của model có thể vẫn nói "khớp", nên không chép vào
    private static string Describe(ImageConsistencyResultDto r)
    {
        var parts = (r.Flags ?? []).Select(f => f switch
        {
            VisionFlags.WrongCharacter => "vẽ nhầm hoặc thiếu nhân vật",
            VisionFlags.ExtraCharacter => "nhân vật bị vẽ nhiều lần trong một khung, chỉ vẽ một lần",
            VisionFlags.OutfitMismatch => "sai trang phục",
            VisionFlags.HairOrFaceMismatch => "sai tóc hoặc khuôn mặt",
            _ => f
        }).Concat(r.Deviations.Select(d => d.Description)).ToList();
        return parts.Count > 0 ? string.Join(", ", parts) : r.SummaryReason ?? "khác thiết kế";
    }
}
