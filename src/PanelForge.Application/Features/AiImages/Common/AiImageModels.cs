using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiConfig.Common;
using PanelForge.Domain.Enums;
using SeriesEntity = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.Application.Features.AiImages.Common;

/// <summary>Một lần thử sinh ảnh: API trong tuyến Ảnh và model trên API đó.</summary>
public sealed record AiImageAttempt(ResolvedAiCredential Credential, string Model, bool IsFallbackApi)
{
    public string Provider => Credential.Provider;
    public ImageModelCapabilities Capabilities => ImageModelCapabilities.For(Provider, Model);
}

public sealed record AiImageChainCapabilities(int MaxReferences, IReadOnlyList<PageCanvas> Canvases, long DefaultTokens)
{
    public int PanelSheetLimit(int existingReferences) =>
        Math.Clamp(MaxReferences - existingReferences, 0, AiImageDraftRules.MaxReferences);

    public int PageSheetLimit(AiImageTool tool) =>
        Math.Max(0, MaxReferences - 1 - (tool is AiImageTool.LineArt or AiImageTool.FlatColor ? 1 : 0));

    public int PatchSheetLimit => Math.Max(0, MaxReferences - 1);

    public int BibleSheetLimit => Math.Min(1, MaxReferences);
}

/// <summary>
/// Thứ tự thử model ảnh cho một Series. <paramref name="Pinned"/> = lấy từ ghim của Series (không ghim lại).
/// Lần thử đầu là API chính, model chính.
/// </summary>
public sealed record AiImageModelChoice(IReadOnlyList<AiImageAttempt> Attempts, bool Pinned)
{
    public string Provider => Attempts[0].Provider;
    public string Model => Attempts[0].Model;
}

/// <summary>
/// Một nơi chọn model sinh ảnh cho mọi đường gọi (nháp AI, worker), TASK-425.34 và plan 24 (Q3):
/// API chính → model chính, model dự phòng cùng API → API dự phòng (chỉ khi Series chưa ghim model).
/// Series đã ghim thì chỉ dùng model ghim trên API chính cùng nhà cung cấp; khác nhà cung cấp thì chặn để Producer chủ động bỏ ghim
/// (đổi model là đổi phong cách).
/// </summary>
public static class AiImageModels
{
    public static string Feature(string template) => $"AiAgents.Copilot.{template}";

    private const int HistorySize = 10;

    /// <summary>
    /// Chỉ giữ khổ dùng được ở mọi lần thử, với diện tích nhỏ nhất của từng tỉ lệ. Số ảnh tham chiếu theo model chính:
    /// model dự phòng yếu hơn không được làm mất ảnh thiết kế, nó bị bỏ qua khi không đủ chỗ (<see cref="Usable"/>).
    /// </summary>
    public static AiImageChainCapabilities Capabilities(AiImageModelChoice choice)
    {
        var models = choice.Attempts.Select(a => a.Capabilities).ToArray();
        var canvases = new List<PageCanvas>();
        foreach (var candidate in models[0].Canvases)
        {
            var smallest = candidate;
            var shared = true;
            foreach (var model in models.Skip(1))
            {
                // Cùng tỉ lệ danh nghĩa nhưng kích thước pixel có thể khác giữa hai model.
                var match = model.Canvases.FirstOrDefault(c => c.NominalRatio == candidate.NominalRatio);
                if (match == default)
                {
                    shared = false;
                    break;
                }
                if (match.Width * match.Height < smallest.Width * smallest.Height)
                    smallest = match;
            }
            if (shared) canvases.Add(new(smallest.Width, smallest.Height));
        }
        return new(models[0].MaxReferences, canvases.AsReadOnly(), models.Max(m => m.DefaultTokens));
    }

    /// <summary>Các lần thử nhận đủ số ảnh tham chiếu sẽ gửi. Model chính luôn được giữ.</summary>
    public static IReadOnlyList<AiImageAttempt> Usable(AiImageModelChoice choice, int referenceCount) =>
        choice.Attempts.Where((a, i) => i == 0 || a.Capabilities.MaxReferences >= referenceCount).ToList();

    /// <summary>Một khoản giữ chỗ cho cả chuỗi. Mỗi model chỉ dùng lịch sử trong workspace và công đoạn này.</summary>
    public static async Task<(long EstimatedTokens, long ReservedTokens)> EstimateAsync(
        IPanelForgeDbContext db, Guid workspaceId, AiImageModelChoice choice, string feature, CancellationToken ct)
    {
        long estimated = 0;
        foreach (var group in choice.Attempts.GroupBy(a => a.Model))
        {
            var model = group.Key;
            var tokens = await db.AiUsageRecords.AsNoTracking()
                .Where(r => r.WorkspaceId == workspaceId && r.Feature == feature && r.Model == model
                            && r.Status == AiUsageStatus.Succeeded && r.TotalTokens > 0)
                .OrderByDescending(r => r.OccurredAtUtc).ThenByDescending(r => r.Id)
                .Take(HistorySize).Select(r => r.TotalTokens).ToListAsync(ct);
            var estimate = tokens.Count == 0
                ? group.Max(a => a.Capabilities.DefaultTokens)
                : (long)Math.Ceiling(tokens.Average(t => (decimal)t));
            estimated = Math.Max(estimated, estimate);
        }
        return (estimated, (long)Math.Ceiling(estimated * 1.5m));
    }

    /// <summary>
    /// Lỗi đáng thử lần kế tiếp. Không gồm SAFETY_BLOCKED (gửi prompt bị chặn sang model khác = lách bộ lọc).
    /// Sang API khác thì nhận thêm AI_UNAVAILABLE (không gọi được nhà cung cấp của API chính).
    /// </summary>
    public static bool ShouldTryNext(ImageGenResponse r, AiImageAttempt current, AiImageAttempt next) =>
        !r.Succeeded && !r.SafetyBlocked
        && (r.ErrorCode is "PROVIDER_ERROR" or "NO_IMAGE" or "INVALID_OUTPUT"
            || (r.ErrorCode is ResultErrorCodes.AiUnavailable or AiAlerts.AuthFailedCode
                && next.Credential.CredentialId != current.Credential.CredentialId));

    // Thứ tự duy nhất cho cả việc chọn tuyến và tính thời gian tối đa của worker.
    private static readonly (bool FallbackApi, bool FallbackModel)[] AttemptOrder =
        [(false, false), (false, true), (true, false), (true, true)];
    public static int MaxAttempts => AttemptOrder.Length;

    public static Result<AiImageModelChoice> Choose(ResolvedAiRoute route, SeriesEntity series)
    {
        var primary = route.Primary;
        // Ghim chỉ giữ khi API ảnh của nền tảng vẫn cùng nhà cung cấp; Admin đổi key sang nhà cung cấp khác thì theo key mới, không chặn.
        var pinned = series.AiImageModel is not null && series.AiImageProvider == primary.Provider;
        var attempts = new List<AiImageAttempt>();
        foreach (var (fallbackApi, fallbackModel) in AttemptOrder)
        {
            var credential = fallbackApi ? route.Fallback : primary;
            if (credential is null || (pinned && fallbackApi)) continue;
            var model = pinned ? series.AiImageModel! : credential.ImageModel!;
            var alternate = pinned ? series.AiImageFallbackModel : credential.ImageFallbackModel;
            if (fallbackModel && (alternate is null || alternate == model)) continue;
            attempts.Add(new(credential, fallbackModel ? alternate! : model, credential.IsRouteFallback));
        }
        return Result<AiImageModelChoice>.Success(new AiImageModelChoice(attempts, pinned));
    }
}
