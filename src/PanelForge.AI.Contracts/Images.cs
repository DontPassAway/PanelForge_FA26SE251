using System.Text;

namespace PanelForge.AI.Contracts;

/// <summary>
/// Ảnh tham chiếu gửi kèm prompt. Provider không hỗ trợ ảnh đầu vào (Cloudflare text-to-image) sẽ bỏ qua. <see cref="Label"/> là
/// <see cref="InputLabel"/> (ảnh cần biến đổi), <see cref="PreviousPanelLabel"/> (panel liền trước), <see cref="ParentDraftLabel"/>
/// (nháp trước của chính panel, khi "Sinh lại từ ảnh này") hoặc tên nhân vật (character sheet).
/// </summary>
public sealed record ImageReference(string Label, string MimeType, string Base64)
{
    public const string InputLabel = "input", PreviousPanelLabel = "previous panel", ParentDraftLabel = "previous version";
}

/// <summary>Backend → AI service: sinh MỘT ảnh. ApiKey (Gemini của Workspace) chỉ nằm trong bộ nhớ, không log.</summary>
public sealed record ImageGenRequest(
    string Provider,
    string Model,
    string? ApiKey,
    string Prompt,
    IReadOnlyList<ImageReference> References,
    int SchemaVersion = AiProtocol.SchemaVersion,
    string? AccountId = null,
    int? Seed = null)   // TASK-425.34: chỉ gửi tới model có trong ImageProviders.SupportsSeed
{
    /// <summary>Trần dùng chung Backend ↔ AI service (Plan 19 AIIMG-01): 1 ảnh đầu vào/panel trước + tối đa 3 character sheet.</summary>
    public const int MaxReferences = 4, MaxPromptChars = 4000;

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Provider = {Provider}, Model = {Model}, ApiKey = ***, References = {References.Count}, Seed = {Seed}");
        return true;
    }
}

/// <summary>SafetyBlocked = provider chặn nội dung: không retry, người dùng sửa prompt rồi sinh lại.</summary>
public sealed record ImageGenResponse(
    bool Succeeded,
    string? ImageBase64,
    string? MimeType,
    bool SafetyBlocked,
    long? PromptTokens,
    long? CompletionTokens,
    DateTime StartedAtUtc,
    DateTime CompletedAtUtc,
    string? ErrorCode,
    string? ErrorMessage);

/// <summary>Payload AiSuggestion kind Thumbnail. Ảnh đã nằm trong kho (AssetId); Accept chỉ tạo AssetReference phiên bản mới cho panel.</summary>
public sealed record ThumbnailSuggestion(
    int SchemaVersion,
    Guid RunId,
    Guid PanelId,
    Guid PageId,
    Guid StageId,
    Guid AssetId,
    string Sha256,
    Guid ImagePromptRevisionId,
    string Prompt,
    string Provider,
    string Model,
    IReadOnlyList<Guid> ReferenceEntryIds);

public static class ImageProviders
{
    public const string Gemini = AiProtocol.ProviderGemini;
    public const string Cloudflare = AiProtocol.ProviderCloudflare;

    public static bool IsKnown(string? p) => p is Gemini or Cloudflare;

    /// <summary>
    /// Model nhận tham số <c>seed</c> theo schema trên trang tài liệu Cloudflare (đã đọc 2026-12-04, TASK-425.34). FLUX schnell không có
    /// <c>seed</c> trong schema; Gemini ảnh chưa xác nhận. Model khác chỉ thêm vào sau khi thử ở Đợt 0 (TASK-425.1): gửi trường lạ có thể bị 400.
    /// </summary>
    private static readonly HashSet<string> SeedModels = new(StringComparer.OrdinalIgnoreCase)
    {
        "@cf/stabilityai/stable-diffusion-xl-base-1.0", "@cf/bytedance/stable-diffusion-xl-lightning", "@cf/runwayml/stable-diffusion-v1-5-inpainting"
    };

    public static bool SupportsSeed(string? provider, string? model) =>
        provider == Cloudflare && model is not null && SeedModels.Contains(model.Trim());

    /// <summary>Tên model tự trỏ sang bản mới (vd. "...-latest"): không dùng để ghim vì phong cách ảnh sẽ trôi (TASK-425.34).</summary>
    public static bool IsFloatingAlias(string? model) =>
        model is not null && model.Contains("latest", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Backend → AI service: so MỘT ảnh panel với character sheet của MỘT nhân vật (vision). ApiKey không log.</summary>
public sealed record VisionCompareRequest(
    string Provider,
    string Model,
    string? ApiKey,
    string CharacterName,
    ImageReference CharacterSheet,
    ImageReference Artwork,
    int SchemaVersion = AiProtocol.SchemaVersion,
    string? AccountId = null,
    AiEndpoint? Fallback = null)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Provider = {Provider}, Model = {Model}, ApiKey = ***, CharacterName = {CharacterName}, Fallback = {Fallback}");
        return true;
    }
}

public sealed record VisionDeviation(string Aspect, string Description, string? RegionHint);

/// <summary>
/// Score 0..1 do model chấm; Succeeded = false khi lỗi/không đọc được (không đoán điểm).
/// Comparable = false (TASK-408): model đọc được hai ảnh nhưng không có gì để so (thiết kế không phải của đối tượng,
/// artwork quá thô/nhỏ để nhận ra) → Score null, lý do ở SummaryReason. Mặc định true để AI service cũ vẫn tương thích.
/// </summary>
public sealed record VisionCompareResponse(
    bool Succeeded,
    decimal? Score,
    IReadOnlyList<VisionDeviation> Deviations,
    string? SummaryReason,
    string Model,
    long? PromptTokens,
    long? CompletionTokens,
    DateTime StartedAtUtc,
    DateTime CompletedAtUtc,
    string? ErrorCode,
    string? ErrorMessage,
    bool Comparable = true,
    string? Provider = null,
    bool IsFallbackUsed = false,
    bool PrimaryAuthFailed = false);
