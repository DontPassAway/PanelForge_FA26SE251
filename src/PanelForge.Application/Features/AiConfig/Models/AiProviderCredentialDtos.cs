using System.Text;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiConfig.Models;

/// <summary>Không bao giờ trả key: chỉ KeyHint dạng "••••abcd".</summary>
public sealed record AiProviderCredentialDto(
    Guid Id,
    string Name,
    string ProviderType,
    string? AccountId,
    string KeyHint,
    string TextModel,
    string? ImageModel,
    bool IsEnabled,
    IReadOnlyList<AiRouteUseDto> RouteUses,   // plan 24: tuyến đang dùng API này; còn tuyến thì không tắt/xoá được
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    bool KeyDecryptable = true,
    AiKeyDataUse DataUse = AiKeyDataUse.Unknown,   // loại gói: miễn phí có thể huấn luyện / trả phí không huấn luyện (TASK-425.33)
    int? LogRetentionDays = null,                  // số ngày nhà cung cấp lưu log; null = chưa rõ
    string? ImageFallbackModel = null);            // model ảnh dự phòng cùng nhà cung cấp (TASK-425.34)

/// <summary>ProviderType: "Gemini" hoặc "OpenAI". AccountId không còn dùng (bỏ Cloudflare).</summary>
public sealed record CreateAiProviderCredentialRequest(
    string Name, string ProviderType, string? AccountId, string ApiKey, string TextModel, string? ImageModel,
    AiKeyDataUse DataUse = AiKeyDataUse.Unknown, int? LogRetentionDays = null, string? ImageFallbackModel = null)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Name = {Name}, ProviderType = {ProviderType}, AccountId = {AccountId}, ApiKey = ***, TextModel = {TextModel}, ImageModel = {ImageModel}");
        return true;
    }
}

/// <summary>ApiKey trống = giữ key cũ. ProviderType không đổi được (tạo credential mới).</summary>
public sealed record UpdateAiProviderCredentialRequest(
    string Name, string? AccountId, string? ApiKey, string TextModel, string? ImageModel, bool IsEnabled,
    AiKeyDataUse? DataUse = null, int? LogRetentionDays = null,   // DataUse null = giữ khai báo cũ (cả số ngày lưu log)
    string? ImageFallbackModel = null)                             // như ImageModel: gửi lại giá trị hiện có, null = bỏ model dự phòng
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Name = {Name}, AccountId = {AccountId}, ApiKey = ***, TextModel = {TextModel}, ImageModel = {ImageModel}, IsEnabled = {IsEnabled}");
        return true;
    }
}


/// <summary>null = bỏ chọn API (Studio không gọi được AI tới khi chọn lại).</summary>

public sealed record AiRouteUseDto(AiCapability Capability, bool IsFallback);
