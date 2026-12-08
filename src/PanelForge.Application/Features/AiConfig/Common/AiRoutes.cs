using System.Text;
using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiConfig.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiConfig.Common;

/// <summary>Một API trong tuyến, khoá đã giải mã: chỉ giữ trong bộ nhớ cho lượt gọi, không log.</summary>
public sealed record ResolvedAiCredential(
    Guid CredentialId, string Provider, string TextModel, string? ImageModel, string? ApiKey, string? AccountId,
    string? ImageFallbackModel = null)
{
    public AiEndpoint TextEndpoint() => new(Provider, TextModel, ApiKey, AccountId);

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"CredentialId = {CredentialId}, Provider = {Provider}, TextModel = {TextModel}, ImageModel = {ImageModel}, ApiKey = ***");
        return true;
    }
}

/// <summary>API chính và API dự phòng (nếu có) của một loại việc AI.</summary>
public sealed record ResolvedAiRoute(AiCapability Capability, ResolvedAiCredential Primary, ResolvedAiCredential? Fallback)
{
    /// <summary>API đã trả lời một lượt: dự phòng khi AI service báo đã chuyển.</summary>
    public ResolvedAiCredential Answered(bool usedFallback) => usedFallback && Fallback is not null ? Fallback : Primary;
}

/// <summary>
/// Chọn API cho một lượt gọi AI theo tuyến nền tảng (bảng ai_routes, spec Q50). Mọi Studio dùng chung tuyến;
/// Studio chỉ khác nhau ở công tắc và hạn mức.
/// </summary>
public static class AiRoutes
{
    public const string NotConfiguredMessage = "Administrator chưa đặt API cho loại việc AI này. Liên hệ Administrator.";

    /// <summary>
    /// Tuyến dùng được: API chính còn bật và giải mã được key. API chính hỏng mà dự phòng dùng được thì dự phòng lên làm chính.
    /// Ảnh cần API có model ảnh; Dịch chỉ nhận Gemini/OpenAI.
    /// </summary>
    public static async Task<Result<ResolvedAiRoute>> ResolveAsync(IPanelForgeDbContext db, IAiKeyProtector protector,
        AiCapability capability, CancellationToken ct)
    {
        var route = await db.AiRoutes.AsNoTracking().FirstOrDefaultAsync(r => r.Capability == capability, ct);
        if (route is null)
            return Result<ResolvedAiRoute>.Failure(NotConfiguredMessage, ResultErrorCodes.AiNotConfigured);

        var ids = route.FallbackCredentialId is { } f ? new[] { route.PrimaryCredentialId, f } : [route.PrimaryCredentialId];
        var creds = await db.AiProviderCredentials.AsNoTracking().Where(c => ids.Contains(c.Id) && c.IsEnabled).ToListAsync(ct);
        var usable = ids.Select(id => creds.FirstOrDefault(c => c.Id == id))
            .Where(c => c is not null && Supports(c, capability))
            .Select(c => ToResolved(c!, protector))
            .Where(c => c.ApiKey is not null)
            .ToList();
        return usable.Count == 0
            ? Result<ResolvedAiRoute>.Failure(NotConfiguredMessage, ResultErrorCodes.AiNotConfigured)
            : Result<ResolvedAiRoute>.Success(new ResolvedAiRoute(capability, usable[0], usable.Count > 1 ? usable[1] : null));
    }

    /// <summary>Khai báo dữ liệu của API chính trong tuyến (TASK-425.33), không giải mã key. Chưa có tuyến → (Unknown, null).</summary>
    public static async Task<(AiKeyDataUse DataUse, int? LogRetentionDays)> PrimaryPolicyAsync(IPanelForgeDbContext db,
        AiCapability capability, CancellationToken ct)
    {
        var policy = await db.AiRoutes.AsNoTracking().Where(r => r.Capability == capability)
            .Join(db.AiProviderCredentials, r => r.PrimaryCredentialId, c => c.Id, (r, c) => new { c.DataUse, c.LogRetentionDays })
            .FirstOrDefaultAsync(ct);
        return policy is null ? (AiKeyDataUse.Unknown, null) : (policy.DataUse, policy.LogRetentionDays);
    }

    /// <summary>Loại API chính của tuyến, để màn Admin ghi Studio đang chạy bằng gì.</summary>
    public static Task<string?> PrimaryProviderAsync(IPanelForgeDbContext db, AiCapability capability, CancellationToken ct) =>
        db.AiRoutes.AsNoTracking().Where(r => r.Capability == capability)
            .Join(db.AiProviderCredentials, r => r.PrimaryCredentialId, c => c.Id, (r, c) => c.ProviderType)
            .FirstOrDefaultAsync(ct);

    /// <summary>Tuyến đang dùng từng API (màn danh sách API, chặn tắt/xoá).</summary>
    public static async Task<Dictionary<Guid, List<AiRouteUseDto>>> UsesAsync(IPanelForgeDbContext db, CancellationToken ct)
    {
        var routes = await db.AiRoutes.AsNoTracking().ToListAsync(ct);
        return routes
            .SelectMany(r => r.FallbackCredentialId is { } f
                ? new[] { (Id: r.PrimaryCredentialId, Use: new AiRouteUseDto(r.Capability, false)), (Id: f, Use: new AiRouteUseDto(r.Capability, true)) }
                : [(Id: r.PrimaryCredentialId, Use: new AiRouteUseDto(r.Capability, false))])
            .GroupBy(x => x.Id)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Use).OrderBy(u => u.Capability).ToList());
    }

    public static async Task<IReadOnlyList<AiRouteUseDto>> UsesOfAsync(IPanelForgeDbContext db, Guid credentialId, CancellationToken ct) =>
        (await UsesAsync(db, ct)).GetValueOrDefault(credentialId) ?? [];

    /// <summary>"Chữ, Ảnh (dự phòng)" để báo vì sao không tắt/xoá được.</summary>
    public static string Describe(IEnumerable<AiRouteUseDto> uses) =>
        string.Join(", ", uses.Select(u => (u.Capability switch
        {
            AiCapability.Text => "Chữ", AiCapability.Image => "Ảnh", _ => "Dịch"
        }) + (u.IsFallback ? " (dự phòng)" : "")));

    /// <summary>API có làm được loại việc này không. Dùng cả khi Admin đặt tuyến.</summary>
    public static bool Supports(AiProviderCredential c, AiCapability capability) => capability switch
    {
        AiCapability.Image => c.ImageModel is not null,
        AiCapability.Translation => c.ProviderType is AiProviderCredential.Gemini or AiProviderCredential.OpenAi,
        _ => true
    };

    private static ResolvedAiCredential ToResolved(AiProviderCredential c, IAiKeyProtector protector) =>
        new(c.Id, c.ProviderType, c.TextModel, c.ImageModel, AiCredentials.Unprotect(protector, c.ApiKeyEncrypted), c.AccountId,
            c.ImageFallbackModel);
}
