using System.Text;

namespace PanelForge.AI.Contracts;

/// <summary>
/// Ảnh tham chiếu gửi kèm prompt (Gemini và OpenAI đều nhận). <see cref="Label"/> là
/// <see cref="InputLabel"/> (ảnh cần biến đổi), <see cref="PreviousPanelLabel"/> (panel liền trước), <see cref="ParentDraftLabel"/>
/// (nháp trước của chính panel, khi "Sinh lại từ ảnh này"), <see cref="GuideFrameLabel"/> (bố cục trang) hoặc tên mục Bible.
/// <see cref="Category"/> phân biệt loại sheet Bible (<see cref="CategoryCharacter"/>, <see cref="CategoryLocation"/>, <see cref="CategoryProp"/>);
/// mặc định null để tương thích ngược với request cũ (coi như nhân vật khi là sheet Bible).
/// </summary>
public sealed record ImageReference(string Label, string MimeType, string Base64, string? Category = null)
{
    public const string GuideFrameLabel = "guide frame";
    public const string InputLabel = "input", PreviousPanelLabel = "previous panel", ParentDraftLabel = "previous version";
    public const string CategoryCharacter = "Character", CategoryLocation = "Location", CategoryProp = "Prop";
}

/// <summary>
/// Backend → AI service: sinh MỘT ảnh. ApiKey (Gemini của Workspace) chỉ nằm trong bộ nhớ, không log.
/// <see cref="AspectRatio"/> = rộng/cao của khung panel; AI service quy về tỉ lệ gần nhất nhà cung cấp nhận. null = để model tự chọn
/// (Gemini: theo ảnh tham chiếu, không có thì 1:1).
/// </summary>
public sealed record ImageGenRequest(
    string Provider,
    string Model,
    string? ApiKey,
    string Prompt,
    IReadOnlyList<ImageReference> References,
    int SchemaVersion = AiProtocol.SchemaVersion,
    string? AccountId = null,
    double? AspectRatio = null,
    bool StrictAspect = false,
    string? Tool = null)
{
    /// <summary>Trần truyền tải chung. Backend giới hạn thêm theo model và công đoạn.</summary>
    public const int MaxReferences = 8, MaxPromptChars = 4000;

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Provider = {Provider}, Model = {Model}, ApiKey = ***, References = {References.Count}, AspectRatio = {AspectRatio}");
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
    string? ErrorMessage,
    int? ActualWidth = null,
    int? ActualHeight = null,
    bool WasDowngraded = false);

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
    public const string OpenAi = AiProtocol.ProviderOpenAi;

    public static bool IsKnown(string? p) => p is Gemini or OpenAi;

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
    AiEndpoint? Fallback = null,
    // TASK-453: artwork đơn sắc (chì, mực) thì không chấm màu; artwork là cả trang nhiều khung
    bool Monochrome = false,
    bool WholePage = false)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Provider = {Provider}, Model = {Model}, ApiKey = ***, CharacterName = {CharacterName}, Fallback = {Fallback}");
        return true;
    }
}

/// <summary>Backend → AI service (TASK-452): rút mô tả ngoại hình từ MỘT ảnh thiết kế. Category: xem <see cref="VisualDnaFields"/>. ApiKey không log.</summary>
public sealed record VisualDnaRequest(
    string Provider,
    string Model,
    string? ApiKey,
    string Category,
    string Name,
    ImageReference Image,
    int SchemaVersion = AiProtocol.SchemaVersion,
    string? AccountId = null,
    AiEndpoint? Fallback = null)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Provider = {Provider}, Model = {Model}, ApiKey = ***, Category = {Category}, Name = {Name}, Fallback = {Fallback}");
        return true;
    }
}

/// <summary>Succeeded = true, VisualDna = null: AI đọc được ảnh nhưng ảnh không phải thiết kế của đối tượng.</summary>
public sealed record VisualDnaResponse(
    bool Succeeded,
    string? VisualDna,
    string Model,
    long? PromptTokens,
    long? CompletionTokens,
    DateTime StartedAtUtc,
    DateTime CompletedAtUtc,
    string? ErrorCode,
    string? ErrorMessage,
    string? Provider = null,
    bool IsFallbackUsed = false,
    bool PrimaryAuthFailed = false);

/// <summary>Các mục phải rút theo loại đối tượng, đúng thứ tự ghép vào prompt (thứ tự cố định để mọi nhân vật mô tả giống nhau).</summary>
public static class VisualDnaFields
{
    private static readonly Dictionary<string, string[]> ByCategory = new(StringComparer.Ordinal)
    {
        ["Character"] = ["face", "hair", "build", "outfit", "signature"],
        ["Location"] = ["structure", "fixtures", "colors"],
        ["Prop"] = ["shape", "material", "colors", "details"]
    };

    public static IReadOnlyList<string>? For(string? category) => category is null ? null : ByCategory.GetValueOrDefault(category);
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
    bool PrimaryAuthFailed = false,
    // TASK-453: cờ chặn của nhân vật, xem VisionFlags
    IReadOnlyList<string>? Flags = null);

/// <summary>Cờ chặn khi chấm nhân vật (TASK-453): có một cờ là nháp AI không đạt, bất kể điểm.</summary>
public static class VisionFlags
{
    public const string WrongCharacter = "wrongCharacter", ExtraCharacter = "extraCharacter",
        OutfitMismatch = "outfitMismatch", HairOrFaceMismatch = "hairOrFaceMismatch";
    public static readonly IReadOnlyList<string> All = [WrongCharacter, ExtraCharacter, OutfitMismatch, HairOrFaceMismatch];
}
